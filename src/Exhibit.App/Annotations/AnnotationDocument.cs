using System.Windows;
using System.Windows.Ink;

namespace Exhibit.App.Annotations;

internal sealed class AnnotationDocument
{
    public const int MaxPoints = 250_000;
    public const int MaxStrokes = 20_000;
    private const long HistoryBudget = 16 * 1024 * 1024;
    private const int HistoryLimit = 128;
    private readonly LinkedList<InkEdit> _undo = [];
    private readonly Stack<InkEdit> _redo = [];
    private readonly Dictionary<(int, int), HashSet<CachedInkStroke>> _index = [];
    private readonly HashSet<CachedInkStroke> _broadStrokes = [];
    private CachedInkStroke[]? _eraseBefore;
    private long _historyBytes;
    public StrokeCollection Strokes { get; } = new();
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public bool IsErasing => _eraseBefore is not null;
    public long Revision { get; private set; }
    public long HistoryBytes => _historyBytes;
    public int PointCount { get; private set; }
    public event Action? Changed;
    public event Action<string>? Notice;

    public bool TrimOldestHistory()
    {
        if (_undo.First is not { } first) return false;
        _historyBytes -= first.Value.Bytes;
        _undo.RemoveFirst();
        return true;
    }

    public void Load(IEnumerable<CachedInkStroke> strokes)
    {
        foreach (var stroke in strokes) AddAt(Strokes.Count, stroke);
    }

    public void Add(CachedInkStroke stroke)
    {
        if (PointCount + stroke.Record.Nodes.Length > MaxPoints || Strokes.Count >= MaxStrokes)
        { Notice?.Invoke("本页批注已达到容量上限，请换页或先另存批注图"); return; }
        var index = Strokes.Count;
        AddAt(index, stroke);
        Commit(new([], [new(index, stroke)]));
    }

    public void BeginErase() => _eraseBefore ??= Strokes.Cast<CachedInkStroke>().ToArray();

    public void Erase(Point from, Point to, double radius)
    {
        if (_eraseBefore is null) throw new InvalidOperationException("No eraser transaction.");
        var bounds = new Rect(from, to);
        bounds.Inflate(radius, radius);
        var candidates = new HashSet<CachedInkStroke>();
        candidates.UnionWith(_broadStrokes);
        foreach (var cell in Cells(bounds))
            if (_index.TryGetValue(cell, out var strokes)) candidates.UnionWith(strokes);
        foreach (var stroke in candidates)
        {
            if (!bounds.IntersectsWith(stroke.InkBounds)) continue;
            var fragments = InkEraser.Cut(stroke, from, to, radius);
            if (fragments is null) continue;
            if (PointCount - stroke.Record.Nodes.Length + fragments.Sum(s => s.Record.Nodes.Length) > MaxPoints || Strokes.Count - 1 + fragments.Length > MaxStrokes)
            { Notice?.Invoke("本页批注已达到容量上限，请先另存批注图"); continue; }
            var index = Strokes.IndexOf(stroke);
            if (index < 0) continue;
            Remove(stroke);
            foreach (var fragment in fragments) AddAt(index++, fragment);
        }
    }

    public void EndErase(bool commit)
    {
        if (_eraseBefore is not { } before) return;
        _eraseBefore = null;
        var beforeSet = before.ToHashSet();
        var after = Strokes.Cast<CachedInkStroke>().ToArray();
        var afterSet = after.ToHashSet();
        var removed = before.Select((s, i) => new IndexedStroke(i, s)).Where(s => !afterSet.Contains(s.Stroke)).ToArray();
        var added = after.Select((s, i) => new IndexedStroke(i, s)).Where(s => !beforeSet.Contains(s.Stroke)).ToArray();
        if (removed.Length == 0 && added.Length == 0) return;
        var edit = new InkEdit(removed, added);
        if (commit) Commit(edit);
        else Apply(edit, undo: true);
    }

    public void Undo()
    {
        if (_undo.Last is not { } last || IsErasing) return;
        _undo.RemoveLast();
        Apply(last.Value, undo: true);
        _redo.Push(last.Value);
        Notify();
    }

    public void Redo()
    {
        if (IsErasing || !_redo.TryPop(out var edit)) return;
        Apply(edit, undo: false);
        _undo.AddLast(edit);
        Notify();
    }

    private void Commit(InkEdit edit)
    {
        foreach (var stale in _redo) _historyBytes -= stale.Bytes;
        _redo.Clear();
        _undo.AddLast(edit);
        _historyBytes += edit.Bytes;
        while ((_historyBytes > HistoryBudget || _undo.Count > HistoryLimit) && _undo.First is { } first)
        {
            _historyBytes -= first.Value.Bytes;
            _undo.RemoveFirst();
        }
        Notify();
    }

    private void Notify() { Revision++; Changed?.Invoke(); }

    private void Apply(InkEdit edit, bool undo)
    {
        var remove = undo ? edit.Added : edit.Removed;
        var add = undo ? edit.Removed : edit.Added;
        foreach (var item in remove) Remove(item.Stroke);
        foreach (var item in add) AddAt(Math.Min(item.Index, Strokes.Count), item.Stroke);
    }

    private void AddAt(int index, CachedInkStroke stroke)
    {
        Strokes.Insert(index, stroke);
        PointCount += stroke.Record.Nodes.Length;
        if (IsBroad(stroke.InkBounds)) { _broadStrokes.Add(stroke); return; }
        foreach (var cell in Cells(stroke.InkBounds))
        {
            if (!_index.TryGetValue(cell, out var set)) _index[cell] = set = [];
            set.Add(stroke);
        }
    }

    private void Remove(CachedInkStroke stroke)
    {
        Strokes.Remove(stroke);
        PointCount -= stroke.Record.Nodes.Length;
        if (_broadStrokes.Remove(stroke)) return;
        foreach (var cell in Cells(stroke.InkBounds))
            if (_index.TryGetValue(cell, out var set))
            {
                set.Remove(stroke);
                if (set.Count == 0) _index.Remove(cell);
            }
    }

    private static IEnumerable<(int, int)> Cells(Rect bounds)
    {
        const double size = 256;
        if (bounds.IsEmpty) yield break;
        for (var x = (int)Math.Floor(bounds.Left / size); x <= Math.Floor(bounds.Right / size); x++)
            for (var y = (int)Math.Floor(bounds.Top / size); y <= Math.Floor(bounds.Bottom / size); y++) yield return (x, y);
    }

    private static bool IsBroad(Rect bounds) => (Math.Floor(bounds.Right / 256) - Math.Floor(bounds.Left / 256) + 1) *
        (Math.Floor(bounds.Bottom / 256) - Math.Floor(bounds.Top / 256) + 1) > 128;

    private sealed record IndexedStroke(int Index, CachedInkStroke Stroke);
    private sealed record InkEdit(IndexedStroke[] Removed, IndexedStroke[] Added)
    {
        public long Bytes => 128 + Removed.Sum(s => s.Stroke.EstimatedBytes) + Added.Sum(s => s.Stroke.EstimatedBytes);
    }
}
