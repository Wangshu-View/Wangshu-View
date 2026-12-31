using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Exhibit.Core;

namespace Exhibit.App.Canvas;

/// <summary>WPF input/presentation adapter. Document data never contains screen coordinates.</summary>
public sealed partial class ZoomCanvas : FrameworkElement
{
    private CanvasPage _page = new(1240, 1754);
    private Viewport View => _page.View;
    private readonly Dictionary<int, Point> _touches = new();
    private BitmapSource? _image;
    private bool _livePlaceholder = true;
    private static readonly DependencyPropertyKey IsWaitingForCameraPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(IsWaitingForCamera), typeof(bool), typeof(ZoomCanvas), new PropertyMetadata(true));
    public static readonly DependencyProperty IsWaitingForCameraProperty = IsWaitingForCameraPropertyKey.DependencyProperty;
    public bool IsWaitingForCamera => (bool)GetValue(IsWaitingForCameraProperty);
    private DrawingGroup? _demoDrawing;
    private Point? _lastMouse;
    private Brush _background => (Brush)Application.Current.FindResource("CanvasBackground");
    private Brush _canvas => (Brush)Application.Current.FindResource("CanvasSurface");
    private readonly Brush _ink = FrozenBrush("#293348");
    private readonly Brush _muted = FrozenBrush("#76839A");
    private Pen _edge => new((Brush)Application.Current.FindResource("CanvasEdge"), 1);
    private int _imageRotation;
    private readonly DrawingVisual _scene = new();
    private readonly MatrixTransform _viewTransform = new();
    private bool _sceneDirty = true;
    protected override int VisualChildrenCount => 4;
    protected override Visual GetVisualChild(int index) => index switch { 0 => _scene, 1 => _inkPresenter, 2 => _liveInk, 3 => _eraserCursor, _ => throw new ArgumentOutOfRangeException(nameof(index)) };
    public void SetImageRotation(int rotation) { if(_imageRotation==rotation)return;_imageRotation=rotation;_sceneDirty=true;InvalidateVisual(); }
    private void ThemeChanged(){_sceneDirty=true;InvalidateVisual();}

    public long RenderPasses { get; private set; }
    public double PhysicalZoom => View.Scale * _page.ImageBounds.Width / _page.PixelWidth * VisualTreeHelper.GetDpi(this).DpiScaleX;
    public ImageSource Preview => _image is not null ? _image : new DrawingImage(DemoDrawing);
    internal ImageSource DemoPreview => new DrawingImage(DemoDrawing);
    private DrawingGroup DemoDrawing
    {
        get
        {
            if (_demoDrawing is not null) return _demoDrawing;
            _demoDrawing = new DrawingGroup();
            using (var drawing = _demoDrawing.Open()) DrawDemo(drawing);
            _demoDrawing.Freeze();
            return _demoDrawing;
        }
    }

    public ZoomCanvas()
    {
        AddVisualChild(_scene); _scene.Transform=_viewTransform;
        InitializeInkVisuals();
        Stylus.SetIsPressAndHoldEnabled(this,false);Stylus.SetIsFlicksEnabled(this,false);
        Focusable = true;
        ClipToBounds = true;
        Cursor = Cursors.Hand;
        SizeChanged += (_, _) => { StopNavigation(); _page.ResizeView(ActualWidth, ActualHeight); Changed(); };
        Loaded += (_, _) => { _page.ResizeView(ActualWidth, ActualHeight); Changed(); };
        Loaded += (_,_) => { Preferences.ThemeManager.Changed-=ThemeChanged;Preferences.ThemeManager.Changed+=ThemeChanged; };
        Unloaded += (_,_) => Preferences.ThemeManager.Changed-=ThemeChanged;
    }
    public void ShowPage(CanvasPage page, BitmapSource? image)
    {
        SetAnnotationDocument(null);
        _livePlaceholder = false; _imageRotation=0;
        SetValue(IsWaitingForCameraPropertyKey, false);
        // Input from the previous page must never continue on the next page.
        _lastMouse = null;
        ReleaseMouseCapture();
        foreach (var touch in TouchesCaptured.ToArray()) touch.Capture(null);
        _touches.Clear();
        _page = page;
        UpdateInkClip();
        _image = image; _sceneDirty=true;
        _page.ResizeView(ActualWidth, ActualHeight);
        Changed();
    }
    public void ShowLivePreview(CanvasPage page)
    {
        ShowPage(page, null);
        _livePlaceholder = true; _sceneDirty=true;
        SetValue(IsWaitingForCameraPropertyKey, true);
        InvalidateVisual();
    }
    public void UpdateLiveFrame(BitmapSource frame)
    {
        // WriteableBitmap invalidates its retained drawing resource when pixels change.
        // Rebuild drawing commands only when the image source actually changes.
        if (ReferenceEquals(_image, frame) && !_livePlaceholder) return;
        _image = frame; _sceneDirty=true;
        _livePlaceholder = false;
        SetValue(IsWaitingForCameraPropertyKey, false);
        InvalidateVisual();
    }
    public void Fit() { CancelAnnotationInput(); _page.FitView(); Changed(); }
    public void ActualSize()
    {
        CancelAnnotationInput();
        var imageScale = _page.ImageBounds.Width / _page.PixelWidth;
        View.SetScaleAt(new(ActualWidth / 2, ActualHeight / 2), 1 / (VisualTreeHelper.GetDpi(this).DpiScaleX * imageScale));
        Changed();
    }
    public void Zoom(double factor) { CancelAnnotationInput(); View.ZoomAt(new(ActualWidth / 2, ActualHeight / 2), factor); Changed(); }
    private void Changed()
    {
        _page.ConstrainView();
        _viewTransform.Matrix=new Matrix(View.Scale,0,0,View.Scale,View.Offset.X,View.Offset.Y);
        if(_sceneDirty)InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc)
    {
        RenderPasses++;
        dc.DrawRectangle(_background, null, new Rect(RenderSize));
        if(!_sceneDirty)return;
        _sceneDirty=false;
        using var sceneDrawing=_scene.RenderOpen();
        DrawScene(sceneDrawing);
    }
    private void DrawScene(DrawingContext dc)
    {
        if (_livePlaceholder) return;
        var finite = new Rect(0, 0, _page.Width, _page.Height);
        dc.DrawRectangle(_canvas, _edge, finite);
        dc.PushClip(new RectangleGeometry(finite));
        var placement = _page.ImageBounds;
        var imageRect = new Rect(placement.X, placement.Y, placement.Width, placement.Height);
        dc.DrawRectangle(Brushes.White, null, imageRect);
        if (_image is not null) DrawOrientedImage(dc,_image,imageRect);
        else
        {
            dc.PushTransform(new MatrixTransform(placement.Width / _page.PixelWidth, 0, 0,
                placement.Height / _page.PixelHeight, placement.X, placement.Y));
            dc.DrawDrawing(DemoDrawing);
            dc.Pop();
        }
        dc.Pop();
    }
    private void DrawOrientedImage(DrawingContext dc,BitmapSource image,Rect rect)
    {
        if(_imageRotation==0){dc.DrawImage(image,rect);return;}
        var width=image.PixelWidth;var height=image.PixelHeight;
        var matrix=_imageRotation switch {
            90=>new Matrix(0,rect.Height/width,-rect.Width/height,0,rect.Right,rect.Top),
            180=>new Matrix(-rect.Width/width,0,0,-rect.Height/height,rect.Right,rect.Bottom),
            270=>new Matrix(0,-rect.Height/width,rect.Width/height,0,rect.Left,rect.Bottom),
            _=>Matrix.Identity
        };
        dc.PushTransform(new MatrixTransform(matrix));dc.DrawImage(image,new Rect(0,0,width,height));dc.Pop();
    }
    private void DrawDemo(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 1240, 1754));
        Text(dc, "课堂练习  /  MATHEMATICS", 92, 100, 24, _muted);
        Text(dc, "把题目看清，把思路讲明白", 92, 172, 49, _ink);
        Text(dc, "示例讲义 · 拖动与缩放，观察画布边界", 92, 260, 25, _muted);
        dc.DrawLine(new Pen(_muted, 2), new(92, 330), new(1148, 330));
        Text(dc, "01   一次函数", 92, 400, 34, _ink);
        Text(dc, "已知直线经过 A（0，2）和 B（4，0）。", 92, 478, 31, _ink);
        Text(dc, "求函数表达式，并说明它与坐标轴的关系。", 92, 542, 31, _ink);
        var axis = new Pen(_muted, 2);
        dc.DrawLine(axis, new(270, 1050), new(940, 1050));
        dc.DrawLine(axis, new(410, 1200), new(410, 680));
        dc.DrawLine(new Pen(FrozenBrush("#3269DF"), 5), new(300, 730), new(950, 1150));
        Text(dc, "y", 425, 690, 25, _muted); Text(dc, "x", 920, 1060, 25, _muted);
        Text(dc, "02   写下你的解题过程", 92, 1320, 34, _ink);
        for (var y = 1430; y < 1640; y += 90) dc.DrawLine(axis, new(92, y), new(1148, y));
    }
    private void Text(DrawingContext dc, string text, double x, double y, double size, Brush brush) =>
        dc.DrawText(new FormattedText(text, CultureInfo.GetCultureInfo("zh-CN"), FlowDirection.LeftToRight,
            new Typeface("Microsoft YaHei UI"), size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip), new(x, y));

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        CancelAnnotationInput();
        View.ZoomAt(ToCore(e.GetPosition(this)), Math.Pow(1.15, e.Delta / 120.0)); Changed(); e.Handled = true;
    }
    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        if (e.StylusDevice is null) StopNavigation();
        if (HandleInkMouseDown(e)) return;
        if (e.StylusDevice is not null || e.ChangedButton is not (MouseButton.Left or MouseButton.Middle)) return;
        Focus();
        if (e.ClickCount == 2) { Fit(); e.Handled = true; return; }
        _lastMouse = e.GetPosition(this); CaptureMouse(); Cursor = Cursors.ScrollAll; e.Handled = true;
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (HandleInkMouseMove(e)) return;
        if (_lastMouse is not Point previous || !IsMouseCaptured) return;
        var current = e.GetPosition(this); View.Pan(new(current.X - previous.X, current.Y - previous.Y));
        _lastMouse = current; Changed(); e.Handled = true;
    }
    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (HandleInkMouseUp(e)) return;
        if (!IsMouseCaptured) return;
        ReleaseMouseCapture(); _lastMouse = null; Cursor = Cursors.Hand; e.Handled = true;
    }
    protected override void OnLostMouseCapture(MouseEventArgs e) { CancelMouseInk(); _lastMouse = null; RefreshInkCursor(); }
    protected override void OnTouchDown(TouchEventArgs e)
    {
        StopCoasting();
        if (HandleInkTouchDown(e)) return;
        Focus();
        e.Handled = true;
        if (!e.TouchDevice.Capture(this)) return;
        FlushNavigation();
        _touches[e.TouchDevice.Id] = e.GetTouchPoint(this).Position;
        AnchorNavigation(_touches);
    }
    protected override void OnTouchMove(TouchEventArgs e)
    {
        if (HandleInkTouchMove(e)) return;
        if (!_touches.ContainsKey(e.TouchDevice.Id)) return;
        _touches[e.TouchDevice.Id] = e.GetTouchPoint(this).Position;
        QueueNavigation(_touches);
        e.Handled = true;
    }
    protected override void OnTouchUp(TouchEventArgs e)
    {
        if (HandleInkTouchUp(e)) return;
        if (!_touches.ContainsKey(e.TouchDevice.Id)) return;
        LiftContact(_touches, e.TouchDevice.Id);
        e.TouchDevice.Capture(null);
        e.Handled = true;
    }
    protected override void OnLostTouchCapture(TouchEventArgs e)
    {
        if (_inkGesture && _inkTouches.Remove(e.TouchDevice.Id))
        {
            _inkTouchOrigins.Remove(e.TouchDevice.Id);
            if (_inkTouches.Count == 0) { _inkGesture = false; _primaryInkTouch = null; }
            StopNavigation();
        }
        else if (_inkTouches.ContainsKey(e.TouchDevice.Id))
        {
            if (e.TouchDevice.Id == _primaryInkTouch) CancelAnnotationInput();
            else { _inkTouches.Remove(e.TouchDevice.Id); _inkTouchOrigins.Remove(e.TouchDevice.Id); }
        }
        if (_touches.Remove(e.TouchDevice.Id)) StopNavigation();
    }
    private static PointD ToCore(Point p) => new(p.X, p.Y);
    private static Brush FrozenBrush(string color) { var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(color)!; brush.Freeze(); return brush; }
}
