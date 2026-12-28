using System.Collections.Generic;

namespace Exhibit.App.Capture;

public sealed record CameraPreference(string DeviceId, string? ModeId, string Orientation = "Portrait", int Rotation = 0, Dictionary<string, CameraParameter>? Parameters = null);
