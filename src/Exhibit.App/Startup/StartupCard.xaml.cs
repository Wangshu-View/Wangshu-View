using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Exhibit.App.Startup;

public partial class StartupCard : UserControl
{
    internal const double AnimationMilliseconds = 820;
    internal const double MinimumDisplayMilliseconds = 960;
    private readonly Stopwatch _animation = new();
    private readonly Geometry _completeOutline;
    private readonly Point[] _outlinePoints;
    private readonly DispatcherTimer _lightTimer = new(DispatcherPriority.Render)
    {
        Interval = TimeSpan.FromMilliseconds(1000d / 30)
    };
    private bool _playing;
    private bool _keepLightTurning;
    private Action? _minimumShown;

    public StartupCard() : this(null) { }

    internal StartupCard(IReadOnlyDictionary<string, Brush>? themeBrushes)
    {
        if (themeBrushes is not null)
            foreach (var (name, brush) in themeBrushes) Resources[name] = brush;
        InitializeComponent();
        _completeOutline = MoonOutline.Data;
        var outlinePath = PathGeometry.CreateFromGeometry(_completeOutline);
        _outlinePoints = new Point[101];
        for (var index = 0; index < _outlinePoints.Length; index++)
            outlinePath.GetPointAtFractionLength(index / 100d, out _outlinePoints[index], out _);
        // Split the disconnected silhouettes in the approved image, including
        // their antialiased edges. Moving the paper must not move any moon pixels.
        (MoonImage.Source, PaperImage.Source) = SplitLogo((BitmapSource)CompleteLogo.Source);
        _lightTimer.Tick += LightTick;
        Unloaded += (_, _) => Stop();
        SetFrame(AnimationMilliseconds);
    }

    internal void Play(bool keepLightTurning = false, Action? minimumShown = null)
    {
        Stop();
        SetFrame(0);
        _animation.Reset();
        _keepLightTurning = keepLightTurning;
        _minimumShown = minimumShown;
        _playing = true;
        CompositionTarget.Rendering += RenderFrame;
    }

    private void RenderFrame(object? sender, EventArgs e)
    {
        // Start counting at the first render, not at window construction.
        if (!_animation.IsRunning) _animation.Start();
        var elapsed = _animation.Elapsed.TotalMilliseconds;
        SetLogoFrame(Math.Min(elapsed, AnimationMilliseconds));
        SetLightFrame(elapsed);
        if (elapsed < AnimationMilliseconds) return;
        // The logo is finished. Only the light remains animated, at 30 fps.
        CompositionTarget.Rendering -= RenderFrame;
        _lightTimer.Start();
    }

    private void LightTick(object? sender, EventArgs e)
    {
        var elapsed = _animation.Elapsed.TotalMilliseconds;
        SetLightFrame(elapsed);
        if (elapsed < MinimumDisplayMilliseconds) return;
        var completed = _minimumShown;
        _minimumShown = null;
        completed?.Invoke();
        if (!_keepLightTurning) Stop();
    }

    private void Stop()
    {
        if (!_playing) return;
        CompositionTarget.Rendering -= RenderFrame;
        _lightTimer.Stop();
        _animation.Stop();
        _playing = false;
        _minimumShown = null;
    }

    internal void SetFrame(double milliseconds)
    {
        SetLogoFrame(Math.Clamp(milliseconds, 0, AnimationMilliseconds));
        SetLightFrame(Math.Max(0, milliseconds));
    }

