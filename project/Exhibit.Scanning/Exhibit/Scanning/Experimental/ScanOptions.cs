namespace Exhibit.Scanning.Experimental;

// Immutable snapshots; ranges are engineering bounds pending classroom tuning.
public sealed record ScanOptions(ScanPreset Preset = ScanPreset.Comfortable,
    double PaperBrightness = 238, double Warmth = 0, double InkStrength = 0.18,
    double BackgroundStrength = 0.85, bool DocResPaperLight = false)
{
    public static ScanOptions For(ScanPreset preset) => preset switch
    {
        ScanPreset.OriginalColor => new(preset, 238, 0, 0, 0),
        ScanPreset.Comfortable => new(preset),
        ScanPreset.Clean => new(preset, 248, 0, 0.4, 1),
        ScanPreset.Pencil => new(preset, 234, 0, 0.10, 0.60),
        _ => throw new ArgumentOutOfRangeException(nameof(preset))
    };
    public void Validate()
    {
        if (!Enum.IsDefined(Preset) || !double.IsFinite(PaperBrightness) || PaperBrightness is < 220 or > 248 ||
            !double.IsFinite(Warmth) || Warmth is < 0 or > 1 || !double.IsFinite(InkStrength) || InkStrength is < 0 or > 0.4 ||
            !double.IsFinite(BackgroundStrength) || BackgroundStrength is < 0 or > 1)
            throw new ArgumentOutOfRangeException(nameof(ScanOptions), "Invalid scan parameters; values are not silently clamped.");
    }
}
