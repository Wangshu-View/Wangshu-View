namespace Exhibit.App.Capture;

public sealed record CameraAdjustment(string Key, string Name, double Minimum, double Maximum, double Step, double Default, double Value, bool AutoSupported, bool Automatic);
