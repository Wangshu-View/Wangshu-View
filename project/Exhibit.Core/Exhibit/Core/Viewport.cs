using System;

namespace Exhibit.Core;

public sealed class Viewport
{
	public const double MinScale = 0.02;

	public const double MaxScale = 8.0;

	public double Scale { get; private set; } = 1.0;

	public double MinimumScale { get; private set; } = 0.02;

	public PointD Offset { get; private set; }

	public bool IsFitted { get; private set; } = true;

	public PointD ToScreen(PointD point)
	{
		return new PointD(point.X * Scale + Offset.X, point.Y * Scale + Offset.Y);
	}

	public PointD ToCanvas(PointD point)
	{
		return new PointD((point.X - Offset.X) / Scale, (point.Y - Offset.Y) / Scale);
	}

	public void Fit(double contentWidth, double contentHeight, double width, double height, double padding = 36.0)
	{
		if (Positive(contentWidth) && Positive(contentHeight) && Positive(width) && Positive(height))
		{
			Scale = Math.Clamp(Math.Min(Math.Max(1.0, width - padding * 2.0) / contentWidth, Math.Max(1.0, height - padding * 2.0) / contentHeight), MinimumScale, 8.0);
			Offset = new PointD((width - contentWidth * Scale) / 2.0, (height - contentHeight * Scale) / 2.0);
			IsFitted = true;
		}
	}

	public void ZoomAt(PointD anchor, double factor)
	{
		if (Finite(anchor) && Positive(factor))
		{
			SetScaleAt(anchor, Math.Clamp(Scale * factor, MinimumScale, 8.0));
		}
	}

	public void FitRegion(RectD region, double width, double height, double padding)
	{
		if (Positive(region.Width) && Positive(region.Height) && Finite(new PointD(region.X, region.Y)) && Positive(width) && Positive(height))
		{
			Fit(region.Width, region.Height, width, height, padding);
			Offset = new PointD(Offset.X - region.X * Scale, Offset.Y - region.Y * Scale);
		}
	}

	public void SetScaleAt(PointD anchor, double scale)
	{
		if (Finite(anchor) && Positive(scale))
		{
			PointD pointD = ToCanvas(anchor);
			Scale = Math.Clamp(scale, MinimumScale, 8.0);
			Offset = new PointD(anchor.X - pointD.X * Scale, anchor.Y - pointD.Y * Scale);
			IsFitted = false;
		}
	}

	public void SetMinimumScale(double scale, PointD anchor)
	{
		if (Positive(scale) && Finite(anchor))
		{
			MinimumScale = Math.Clamp(scale, 0.02, 8.0);
			if (Scale < MinimumScale)
			{
				SetScaleAt(anchor, MinimumScale);
			}
		}
	}

	public void Pan(PointD delta)
	{
		if (Finite(delta))
		{
			Offset += delta;
			IsFitted = false;
		}
	}

	/// <summary>外部（原生画布手势/滚轮）同步视图：直接设置缩放与偏移。</summary>
	public void SetView(double scale, PointD offset)
	{
		if (Positive(scale) && Finite(offset))
		{
			Scale = Math.Clamp(scale, MinimumScale, MaxScale);
			Offset = offset;
			IsFitted = false;
		}
	}

	public void Constrain(double contentWidth, double contentHeight, double width, double height)
	{
		if (Positive(contentWidth) && Positive(contentHeight) && Positive(width) && Positive(height))
		{
			Offset = new PointD(ConstrainAxis(Offset.X, contentWidth, width), ConstrainAxis(Offset.Y, contentHeight, height));
		}
	}

	private double ConstrainAxis(double offset, double content, double viewport)
	{
		double num = content * Scale;
		if (!(num <= viewport))
		{
			return Math.Clamp(offset, viewport - num, 0.0);
		}
		return (viewport - content * Scale) / 2.0;
	}

	private static bool Positive(double value)
	{
		if (double.IsFinite(value))
		{
			return value > 0.0;
		}
		return false;
	}

	private static bool Finite(PointD p)
	{
		if (double.IsFinite(p.X))
		{
			return double.IsFinite(p.Y);
		}
		return false;
	}
}
