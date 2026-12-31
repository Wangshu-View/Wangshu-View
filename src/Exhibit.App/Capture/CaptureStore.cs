using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace Exhibit.App.Capture;
public static class CaptureStore
{
    public static string Folder => StorageSettings.Folder;
    public static Task<string> SaveAsync(CameraPhoto photo) => Task.Run(() =>
    {
        var now = DateTime.Now;
        var directory = Path.Combine(Folder, now.ToString("yyyy.MM"), now.ToString("yyyy.MM.dd"));
        Directory.CreateDirectory(directory);
        var name = now.ToString("HH-mm-ss");
        var final = Path.Combine(directory, name + ".png");
        for (var index = 2; File.Exists(final) || File.Exists(final + ".tmp"); index++) final = Path.Combine(directory, name + "-" + index + ".png");
        var temp = final + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (photo.Encoded is not null) file.Write(photo.Encoded);
                else
                {
                    var raw = photo.Raw ?? throw new InvalidDataException("照片数据为空");
                    var bitmap = BitmapSource.Create(raw.Width, raw.Height, 96, 96, PixelFormats.Bgr32, null, raw.Pixels, raw.Width * 4);
                    bitmap.Freeze(); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); encoder.Save(file);
                }
                file.Flush(true);
            }
            File.Move(temp, final);
            // Sidecar is diagnostic metadata; a metadata failure must not discard a saved original.
            try { File.WriteAllText(final + ".json", JsonSerializer.Serialize(new { photo.Width, photo.Height, photo.Method, SavedUtc = DateTimeOffset.UtcNow })); }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
            return final;
        }
        catch { if (File.Exists(temp)) File.Delete(temp); throw; }
    });
}
