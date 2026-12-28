using System;
using System.Collections.Generic;
using System.Linq;

namespace Exhibit.Core;

public static class CapturePolicy
{
	public static IEnumerable<CaptureMode> Rank(IEnumerable<CaptureMode> modes)
	{
		return from m in modes
			where m.Width > 0 && m.Height > 0 && double.IsFinite(m.Fps) && m.Fps > 0.0
			orderby m.Pixels descending, m.Compressed descending, Math.Min(m.Fps, 30.0) descending, m.Fps
			select m;
	}
}
