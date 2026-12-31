using System.IO;
using System.Text.Json;
namespace Exhibit.App.Preferences;

public sealed record PresentationPreference(string Theme = "qinghui", bool SoundEnabled = false, string? OutputDevice = null, double Volume = .35, string IconStyle = "layered", bool SelectionBackground = true, string SelectionIconEffect = "layered", int MainInterfacePercent = PresentationSettings.DefaultMainInterfacePercent, bool SharpAlbumThumbnails = false, double? ShutterVolume = null, double? PageVolume = null, bool InterfaceTransitions = true)
{
    [System.Text.Json.Serialization.JsonIgnore] public double EffectiveShutterVolume => Level(ShutterVolume ?? Volume * .7);
    [System.Text.Json.Serialization.JsonIgnore] public double EffectivePageVolume => Level(PageVolume ?? Volume * .55);
    private static double Level(double value) => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : .2;
}

/// <summary>Presentation preferences only; capture and processing never depend on sound playback.</summary>
public static class PresentationSettings
{
    internal const int DefaultMainInterfacePercent = 110;
    internal const int MinimumMainInterfacePercent = 100;
    internal const int MaximumMainInterfacePercent = 150;
    internal const int MainInterfacePercentStep = 5;
    private static string? _testDirectory;
    private static string PathName => Path.Combine(_testDirectory ?? Path.Combine(AppContext.BaseDirectory, "data"), "presentation.json");
    public static PresentationPreference Current { get; private set; } = Load();
    public static event Action? Changed;
    internal static void UseTransientStore(string directory)
    { _testDirectory=directory;Current=Load();ThemeManager.Apply(Current.Theme);Changed?.Invoke(); }
    private static PresentationPreference Load()
    {
        try
        {
            var value = JsonSerializer.Deserialize<PresentationPreference>(File.ReadAllText(PathName)) ?? new();
            return value with { MainInterfacePercent = NormalizeMainInterfacePercent(value.MainInterfacePercent) };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }
    public static void Save(PresentationPreference value)
    {
        value = value with
        {
            ShutterVolume = value.EffectiveShutterVolume, PageVolume = value.EffectivePageVolume,
            Volume = double.IsFinite(value.Volume) ? Math.Clamp(value.Volume, 0, 1) : .35,
            MainInterfacePercent = NormalizeMainInterfacePercent(value.MainInterfacePercent)
        };
        Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);
        File.WriteAllText(PathName + ".tmp", JsonSerializer.Serialize(value));
        File.Move(PathName + ".tmp", PathName, true);
        Current = value; ThemeManager.Apply(value.Theme); Changed?.Invoke();
    }
    private static int NormalizeMainInterfacePercent(int percent)
    {
        if (percent is < MinimumMainInterfacePercent or > MaximumMainInterfacePercent) return DefaultMainInterfacePercent;
        var steps = (percent - MinimumMainInterfacePercent + MainInterfacePercentStep / 2) / MainInterfacePercentStep;
        return MinimumMainInterfacePercent + steps * MainInterfacePercentStep;
    }
}
