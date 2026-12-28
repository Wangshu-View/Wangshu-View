using System.Windows;

namespace Exhibit.App.Annotations;

internal readonly record struct InkSample(Point Position, Point ScreenPosition, double TimeMs, float? DevicePressure);
