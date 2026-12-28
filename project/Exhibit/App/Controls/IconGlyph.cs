using System.Windows.Media;

namespace Exhibit.App.Controls;

internal sealed record IconGlyph(string Role, Geometry Body, Geometry? Cutout, Geometry? Detail, Geometry? Back);
