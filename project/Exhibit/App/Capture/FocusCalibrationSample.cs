namespace Exhibit.App.Capture;

public sealed record FocusCalibrationSample(double ObservedSeconds, double? HardwareSeconds, bool CommandTriggered);