    private void SetLogoFrame(double time)
    {
        var edgeProgress = Progress(time, 0, 205);
        MoonOutline.Opacity = edgeProgress == 0 ? 0 : 1 - Ease(time, 195, 350);
        if (edgeProgress > 0 && edgeProgress < 1)
        {
            var midpoint = (_outlinePoints.Length - 1) / 2d;
            var start = midpoint * (1 - edgeProgress);
            var end = midpoint * (1 + edgeProgress);
            var geometry = new StreamGeometry();
            using (var drawing = geometry.Open())
            {
                drawing.BeginFigure(OutlinePoint(start), false, false);
                for (var index = (int)Math.Ceiling(start); index < end; index++)
                    drawing.LineTo(_outlinePoints[index], true, false);
                drawing.LineTo(OutlinePoint(end), true, false);
            }
            geometry.Freeze();
            MoonOutline.Data = geometry;
        }
        else MoonOutline.Data = _completeOutline;
        MoonImage.Opacity = Ease(time, 185, 345);

        PaperImage.Opacity = Ease(time, 305, 420);
        var paperSize = time < 515 ? Interpolate(.72, 1.075, Ease(time, 305, 515)) :
            time < 625 ? Interpolate(1.075, .985, Ease(time, 515, 625)) :
            Interpolate(.985, 1, Ease(time, 625, 725));
        PaperScale.ScaleX = PaperScale.ScaleY = paperSize;
        PaperPosition.Y = Interpolate(21, 0, Ease(time, 305, 515));
        PaperRotation.Angle = time < 515 ? Interpolate(-7, 2, Ease(time, 305, 515)) :
            Interpolate(2, 0, Ease(time, 515, 725));

        BrandName.Opacity = Ease(time, 115, 420);
        BrandPosition.Y = 6 * (1 - Ease(time, 115, 420));
        Signature.Opacity = .70 * BrandName.Opacity;
        var settled = time >= 725;
        CompleteLogo.Visibility = settled ? Visibility.Visible : Visibility.Hidden;
        MoonImage.Visibility = PaperImage.Visibility = settled ? Visibility.Hidden : Visibility.Visible;
    }

    private void SetLightFrame(double milliseconds)
    {
        // One uninterrupted horizontal revolution every 1.64 s, including after
        // the logo has settled. No logo elements are reanimated while waiting.
        Lighthouse.SetLight(milliseconds / (AnimationMilliseconds * 2));
    }

    private static double Progress(double value, double start, double end)
        => Math.Clamp((value - start) / (end - start), 0, 1);

    private static double Ease(double value, double start, double end)
    {
        var t = Progress(value, start, end);
        return t * t * (3 - 2 * t);
    }

    private static double Interpolate(double from, double to, double progress)
        => from + (to - from) * progress;

    private Point OutlinePoint(double index)
    {
        var lower = (int)index;
        var upper = Math.Min(lower + 1, _outlinePoints.Length - 1);
        return _outlinePoints[lower] + (_outlinePoints[upper] - _outlinePoints[lower]) * (index - lower);
    }

    private static (BitmapSource Moon, BitmapSource Paper) SplitLogo(BitmapSource logo)
    {
        var bitmap = new FormatConvertedBitmap(logo, PixelFormats.Bgra32, null, 0);
        var width = bitmap.PixelWidth;
        var height = bitmap.PixelHeight;
        var stride = width * 4;
        var pixels = new byte[stride * height];
        bitmap.CopyPixels(pixels, stride, 0);
        var labels = new byte[width * height];
        var queue = new Queue<int>();

        void Mark(int index, byte label, bool silhouetteOnly)
        {
            if (labels[index] != 0 || silhouetteOnly && pixels[index * 4 + 3] < 8) return;
            labels[index] = label;
            queue.Enqueue(index);
        }

        void Spread(bool silhouetteOnly)
        {
            while (queue.TryDequeue(out var index))
            {
                var label = labels[index];
                var x = index % width;
                if (x > 0) Mark(index - 1, label, silhouetteOnly);
                if (x < width - 1) Mark(index + 1, label, silhouetteOnly);
                if (index >= width) Mark(index - width, label, silhouetteOnly);
                if (index < width * (height - 1)) Mark(index + width, label, silhouetteOnly);
            }
        }

        int Seed(int x, int y) => (y * height / 256) * width + x * width / 256;
        Mark(Seed(35, 135), 1, true);
        Mark(Seed(140, 115), 2, true);
        Spread(true);

        // Assign the subpixel fringe to whichever opaque silhouette is closest.
        for (var index = 0; index < labels.Length; index++)
            if (labels[index] != 0) queue.Enqueue(index);
        Spread(false);

        var moon = new byte[pixels.Length];
        var paper = new byte[pixels.Length];
        for (var index = 0; index < labels.Length; index++)
            if (pixels[index * 4 + 3] != 0)
                Array.Copy(pixels, index * 4, labels[index] == 1 ? moon : paper, index * 4, 4);

        BitmapSource Create(byte[] layer)
        {
            var image = BitmapSource.Create(width, height, bitmap.DpiX, bitmap.DpiY, PixelFormats.Bgra32, null, layer, stride);
            image.Freeze();
            return image;
        }
        return (Create(moon), Create(paper));
    }
}
