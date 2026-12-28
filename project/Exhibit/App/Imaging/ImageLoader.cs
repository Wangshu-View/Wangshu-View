using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Exhibit.App.Imaging;

public static class ImageLoader
{
	private sealed class LoadActivity : IDisposable
	{
		public LoadActivity()
		{
			int num = Interlocked.Increment(ref ActiveLoads);
			int peakLoads;
			do
			{
				peakLoads = PeakLoads;
			}
			while (num > peakLoads && Interlocked.CompareExchange(ref PeakLoads, num, peakLoads) != peakLoads);
		}

		public void Dispose()
		{
			Interlocked.Decrement(ref ActiveLoads);
			Interlocked.Increment(ref CompletedLoads);
		}
	}

	internal static int ActiveLoads;

	internal static int PeakLoads;

	internal static int CompletedLoads;

	public static (int Width, int Height, BitmapSource Thumbnail) LoadThumbnail(string path, int maxEdge = 192)
	{
		using FileStream fileStream = File.OpenRead(path);
		BitmapDecoder val = BitmapDecoder.Create((Stream)fileStream, (BitmapCreateOptions)2, (BitmapCacheOption)2);
		int pixelWidth = ((BitmapSource)val.Frames[0]).PixelWidth;
		int pixelHeight = ((BitmapSource)val.Frames[0]).PixelHeight;
		if ((long)pixelWidth * (long)pixelHeight > 40000000)
		{
			throw new NotSupportedException("图片超过4000万像素预算，未自动降低画质。");
		}
		fileStream.Position = 0L;
		BitmapImage val2 = new BitmapImage();
		val2.BeginInit();
		val2.CacheOption = (BitmapCacheOption)1;
		if (pixelWidth >= pixelHeight)
		{
			val2.DecodePixelWidth = Math.Min(pixelWidth, maxEdge);
		}
		else
		{
			val2.DecodePixelHeight = Math.Min(pixelHeight, maxEdge);
		}
		val2.StreamSource = fileStream;
		val2.EndInit();
		((Freezable)val2).Freeze();
		return (Width: pixelWidth, Height: pixelHeight, Thumbnail: (BitmapSource)(object)val2);
	}

	public static BitmapSource CreateThumbnail(BitmapSource image)
	{
		double num = Math.Min(192.0 / (double)image.PixelWidth, 192.0 / (double)image.PixelHeight);
		int num2 = Math.Max(1, (int)((double)image.PixelWidth * num));
		int num3 = Math.Max(1, (int)((double)image.PixelHeight * num));
		DrawingVisual val = new DrawingVisual();
		DrawingContext val2 = val.RenderOpen();
		try
		{
			val2.DrawImage((ImageSource)(object)image, new Rect(0.0, 0.0, (double)num2, (double)num3));
		}
		finally
		{
			((IDisposable)val2)?.Dispose();
		}
		RenderTargetBitmap val3 = new RenderTargetBitmap(num2, num3, 96.0, 96.0, PixelFormats.Pbgra32);
		val3.Render((Visual)(object)val);
		((Freezable)val3).Freeze();
		return (BitmapSource)val3;
	}

	public static BitmapSource Load(string path)
	{
		using (new LoadActivity())
		{
			using FileStream fileStream = File.OpenRead(path);
			BitmapFrame val = BitmapDecoder.Create((Stream)fileStream, (BitmapCreateOptions)1, (BitmapCacheOption)2).Frames[0];
			if ((long)((BitmapSource)val).PixelWidth * (long)((BitmapSource)val).PixelHeight > 40000000)
			{
				throw new NotSupportedException("当前原型支持不超过4000万像素的图片，未自动降低画质。");
			}
			fileStream.Position = 0L;
			BitmapImage val2 = new BitmapImage();
			val2.BeginInit();
			val2.CacheOption = (BitmapCacheOption)1;
			val2.CreateOptions = (BitmapCreateOptions)1;
			val2.StreamSource = fileStream;
			val2.EndInit();
			((Freezable)val2).Freeze();
			return (BitmapSource)val2;
		}
	}
}
