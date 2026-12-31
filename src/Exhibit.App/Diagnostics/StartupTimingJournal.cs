using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;

namespace Exhibit.App.Diagnostics;

/// <summary>Local startup measurements. Disk writes are serialized off the UI thread.</summary>
internal static class StartupTimingJournal
{
    internal const string FileName = "startup-timing.txt";
    private static readonly object Gate = new();
    private static readonly HashSet<string> Recorded = new();
    private static readonly StringBuilder Pending = new();
    private static Task _writes = Task.CompletedTask;
    private static long _managedEntry;
    private static double _beforeManagedEntry;
    private static bool _windowReady, _cameraReady, _published;

    internal static bool Enabled => _managedEntry != 0;
    internal static long ManagedEntry => _managedEntry;

    internal static void Begin()
    {
        _managedEntry = Stopwatch.GetTimestamp();
        var now = DateTimeOffset.Now;
        var launch = $"{now:yyyy-MM-dd HH:mm:ss.fff} / PID {Environment.ProcessId}";
        try
        {
            using var process = Process.GetCurrentProcess();
            _beforeManagedEntry = Math.Max(0, (now.UtcDateTime - process.StartTime.ToUniversalTime()).TotalMilliseconds);
        }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _beforeManagedEntry = 0;
        }
        Enqueue($"{Environment.NewLine}=== {launch} ==={Environment.NewLine}");
        RecordDuration("进程启动到程序入口", _beforeManagedEntry, _managedEntry, "系统时间估算");
    }

    internal static void Record(string stage, long startedAt, string? detail = null, long? finishedAt = null)
    {
        if (!Enabled) return;
        var end = finishedAt ?? Stopwatch.GetTimestamp();
        RecordDuration(stage, Stopwatch.GetElapsedTime(startedAt, end).TotalMilliseconds, end, detail);
    }

    internal static bool RecordOnce(string key, string stage, long startedAt, string? detail = null)
    {
        if (!Enabled) return false;
        lock (Gate)
            if (!Recorded.Add(key)) return false;
        Record(stage, startedAt, detail);
        return true;
    }

    internal static void RecordDuration(string stage, double? durationMs, long finishedAt, string? detail = null)
    {
        if (!Enabled) return;
        var elapsed = _beforeManagedEntry + Stopwatch.GetElapsedTime(_managedEntry, finishedAt).TotalMilliseconds;
        var duration = durationMs is { } value ? Milliseconds(value) : "—";
        var note = string.IsNullOrWhiteSpace(detail) ? "" : $"  {detail.Replace('\r', ' ').Replace('\n', ' ')}";
        Enqueue($"PID {Environment.ProcessId}  {stage,-18}  耗时 {duration,-9}  启动后 {Milliseconds(elapsed)}{note}{Environment.NewLine}");
    }

    private static string Milliseconds(double value)
        => Math.Max(0, value).ToString("0.0", CultureInfo.InvariantCulture) + " ms";

    private static void Enqueue(string line)
    {
        lock (Gate)
        {
            Pending.Append(line);
            if (_published) ScheduleWrite();
        }
    }

    internal static void WindowReady() => FinishInitialPhase(window: true);
    internal static void CameraReady() => FinishInitialPhase(window: false);

    private static void FinishInitialPhase(bool window)
    {
        if (!Enabled) return;
        lock (Gate)
        {
            if (window) _windowReady = true;
            else _cameraReady = true;
            if (!_windowReady || !_cameraReady || _published) return;
            _published = true;
            ScheduleWrite();
        }
    }

    // Called under Gate. Buffer the entire initial measurement until the UI
    // and the first camera attempt have finished so log I/O cannot compete
    // with cold-start reads on a slow USB drive.
    private static void ScheduleWrite()
    {
        if (Pending.Length == 0) return;
        var batch = Pending.ToString();
        Pending.Clear();
        _writes = _writes.ContinueWith(_ => Append(batch), CancellationToken.None,
            TaskContinuationOptions.None, TaskScheduler.Default);
    }

    private static void Append(string line)
    {
        try
        {
            var directory = Path.Combine(AppContext.BaseDirectory, "data", "diagnostics");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, FileName);
            if (File.Exists(path) && new FileInfo(path).Length > 1_000_000)
                File.Move(path, path + ".previous", true);
            File.AppendAllText(path, line, Encoding.UTF8);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
    }

    internal static void Flush()
    {
        Task pending;
        lock (Gate)
        {
            _published = true;
            ScheduleWrite();
            pending = _writes;
        }
        // Only the process exit path flushes. Startup and capture never wait
        // for the diagnostic drive to finish writing.
        try { pending.Wait(TimeSpan.FromSeconds(2)); }
        catch (AggregateException) { }
    }
}
