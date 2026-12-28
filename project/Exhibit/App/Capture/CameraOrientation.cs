using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Exhibit.App.Capture;

public static class CameraOrientation
{
	public static int Effective(CameraPreference? preference, int width, int height)
	{
		int num = ((preference?.Rotation ?? 0) % 360 + 360) % 360;
		if ((preference?.Orientation == "Portrait" && width > height) || (preference?.Orientation == "Landscape" && height > width))
		{
			num = (num + 90) % 360;
		}
		return num;
	}

	public static CameraPhoto Rotate(CameraPhoto photo, int rotation)
	{
		if (rotation == 0)
		{
			return photo;
		}
		using MemoryStream memoryStream = ((photo.Encoded != null) ? new MemoryStream(photo.Encoded) : null);
		BitmapSource val;
		if (memoryStream != null)
		{
			val = (BitmapSource)(object)BitmapFrame.Create((Stream)memoryStream, (BitmapCreateOptions)1, (BitmapCacheOption)1);
		}
		else
		{
			RawPhoto rawPhoto = photo.Raw ?? throw new InvalidDataException("照片数据为空");
			val = BitmapSource.Create(rawPhoto.Width, rawPhoto.Height, 96.0, 96.0, PixelFormats.Bgr32, (BitmapPalette)null, (Array)rawPhoto.Pixels, rawPhoto.Width * 4);
		}
		FormatConvertedBitmap val2 = new FormatConvertedBitmap((BitmapSource)new TransformedBitmap(val, (Transform)new RotateTransform((double)rotation)), PixelFormats.Bgra32, (BitmapPalette)null, 0.0);
		byte[] array = new byte[checked(((BitmapSource)val2).PixelWidth * ((BitmapSource)val2).PixelHeight * 4)];
		((BitmapSource)val2).CopyPixels((Array)array, ((BitmapSource)val2).PixelWidth * 4, 0);
		return new CameraPhoto(null, new RawPhoto(array, ((BitmapSource)val2).PixelWidth, ((BitmapSource)val2).PixelHeight), ((BitmapSource)val2).PixelWidth, ((BitmapSource)val2).PixelHeight, photo.Method + $" · 旋转{rotation}°");
	}
}
