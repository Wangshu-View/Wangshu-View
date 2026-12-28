using System;

namespace Exhibit.App.Capture;

public sealed record CameraDevice(string Id, string Name, string[]? Aliases = null)
{
	public bool Matches(string? id)
	{
		if (!(Id == id))
		{
			if (id != null)
			{
				string[]? aliases = Aliases;
				if (aliases == null)
				{
					return false;
				}
				return MemoryExtensions.Contains(aliases, id);
			}
			return false;
		}
		return true;
	}
}
