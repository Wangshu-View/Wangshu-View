using System.Windows;

namespace Exhibit.App.Annotations;

internal readonly record struct InkNode(Point Position, double Radius, float Pressure);
