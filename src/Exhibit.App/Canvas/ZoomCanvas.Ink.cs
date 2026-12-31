using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Exhibit.App.Annotations;

namespace Exhibit.App.Canvas;

internal enum AnnotationTool { Move, Pen, Eraser }

public sealed partial class ZoomCanvas
{
    private readonly InkPresenter _inkPresenter = new() { IsHitTestVisible = false };
    private readonly DrawingVisual _liveInk = new();
    private readonly DrawingVisual _eraserCursor = new();
    private readonly Dictionary<int, Point> _inkTouches = [];
    private readonly Dictionary<int, Point> _inkTouchOrigins = [];
    private int? _primaryInkTouch;
    private double _touchInkStarted, _touchInkDistance;
    private bool _earlyTwoFingerStart;
    private AnnotationDocument? _annotationDocument;
    private InkBuilder? _inkBuilder;
    private PointerSource? _inkSource;
    private StylusDevice? _capturedPen;
    private Point _lastInkScreen;
    private double _lastInkTime, _eraserRadius = SpeedEraserDynamics.MinimumDiameter / 2;
    private readonly SpeedEraserDynamics _eraserDynamics = new();
    private bool _inkAnimationAttached;
    private bool _inkGesture, _resettingInk, _inkPanning;
    internal AnnotationTool Tool { get; private set; }
    internal BrushSettings InkSettings { get; private set; } = new(BrushKind.Soft, Color.FromRgb(0, 102, 255), 3);
    internal AnnotationDocument? AnnotationDocument => _annotationDocument;
    internal string PressureDescription { get; private set; } = "无压输入可用";
    internal int CancelledInkOperations { get; private set; }
    internal bool InkInputEnabled { get; set; } = true;
    internal event Action? AnnotationStateChanged;

    private void InitializeInkVisuals()
    {
        AddVisualChild(_inkPresenter); AddVisualChild(_liveInk); AddVisualChild(_eraserCursor);
        _inkPresenter.RenderTransform = _viewTransform;
        _liveInk.Transform = _viewTransform;
        UpdateInkClip();
        Unloaded += (_, _) => CancelAnnotationInput();
        IsVisibleChanged += (_, _) => { if (!IsVisible) CancelAnnotationInput(); };
    }

    private void UpdateInkClip()
    {
        var clip = new RectangleGeometry(new Rect(0, 0, _page.Width, _page.Height)); clip.Freeze();
        _inkPresenter.Clip = clip; _liveInk.Clip = clip;
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        _inkPresenter.Measure(new Size(_page.Width, _page.Height));
        return new(double.IsFinite(availableSize.Width) ? availableSize.Width : 0, double.IsFinite(availableSize.Height) ? availableSize.Height : 0);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _inkPresenter.Arrange(new Rect(0, 0, _page.Width, _page.Height));
        return finalSize;
    }

    internal void SetAnnotationDocument(AnnotationDocument? document)
    {
        CancelAnnotationInput();
        _lastMouse = null; ReleaseMouseCapture();
        foreach (var touch in TouchesCaptured.ToArray()) touch.Capture(null);
        _touches.Clear();
        if (_annotationDocument is not null) _annotationDocument.Changed -= InkDocumentChanged;
        _annotationDocument = document;
        _inkPresenter.Strokes = document?.Strokes ?? new();
        if (document is not null) document.Changed += InkDocumentChanged;
        RefreshInkCursor();
        AnnotationStateChanged?.Invoke();
    }

    private void InkDocumentChanged() => AnnotationStateChanged?.Invoke();

    internal void SelectAnnotationTool(AnnotationTool tool, BrushSettings? settings = null)
    {
        CancelAnnotationInput();
        _lastMouse = null; ReleaseMouseCapture();
        foreach (var touch in TouchesCaptured.ToArray()) touch.Capture(null);
        _touches.Clear();
        Tool = tool;
        if (settings is not null) InkSettings = settings;
        RefreshInkCursor();
        AnnotationStateChanged?.Invoke();
    }

