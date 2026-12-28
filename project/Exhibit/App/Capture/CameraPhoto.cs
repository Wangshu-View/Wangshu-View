namespace Exhibit.App.Capture;

public sealed record CameraPhoto(byte[]? Encoded, RawPhoto? Raw, int Width, int Height, string Method);
