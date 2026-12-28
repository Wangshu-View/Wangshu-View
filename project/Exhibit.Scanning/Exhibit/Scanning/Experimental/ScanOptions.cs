using System;

namespace Exhibit.Scanning.Experimental;

public sealed record ScanOptions(ScanPreset Preset = ScanPreset.Comfortable, double PaperBrightness = 238.0, double Warmth = 0.0, double InkStrength = 0.18, double BackgroundStrength = 0.85, bool DocResPaperLight = false)
{
	public static ScanOptions For(ScanPreset preset)
	{
		return preset switch
		{
			ScanPreset.OriginalColor => new ScanOptions(preset, 238.0, 0.0, 0.0, 0.0), 
			ScanPreset.Comfortable => new ScanOptions(preset), 
			ScanPreset.Clean => new ScanOptions(preset, 248.0, 0.0, 0.4, 1.0), 
			ScanPreset.Pencil => new ScanOptions(preset, 234.0, 0.0, 0.1, 0.6), 
			_ => throw new ArgumentOutOfRangeException("preset"), 
		};
	}

	public void Validate()
	{
		bool flag = !Enum.IsDefined(Preset) || !double.IsFinite(PaperBrightness);
		if (!flag)
		{
			double paperBrightness = PaperBrightness;
			bool flag2 = ((paperBrightness < 220.0 || paperBrightness > 248.0) ? true : false);
			flag = flag2;
		}
		bool flag3 = flag || !double.IsFinite(Warmth);
		if (!flag3)
		{
			double paperBrightness = Warmth;
			bool flag2 = ((paperBrightness < 0.0 || paperBrightness > 1.0) ? true : false);
			flag3 = flag2;
		}
		bool flag4 = flag3 || !double.IsFinite(InkStrength);
		if (!flag4)
		{
			double paperBrightness = InkStrength;
			bool flag2 = ((paperBrightness < 0.0 || paperBrightness > 0.4) ? true : false);
			flag4 = flag2;
		}
		bool flag5 = flag4 || !double.IsFinite(BackgroundStrength);
		if (!flag5)
		{
			double paperBrightness = BackgroundStrength;
			bool flag2 = ((paperBrightness < 0.0 || paperBrightness > 1.0) ? true : false);
			flag5 = flag2;
		}
		if (flag5)
		{
			throw new ArgumentOutOfRangeException("ScanOptions", "Invalid scan parameters; values are not silently clamped.");
		}
	}
}
