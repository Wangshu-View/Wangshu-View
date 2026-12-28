using System;
using System.Linq;

namespace Exhibit.App.Capture;

public sealed record FocusCalibrationProfile(string DeviceId, string ModeId, FocusCalibrationSample[] Samples, DateTimeOffset SavedAt)
{
	public double TypicalSeconds => Samples.Select((FocusCalibrationSample s) => s.ObservedSeconds).Order().ElementAt(1);

	public double MinSeconds => Samples.Min((FocusCalibrationSample s) => s.ObservedSeconds);

	public double MaxSeconds => Samples.Max((FocusCalibrationSample s) => s.ObservedSeconds);

	public bool Valid
	{
		get
		{
			if (!string.IsNullOrWhiteSpace(DeviceId) && !string.IsNullOrWhiteSpace(ModeId))
			{
				FocusCalibrationSample[] samples = Samples;
				if (samples != null && samples.Length == 3)
				{
					return Samples.All((FocusCalibrationSample s) =>
					{
						if ((object)s != null && double.IsFinite(s.ObservedSeconds))
						{
							double observedSeconds = s.ObservedSeconds;
							if (observedSeconds >= 0.15 && observedSeconds <= 60.0)
							{
								if (s.HardwareSeconds.HasValue)
								{
									if (double.IsFinite(s.HardwareSeconds.Value))
									{
										double? hardwareSeconds = s.HardwareSeconds;
										if (hardwareSeconds.HasValue)
										{
											observedSeconds = hardwareSeconds.GetValueOrDefault();
											if (observedSeconds >= 0.0)
											{
												return observedSeconds <= 60.0;
											}
										}
										return false;
									}
									return false;
								}
								return true;
							}
						}
						return false;
					});
				}
			}
			return false;
		}
	}
}
