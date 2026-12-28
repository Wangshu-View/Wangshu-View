using System;
using System.IO;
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
				using (FileStream fileStream = new FileStream(text4, FileMode.CreateNew, FileAccess.Write, FileShare.None))
				{
					if (photo.Encoded != null)
					{
						fileStream.Write(photo.Encoded);
					}
					else
					{
						RawPhoto rawPhoto = photo.Raw ?? throw new InvalidDataException("照片数据为空");
						BitmapSource val = BitmapSource.Create(rawPhoto.Width, rawPhoto.Height, 96.0, 96.0, PixelFormats.Bgr32, (BitmapPalette)null, (Array)rawPhoto.Pixels, rawPhoto.Width * 4);
						((Freezable)val).Freeze();
						((BitmapEncoder)new PngBitmapEncoder
						{
							Frames = { BitmapFrame.Create(val) }
						}).Save((Stream)fileStream);
					}
					fileStream.Flush(flushToDisk: true);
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
}