    private void RefreshInkCursor() => Cursor = _annotationDocument is null || Tool == AnnotationTool.Move ? Cursors.Hand : Tool == AnnotationTool.Eraser ? Cursors.Cross : Cursors.Pen;
    private static double InkTime => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;
    private Point InkPoint(Point screen)
    {
        var point = View.ToCanvas(ToCore(screen));
        return new(Math.Clamp(point.X, 0, _page.Width), Math.Clamp(point.Y, 0, _page.Height));
    }

    private void BeginInk(Point screen, PointerSource source, float? pressure, double time, bool pan = false)
    {
        if (_inkSource is not null) return;
        _inkSource = source; _lastInkScreen = screen; _lastInkTime = time;
        _inkPanning = pan || Tool == AnnotationTool.Move;
        if (_inkPanning) return;
        PressureDescription = pressure is not null ? "设备压力" : InkSettings.Kind == BrushKind.Soft ? "速度模拟压力" : "无压硬笔";
        if (Tool == AnnotationTool.Pen)
        {
            var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            var resolved = InkSettings with { Width = InkMetrics.CanvasWidth(InkSettings.Width, View.Scale, dpi) };
            _inkBuilder = new(resolved, source, 1 / View.Scale, dpi);
            using (var dc = _liveInk.RenderOpen()) dc.DrawDrawing(_inkBuilder.Drawing);
            AppendInk(screen, pressure, time);
            if (_inkBuilder.ModelFailure is not null) PressureDescription = "基础平滑（Google 墨迹模型未加载）";
        }
        else if (Tool == AnnotationTool.Eraser)
        {
            _eraserDynamics.Reset(screen, time);
            _eraserRadius = _eraserDynamics.Radius;
            _annotationDocument?.BeginErase();
            var point = InkPoint(screen);
            _annotationDocument?.Erase(point, point, _eraserRadius / View.Scale);
            DrawEraser(screen);
        }
        AnnotationStateChanged?.Invoke();
    }

    private void AppendInk(Point screen, float? pressure, double time)
    {
        if (_inkSource is null) return;
        if (_inkPanning) { View.Pan(new(screen.X - _lastInkScreen.X, screen.Y - _lastInkScreen.Y)); Changed(); }
        else if (_inkBuilder is not null)
        {
            var sample = new InkSample(InkPoint(screen), screen, time, pressure);
            _inkBuilder.Append([sample]);
            StartInkAnimation();
        }
        else if (Tool == AnnotationTool.Eraser)
        {
            var oldRadius = _eraserRadius;
            _eraserDynamics.Observe(screen, time);
            _eraserRadius = _eraserDynamics.Advance(time);
            _annotationDocument?.Erase(InkPoint(_lastInkScreen), InkPoint(screen), Math.Max(oldRadius, _eraserRadius) / View.Scale);
            DrawEraser(screen);
            StartInkAnimation();
        }
        _lastInkScreen = screen; _lastInkTime = time;
    }

    private void EndInk(bool commit)
    {
        StopInkAnimation();
        var builder = _inkBuilder;
        _inkBuilder = null; _inkSource = null; _inkPanning = false;
        try
        {
            if (commit && builder is { Count: > 0 }) { builder.Complete(Math.Max(_lastInkTime, InkTime)); _annotationDocument?.Add(builder.Finish()); }
            else if (builder is not null) CancelledInkOperations++;
        }
        finally { builder?.Dispose(); }
        _annotationDocument?.EndErase(commit);
        using (_liveInk.RenderOpen()) { }
        using (_eraserCursor.RenderOpen()) { }
        AnnotationStateChanged?.Invoke();
    }

    private void StartInkAnimation()
    {
        if (_inkAnimationAttached || _inkPanning || _inkSource is null) return;
        if (_inkBuilder?.NeedsAnimation != true && !_eraserDynamics.NeedsAnimation) return;
        _inkAnimationAttached = true;
        CompositionTarget.Rendering += AdvanceInkAnimation;
    }

