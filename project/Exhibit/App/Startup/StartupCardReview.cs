using System;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Exhibit.App.Startup;

internal static class StartupCardReview
{
	internal static void Show()
	{
		StartupCard startupCard = new StartupCard();
		((FrameworkElement)startupCard).Margin = new Thickness(16.0);
		((FrameworkElement)startupCard).Cursor = Cursors.Hand;
		StartupCard card = startupCard;
		Window window = new Window
		{
			Title = "望舒展台 · 启动动画预览（点击重播）",
			Content = card,
			Background = (Brush)Application.Current.FindResource((object)"CanvasBackground"),
			WindowStartupLocation = (WindowStartupLocation)1,
			SizeToContent = (SizeToContent)3,
			ResizeMode = (ResizeMode)0
		};
		((UIElement)card).MouseLeftButtonUp += (object _, MouseButtonEventArgs _) =>
		{
			card.Play(keepLightTurning: true);
		};
		((UIElement)window).PreviewKeyDown += (object _, KeyEventArgs e) =>
		{
			if ((int)e.Key == 13)
			{
				window.Close();
			}
			else if ((int)e.Key == 18)
			{
				card.Play(keepLightTurning: true);
			}
		};
		card.SetFrame(0.0);
		window.Show();
		card.Play(keepLightTurning: true);
	}

	internal static void Export(string directory)
	{
		Directory.CreateDirectory(directory);
		StartupCard startupCard = new StartupCard();
		((UIElement)startupCard).Measure(new Size(((FrameworkElement)startupCard).Width, ((FrameworkElement)startupCard).Height));
		((UIElement)startupCard).Arrange(new Rect(0.0, 0.0, ((FrameworkElement)startupCard).Width, ((FrameworkElement)startupCard).Height));
		((UIElement)startupCard).UpdateLayout();
		startupCard.SetFrame(820.0);
		RenderTargetBitmap val = new RenderTargetBitmap((int)((FrameworkElement)startupCard).Width * 2, (int)((FrameworkElement)startupCard).Height * 2, 192.0, 192.0, PixelFormats.Pbgra32);
		val.Render((Visual)(object)startupCard);
		PngBitmapEncoder val2 = new PngBitmapEncoder();
		((BitmapEncoder)val2).Frames.Add(BitmapFrame.Create((BitmapSource)(object)val));
		using (FileStream fileStream = File.Create(Path.Combine(directory, "启动卡片.png")))
		{
			((BitmapEncoder)val2).Save((Stream)fileStream);
		}
		GifBitmapEncoder val3 = new GifBitmapEncoder();
		int num = (int)Math.Ceiling(24.600246002460025);
		for (int i = 0; i <= num; i++)
		{
			startupCard.SetFrame((double)i * 33.333);
			((UIElement)startupCard).UpdateLayout();
			RenderTargetBitmap val4 = new RenderTargetBitmap((int)((FrameworkElement)startupCard).Width, (int)((FrameworkElement)startupCard).Height, 96.0, 96.0, PixelFormats.Pbgra32);
			DrawingVisual val5 = new DrawingVisual();
			DrawingContext val6 = val5.RenderOpen();
			try
			{
				val6.DrawRectangle((Brush)Application.Current.FindResource((object)"CanvasBackground"), (Pen)null, new Rect(0.0, 0.0, ((FrameworkElement)startupCard).Width, ((FrameworkElement)startupCard).Height));
			}
			finally
			{
				((IDisposable)val6)?.Dispose();
			}
			val4.Render((Visual)(object)val5);
			val4.Render((Visual)(object)startupCard);
			((BitmapEncoder)val3).Frames.Add(BitmapFrame.Create((BitmapSource)(object)val4));
		}
		using MemoryStream memoryStream = new MemoryStream();
		((BitmapEncoder)val3).Save((Stream)memoryStream);
		File.WriteAllBytes(Path.Combine(directory, "启动动画.gif"), ApplyGifTiming(memoryStream.ToArray(), num));
	}

	private static byte[] ApplyGifTiming(byte[] bytes, int finalFrame)
	{
		int i = 13;
		if ((bytes[10] & 0x80) != 0)
		{
			i += 3 * (1 << (bytes[10] & 7) + 1);
		}
		int num = i;
		int num2 = 0;
		for (; i < bytes.Length; i++)
		{
			byte b = bytes[i++];
			if (b == 59)
			{
				break;
			}
			switch (b)
			{
			case 33:
				if (bytes[i++] == 249)
				{
					int num3;
					if (num2 == finalFrame)
					{
						num3 = 75;
					}
					else
					{
						num3 = ((num2 % 3 == 2) ? 4 : 3);
					}
					bytes[i + 2] = (byte)num3;
					bytes[i + 3] = 0;
					num2++;
				}
				break;
			case 44:
			{
				byte b2 = bytes[i + 8];
				i += 9;
				if ((b2 & 0x80) != 0)
				{
					i += 3 * (1 << (b2 & 7) + 1);
				}
				i++;
				break;
			}
			default:
				throw new InvalidDataException("Unexpected GIF block.");
			}
			for (; bytes[i] != 0; i += 1 + bytes[i])
			{
			}
		}
		if (num2 != finalFrame + 1)
		{
			throw new InvalidDataException("Unexpected GIF frame count.");
		}
		byte[] array = new byte[19]
		{
			33, 255, 11, 78, 69, 84, 83, 67, 65, 80,
			69, 50, 46, 48, 3, 1, 0, 0, 0
		};
		using MemoryStream memoryStream = new MemoryStream(bytes.Length + array.Length);
		memoryStream.Write(bytes, 0, num);
		memoryStream.Write(array);
		memoryStream.Write(bytes, num, bytes.Length - num);
		return memoryStream.ToArray();
	}
}
