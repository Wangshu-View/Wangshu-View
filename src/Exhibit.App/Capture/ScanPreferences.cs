using System.IO;
using System.Text.Json;
namespace Exhibit.App.Capture;
public enum ScanPresetChoice { OriginalColor, Comfortable, Clean, Pencil }
public static class ScanPreferences
{
    private static string Config => Path.Combine(AppContext.BaseDirectory, "data", "scan-preferences.json");
    public static ScanPresetChoice Load()
    {
        try { var value = JsonSerializer.Deserialize<ScanPresetChoice>(File.ReadAllText(Config)); return Enum.IsDefined(value) ? value : ScanPresetChoice.Comfortable; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return ScanPresetChoice.Comfortable; }
    }
    public static void Save(ScanPresetChoice value)
    {
        if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
        Directory.CreateDirectory(Path.GetDirectoryName(Config)!);
        File.WriteAllText(Config + ".tmp", JsonSerializer.Serialize(value)); File.Move(Config + ".tmp", Config, true);
    }
}