    private void StopInkAnimation()
    {
        if (!_inkAnimationAttached) return;
        CompositionTarget.Rendering -= AdvanceInkAnimation;
        _inkAnimationAttached = false;
    }

    private void AdvanceInkAnimation(object? sender, EventArgs e)
    {
        if (_inkSource is null) { StopInkAnimation(); return; }
        var now = InkTime;
        if (_inkBuilder is not null)
        {
            _inkBuilder.Advance(now);
            if (!_inkBuilder.NeedsAnimation) StopInkAnimation();
        }
        else if (Tool == AnnotationTool.Eraser && !_inkPanning)
        {
            var oldRadius = _eraserRadius;
            _eraserRadius = _eraserDynamics.Advance(now);
            if (_eraserRadius > oldRadius + .05)
            {
                var point = InkPoint(_lastInkScreen);
                _annotationDocument?.Erase(point, point, _eraserRadius / View.Scale);
            }
            if (Math.Abs(_eraserRadius - oldRadius) > .02) DrawEraser(_lastInkScreen);
            if (!_eraserDynamics.NeedsAnimation) StopInkAnimation();
        }
        else StopInkAnimation();
    }

    private void DrawEraser(Point point)
    {
        using var dc = _eraserCursor.RenderOpen();
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(32, 160, 190, 255)), new Pen(Brushes.White, 1.5), point, _eraserRadius, _eraserRadius);
        dc.DrawEllipse(null, new Pen(Brushes.SlateGray, .7), point, _eraserRadius + 1.5, _eraserRadius + 1.5);
    }

    internal void CancelAnnotationInput()
    {
        StopNavigation();
        if (_resettingInk) return;
        if (_inkSource is null && _inkBuilder is null && _inkTouches.Count == 0 && _capturedPen is null && _annotationDocument?.IsErasing != true) return;
        _resettingInk = true;
        try
        {
            EndInk(false);
            _inkTouches.Clear(); _inkTouchOrigins.Clear(); _primaryInkTouch = null; _inkGesture = false;
            if (_capturedPen is { } pen) { _capturedPen = null; if (pen.Captured == this) pen.Capture(null); }
            foreach (var touch in TouchesCaptured.ToArray()) touch.Capture(null);
            if (IsMouseCaptured && _lastMouse is null) ReleaseMouseCapture();
        }
        finally { _resettingInk = false; }
    }

    private bool HandleInkMouseDown(MouseButtonEventArgs e)
    {
        if (_annotationDocument is null || !InkInputEnabled || Tool == AnnotationTool.Move) return false;
        if (e.StylusDevice is not null || _inkTouches.Count > 0 || _inkSource is not null) { e.Handled = true; return true; }
        if (e.ChangedButton is not (MouseButton.Left or MouseButton.Middle)) return false;
        Focus();
        if (CaptureMouse()) BeginInk(e.GetPosition(this), PointerSource.Mouse, null, InkTime, e.ChangedButton == MouseButton.Middle);
        e.Handled = true; return true;
    }

    private bool HandleInkMouseMove(MouseEventArgs e)
    {
        if (_inkSource != PointerSource.Mouse) return e.StylusDevice is not null && Tool != AnnotationTool.Move;
        if (e.StylusDevice is not null) { e.Handled = true; return true; }
        if (e.LeftButton == MouseButtonState.Released && e.MiddleButton == MouseButtonState.Released) { EndInk(false); ReleaseMouseCapture(); }
        else AppendInk(e.GetPosition(this), null, InkTime);
        e.Handled = true; return true;
    }

    private bool HandleInkMouseUp(MouseButtonEventArgs e)
    {
        if (_inkSource != PointerSource.Mouse || e.StylusDevice is not null || e.ChangedButton is not (MouseButton.Left or MouseButton.Middle)) return false;
        AppendInk(e.GetPosition(this), null, InkTime); EndInk(true); ReleaseMouseCapture();
        e.Handled = true; return true;
    }

    private void CancelMouseInk() { if (_inkSource == PointerSource.Mouse) EndInk(false); }

    private bool HandleInkTouchDown(TouchEventArgs e)
    {
        if (_annotationDocument is null || !InkInputEnabled || Tool == AnnotationTool.Move) return false;
        Focus();
        if (_inkSource is PointerSource.Pen or PointerSource.Mouse) { e.Handled = true; return true; }
        var point = e.GetTouchPoint(this).Position;
        if (_inkGesture) FlushNavigation();
        _inkTouches[e.TouchDevice.Id] = point;
        _inkTouchOrigins[e.TouchDevice.Id] = point;
        if (!e.TouchDevice.Capture(this)) { _inkTouches.Remove(e.TouchDevice.Id); _inkTouchOrigins.Remove(e.TouchDevice.Id); e.Handled = true; return true; }
        if (_inkGesture) AnchorNavigation(_inkTouches);
        else if (_inkTouches.Count == 1)
        { _primaryInkTouch = e.TouchDevice.Id; _touchInkStarted = InkTime; _touchInkDistance = 0; _earlyTwoFingerStart = false; BeginInk(point, PointerSource.Touch, null, InkTime); }
        else if (_inkTouches.Count == 2)
            _earlyTwoFingerStart = InkTime - _touchInkStarted <= 180 && _touchInkDistance <= 24;
        e.Handled = true; return true;
    }

    private bool HandleInkTouchMove(TouchEventArgs e)
    {
        if (!_inkTouches.TryGetValue(e.TouchDevice.Id, out var old)) return false;
        var current = e.GetTouchPoint(this).Position;
        var hasSecond = _inkTouches.Count >= 2;
        _inkTouches[e.TouchDevice.Id] = current;
        if (hasSecond && !_inkGesture && _primaryInkTouch is { } primary &&
            _inkTouches.TryGetValue(primary, out var primaryPoint) &&
            _inkTouchOrigins.TryGetValue(primary, out var primaryOrigin) && (_earlyTwoFingerStart || (primaryPoint - primaryOrigin).Length >= 8) &&
            ConfirmNavigation(primary))
        {
            // Confirm movement of the additional contact before switching tools.
            // Preserve work already drawn/erased when a deliberate gesture begins.
            _inkGesture = true; EndInk(!_earlyTwoFingerStart);
            AnchorNavigation(_inkTouches);
        }
        if (_inkGesture && hasSecond) QueueNavigation(_inkTouches);
        else if (!_inkGesture && e.TouchDevice.Id == _primaryInkTouch)
        {
            _touchInkDistance += (current - old).Length;
            if (_earlyTwoFingerStart && hasSecond) { e.Handled = true; return true; }
            var points = e.GetIntermediateTouchPoints(this);
            var now = InkTime; var start = _lastInkTime;
            for (var i = 0; i < points.Count; i++) AppendInk(points[i].Position, null, start + (now - start) * (i + 1) / points.Count);
            AppendInk(current, null, now);
        }
        e.Handled = true; return true;
    }

    private bool ConfirmNavigation(int primary)
    {
        var moving = 0;
        foreach (var contact in _inkTouches)
        {
            if (!_earlyTwoFingerStart && contact.Key == primary) continue;
            var distance = (contact.Value - _inkTouchOrigins[contact.Key]).Length;
            if (distance >= 18) return true;
            if (_earlyTwoFingerStart && distance >= 4 && ++moving >= 2) return true;
        }
        return false;
    }

    private bool HandleInkTouchUp(TouchEventArgs e)
    {
        if (!_inkTouches.ContainsKey(e.TouchDevice.Id)) return false;
        if (_inkGesture) LiftContact(_inkTouches, e.TouchDevice.Id);
        else _inkTouches.Remove(e.TouchDevice.Id);
        _inkTouchOrigins.Remove(e.TouchDevice.Id);
        if (_inkTouches.Count < 2) _earlyTwoFingerStart = false;
        if (!_inkGesture && e.TouchDevice.Id == _primaryInkTouch && _inkSource == PointerSource.Touch)
        { AppendInk(e.GetTouchPoint(this).Position, null, InkTime); EndInk(true); _primaryInkTouch = null; _inkGesture = _inkTouches.Count > 0; }
        e.TouchDevice.Capture(null);
        if (_inkTouches.Count == 0) { _inkGesture = false; _primaryInkTouch = null; _inkTouchOrigins.Clear(); }
        e.Handled = true; return true;
    }

    // WPF promotes an unhandled touch stylus to Touch events. Leave those events
    // unhandled here; handling both streams would create duplicate strokes.
    protected override void OnPreviewStylusDown(StylusDownEventArgs e)
    {
        if (e.StylusDevice.TabletDevice.Type == TabletDeviceType.Touch || _annotationDocument is null || !InkInputEnabled) return;
        StopCoasting();
        if (_inkSource is not null || _inkTouches.Count > 0) { e.Handled = true; return; }
        Focus();
        if (e.StylusDevice.Capture(this))
        {
            _capturedPen = e.StylusDevice;
            var points = e.GetStylusPoints(this);
            if (points.Count > 0) BeginInk((Point)points[0], PointerSource.Pen, PenPressure(e, points[0]), InkTime);
        }
        e.Handled = true;
    }

    protected override void OnPreviewStylusMove(StylusEventArgs e)
    {
        if (_capturedPen != e.StylusDevice) return;
        var points = e.GetStylusPoints(this); var now = InkTime; var start = _lastInkTime;
        for (var i = 0; i < points.Count; i++) AppendInk((Point)points[i], PenPressure(e, points[i]), start + (now - start) * (i + 1) / points.Count);
        e.Handled = true;
    }

    protected override void OnPreviewStylusUp(StylusEventArgs e)
    {
        if (_capturedPen != e.StylusDevice) return;
        OnPreviewStylusMove(e); EndInk(true); _capturedPen = null; e.StylusDevice.Capture(null); e.Handled = true;
    }

    protected override void OnLostStylusCapture(StylusEventArgs e)
    { if (!_resettingInk && _capturedPen == e.StylusDevice) CancelAnnotationInput(); }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    { CancelAnnotationInput(); base.OnDpiChanged(oldDpi, newDpi); }

    private static float? PenPressure(StylusEventArgs e, StylusPoint point) =>
        (e.StylusDevice.TabletDevice.TabletHardwareCapabilities & TabletHardwareCapabilities.SupportsPressure) != 0 ? point.PressureFactor : null;

    internal (DrawingGroup Drawing, Size Size) CreateAnnotationExport()
    {
        var placement = _page.ImageBounds;
        var region = new Rect(placement.X, placement.Y, placement.Width, placement.Height);
        if (_annotationDocument is not null)
            foreach (var stroke in _annotationDocument.Strokes.Cast<CachedInkStroke>()) region.Union(stroke.InkBounds);
        region.Intersect(new Rect(0, 0, _page.Width, _page.Height));
        var scale = Math.Min(_page.PixelWidth / placement.Width, Math.Min(12000 / region.Width, 12000 / region.Height));
        scale = Math.Min(scale, Math.Sqrt(24_000_000 / (region.Width * region.Height)));
        var size = new Size(Math.Max(1, Math.Ceiling(region.Width * scale)), Math.Max(1, Math.Ceiling(region.Height * scale)));
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(size));
            dc.PushTransform(new MatrixTransform(scale, 0, 0, scale, -region.X * scale, -region.Y * scale));
            dc.PushClip(new RectangleGeometry(region));
            dc.DrawImage(Preview, new Rect(placement.X, placement.Y, placement.Width, placement.Height));
            if (_annotationDocument is not null)
                foreach (var stroke in _annotationDocument.Strokes.Cast<CachedInkStroke>()) stroke.Draw(dc);
            dc.Pop(); dc.Pop();
        }
        drawing.Freeze();
        return (drawing, size);
    }
}
