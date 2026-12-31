using System;
using System.Diagnostics;

namespace Exhibit.App.Capture;

internal sealed class FocusCalibrationTrial
{
	private readonly bool _commandTriggeredP;

	private readonly long _startedP;

	private bool _searchSeen;

	private double? _hardwareSeconds;

	public FocusCalibrationTrial(long started, bool commandTriggered)
	{
		_startedP = started;
		_commandTriggeredP = commandTriggered;
	}

	public double Elapsed(long now)
	{
		return Stopwatch.GetElapsedTime(_startedP, now).TotalSeconds;
	}

	public void Observe(CameraFocusStatus state, long now)
	{
		bool flag = !state.Connected || state.Error != null;
		if (!flag)
		{
			double num = Elapsed(now);
			bool flag2 = ((num < 0.0 || num > 60.0) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			return;
		}
		if ((int)state.State.GetValueOrDefault() == 2)
		{
			_searchSeen = true;
		}
		if (_searchSeen && state.IsFocused)
		{
			double num = _hardwareSeconds.GetValueOrDefault();
			if (!_hardwareSeconds.HasValue)
			{
				num = Elapsed(now);
				_hardwareSeconds = num;
			}
		}
	}

	public FocusCalibrationSample Confirm(long now)
	{
		double num = Elapsed(now);
		bool flag = !double.IsFinite(num);
		if (!flag)
		{
			bool flag2 = ((num < 0.15 || num > 60.0) ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			throw new InvalidOperationException("本次计时无效，请重新测量。");
		}
		return new FocusCalibrationSample(num, _hardwareSeconds, _commandTriggeredP);
	}
}
