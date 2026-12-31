using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Exhibit.Core;

namespace Exhibit.App.Annotations;

/// <summary>One throttled writer, immutable snapshots, per-version sidecars and atomic replacement.</summary>
internal sealed class AnnotationStore
{
    private readonly Dictionary<string, Task<Entry>> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(400) };
    private Task _saving = Task.CompletedTask;
    private bool _closing;
    public event Action<string>? Notice;

    public AnnotationStore()
    {
        _timer.Tick += (_, _) =>
        {
            if (!_saving.IsCompleted || _closing) return;
            var entry = ReadyEntries().FirstOrDefault(e => e.Document.Revision != e.SavedRevision && !e.Document.IsErasing && Environment.TickCount64 - e.DirtyAt > 700);
            if (entry is not null) _saving = SaveAsync(entry);
        };
        _timer.Start();
    }

    public async Task<AnnotationDocument> OpenAsync(string root, string? source, CanvasPage page)
    {
        root = Path.GetFullPath(root);
        var relative = source is null ? "demo-v1" : Path.GetRelativePath(root, Path.GetFullPath(source));
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(relative.ToUpperInvariant())));
        var path = Path.Combine(root, ".annotations", key + ".json");
        // A replacement file at the same path must never inherit unrelated annotations.
        var stamp = source is null ? "demo-v1" : await Task.Run(() =>
        {
            var file = new FileInfo(source);
            return file.Length + ":" + file.LastWriteTimeUtc.Ticks;
        });
        var cacheKey = path + ":" + stamp;
        if (!_entries.TryGetValue(cacheKey, out var loading)) _entries[cacheKey] = loading = LoadAsync(path, stamp, page);
        return (await loading).Document;
    }

    private async Task<Entry> LoadAsync(string path, string stamp, CanvasPage page)
    {
        var loaded = await Task.Run(() => Read(path, stamp, page));
        var document = new AnnotationDocument();
        document.Notice += message => Notice?.Invoke(message);
        var entry = new Entry(document, path, stamp, page);
        if (loaded.Data is { } data)
        {
            var batch = 0;
            foreach (var stored in data.Strokes)
            {
                document.Load([InkBuilder.Restore(ToRecord(stored))]);
                if (++batch % 32 == 0) await Dispatcher.Yield(DispatcherPriority.Background);
            }
        }
        if (loaded.Message is { } message) Notice?.Invoke(message);
        document.Changed += () =>
        {
            entry.DirtyAt = Environment.TickCount64;
            // A shared budget prevents many pages from each retaining their own full allowance.
            var ready = ReadyEntries().ToArray();
            var total = ready.Sum(e => e.Document.HistoryBytes);
            foreach (var old in ready.OrderBy(e => e.DirtyAt))
                while (total > 64 * 1024 * 1024)
                {
                    var before = old.Document.HistoryBytes;
                    if (!old.Document.TrimOldestHistory()) break;
                    total -= before - old.Document.HistoryBytes;
                }
        };
        return entry;
    }

    private static (SavedInk? Data, string? Message) Read(string path, string stamp, CanvasPage page)
    {
        Exception? failure = null;
        foreach (var candidate in new[] { path, path + ".bak" })
        {
            if (!File.Exists(candidate)) continue;
            try
            {
                var file = new FileInfo(candidate);
                if (file.Length > 64 * 1024 * 1024) throw new InvalidDataException("批注文件超过64MB读取预算");
                var data = JsonSerializer.Deserialize<SavedInk>(File.ReadAllText(candidate)) ?? throw new InvalidDataException("批注文件为空");
                Validate(data, stamp, page);
                return (data, candidate == path ? null : "批注文件异常，已从上一份备份恢复");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or ArgumentException or FormatException or OverflowException or NotSupportedException)
            { failure = error; }
        }
        return (null, failure is null ? null : "批注暂未恢复，旧文件已保留：" + failure.Message);
    }

    private async Task SaveAsync(Entry entry)
    {
        if (entry.Document.IsErasing) return;
        var revision = entry.Document.Revision;
        // Only reference immutable stroke records here; geometry is never sent to the worker.
        var records = entry.Document.Strokes.Cast<CachedInkStroke>().Select(s => s.Record).ToArray();
        try
        {
            await Task.Run(() =>
            {
                var data = new SavedInk(3, 3, entry.Stamp, entry.Page.Width, entry.Page.Height, entry.Page.PixelWidth, entry.Page.PixelHeight, records.Select(ToStored).ToArray());
                Directory.CreateDirectory(Path.GetDirectoryName(entry.Path)!);
                var temp = entry.Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    { JsonSerializer.Serialize(stream, data); stream.Flush(true); }
                    if (File.Exists(entry.Path)) File.Replace(temp, entry.Path, entry.Path + ".bak", true);
                    else File.Move(temp, entry.Path);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            });
            entry.SavedRevision = revision;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            entry.DirtyAt = Environment.TickCount64 + 5000;
            Notice?.Invoke("批注仍在内存中，保存失败：" + error.Message);
        }
    }

    public async Task FlushAsync()
    {
        _closing = true;
        _timer.Stop();
        await _saving;
        foreach (var pending in _entries.Values.ToArray())
        {
            Entry entry;
            try { entry = await pending; } catch (IOException) { continue; }
            if (entry.Document.Revision != entry.SavedRevision) await SaveAsync(entry);
        }
    }

    private IEnumerable<Entry> ReadyEntries() => _entries.Values.Where(t => t.IsCompletedSuccessfully).Select(t => t.Result);

    private static void Validate(SavedInk data, string stamp, CanvasPage page)
    {
        if (data.Format is not (1 or 2 or 3) || data.Algorithm is not (1 or 2 or 3) || data.Stamp != stamp || data.Width != page.Width || data.Height != page.Height ||
            data.PixelWidth != page.PixelWidth || data.PixelHeight != page.PixelHeight || data.Strokes is null || data.Strokes.Length > AnnotationDocument.MaxStrokes)
            throw new InvalidDataException("批注版本或照片身份不匹配");
        long points = 0, rawPoints = 0;
        foreach (var stroke in data.Strokes)
        {
            if (stroke is null || !Enum.IsDefined(stroke.Kind) || !Enum.IsDefined(stroke.Source) || !double.IsFinite(stroke.Width) || stroke.Width is < .01 or > 4096 || stroke.Algorithm is not (1 or 2 or 3) ||
                stroke.Points is not { Length: > 0 } || (points += stroke.Points.Length) > AnnotationDocument.MaxPoints)
                throw new InvalidDataException("批注数据超过预算或笔刷无效");
            if(stroke.StablePrefixCount < 0 || stroke.StablePrefixCount >= stroke.Points.Length || stroke.StablePrefixCount % 32 != 0)
                throw new InvalidDataException("批注缓存边界无效");
            _ = (Color)ColorConverter.ConvertFromString(stroke.Color);
            var lastTime = double.NegativeInfinity;
            foreach (var p in stroke.Points)
            {
                if (p is not { Length: 8 or 10 } || p.Any(v => !double.IsFinite(v)) || p[0] < 0 || p[0] > page.Width || p[1] < 0 || p[1] > page.Height ||
                    p[4] < lastTime || p[5] != -1 && p[5] is < 0 or > 1 || p[6] is <= 0 or > 4096 || p[7] is < 0 or > 1)
                    throw new InvalidDataException("批注点数据无效");
                if (p.Length == 10 && (p[8] < -4096 || p[8] > page.Width + 4096 || p[9] < -4096 || p[9] > page.Height + 4096))
                    throw new InvalidDataException("批注平滑点超出范围");
                lastTime = p[4];
            }
            if (stroke.RawPoints is { } raw)
            {
                if ((rawPoints += raw.Length) > AnnotationDocument.MaxPoints * 2L) throw new InvalidDataException("批注原始输入超过预算");
                lastTime = double.NegativeInfinity;
                foreach (var p in raw)
                {
                    if (p is not { Length: 6 } || p.Any(v => !double.IsFinite(v)) || p[0] < 0 || p[0] > page.Width || p[1] < 0 || p[1] > page.Height ||
                        p[4] < lastTime || p[5] != -1 && p[5] is < 0 or > 1) throw new InvalidDataException("批注原始输入无效");
                    lastTime = p[4];
                }
            }
        }
    }

    private static StoredStroke ToStored(RecordedInk record) => new(record.Settings.Kind, record.Settings.Color.ToString(), record.Settings.Width, record.Source,
        record.Samples.Select((s, i) => new[] { s.Position.X, s.Position.Y, s.ScreenPosition.X, s.ScreenPosition.Y, s.TimeMs,
            s.DevicePressure is { } pressure ? pressure : -1, record.Nodes[i].Radius, record.Nodes[i].Pressure,
            record.Nodes[i].Position.X, record.Nodes[i].Position.Y }).ToArray(), record.Algorithm, record.StablePrefixCount,
        record.RawSamples?.Select(s => new[] { s.Position.X, s.Position.Y, s.ScreenPosition.X, s.ScreenPosition.Y, s.TimeMs, s.DevicePressure is { } p ? p : -1 }).ToArray());

    private static RecordedInk ToRecord(StoredStroke stored) => new(new(stored.Kind, (Color)ColorConverter.ConvertFromString(stored.Color), stored.Width), stored.Source,
        stored.Points.Select(p => new InkSample(new(p[0], p[1]), new(p[2], p[3]), p[4], p[5] < 0 ? null : (float)p[5])).ToArray(),
        stored.Points.Select(p => new InkNode(p.Length == 10 ? new(p[8], p[9]) : new(p[0], p[1]), p[6], (float)p[7])).ToArray(), stored.Algorithm, stored.StablePrefixCount,
        stored.RawPoints?.Select(p => new InkSample(new(p[0], p[1]), new(p[2], p[3]), p[4], p[5] < 0 ? null : (float)p[5])).ToArray());

    private sealed class Entry(AnnotationDocument document, string path, string stamp, CanvasPage page)
    {
        public AnnotationDocument Document { get; } = document;
        public string Path { get; } = path;
        public string Stamp { get; } = stamp;
        public CanvasPage Page { get; } = page;
        public long SavedRevision { get; set; }
        public long DirtyAt { get; set; }
    }
    private sealed record SavedInk(int Format, int Algorithm, string Stamp, double Width, double Height, double PixelWidth, double PixelHeight, StoredStroke[] Strokes);
    private sealed record StoredStroke(BrushKind Kind, string Color, double Width, PointerSource Source, double[][] Points, int Algorithm = 1, int StablePrefixCount = 0, double[][]? RawPoints = null);
}
