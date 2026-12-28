using System;

namespace Exhibit.Core;

public sealed record CaptureMode(string Id, int Width, int Height, string Subtype, double Fps)
{
	public long Pixels => (long)Width * (long)Height;

	public bool Compressed
	{
		get
		{
			if (!Subtype.Equals("MJPG", StringComparison.OrdinalIgnoreCase))
			{
				return Subtype.Equals("MJPEG", StringComparison.OrdinalIgnoreCase);
			}
			return true;
		}
	}

	public string Label => $"{Width} × {Height} · {Subtype} · {Fps:0.#} fps";
}
