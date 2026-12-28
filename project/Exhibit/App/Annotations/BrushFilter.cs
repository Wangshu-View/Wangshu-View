using System;
using System.Windows;

namespace Exhibit.App.Annotations;

internal sealed class BrushFilter
{
	private readonly double _canvasPerDipP;

	private readonly BrushSettings _settingsP;

	private readonly double _dpiScaleP;

	private readonly InkPositionFilter _position;

	private readonly MotionWindow _motion;

	private InkSample? _previous;

	private double _widthFactor;

	public double Speed { get; private set; }

	public BrushFilter(BrushSettings settings, double canvasPerDip, double dpiScale)
	{
		_settingsP = settings;
		_canvasPerDipP = canvasPerDip;
		_dpiScaleP = dpiScale;
		_position = new InkPositionFilter();
		_motion = new MotionWindow();
		_widthFactor = 1.0;
	}

	public InkNode Add(InkSample sample)
	{
		InkSample? previous = _previous;
		double num;
		if (previous.HasValue)
		{
			InkSample valueOrDefault = previous.GetValueOrDefault();
			num = Math.Clamp(sample.TimeMs - valueOrDefault.TimeMs, 0.25, 80.0);
		}
		else
		{
			num = 8.0;
		}
		double num2 = num;
		Point screenPosition = sample.ScreenPosition;
		double num3 = screenPosition.X * _dpiScaleP;
		screenPosition = sample.ScreenPosition;
		Point val = new Point(num3, screenPosition.Y * _dpiScaleP);
		previous = _previous;
		if (!previous.HasValue)
		{
			_motion.Reset(val, sample.TimeMs);
		}
		else
		{
			_motion.Add(val, sample.TimeMs);
		}
		Speed = _motion.Speed(sample.TimeMs);
		Point val2 = _position.Add(val, sample.TimeMs);
		Point position = sample.Position + (val2 - val) * (_canvasPerDipP / _dpiScaleP);
		float pressure = sample.DevicePressure ?? 0.5f;
		double radius;
		if (_settingsP.Kind == BrushKind.Hard)
		{
			radius = _settingsP.Width / 2.0;
		}
		else if (_settingsP.Kind == BrushKind.NativePressure)
		{
			radius = _settingsP.Width / 2.0;
		}
		else
		{
			float? devicePressure = sample.DevicePressure;
			double num4;
			if (devicePressure.HasValue)
			{
				float valueOrDefault2 = devicePressure.GetValueOrDefault();
				num4 = 0.22 + 0.78 * Math.Sqrt(Math.Clamp(valueOrDefault2, 0f, 1f));
			}
			else
			{
				num4 = 0.98 - 0.13 * InkMetrics.SmoothStep((Speed - 200.0) / 1300.0);
			}
			double num5 = num4;
			previous = _previous;
			if (!previous.HasValue && sample.DevicePressure.HasValue)
			{
				_widthFactor = num5;
			}
			_widthFactor += (num5 - _widthFactor) * (1.0 - Math.Exp((0.0 - num2) / 42.0));
			radius = _settingsP.Width * Math.Clamp(_widthFactor, 0.22, 1.0) / 2.0;
		}
		_previous = sample;
		return new InkNode(position, radius, pressure);
	}
}
