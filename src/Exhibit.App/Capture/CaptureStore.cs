using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Exhibit.App.Capture;

public static class CaptureStore
{
	public static string Folder => StorageSettings.Folder;

	public static Task<string> SaveAsync(CameraPhoto photo)
	{
		return Task.Run(() =>
		{
			DateTime now = DateTime.Now;
			string text = Path.Combine(Folder, now.ToString("yyyy.MM"), now.ToString("yyyy.MM.dd"));
			Directory.CreateDirectory(text);
			string text2 = now.ToString("HH-mm-ss");
			string text3 = Path.Combine(text, text2 + ".png");
			int num = 2;
			while (File.Exists(text3) || File.Exists(text3 + ".tmp"))
			{
				text3 = Path.Combine(text, text2 + "-" + num + ".png");
				num++;
			}
			string text4 = text3 + ".tmp";
			try
			{
				byte[] encoded = photo.Encoded;
				if (encoded == null)
				{
					RawPhoto rawPhoto = photo.Raw ?? throw new InvalidDataException("照片数据为空");
					encoded = EncodePngFast(rawPhoto);
					if (encoded == null)
					{
						using MemoryStream fallback = new MemoryStream();
						BitmapSource val = BitmapSource.Create(rawPhoto.Width, rawPhoto.Height, 96.0, 96.0, PixelFormats.Bgr32, (BitmapPalette)null, (Array)rawPhoto.Pixels, rawPhoto.Width * 4);
						((Freezable)val).Freeze();
						((BitmapEncoder)new PngBitmapEncoder
						{
							Frames = { BitmapFrame.Create(val) }
						}).Save((Stream)fallback);
						encoded = fallback.ToArray();
					}
				}
				using (FileStream fileStream = new FileStream(text4, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072))
				{
					fileStream.Write(encoded);
				}
				File.Move(text4, text3);
				try
				{
					File.WriteAllText(text3 + ".json", JsonSerializer.Serialize(new
					{
						Width = photo.Width,
						Height = photo.Height,
						Method = photo.Method,
						SavedUtc = DateTimeOffset.UtcNow
					}));
				}
				catch (IOException)
				{
				}
				catch (UnauthorizedAccessException)
				{
				}
				return text3;
			}
			catch
			{
				if (File.Exists(text4))
				{
					File.Delete(text4);
				}
				throw;
			}
		});
	}

	/// <summary>
	/// 快速 PNG 编码：直接用 OpenCV 压缩 BGRA→BGR 像素，比 WPF PngBitmapEncoder 快数倍；
	/// 照片仍为无损 PNG 原分辨率。OpenCV 不可用时由调用方回退 WPF 编码。
	/// </summary>
	private static byte[]? EncodePngFast(RawPhoto raw)
	{
		try
		{
			using OpenCvSharp.Mat bgra = new OpenCvSharp.Mat(raw.Height, raw.Width, OpenCvSharp.MatType.CV_8UC4);
			Marshal.Copy(raw.Pixels, 0, bgra.Data, raw.Pixels.Length);
			using OpenCvSharp.Mat bgr = new OpenCvSharp.Mat();
			OpenCvSharp.Cv2.CvtColor(bgra, bgr, OpenCvSharp.ColorConversionCodes.BGRA2BGR);
			OpenCvSharp.Cv2.ImEncode(".png", bgr, out byte[] encoded, new OpenCvSharp.ImageEncodingParam[] { new OpenCvSharp.ImageEncodingParam(OpenCvSharp.ImwriteFlags.PngCompression, 1) });
			return encoded;
		}
		catch (Exception)
		{
			return null;
		}
	}
}
