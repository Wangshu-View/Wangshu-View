using System;

namespace Exhibit.App.Annotations;

internal static class InkMetrics
{
	public static double CanvasWidth(double pixels, double zoom, double dpiScale)
	{
		return pixels / (zoom * dpiScale);
	}

	public static double SmoothStep(double value)
	{
		double num = Math.Clamp(value, 0.0, 1.0);
		return num * num * (3.0 - 2.0 * num);
	}
}
