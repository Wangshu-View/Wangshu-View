using System.IO;
namespace Exhibit.Core;
public sealed record BatchExportItem(string Name, string? SourcePath, byte[]? PngData = null);
public sealed record BatchExportResult(int Exported, IReadOnlyList<string> Failed);
/// <summary>Copies originals without overwriting sources or existing destination files.</summary>
public static class BatchExporter
{
    public static BatchExportResult Export(IReadOnlyList<BatchExportItem> items, string folder)
    {
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException(folder);
        var exported = 0;
        var failed = new List<string>();
        foreach (var item in items)
        {
            string? created = null;
            try
            {
                var name = item.SourcePath is null ? Path.GetFileNameWithoutExtension(item.Name) + ".png" : Path.GetFileName(item.SourcePath);
                foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
                if (string.IsNullOrWhiteSpace(name)) name = "image.png";
                var stem = Path.GetFileNameWithoutExtension(name);
                var extension = Path.GetExtension(name);
                var target = Path.Combine(folder, name);
                for (var suffix = 2; File.Exists(target) || Directory.Exists(target); suffix++)
                    target = Path.Combine(folder, $"{stem} ({suffix}){extension}");
                using var source = item.SourcePath is null
                    ? (Stream)new MemoryStream(item.PngData ?? throw new InvalidDataException("No image data"))
                    : File.OpenRead(item.SourcePath);
                using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { created = target; source.CopyTo(output); }
                exported++;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                if (created is not null) { try { File.Delete(created); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
                failed.Add(item.Name);
            }
        }
        return new(exported, failed);
    }
}
