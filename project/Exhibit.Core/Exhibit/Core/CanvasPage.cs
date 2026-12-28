using System;

namespace Exhibit.Core;

public sealed class CanvasPage
{
	public const double DefaultWidth = 7200.0;

	public const double DefaultHeight = 9600.0;

	private const double ImageAreaWidth = 1152.0;

	private const double ImageAreaHeight = 1728.0;

	private const double FitPadding = 72.0;

	public Guid Id { get; } = Guid.NewGuid();

	public double Width { get; }

	public double Height { get; }

	public double PixelWidth { get; }

	public double PixelHeight { get; }

	public RectD ImageBounds { get; }

	public Viewport View { get; } = new Viewport();

	public double ViewWidth { get; private set; }

	public double ViewHeight { get; private set; }

	public CanvasPage(double pixelWidth, double pixelHeight, double width = 7200.0, double height = 9600.0)
	{
		if (!Valid(pixelWidth) || !Valid(pixelHeight) || !Valid(width) || !Valid(height))
		{
			throw new ArgumentOutOfRangeException("pixelWidth", "Image and page dimensions must be positive and finite.");
		}
		Width = width;
		Height = height;
		PixelWidth = pixelWidth;
		PixelHeight = pixelHeight;
		double num = Math.Min(Math.Min(width * 0.8, 1152.0) / pixelWidth, Math.Min(height * 0.8, 1728.0) / pixelHeight);
		double num2 = pixelWidth * num;
		double num3 = pixelHeight * num;
		ImageBounds = new RectD((width - num2) / 2.0, (height - num3) / 2.0, num2, num3);
	}

	public void ResizeView(double width, double height)
	{
		if (Valid(width) && Valid(height) && (ViewWidth != width || ViewHeight != height))
		{
			bool num = ViewWidth == 0.0 || View.IsFitted;
			View.SetMinimumScale(Math.Max(width / Width, height / Height), new PointD(width / 2.0, height / 2.0));
			if (num)
			{
				View.FitRegion(ImageBounds, width, height, 72.0);
			}
			else
			{
				View.Pan(new PointD((width - ViewWidth) / 2.0, (height - ViewHeight) / 2.0));
			}
			ViewWidth = width;
			ViewHeight = height;
			ConstrainView();
		}
	}

	public void FitView()
	{
		View.FitRegion(ImageBounds, ViewWidth, ViewHeight, 72.0);
		ConstrainView();
	}

	public void ConstrainView()
	{
		View.Constrain(Width, Height, ViewWidth, ViewHeight);
	}

	public PointD PixelToCanvas(PointD p)
	{
		return new PointD(ImageBounds.X + p.X * ImageBounds.Width / PixelWidth, ImageBounds.Y + p.Y * ImageBounds.Height / PixelHeight);
	}

	public PointD CanvasToPixel(PointD p)
	{
		return new PointD((p.X - ImageBounds.X) * PixelWidth / ImageBounds.Width, (p.Y - ImageBounds.Y) * PixelHeight / ImageBounds.Height);
	}

	private static bool Valid(double v)
	{
		if (double.IsFinite(v))
		{
			return v > 0.0;
		}
		return false;
	}
}
