using System.IO;
using System.Text.Json;
namespace Exhibit.App.Capture;
public sealed record CameraParameter(double Value, bool Automatic = false);
public sealed record CameraPreference(string DeviceId, string? ModeId, string Orientation = "Portrait", int Rotation = 0, Dictionary<string, CameraParameter>? Parameters = null);
public static class CameraPreferences
{
    private static readonly SemaphoreSlim SaveGate = new(1,1);
    private static string FilePath => Path.Combine(AppContext.BaseDirectory, "data", "camera-preferences.json");
    public static CameraPreference? Load()
    { try { return File.Exists(FilePath) ? JsonSerializer.Deserialize<CameraPreference>(File.ReadAllText(FilePath)) : null; } catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; } }
    public static async Task SaveAsync(CameraPreference preference)
    {
        await SaveGate.WaitAsync();
        try { Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!); var temp = FilePath + ".tmp"; await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(preference)); File.Move(temp, FilePath, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        finally { SaveGate.Release(); }
    }
}
