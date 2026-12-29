using System;
using System.Windows;
using System.Windows.Media;

namespace Exhibit.App.Controls;

/// <summary>围绕控件边缘的进度环：随 Progress 由黑转红并逐渐闭合，Progress 达到 1 时为完整全红圆环。</summary>
public sealed class HoldRing : FrameworkElement
{
	public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register("Progress", typeof(double), typeof(HoldRing), (PropertyMetadata)new FrameworkPropertyMetadata((object)0.0, (FrameworkPropertyMetadataOptions)16));

	public static readonly DependencyProperty RotationProperty = DependencyProperty.Register("Rotation", typeof(double), typeof(HoldRing), (PropertyMetadata)new FrameworkPropertyMetadata((object)0.0, (FrameworkPropertyMetadataOptions)16));

	private static readonly Color StartColor = Color.FromRgb((byte)24, (byte)28, (byte)36);

	private static readonly Color EndColor = Color.FromRgb((byte)229, (byte)52, (byte)48);

	public double Progress
	{
		get
		{
			return (double)GetValue(ProgressProperty);
		}
		set
		{
			SetValue(ProgressProperty, (object)value);
		}
	}

	public double Rotation
	{
		get
		{
			return (double)GetValue(RotationProperty);
		}
		set
		{
			SetValue(RotationProperty, (object)value);
		}
	}

	internal Color CurrentColor => Lerp(StartColor, EndColor, Math.Clamp(Progress, 0.0, 1.0));

	protected override void OnRender(DrawingContext dc)
	{
		double num = ActualWidth;
		double num2 = ActualHeight;
		if (num <= 0.0 || num2 <= 0.0)
		{
			return;
		}
		double num3 = Math.Clamp(Progress, 0.0, 1.0);
		if (num3 <= 0.0)
		{
			return;
		}
		double num4 = Math.Max(3.0, Math.Min(num, num2) * 0.085);
		double radius = Math.Min(num, num2) / 2.0 - num4 / 2.0 - 0.5;
		if (radius <= 0.0)
		{
			return;
		}
		Point center = new Point(num / 2.0, num2 / 2.0);
		Color color = Lerp(StartColor, EndColor, num3);
		SolidColorBrush brush = new SolidColorBrush(color);
		brush.Freeze();
		Pen pen = new Pen(brush, num4)
		{
			StartLineCap = PenLineCap.Round,
			EndLineCap = PenLineCap.Round
		};
		if (num3 >= 0.999)
		{
			dc.DrawEllipse((Brush)null, pen, center, radius, radius);
			return;
		}
		double num5 = -90.0 + Rotation;
		double num6 = 360.0 * num3;
		Point startPoint = PointOnCircle(center, radius, num5);
		Point endPoint = PointOnCircle(center, radius, num5 + num6);
		StreamGeometry geometry = new StreamGeometry();
		using (StreamGeometryContext streamGeometryContext = geometry.Open())
		{
			streamGeometryContext.BeginFigure(startPoint, isFilled: false, isClosed: false);
			streamGeometryContext.ArcTo(endPoint, new Size(radius, radius), 0.0, num6 > 180.0, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: false);
		}
		geometry.Freeze();
		dc.DrawGeometry((Brush)null, pen, (Geometry)geometry);
	}

	private static Point PointOnCircle(Point center, double radius, double degrees)
	{
		double num = degrees * Math.PI / 180.0;
		return new Point(center.X + radius * Math.Cos(num), center.Y + radius * Math.Sin(num));
	}

	private static Color Lerp(Color from, Color to, double amount)
	{
		return Color.FromRgb((byte)Math.Round(from.R + (to.R - from.R) * amount), (byte)Math.Round(from.G + (to.G - from.G) * amount), (byte)Math.Round(from.B + (to.B - from.B) * amount));
	}
}
