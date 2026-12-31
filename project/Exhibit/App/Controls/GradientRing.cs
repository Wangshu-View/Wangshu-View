using System.Windows;
using System.Windows.Media;

namespace Exhibit.App.Controls;

/// <summary>Static, cached circumferential gradient; no timer, bitmap or idle animation.</summary>
public sealed class GradientRing : FrameworkElement
{
    public static readonly DependencyProperty FirstProperty = Register(nameof(First), typeof(Color), Colors.CornflowerBlue);
    public static readonly DependencyProperty SecondProperty = Register(nameof(Second), typeof(Color), Colors.MediumPurple);
    public static readonly DependencyProperty ThirdProperty = Register(nameof(Third), typeof(Color), Colors.LightPink);
    public static readonly DependencyProperty StrokeThicknessProperty = Register(nameof(StrokeThickness), typeof(double), 2.5);
    private DrawingGroup? _drawing;
    private Size _size;
    private static DependencyProperty Register(string name, Type type, object value) =>
        DependencyProperty.Register(name, type, typeof(GradientRing), new FrameworkPropertyMetadata(value,
            FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((GradientRing)d)._drawing = null));
    public Color First { get => (Color)GetValue(FirstProperty); set => SetValue(FirstProperty, value); }
    public Color Second { get => (Color)GetValue(SecondProperty); set => SetValue(SecondProperty, value); }
    public Color Third { get => (Color)GetValue(ThirdProperty); set => SetValue(ThirdProperty, value); }
    public double StrokeThickness { get => (double)GetValue(StrokeThicknessProperty); set => SetValue(StrokeThicknessProperty, value); }

    protected override void OnRender(DrawingContext dc)
    {
        var radius = Math.Min(ActualWidth, ActualHeight) / 2;
        if (radius <= 0 || !double.IsFinite(StrokeThickness) || StrokeThickness <= 0) return;
        if (_drawing is null || _size != RenderSize)
        {
            _size = RenderSize;
            _drawing = new DrawingGroup();
            using (var context = _drawing.Open())
            {
                // Overlap neighboring wedges slightly to avoid antialiasing seams.
                const int segments = 180;
                var inner = Math.Max(0, radius - StrokeThickness);
                Point At(double angle, double r) => new(ActualWidth / 2 + Math.Cos(angle) * r, ActualHeight / 2 + Math.Sin(angle) * r);
                for (var i = 0; i < segments; i++)
                {
                    var start = -Math.PI / 2 + i * Math.Tau / segments;
                    var end = start + Math.Tau / segments + .002;
                    var geometry = new StreamGeometry();
                    using (var path = geometry.Open())
                    {
                        path.BeginFigure(At(start, radius), true, true);
                        path.ArcTo(At(end, radius), new(radius, radius), 0, false, SweepDirection.Clockwise, true, false);
                        path.LineTo(At(end, inner), true, false);
                        path.ArcTo(At(start, inner), new(inner, inner), 0, false, SweepDirection.Counterclockwise, true, false);
                    }
                    geometry.Freeze();
                    var brush = new SolidColorBrush(ColorAt((i + .5) / segments)); brush.Freeze();
                    context.DrawGeometry(brush, null, geometry);
                }
            }
            _drawing.Freeze();
        }
        dc.DrawDrawing(_drawing);
    }

    internal Color ColorAt(double position)
    {
        var scaled = (position - Math.Floor(position)) * 3;
        var colors = new[] { First, Second, Third, First };
        var index = (int)scaled; var t = scaled - index;
        var a = colors[index]; var b = colors[index + 1];
        return Color.FromArgb((byte)Math.Round(a.A + (b.A - a.A) * t), (byte)Math.Round(a.R + (b.R - a.R) * t),
            (byte)Math.Round(a.G + (b.G - a.G) * t), (byte)Math.Round(a.B + (b.B - a.B) * t));
    }
}
