namespace Exhibit.App.Capture;

public sealed record CameraAttempt(string Strategy, string? Source, string? Mode, string Output, bool Success, string? Error);
