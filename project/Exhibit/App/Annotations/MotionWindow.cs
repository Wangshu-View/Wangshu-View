using System;
using System.Collections.Generic;
using System.Windows;

namespace Exhibit.App.Annotations;

internal sealed class MotionWindow
{
	private readonly Queue<(double Time, double Distance)> _history = new Queue<(double, double)>();

	private Point _last;

	private double _distance;

	private double _lastTime;

	public void Reset(Point point, double time)
	{
		_history.Clear();
		_last = point;
		_lastTime = time;
		_distance = 0.0;
		_history.Enqueue((time, 0.0));
	}

	public void Add(Point point, double time)
	{
		if (!(time < _lastTime))
		{
			double distance = _distance;
			Vector val = point - _last;
			_distance = distance + val.Length;
			_last = point;
			_lastTime = time;
			_history.Enqueue((time, _distance));
			while (_history.Count > 2 && (_history.Peek().Time < time - 160.0 || _history.Count > 512))
			{
				_history.Dequeue();
			}
		}
	}

	public double Speed(double time, double windowMs = 85.0)
	{
		if (_history.Count == 0)
		{
			return 0.0;
		}
		double num = Math.Max(_history.Peek().Time, time - windowMs);
		return Math.Clamp((DistanceAt(time) - DistanceAt(num)) * 1000.0 / Math.Max(8.0, time - num), 0.0, 8000.0);
	}

	private double DistanceAt(double time)
	{
		(double, double) tuple = _history.Peek();
		if (time <= tuple.Item1)
		{
			return tuple.Item2;
		}
		foreach (var item in _history)
		{
			if (item.Time >= time && item.Time > tuple.Item1)
			{
				return tuple.Item2 + (item.Distance - tuple.Item2) * (time - tuple.Item1) / (item.Time - tuple.Item1);
			}
			tuple = item;
		}
		return _distance;
	}
}
