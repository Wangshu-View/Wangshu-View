using System;
using System.Windows;

namespace Exhibit.App.Annotations;

internal sealed class InkPositionFilter
{
	private Point _raw;

	private Point _filtered;

	private Vector _velocity;

	private double _time;

	private bool _started;

	public Point Add(Point point, double timeMs)
	{
		if (!_started)
		{
			_started = true;
			_raw = (_filtered = point);
			_time = timeMs;
			return point;
		}
		double num = Math.Clamp((timeMs - _time) / 1000.0, 0.00025, 0.1);
		Vector val = (point - _raw) / num;
		_velocity += (val - _velocity) * Alpha(1.2, num);
		double cutoff = 1.7 + 0.035 * _velocity.Length;
		_filtered += (point - _filtered) * Alpha(cutoff, num);
		Vector val2 = point - _filtered;
		double num2 = 3.5 + Math.Min(3.0, _velocity.Length * 0.004);
		if (val2.Length > num2)
		{
			_filtered = point - val2 / val2.Length * num2;
		}
		_raw = point;
		_time = timeMs;
		return _filtered;
	}

	private static double Alpha(double cutoff, double dt)
	{
		return 1.0 / (1.0 + 1.0 / (Math.PI * 2.0 * cutoff * dt));
	}
}
