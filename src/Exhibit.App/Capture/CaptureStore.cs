using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenCvSharp;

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
            var encoded = photo.Encoded;
            if (encoded is null)
            {
                var raw = photo.Raw ?? throw new InvalidDataException("照片数据为空");
                encoded = EncodePngFast(raw);
                if (encoded is null)
                {
                    using var fallback = new MemoryStream();
                    var bitmap = BitmapSource.Create(raw.Width, raw.Height, 96, 96, PixelFormats.Bgr32, null, raw.Pixels, raw.Width * 4);
                    bitmap.Freeze();
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    encoder.Save(fallback);
                    encoded = fallback.ToArray();
                }
            }
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072))
            {
                file.Write(encoded);
            }
            File.Move(temp, final);
            // Sidecar is diagnostic metadata; a metadata failure must not discard a saved original.
            try { File.WriteAllText(final + ".json", JsonSerializer.Serialize(new { photo.Width, photo.Height, photo.Method, SavedUtc = DateTimeOffset.UtcNow })); }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
            return final;
        }
        catch { if (File.Exists(temp)) File.Delete(temp); throw; }
    });

    /// <summary>快速 PNG 编码：OpenCV 压缩 BGRA→BGR（无损 PNG，压缩级别 1）；失败返回 null 由调用方回退 WPF 编码。</summary>
    private static byte[]? EncodePngFast(RawPhoto raw)
    {
        try
        {
            using var bgra = new Mat(raw.Height, raw.Width, MatType.CV_8UC4);
            Marshal.Copy(raw.Pixels, 0, bgra.Data, raw.Pixels.Length);
            using var bgr = new Mat();
            Cv2.CvtColor(bgra, bgr, ColorConversionCodes.BGRA2BGR);
            Cv2.ImEncode(".png", bgr, out byte[] encoded, new ImageEncodingParam[] { new ImageEncodingParam(ImwriteFlags.PngCompression, 1) });
            return encoded;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
