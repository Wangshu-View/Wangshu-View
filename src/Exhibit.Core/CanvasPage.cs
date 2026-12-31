namespace Exhibit.Core;

public readonly record struct RectD(double X, double Y, double Width, double Height);

/// <summary>A finite page and its view, independent of source resolution and UI controls.</summary>
public sealed class CanvasPage
{
    // Provisional page preset, not a camera resolution or a user-confirmed final size.
    public const double DefaultWidth = 7200;
    public const double DefaultHeight = 9600;
    private const double ImageAreaWidth = 1152;
    private const double ImageAreaHeight = 1728;
    private const double FitPadding = 72;
    public Guid Id { get; } = Guid.NewGuid();
    public double Width { get; }
    public double Height { get; }
    public double PixelWidth { get; }
    public double PixelHeight { get; }
    public RectD ImageBounds { get; }
    public Viewport View { get; } = new();
    public double ViewWidth { get; private set; }
    public double ViewHeight { get; private set; }

    public CanvasPage(double pixelWidth, double pixelHeight,
        double width = DefaultWidth, double height = DefaultHeight)
    {
        if (!Valid(pixelWidth) || !Valid(pixelHeight) || !Valid(width) || !Valid(height))
            throw new ArgumentOutOfRangeException(nameof(pixelWidth), "Image and page dimensions must be positive and finite.");
        Width = width; Height = height; PixelWidth = pixelWidth; PixelHeight = pixelHeight;
        // Enlarge the surrounding canvas without enlarging the document with it.
        var scale = Math.Min(Math.Min(width * 0.8, ImageAreaWidth) / pixelWidth,
            Math.Min(height * 0.8, ImageAreaHeight) / pixelHeight);
        var imageWidth = pixelWidth * scale;
        var imageHeight = pixelHeight * scale;
        ImageBounds = new((width - imageWidth) / 2, (height - imageHeight) / 2, imageWidth, imageHeight);
    }

    public void ResizeView(double width, double height)
    {
        if (!Valid(width) || !Valid(height)) return;
        if (ViewWidth == width && ViewHeight == height) return;
        var fit = ViewWidth == 0 || View.IsFitted;
        View.SetMinimumScale(Math.Max(width / Width, height / Height), new(width / 2, height / 2));
        if (fit) View.FitRegion(ImageBounds, width, height, FitPadding);
        else View.Pan(new((width - ViewWidth) / 2, (height - ViewHeight) / 2));
        ViewWidth = width; ViewHeight = height;
        ConstrainView();
    }

    public void FitView()
    {
        View.FitRegion(ImageBounds, ViewWidth, ViewHeight, FitPadding);
        ConstrainView();
    }
    public void ConstrainView() => View.Constrain(Width, Height, ViewWidth, ViewHeight);
    public PointD PixelToCanvas(PointD p) => new(ImageBounds.X + p.X * ImageBounds.Width / PixelWidth,
        ImageBounds.Y + p.Y * ImageBounds.Height / PixelHeight);
    public PointD CanvasToPixel(PointD p) => new((p.X - ImageBounds.X) * PixelWidth / ImageBounds.Width,
        (p.Y - ImageBounds.Y) * PixelHeight / ImageBounds.Height);
    private static bool Valid(double v) => double.IsFinite(v) && v > 0;
}
