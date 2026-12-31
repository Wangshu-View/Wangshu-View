using System.IO;
using System.Text.Json;
namespace Exhibit.App.Capture;
public static class StorageSettings
{
    private static readonly string Config = Path.Combine(AppContext.BaseDirectory, "data", "storage.json");
    private static string? _folder;
    public static string Folder => _folder ??= Load();
    private static string Load()
    {
        try { var saved = JsonSerializer.Deserialize<string>(File.ReadAllText(Config)); if (!string.IsNullOrWhiteSpace(saved) && Path.IsPathFullyQualified(saved)) return saved; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return Path.Combine(AppContext.BaseDirectory, "data", "captures");
    }
    public static void SetFolder(string folder)
    {
        folder = Path.GetFullPath(folder); Directory.CreateDirectory(folder);
        var probe = Path.Combine(folder, ".exhibit-write-" + Guid.NewGuid().ToString("N"));
        using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
        Directory.CreateDirectory(Path.GetDirectoryName(Config)!);
        File.WriteAllText(Config + ".tmp", JsonSerializer.Serialize(folder)); File.Move(Config + ".tmp", Config, true);
        _folder = folder;
    }
}
