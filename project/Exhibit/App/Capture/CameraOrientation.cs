using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace Exhibit.App.Capture;

public static class CameraOrientation
{
    public static int Effective(CameraPreference? preference, int width, int height)
    {
        var rotation = ((preference?.Rotation ?? 0) % 360 + 360) % 360;
        // Set a base orientation first, then apply the user's explicit quarter turn.
        // All four rotation choices must remain distinct even with portrait selected.
        if (preference?.Orientation == "Portrait" && width > height || preference?.Orientation == "Landscape" && height > width) rotation = (rotation + 90) % 360;
        return rotation;
    }
    public static CameraPhoto Rotate(CameraPhoto photo, int rotation)
    {
        if (rotation == 0) return photo;
        BitmapSource bitmap;
        using var stream = photo.Encoded is not null ? new MemoryStream(photo.Encoded) : null;
        if (stream is not null) bitmap = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        else
        {
            var raw = photo.Raw ?? throw new InvalidDataException("照片数据为空");
            bitmap = BitmapSource.Create(raw.Width, raw.Height, 96, 96, PixelFormats.Bgr32, null, raw.Pixels, raw.Width * 4);
        }
        var transformed = new TransformedBitmap(bitmap, new RotateTransform(rotation));
        var bgra = new FormatConvertedBitmap(transformed, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[checked(bgra.PixelWidth * bgra.PixelHeight * 4)]; bgra.CopyPixels(pixels, bgra.PixelWidth * 4, 0);
        return new(null, new(pixels, bgra.PixelWidth, bgra.PixelHeight), bgra.PixelWidth, bgra.PixelHeight, photo.Method + $" · 旋转{rotation}°");
    }
}
