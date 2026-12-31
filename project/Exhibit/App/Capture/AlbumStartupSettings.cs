using System.IO;
using System.Text.Json;
namespace Exhibit.App.Capture;
public enum AlbumStartupScope { None, Today, Recent, CurrentLesson }
public static class AlbumStartupSettings
{
    private static string Config => Path.Combine(AppContext.BaseDirectory, "data", "album-startup.json");
    public static AlbumStartupScope Load()
    {
        try { return Enum.TryParse<AlbumStartupScope>(JsonSerializer.Deserialize<string>(File.ReadAllText(Config)), out var scope) && scope is AlbumStartupScope.None or AlbumStartupScope.Today or AlbumStartupScope.Recent ? scope : AlbumStartupScope.Recent; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return AlbumStartupScope.Recent; }
    }
    public static void Save(AlbumStartupScope scope)
    {
        if (scope is not (AlbumStartupScope.None or AlbumStartupScope.Today or AlbumStartupScope.Recent)) throw new ArgumentOutOfRangeException(nameof(scope));
        Directory.CreateDirectory(Path.GetDirectoryName(Config)!);
        File.WriteAllText(Config + ".tmp", JsonSerializer.Serialize(scope.ToString())); File.Move(Config + ".tmp", Config, true);
    }
}
