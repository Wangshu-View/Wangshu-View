using System;
using System.Text.Json.Serialization;

namespace Exhibit.App.Preferences;

public sealed record PresentationPreference(string Theme = "qinghui", bool SoundEnabled = false, string? OutputDevice = null, double Volume = 0.35, string IconStyle = "layered", bool SelectionBackground = true, string SelectionIconEffect = "layered", int MainInterfacePercent = 110, bool SharpAlbumThumbnails = false, double? ShutterVolume = null, double? PageVolume = null, bool InterfaceTransitions = true)
{
	[JsonIgnore]
	public double EffectiveShutterVolume => Level(ShutterVolume ?? (Volume * 0.7));

	[JsonIgnore]
	public double EffectivePageVolume => Level(PageVolume ?? (Volume * 0.55));

	private static double Level(double value)
	{
		if (!double.IsFinite(value))
		{
			return 0.2;
		}
		return Math.Clamp(value, 0.0, 1.0);
	}
}
