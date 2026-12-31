using System.IO;
using System.Text.Json;
using System.Diagnostics;
using Windows.Media.Devices;

namespace Exhibit.App.Capture;

public sealed record FocusCalibrationSample(double ObservedSeconds, double? HardwareSeconds, bool CommandTriggered);
internal sealed class FocusCalibrationTrial(long started, bool commandTriggered)
{
    private bool _searchSeen;
    private double? _hardwareSeconds;
    public double Elapsed(long now) => Stopwatch.GetElapsedTime(started, now).TotalSeconds;
    public void Observe(CameraFocusStatus state, long now)
    {
        if (!state.Connected || state.Error is not null || Elapsed(now) is < 0 or > 60) return;
        if (state.State == MediaCaptureFocusState.Searching) _searchSeen = true;
        if (_searchSeen && state.IsFocused) _hardwareSeconds ??= Elapsed(now);
    }
    public FocusCalibrationSample Confirm(long now)
    {
        var seconds = Elapsed(now);
        if (!double.IsFinite(seconds) || seconds is < .15 or > 60) throw new InvalidOperationException("本次计时无效，请重新测量。");
        return new(seconds, _hardwareSeconds, commandTriggered);
    }
}
public sealed record FocusCalibrationProfile(string DeviceId, string ModeId, FocusCalibrationSample[] Samples, DateTimeOffset SavedAt)
{
    public double TypicalSeconds => Samples.Select(s => s.ObservedSeconds).Order().ElementAt(1);
    public double MinSeconds => Samples.Min(s => s.ObservedSeconds);
    public double MaxSeconds => Samples.Max(s => s.ObservedSeconds);
    public bool Valid => !string.IsNullOrWhiteSpace(DeviceId) && !string.IsNullOrWhiteSpace(ModeId) && Samples is { Length: 3 }
        && Samples.All(s => s is not null && double.IsFinite(s.ObservedSeconds) && s.ObservedSeconds is >= .15 and <= 60
            && (s.HardwareSeconds is null || double.IsFinite(s.HardwareSeconds.Value) && s.HardwareSeconds is >= 0 and <= 60));
}

public static class FocusCalibrationStore
{
    private static string FilePath => Path.Combine(AppContext.BaseDirectory, "data", "focus-calibrations.json");
    public static FocusCalibrationProfile? Find(string deviceId, string modeId)
        => Read(FilePath).LastOrDefault(p => p.DeviceId == deviceId && p.ModeId == modeId);
    internal static FocusCalibrationProfile[] Read(string path)
    {
        try { return (JsonSerializer.Deserialize<FocusCalibrationProfile[]>(File.ReadAllText(path)) ?? [])
            .Where(p => p is not null && p.Valid).ToArray(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        { return []; }
    }
    public static void Save(FocusCalibrationProfile profile) => Save(profile, FilePath);
    internal static void Save(FocusCalibrationProfile profile, string path)
    {
        if (!profile.Valid) throw new ArgumentException("请完成三次有效测量后保存。");
        var profiles = Read(path).Where(p => p.DeviceId != profile.DeviceId || p.ModeId != profile.ModeId).Append(profile).ToArray();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + ".tmp";
        try { File.WriteAllText(temp, JsonSerializer.Serialize(profiles)); File.Move(temp, path, true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
