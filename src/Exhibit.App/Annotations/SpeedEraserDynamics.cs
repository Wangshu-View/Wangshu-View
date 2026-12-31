using System;
using System.Windows;

namespace Exhibit.App.Annotations;

internal sealed class SpeedEraserDynamics
{
	public const double MinimumDiameter = 48.0;

	public const double MaximumDiameter = 320.0;

	private readonly MotionWindow _motion = new MotionWindow();

	private InkPositionFilter _position = new InkPositionFilter();

	private Point _origin;

	private double _time;

	private double _logRadius;

	private double _velocity;

	private double _heldTarget;

	private double _holdUntil;

	public double Radius => Math.Exp(_logRadius);

	public bool NeedsAnimation { get; private set; }

	public void Reset(Point point, double timeMs)
	{
		_motion.Reset(default, timeMs);
		_time = timeMs;
		_origin = point;
		_position = new InkPositionFilter();
		_position.Add(default, timeMs);
		_logRadius = (_heldTarget = Math.Log(24.0));
		_velocity = 0.0;
		_holdUntil = timeMs;
		NeedsAnimation = false;
	}

	public void Observe(Point point, double timeMs)
	{
		_motion.Add(_position.Add(point - (Vector)_origin, timeMs), timeMs);
		NeedsAnimation = true;
	}

	public double Advance(double timeMs)
	{
		if (timeMs <= _time)
		{
			return Radius;
		}
		if (timeMs - _time > 1000.0)
		{
			_time = timeMs - 1000.0;
		}
		while (_time < timeMs)
		{
			double num = Math.Min(timeMs, _time + 8.0);
			double num2 = (num - _time) / 1000.0;
			double num3 = InkMetrics.SmoothStep((_motion.Speed(num, 140.0) - 250.0) / 2200.0);
			double num4 = Math.Log((48.0 + 272.0 * num3) / 2.0);
			if (num4 >= _heldTarget)
			{
				_heldTarget = num4;
				_holdUntil = num + 150.0;
			}
			else if (num >= _holdUntil)
			{
				_heldTarget = num4;
			}
			double num5 = ((_heldTarget > _logRadius) ? 13.0 : 10.0);
			double num6 = _logRadius - _heldTarget;
			double num7 = _velocity + num5 * num6;
			double num8 = Math.Exp((0.0 - num5) * num2);
			double logRadius = _logRadius;
			double value = _heldTarget + (num6 + num7 * num2) * num8;
			_logRadius = Math.Clamp(value, logRadius - 3.0 * num2, logRadius + 4.0 * num2);
			_velocity = Math.Clamp((_velocity - num5 * num7 * num2) * num8, -3.0, 4.0);
			_logRadius = Math.Clamp(_logRadius, Math.Log(24.0), Math.Log(160.0));
			_time = num;
		}
		NeedsAnimation = Math.Abs(_logRadius - Math.Log(24.0)) > 0.002 || Math.Abs(_velocity) > 0.005 || _motion.Speed(timeMs, 100.0) > 1.0;
		return Radius;
	}
}
