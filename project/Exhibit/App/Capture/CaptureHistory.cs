using System.IO;
namespace Exhibit.App.Capture;
public static class CaptureHistory
{
    // O(limit) retained entries; callers run directory I/O away from the UI thread.
    public static string[] RecentPaths(string folder, int limit, AlbumStartupScope scope = AlbumStartupScope.Recent, DateTime? localToday = null)
    {
        if (scope is AlbumStartupScope.None or AlbumStartupScope.CurrentLesson) return Array.Empty<string>();
        var today = (localToday ?? DateTime.Today).Date;
        if (limit <= 0 || !Directory.Exists(folder)) return Array.Empty<string>();
        var recent = new PriorityQueue<string, DateTime>();
        foreach (var path in Directory.EnumerateFiles(folder, "*.png", SearchOption.AllDirectories))
        {
            if (path.Contains(Path.DirectorySeparatorChar+".processed"+Path.DirectorySeparatorChar)) continue;
            if (scope == AlbumStartupScope.Today && CaptureDate(path) != today) continue;
            recent.Enqueue(path, File.GetLastWriteTimeUtc(path));
            if (recent.Count > limit) recent.Dequeue();
        }
        var paths = new List<string>(recent.Count);
        while (recent.TryDequeue(out var path, out _)) paths.Add(path);
        return paths.ToArray();
    }
    private static DateTime CaptureDate(string path)
    {
        var day = Path.GetFileName(Path.GetDirectoryName(path));
        if (DateTime.TryParseExact(day, new[]{"yyyy.MM.dd","yyyy-MM-dd"}, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date)) return date.Date;
        var name = Path.GetFileNameWithoutExtension(path);
        if (name.Length >= 8 && DateTime.TryParseExact(name[..8], "yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out date)) return date.Date;
        return File.GetCreationTime(path).Date;
    }
}
