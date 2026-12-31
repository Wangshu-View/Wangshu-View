namespace Exhibit.Core;

public readonly record struct PointD(double X, double Y)
{
    public static PointD operator +(PointD a, PointD b) => new(a.X + b.X, a.Y + b.Y);
    public static PointD operator -(PointD a, PointD b) => new(a.X - b.X, a.Y - b.Y);
}

/// <summary>Canvas units → viewport DIPs. Image pixels have a separate placement transform.</summary>
public sealed class Viewport
{
    public const double MinScale = 0.02;
    public const double MaxScale = 8;
    public double Scale { get; private set; } = 1;
    public double MinimumScale { get; private set; } = MinScale;
    public PointD Offset { get; private set; }
    public bool IsFitted { get; private set; } = true;

    public PointD ToScreen(PointD point) => new(point.X * Scale + Offset.X, point.Y * Scale + Offset.Y);
    public PointD ToCanvas(PointD point) => new((point.X - Offset.X) / Scale, (point.Y - Offset.Y) / Scale);

    public void Fit(double contentWidth, double contentHeight, double width, double height, double padding = 36)
    {
        if (!Positive(contentWidth) || !Positive(contentHeight) || !Positive(width) || !Positive(height)) return;
        Scale = Math.Clamp(Math.Min(Math.Max(1, width - padding * 2) / contentWidth,
            Math.Max(1, height - padding * 2) / contentHeight), MinimumScale, MaxScale);
        Offset = new((width - contentWidth * Scale) / 2, (height - contentHeight * Scale) / 2);
        IsFitted = true;
    }

    public void ZoomAt(PointD anchor, double factor)
    {
        if (!Finite(anchor) || !Positive(factor)) return;
        SetScaleAt(anchor, Math.Clamp(Scale * factor, MinimumScale, MaxScale));
    }

    public void FitRegion(RectD region, double width, double height, double padding)
    {
        if (!Positive(region.Width) || !Positive(region.Height) || !Finite(new(region.X, region.Y))
            || !Positive(width) || !Positive(height)) return;
        Fit(region.Width, region.Height, width, height, padding);
        Offset = new(Offset.X - region.X * Scale, Offset.Y - region.Y * Scale);
    }

    public void SetScaleAt(PointD anchor, double scale)
    {
        if (!Finite(anchor) || !Positive(scale)) return;
        var documentAnchor = ToCanvas(anchor);
        Scale = Math.Clamp(scale, MinimumScale, MaxScale);
        Offset = new(anchor.X - documentAnchor.X * Scale, anchor.Y - documentAnchor.Y * Scale);
        IsFitted = false;
    }

    public void SetMinimumScale(double scale, PointD anchor)
    {
        if (!Positive(scale) || !Finite(anchor)) return;
        MinimumScale = Math.Clamp(scale, MinScale, MaxScale);
        if (Scale < MinimumScale) SetScaleAt(anchor, MinimumScale);
    }

    public void Pan(PointD delta)
    {
        if (!Finite(delta)) return;
        Offset += delta;
        IsFitted = false;
    }

    /// <summary>Clamp against explicit page bounds, never against the image dimensions.</summary>
    public void Constrain(double contentWidth, double contentHeight, double width, double height)
    {
        if (!Positive(contentWidth) || !Positive(contentHeight) || !Positive(width) || !Positive(height)) return;
        Offset = new(ConstrainAxis(Offset.X, contentWidth, width), ConstrainAxis(Offset.Y, contentHeight, height));
    }

    private double ConstrainAxis(double offset, double content, double viewport)
    {
        var extent = content * Scale;
        // Center a canvas smaller than the viewport; otherwise stop at its outer edge.
        return extent <= viewport ? (viewport - content * Scale) / 2
            : Math.Clamp(offset, viewport - extent, 0);
    }

    private static bool Positive(double value) => double.IsFinite(value) && value > 0;
    private static bool Finite(PointD p) => double.IsFinite(p.X) && double.IsFinite(p.Y);
}
