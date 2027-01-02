using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Exhibit.App.Annotations;
using Exhibit.App.Preferences;
using Exhibit.Core;

namespace Exhibit.App.Canvas;

public sealed class ZoomCanvas : FrameworkElement
{
	internal struct PanSpeed
	{
		private Point _origin;

		private Vector _velocity;

		private double _sampleTime;

		private double _movingTime;

		public void Reset(Point point, double now)
		{
			_origin = point;
			_sampleTime = now;
		}

		public void Sample(Point point, double now)
		{
			double num = now - _sampleTime;
			if (!(num < 8.0))
			{
				Vector val = (point - _origin) * (1000.0 / num);
				if (now - _movingTime > 85.0)
				{
					_velocity = default;
				}
				_velocity += (val - _velocity) * (1.0 - Math.Exp((0.0 - num) / 38.0));
				_movingTime = now;
				Reset(point, now);
			}
		}

		public readonly Vector Release(double now)
		{
			Vector result = _velocity;
			double length = result.Length;
			if (length <= 110.0 || now - _movingTime > 85.0)
			{
				result = default;
				return result;
			}
			return _velocity * (Math.Min(2600.0, length - 110.0) / length);
		}

		public static Vector Advance(ref Vector velocity, double seconds)
		{
			double length = velocity.Length;
			if (length == 0.0)
			{
				return default;
			}
			double num = Math.Min(seconds, Math.Log(1.0 + length / 100.0) / 6.0);
			double num2 = Math.Max(0.0, (length + 100.0) * Math.Exp(-6.0 * num) - 100.0);
			Vector result = velocity * ((length - num2 - 600.0 * num) / (6.0 * length));
			velocity *= ((num2 < 1.0) ? 0.0 : (num2 / length));
			return result;
		}
	}

	private CanvasPage _page = new CanvasPage(1240.0, 1754.0);

	private readonly Dictionary<int, Point> _touches = new Dictionary<int, Point>();

	private BitmapSource? _image;

	private bool _livePlaceholder = true;

	private long _frameVersion;

	private static readonly DependencyPropertyKey IsWaitingForCameraPropertyKey = DependencyProperty.RegisterReadOnly("IsWaitingForCamera", typeof(bool), typeof(ZoomCanvas), new PropertyMetadata((object)true));

	public static readonly DependencyProperty IsWaitingForCameraProperty = IsWaitingForCameraPropertyKey.DependencyProperty;

	private DrawingGroup? _demoDrawing;

	private Point? _lastMouse;

	private readonly Brush _ink = FrozenBrush("#293348");

	private readonly Brush _muted = FrozenBrush("#76839A");

	private int _imageRotation;

	private readonly DrawingVisual _scene = new DrawingVisual();

	private readonly MatrixTransform _viewTransform = new MatrixTransform();

	private bool _sceneDirty = true;

	private Dictionary<int, Point>? _navigation;

	private Point _center;

	private double _span;

	private double _lastFrameMs;

	private double _lastMoveMs;

	private bool _framePending;

	private Vector _coast;

	private PanSpeed _speed;

	// 重构后的墨迹层（参考 Draw3 的 L2/L0 分层）：已提交笔迹全部烘焙进与视口同分辨率的位图，
	// 新增只做脏矩形 patch 合成、擦除/撤销只重烘焙脏区；实时笔迹仍由 _liveInk 矢量层承担。
	// 墨迹层：优先 GPU（原生 D3D9Ex 渲染 + D3DImage），不可用时回退纯托管位图层。
	private readonly InkLayerBase _inkLayer;

	private DispatcherTimer? _inkViewTimer;

	private bool _inkFlushScheduled;

	private StrokeCollection? _boundStrokes;

	private long _inkVisualChanges;

	private readonly DrawingVisual _liveInk = new DrawingVisual();

	private readonly DrawingVisual _eraserCursor = new DrawingVisual();

	private readonly Dictionary<int, Point> _inkTouches = new Dictionary<int, Point>();

	private readonly Dictionary<int, Point> _inkTouchOrigins = new Dictionary<int, Point>();

	private int? _primaryInkTouch;

	private double _touchInkStarted;

	private double _touchInkDistance;

	private bool _earlyTwoFingerStart;

	private AnnotationDocument? _annotationDocument;

	private InkBuilder? _inkBuilder;

	private PointerSource? _inkSource;

	private StylusDevice? _capturedPen;

	private Point _lastInkScreen;

	private double _lastInkTime;

	private Matrix _lastInkNotifyView = Matrix.Identity;

	private double _eraserRadius = 24.0;

	private readonly SpeedEraserDynamics _eraserDynamics = new SpeedEraserDynamics();

	private readonly HashSet<int> _palmSuppressed = new HashSet<int>();

	private int? _palmTouch;

	private Point _palmLastScreen;

	private double _palmRadius = 60.0;

	private bool _inkAnimationAttached;

	private bool _inkGesture;

	private bool _resettingInk;

	private bool _inkPanning;

	// 阶段② 单页集成：DX 覆盖层接管渲染与输入期间，旧墨迹层/实时矢量停用，避免重复烘焙与双份输入
	private bool _dxOverlayActive;

	internal bool DxOverlayActive => _dxOverlayActive;

	internal CanvasPage CurrentPage => _page;

	internal BitmapSource? CurrentImage => _image;

	internal int CurrentImageRotation => _imageRotation;

	internal bool IsLivePlaceholder => _livePlaceholder;

	/// <summary>实况帧版本：每次 UpdateLiveFrame 递增（同一 WriteableBitmap 原地更新也能被覆盖层感知）。</summary>
	internal long LiveFrameVersion => _frameVersion;

	internal Matrix CanvasViewMatrix => _viewTransform.Matrix;

	internal uint PaperArgb
	{
		get
		{
			try
			{
				if (Application.Current.FindResource((object)"CanvasSurface") is SolidColorBrush solid)
				{
					Color c = solid.Color;
					return 0xFF000000u | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
				}
			}
			catch (Exception)
			{
			}
			return 0xFFFFFFFFu;
		}
	}

	internal uint BackdropArgb
	{
		get
		{
			try
			{
				if (Application.Current.FindResource((object)"CanvasBackground") is SolidColorBrush solid)
				{
					Color c = solid.Color;
					return 0xFF000000u | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
				}
			}
			catch (Exception)
			{
			}
			return 0xFF1B2030u;
		}
	}

	/// <summary>DX 覆盖层开关：开启时停用托管墨迹层与 WPF 实时矢量层，关闭时重新绑定并整层重烘焙。</summary>
	internal void SetDxOverlayActive(bool active)
	{
		if (_dxOverlayActive == active)
		{
			return;
		}
		_dxOverlayActive = active;
		if (active)
		{
			_inkViewTimer?.Stop();
			CancelAnnotationInput();
			_lastMouse = null;
			ReleaseMouseCapture();
			TouchDevice[] array = TouchesCaptured.ToArray();
			for (int i = 0; i < array.Length; i++)
			{
				array[i].Capture((IInputElement)null);
			}
			_touches.Clear();
			_liveInk.RenderOpen().Close();
			_eraserCursor.RenderOpen().Close();
			// 一批宿主墨迹层（WPF 位图/GPU 层）：DX 接管期间不显示托管画布，避免旧烘焙内容与新画布叠成两套墨迹
			_inkLayer.Attach(null, new Rect(0.0, 0.0, _page.Width, _page.Height));
			if (!_inkLayer.IsGpuBacked)
			{
				_inkLayer.Flush();
			}
		}
		else
		{
			if (_annotationDocument != null)
			{
				_inkLayer.Attach(_boundStrokes, new Rect(0.0, 0.0, _page.Width, _page.Height));
				_inkLayer.Flush();
				NotifyInkLayerView();
			}
		}
		InvalidateVisual();
	}

	/// <summary>原生画布手势/滚轮改视图后同步回 ZoomCanvas（传入 画布坐标→控件 DIP 的缩放平移矩阵）。</summary>
	internal void ApplyExternalView(Matrix m)
	{
		if (Math.Abs(m.M12) > 1e-9 || Math.Abs(m.M21) > 1e-9)
		{
			return;
		}
		if (!(m.M11 > 0.0) || !(m.M22 > 0.0))
		{
			return;
		}
		double scale = m.M11;
		double clamped = Math.Clamp(scale, View.MinimumScale, Viewport.MaxScale);
		if (clamped != scale)
		{
			// 原生视图超出托管缩放范围：保持控件中心对应的页面点不变，只按夹紧后的缩放重算偏移，
			// 否则 SetView 夹缩放却保留按旧缩放算的 Offset，Changed→ConstrainView 会把视口甩到别处。
			double cx = ActualWidth / 2.0;
			double cy = ActualHeight / 2.0;
			double px = (cx - m.OffsetX) / scale;
			double py = (cy - m.OffsetY) / scale;
			View.SetView(clamped, new PointD(cx - px * clamped, cy - py * clamped));
		}
		else
		{
			View.SetView(scale, new PointD(m.OffsetX, m.OffsetY));
		}
		Changed();
	}

	private Viewport View => _page.View;

	public bool IsWaitingForCamera => (bool)GetValue(IsWaitingForCameraProperty);

	private Brush _background
	{
		get
		{
			return (Brush)Application.Current.FindResource((object)"CanvasBackground");
		}
	}

	private Brush _canvas
	{
		get
		{
			return (Brush)Application.Current.FindResource((object)"CanvasSurface");
		}
	}

	private Pen _edge
	{
		get
		{
			return new Pen((Brush)Application.Current.FindResource((object)"CanvasEdge"), 1.0);
		}
	}

	protected override int VisualChildrenCount => 4;

	public long RenderPasses { get; private set; }

	internal int InkVisualCount => ((_annotationDocument == null) ? 0 : ((Collection<Stroke>)(object)_annotationDocument.Strokes).Count);

	internal long InkVisualChanges => _inkVisualChanges;

	internal InkLayerBase InkLayer => _inkLayer;

	public double PhysicalZoom
	{
		get
		{
			double num = View.Scale * _page.ImageBounds.Width / _page.PixelWidth;
			DpiScale dpi = VisualTreeHelper.GetDpi((Visual)(object)this);
			return num * dpi.DpiScaleX;
		}
	}

	public ImageSource Preview
	{
		get
		{
			if (_image == null)
			{
				return (ImageSource)new DrawingImage((Drawing)(object)DemoDrawing);
			}
			return (ImageSource)(object)_image;
		}
	}

	internal ImageSource DemoPreview
	{
		get
		{
			return (ImageSource)new DrawingImage((Drawing)(object)DemoDrawing);
		}
	}

	private DrawingGroup DemoDrawing
	{
		get
		{
			if (_demoDrawing != null)
			{
				return _demoDrawing;
			}
			_demoDrawing = new DrawingGroup();
			DrawingContext val = _demoDrawing.Open();
			try
			{
				DrawDemo(val);
			}
			finally
			{
				((IDisposable)val)?.Dispose();
			}
			((Freezable)_demoDrawing).Freeze();
			return _demoDrawing;
		}
	}

	internal bool IsCoasting => _coast.LengthSquared > 0.0;

	internal AnnotationTool Tool { get; private set; }

	internal BrushSettings InkSettings { get; private set; } = new BrushSettings(BrushKind.Soft, Color.FromRgb((byte)0, (byte)102, byte.MaxValue), 3.0);

	internal AnnotationDocument? AnnotationDocument => _annotationDocument;

	internal string PressureDescription { get; private set; } = "无压输入可用";

	internal int CancelledInkOperations { get; private set; }

	internal bool InkInputEnabled { get; set; } = true;

	private static double InkTime => (double)Stopwatch.GetTimestamp() * 1000.0 / (double)Stopwatch.Frequency;

	internal event Action? AnnotationStateChanged;

	protected override Visual GetVisualChild(int index)
	{
		return index switch
		{
			0 => (Visual)(object)_scene, 
			1 => (Visual)(object)_inkLayer.Visual, 
			2 => (Visual)(object)_liveInk, 
			3 => (Visual)(object)_eraserCursor, 
			_ => throw new ArgumentOutOfRangeException("index"), 
		};
	}

	public void SetImageRotation(int rotation)
	{
		if (_imageRotation != rotation)
		{
			_imageRotation = rotation;
			_sceneDirty = true;
			InvalidateVisual();
		}
	}

	private void ThemeChanged()
	{
		_sceneDirty = true;
		InvalidateVisual();
	}

	public ZoomCanvas()
	{
		_inkLayer = InkGpuLayer.TryCreate() ?? (InkLayerBase)new InkBitmapLayer();
		AddVisualChild((Visual)(object)_scene);
		((ContainerVisual)_scene).Transform = (Transform)(object)_viewTransform;
		InitializeInkVisuals();
		Stylus.SetIsPressAndHoldEnabled((DependencyObject)(object)this, false);
		Stylus.SetIsFlicksEnabled((DependencyObject)(object)this, false);
		Focusable = true;
		ClipToBounds = true;
		Cursor = Cursors.Hand;
		SizeChanged += (object _, SizeChangedEventArgs _) =>
		{
			StopNavigation();
			_page.ResizeView(ActualWidth, ActualHeight);
			Changed();
		};
		Loaded += (object _, RoutedEventArgs _) =>
		{
			_inkLayer.Warmup();
			_page.ResizeView(ActualWidth, ActualHeight);
			Changed();
		};
		Loaded += (object _, RoutedEventArgs _) =>
		{
			ThemeManager.Changed -= ThemeChanged;
			ThemeManager.Changed += ThemeChanged;
		};
		Unloaded += (object _, RoutedEventArgs _) =>
		{
			ThemeManager.Changed -= ThemeChanged;
		};
	}

	public void ShowPage(CanvasPage page, BitmapSource? image)
	{
		SetAnnotationDocument(null);
		_livePlaceholder = false;
		_imageRotation = 0;
		SetValue(IsWaitingForCameraPropertyKey, (object)false);
		_lastMouse = null;
		ReleaseMouseCapture();
		TouchDevice[] array = TouchesCaptured.ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			array[i].Capture((IInputElement)null);
		}
		_touches.Clear();
		_page = page;
		UpdateInkClip();
		_image = image;
		_sceneDirty = true;
		_page.ResizeView(ActualWidth, ActualHeight);
		Changed();
	}

	public void ShowLivePreview(CanvasPage page)
	{
		ShowPage(page, null);
		_livePlaceholder = true;
		_sceneDirty = true;
		SetValue(IsWaitingForCameraPropertyKey, (object)true);
		InvalidateVisual();
	}

	public void UpdateLiveFrame(BitmapSource frame)
	{
		_frameVersion++;
		if (_image != frame || _livePlaceholder)
		{
			_image = frame;
			_sceneDirty = true;
			_livePlaceholder = false;
			SetValue(IsWaitingForCameraPropertyKey, (object)false);
			InvalidateVisual();
		}
	}

	public void Fit()
	{
		CancelAnnotationInput();
		_page.FitView();
		Changed();
	}

	internal bool ClearAnnotationStrokes()
	{
		if (_annotationDocument == null)
		{
			return false;
		}
		CancelAnnotationInput();
		return _annotationDocument.ClearAll();
	}

	internal bool HasAnnotationStrokes => _annotationDocument?.HasStrokes ?? false;

	internal void Recenter()
	{
		Fit();
	}

	public void ActualSize()
	{
		CancelAnnotationInput();
		double num = _page.ImageBounds.Width / _page.PixelWidth;
		Viewport view = View;
		PointD anchor = new PointD(ActualWidth / 2.0, ActualHeight / 2.0);
		DpiScale dpi = VisualTreeHelper.GetDpi((Visual)(object)this);
		view.SetScaleAt(anchor, 1.0 / (dpi.DpiScaleX * num));
		Changed();
	}

	public void Zoom(double factor)
	{
		CancelAnnotationInput();
		View.ZoomAt(new PointD(ActualWidth / 2.0, ActualHeight / 2.0), factor);
		Changed();
	}

	private void Changed()
	{
		_page.ConstrainView();
		_viewTransform.Matrix = new Matrix(View.Scale, 0.0, 0.0, View.Scale, View.Offset.X, View.Offset.Y);
		NotifyInkLayerView();
		if (_sceneDirty)
		{
			InvalidateVisual();
		}
	}

	private void NotifyInkLayerView()
	{
		if (_dxOverlayActive)
		{
			return;
		}
		Matrix view = _viewTransform.Matrix;
		bool matrixChanged = view != _lastInkNotifyView;
		_lastInkNotifyView = view;
		DpiScale dpi = VisualTreeHelper.GetDpi((Visual)(object)this);
		_inkLayer.NotifyView(view, ActualWidth, ActualHeight, dpi.DpiScaleX, dpi.DpiScaleY);
		if (matrixChanged && _inkLayer.HasStrokesForView)
		{
			if (!_inkLayer.RequiresViewBake)
			{
				// GPU 层：视图矩阵已在 VS 中生效，只需按新矩阵重绘一次（代价极小）。
				ScheduleInkFlush();
			}
			else
			{
				// CPU 位图层：缩放/平移期间只变换已有位图（即时、不重烘焙），停手后再按新视图重烘焙。
				DispatcherTimer timer = _inkViewTimer;
				if (timer == null)
				{
					timer = new DispatcherTimer((DispatcherPriority)5, Dispatcher)
					{
						Interval = TimeSpan.FromMilliseconds(160L)
					};
					timer.Tick += InkViewTimerTick;
					_inkViewTimer = timer;
				}
				timer.Stop();
				timer.Start();
			}
		}
	}

	private void SyncInkGpuLive()
	{
		// 实时笔迹由 WPF 矢量实时层 _liveInk 承担（与原默认引擎一致），不走这里。
		if (_inkLayer is InkGpuLayer gpu)
		{
			gpu.SetLiveFromBuilder(_inkBuilder);
		}
	}

	private void ClearInkGpuLive()
	{
		if (_inkLayer is InkGpuLayer gpu)
		{
			gpu.ClearLive();
		}
	}

	private void InkViewTimerTick(object? sender, EventArgs e)
	{
		_inkViewTimer?.Stop();
		FlushInkLayer();
	}

	private void ScheduleInkFlush()
	{
		if (_inkFlushScheduled)
		{
			return;
		}
		_inkFlushScheduled = true;
		Dispatcher.BeginInvoke((DispatcherPriority)7, (Delegate)(Action)(() =>
		{
			_inkFlushScheduled = false;
			FlushInkLayer();
		}));
	}

	private void FlushInkLayer()
	{
		_inkLayer.Flush();
	}

	protected override void OnRender(DrawingContext dc)
	{
		RenderPasses++;
		dc.DrawRectangle(_background, (Pen)null, new Rect(RenderSize));
		if (!_sceneDirty)
		{
			return;
		}
		_sceneDirty = false;
		DrawingContext val = _scene.RenderOpen();
		try
		{
			DrawScene(val);
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
	}

	private void DrawScene(DrawingContext dc)
	{
		if (!_livePlaceholder)
		{
			Rect val = new Rect(0.0, 0.0, _page.Width, _page.Height);
			dc.DrawRectangle(_canvas, _edge, val);
			dc.PushClip((Geometry)new RectangleGeometry(val));
			RectD imageBounds = _page.ImageBounds;
			Rect val2 = new Rect(imageBounds.X, imageBounds.Y, imageBounds.Width, imageBounds.Height);
			dc.DrawRectangle((Brush)(object)Brushes.White, (Pen)null, val2);
			if (_image != null)
			{
				DrawOrientedImage(dc, _image, val2);
			}
			else
			{
				dc.PushTransform((Transform)new MatrixTransform(imageBounds.Width / _page.PixelWidth, 0.0, 0.0, imageBounds.Height / _page.PixelHeight, imageBounds.X, imageBounds.Y));
				dc.DrawDrawing((Drawing)(object)DemoDrawing);
				dc.Pop();
			}
			dc.Pop();
		}
	}

	private void DrawOrientedImage(DrawingContext dc, BitmapSource image, Rect rect)
	{
		if (_imageRotation == 0)
		{
			dc.DrawImage((ImageSource)(object)image, rect);
			return;
		}
		int pixelWidth = image.PixelWidth;
		int pixelHeight = image.PixelHeight;
		dc.PushTransform((Transform)new MatrixTransform(_imageRotation switch
		{
			90 => new Matrix(0.0, rect.Height / (double)pixelWidth, (0.0 - rect.Width) / (double)pixelHeight, 0.0, rect.Right, rect.Top), 
			180 => new Matrix((0.0 - rect.Width) / (double)pixelWidth, 0.0, 0.0, (0.0 - rect.Height) / (double)pixelHeight, rect.Right, rect.Bottom), 
			270 => new Matrix(0.0, (0.0 - rect.Height) / (double)pixelWidth, rect.Width / (double)pixelHeight, 0.0, rect.Left, rect.Bottom), 
			_ => Matrix.Identity, 
		}));
		dc.DrawImage((ImageSource)(object)image, new Rect(0.0, 0.0, (double)pixelWidth, (double)pixelHeight));
		dc.Pop();
	}

	private void DrawDemo(DrawingContext dc)
	{
		dc.DrawRectangle((Brush)(object)Brushes.White, (Pen)null, new Rect(0.0, 0.0, 1240.0, 1754.0));
		Text(dc, "课堂练习  /  MATHEMATICS", 92.0, 100.0, 24.0, _muted);
		Text(dc, "把题目看清，把思路讲明白", 92.0, 172.0, 49.0, _ink);
		Text(dc, "示例讲义 · 拖动与缩放，观察画布边界", 92.0, 260.0, 25.0, _muted);
		dc.DrawLine(new Pen(_muted, 2.0), new Point(92.0, 330.0), new Point(1148.0, 330.0));
		Text(dc, "01   一次函数", 92.0, 400.0, 34.0, _ink);
		Text(dc, "已知直线经过 A（0，2）和 B（4，0）。", 92.0, 478.0, 31.0, _ink);
		Text(dc, "求函数表达式，并说明它与坐标轴的关系。", 92.0, 542.0, 31.0, _ink);
		Pen val = new Pen(_muted, 2.0);
		dc.DrawLine(val, new Point(270.0, 1050.0), new Point(940.0, 1050.0));
		dc.DrawLine(val, new Point(410.0, 1200.0), new Point(410.0, 680.0));
		dc.DrawLine(new Pen(FrozenBrush("#3269DF"), 5.0), new Point(300.0, 730.0), new Point(950.0, 1150.0));
		Text(dc, "y", 425.0, 690.0, 25.0, _muted);
		Text(dc, "x", 920.0, 1060.0, 25.0, _muted);
		Text(dc, "02   写下你的解题过程", 92.0, 1320.0, 34.0, _ink);
		for (int i = 1430; i < 1640; i += 90)
		{
			dc.DrawLine(val, new Point(92.0, (double)i), new Point(1148.0, (double)i));
		}
	}

	private void Text(DrawingContext dc, string text, double x, double y, double size, Brush brush)
	{
		CultureInfo cultureInfo = CultureInfo.GetCultureInfo("zh-CN");
		Typeface val = new Typeface("Microsoft YaHei UI");
		DpiScale dpi = VisualTreeHelper.GetDpi((Visual)(object)this);
		dc.DrawText(new FormattedText(text, cultureInfo, (FlowDirection)0, val, size, brush, dpi.PixelsPerDip), new Point(x, y));
	}

	protected override void OnMouseWheel(MouseWheelEventArgs e)
	{
		if (_dxOverlayActive)
		{
			((RoutedEventArgs)e).Handled = true;
			return;
		}
		CancelAnnotationInput();
		View.ZoomAt(ToCore(((MouseEventArgs)e).GetPosition((IInputElement)(object)this)), Math.Pow(1.15, (double)e.Delta / 120.0));
		Changed();
		((RoutedEventArgs)e).Handled = true;
	}

	protected override void OnMouseDown(MouseButtonEventArgs e)
	{
		if (((MouseEventArgs)e).StylusDevice == null)
		{
			StopNavigation();
		}
		if (HandleInkMouseDown(e))
		{
			return;
		}
		bool flag = ((MouseEventArgs)e).StylusDevice != null;
		if (!flag)
		{
			MouseButton changedButton = e.ChangedButton;
			bool flag2 = (int)changedButton <= 1;
			flag = !flag2;
		}
		if (!flag)
		{
			Focus();
			if (e.ClickCount == 2)
			{
				Fit();
				((RoutedEventArgs)e).Handled = true;
				return;
			}
			_lastMouse = ((MouseEventArgs)e).GetPosition((IInputElement)(object)this);
			CaptureMouse();
			Cursor = Cursors.ScrollAll;
			((RoutedEventArgs)e).Handled = true;
		}
	}

	protected override void OnMouseMove(MouseEventArgs e)
	{
		if (HandleInkMouseMove(e))
		{
			return;
		}
		Point? lastMouse = _lastMouse;
		if (lastMouse.HasValue)
		{
			Point valueOrDefault = lastMouse.GetValueOrDefault();
			if (IsMouseCaptured)
			{
				Point position = e.GetPosition((IInputElement)(object)this);
				View.Pan(new PointD(position.X - valueOrDefault.X, position.Y - valueOrDefault.Y));
				_lastMouse = position;
				Changed();
				((RoutedEventArgs)e).Handled = true;
			}
		}
	}

	protected override void OnMouseUp(MouseButtonEventArgs e)
	{
		if (!HandleInkMouseUp(e) && IsMouseCaptured)
		{
			ReleaseMouseCapture();
			_lastMouse = null;
			Cursor = Cursors.Hand;
			((RoutedEventArgs)e).Handled = true;
		}
	}

	protected override void OnLostMouseCapture(MouseEventArgs e)
	{
		CancelMouseInk();
		_lastMouse = null;
		RefreshInkCursor();
	}

	protected override void OnTouchDown(TouchEventArgs e)
	{
		StopCoasting();
		if (!HandleInkTouchDown(e))
		{
			Focus();
			((RoutedEventArgs)e).Handled = true;
			if (e.TouchDevice.Capture((IInputElement)(object)this))
			{
				FlushNavigation();
				_touches[e.TouchDevice.Id] = e.GetTouchPoint((IInputElement)(object)this).Position;
				AnchorNavigation(_touches);
			}
		}
	}

	protected override void OnTouchMove(TouchEventArgs e)
	{
		if (!HandleInkTouchMove(e) && _touches.ContainsKey(e.TouchDevice.Id))
		{
			_touches[e.TouchDevice.Id] = e.GetTouchPoint((IInputElement)(object)this).Position;
			QueueNavigation(_touches);
			((RoutedEventArgs)e).Handled = true;
		}
	}

	protected override void OnTouchUp(TouchEventArgs e)
	{
		if (!HandleInkTouchUp(e) && _touches.ContainsKey(e.TouchDevice.Id))
		{
			LiftContact(_touches, e.TouchDevice.Id);
			e.TouchDevice.Capture((IInputElement)null);
			((RoutedEventArgs)e).Handled = true;
		}
	}

	protected override void OnLostTouchCapture(TouchEventArgs e)
	{
		if (_dxOverlayActive)
		{
			return;
		}
		if (_palmSuppressed.Remove(e.TouchDevice.Id))
		{
			return;
		}
		if (_palmTouch == e.TouchDevice.Id)
		{
			EndPalmErase(commit: true);
			return;
		}
		if (_inkGesture && _inkTouches.Remove(e.TouchDevice.Id))
		{
			_inkTouchOrigins.Remove(e.TouchDevice.Id);
			if (_inkTouches.Count == 0)
			{
				_inkGesture = false;
				_primaryInkTouch = null;
			}
			StopNavigation();
		}
		else if (_inkTouches.ContainsKey(e.TouchDevice.Id))
		{
			if (e.TouchDevice.Id == _primaryInkTouch)
			{
				CancelAnnotationInput();
			}
			else
			{
				_inkTouches.Remove(e.TouchDevice.Id);
				_inkTouchOrigins.Remove(e.TouchDevice.Id);
			}
		}
		if (_touches.Remove(e.TouchDevice.Id))
		{
			StopNavigation();
		}
	}

	private static PointD ToCore(Point p)
	{
		return new PointD(p.X, p.Y);
	}

	private static Brush FrozenBrush(string color)
	{
		SolidColorBrush val = (SolidColorBrush)((TypeConverter)new BrushConverter()).ConvertFromString(color);
		((Freezable)val).Freeze();
		return (Brush)val;
	}

	private static (Point Center, double Span) MeasureContacts(Dictionary<int, Point> contacts)
	{
		Vector val = default;
		Point val2 = default;
		foreach (Point value in contacts.Values)
		{
			val2 = value;
			val += (Vector)value;
		}
		Point val3 = (Point)(val / (double)contacts.Count);
		double item;
		if (contacts.Count != 2)
		{
			item = 0.0;
		}
		else
		{
			Vector val4 = val2 - val3;
			item = 2.0 * val4.Length;
		}
		return (Center: val3, Span: item);
	}

	private void AnchorNavigation(Dictionary<int, Point> contacts, bool lifting = false)
	{
		if (!lifting)
		{
			_speed = default;
		}
		_navigation = contacts;
		(Point, double) tuple = MeasureContacts(contacts);
		_center = tuple.Item1;
		_span = tuple.Item2;
		_lastFrameMs = InkTime;
		_speed.Reset(_center, _lastFrameMs);
	}

	private void QueueNavigation(Dictionary<int, Point> contacts)
	{
		if (_navigation != contacts)
		{
			AnchorNavigation(contacts);
		}
		_lastMoveMs = InkTime;
		RequestNavigationFrame();
	}

	private void RequestNavigationFrame()
	{
		if (!_framePending)
		{
			_framePending = true;
			CompositionTarget.Rendering += RenderNavigation;
		}
	}

	private void DetachNavigationFrame()
	{
		if (_framePending)
		{
			CompositionTarget.Rendering -= RenderNavigation;
			_framePending = false;
		}
	}

	private void RenderNavigation(object? sender, EventArgs e)
	{
		double inkTime = InkTime;
		if (_navigation != null)
		{
			if (!ApplyContacts(inkTime, finish: false))
			{
				DetachNavigationFrame();
			}
			return;
		}
		double seconds = Math.Clamp((inkTime - _lastFrameMs) / 1000.0, 0.0, 0.04);
		_lastFrameMs = inkTime;
		Vector val = PanSpeed.Advance(ref _coast, seconds);
		PointD offset = View.Offset;
		View.Pan(new PointD(val.X, val.Y));
		Changed();
		if (View.Offset.X == offset.X)
		{
			_coast.X = 0.0;
		}
		if (View.Offset.Y == offset.Y)
		{
			_coast.Y = 0.0;
		}
		if (_coast.LengthSquared == 0.0)
		{
			DetachNavigationFrame();
		}
	}

	private bool ApplyContacts(double now, bool finish)
	{
		if (_navigation == null)
		{
			return false;
		}
		(Point Center, double Span) tuple = MeasureContacts(_navigation);
		Point item = tuple.Center;
		double item2 = tuple.Span;
		double num = Math.Clamp(now - _lastFrameMs, 1.0, 50.0);
		_lastFrameMs = now;
		Vector val = item - _center;
		double num2 = item2 - _span;
		bool flag = item2 >= 24.0 && _span >= 24.0 && Math.Abs(num2) > 2.0;
		if (item2 < 24.0 || _span < 24.0)
		{
			_span = item2;
		}
		if (val.LengthSquared < 0.0001 && !flag)
		{
			return false;
		}
		double num3 = Math.Max(val.Length, flag ? (Math.Abs(num2) - 2.0) : 0.0);
		double num4 = (finish ? 1.0 : (1.0 - Math.Exp((0.0 - num) / 16.0 - num3 * 0.18)));
		if (flag)
		{
			double num5 = _span + (num2 - (double)(Math.Sign(num2) * 2)) * num4;
			View.ZoomAt(ToCore(_center), num5 / _span);
			_span = num5;
		}
		Vector val2 = val * num4;
		_center += val2;
		_speed.Sample(_center, _lastMoveMs);
		View.Pan(new PointD(val2.X, val2.Y));
		Changed();
		if (!finish)
		{
			return num3 * (1.0 - num4) > 0.1;
		}
		return false;
	}

	private void FlushNavigation()
	{
		if (_navigation != null)
		{
			DetachNavigationFrame();
			ApplyContacts(InkTime, finish: true);
		}
	}

	private void LiftContact(Dictionary<int, Point> contacts, int id)
	{
		FlushNavigation();
		contacts.Remove(id);
		if (contacts.Count > 0)
		{
			AnchorNavigation(contacts, lifting: true);
			return;
		}
		_navigation = null;
		_lastFrameMs = InkTime;
		_coast = _speed.Release(_lastFrameMs);
		if (_coast.LengthSquared > 0.0)
		{
			RequestNavigationFrame();
		}
	}

	private void StopCoasting()
	{
		if (_navigation == null)
		{
			StopNavigation();
		}
	}

	private void StopNavigation()
	{
		DetachNavigationFrame();
		_navigation = null;
		_speed = default;
		_coast = default;
	}

	private void InitializeInkVisuals()
	{
		AddVisualChild((Visual)(object)_inkLayer.Visual);
		AddVisualChild((Visual)(object)_liveInk);
		AddVisualChild((Visual)(object)_eraserCursor);
		((ContainerVisual)_liveInk).Transform = (Transform)(object)_viewTransform;
		UpdateInkClip();
		Unloaded += (object _, RoutedEventArgs _) =>
		{
			CancelAnnotationInput();
		};
		IsVisibleChanged += (object _, DependencyPropertyChangedEventArgs _) =>
		{
			if (!IsVisible)
			{
				CancelAnnotationInput();
			}
		};
	}

	private void UpdateInkClip()
	{
		RectangleGeometry val = new RectangleGeometry(new Rect(0.0, 0.0, _page.Width, _page.Height));
		((Freezable)val).Freeze();
		((ContainerVisual)_liveInk).Clip = (Geometry)(object)val;
		_inkLayer.SetPageClip(new Rect(0.0, 0.0, _page.Width, _page.Height));
	}

	protected override Size MeasureOverride(Size availableSize)
	{
		return new Size(double.IsFinite(availableSize.Width) ? availableSize.Width : 0.0, double.IsFinite(availableSize.Height) ? availableSize.Height : 0.0);
	}

	protected override Size ArrangeOverride(Size finalSize)
	{
		return finalSize;
	}

	internal void SetAnnotationDocument(AnnotationDocument? document)
	{
		CancelAnnotationInput();
		_lastMouse = null;
		ReleaseMouseCapture();
		TouchDevice[] array = TouchesCaptured.ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			array[i].Capture((IInputElement)null);
		}
		_touches.Clear();
		if (_annotationDocument != null)
		{
			_annotationDocument.Changed -= InkDocumentChanged;
			if (_boundStrokes != null)
			{
				_boundStrokes.StrokesChanged -= InkStrokesChanged;
			}
		}
		_annotationDocument = document;
		_boundStrokes = document?.Strokes;
		if (!_dxOverlayActive)
		{
			_inkLayer.Attach(_boundStrokes, new Rect(0.0, 0.0, _page.Width, _page.Height));
		}
		if (document != null)
		{
			document.Changed += InkDocumentChanged;
			_boundStrokes!.StrokesChanged += InkStrokesChanged;
		}
		// 切换文档时整层烘焙一次（同步，保证绑定后立即可见）。
		if (!_dxOverlayActive)
		{
			_inkLayer.Flush();
		}
		RefreshInkCursor();
		AnnotationStateChanged?.Invoke();
	}

	private void InkDocumentChanged()
	{
		AnnotationStateChanged?.Invoke();
	}

	private void InkStrokesChanged(object? sender, StrokeCollectionChangedEventArgs e)
	{
		if (_dxOverlayActive)
		{
			return; // DX 覆盖层自己同步墨迹
		}
		bool onlyAdds = e.Removed.Count == 0;
		if (onlyAdds)
		{
			foreach (Stroke item in e.Added)
			{
				if (item is CachedInkStroke stroke)
				{
					_inkVisualChanges++;
					_inkLayer.NotifyAdded(stroke);
				}
			}
			if (e.Added.Count > 0)
			{
				ScheduleInkFlush();
			}
			return;
		}
		// 擦除 / 撤销 / 重做 / 清空：按受影响笔迹的包围盒做区域重烘焙（脏矩形）。
		Rect dirty = Rect.Empty;
		foreach (Stroke item2 in e.Removed)
		{
			if (item2 is CachedInkStroke stroke2)
			{
				_inkVisualChanges++;
				dirty.Union(stroke2.InkBounds);
			}
		}
		foreach (Stroke item3 in e.Added)
		{
			if (item3 is CachedInkStroke stroke3)
			{
				_inkVisualChanges++;
				dirty.Union(stroke3.InkBounds);
			}
		}
		if (!dirty.IsEmpty)
		{
			_inkLayer.NotifyDirty(dirty);
			ScheduleInkFlush();
		}
	}

	internal void SelectAnnotationTool(AnnotationTool tool, BrushSettings? settings = null)
	{
		CancelAnnotationInput();
		_lastMouse = null;
		ReleaseMouseCapture();
		TouchDevice[] array = TouchesCaptured.ToArray();
		for (int i = 0; i < array.Length; i++)
		{
			array[i].Capture((IInputElement)null);
		}
		_touches.Clear();
		Tool = tool;
		if ((object)settings != null)
		{
			InkSettings = settings;
		}
		RefreshInkCursor();
		AnnotationStateChanged?.Invoke();
	}

	private void RefreshInkCursor()
	{
		Cursor = ((_annotationDocument == null || Tool == AnnotationTool.Move) ? Cursors.Hand : ((Tool == AnnotationTool.Eraser) ? Cursors.Cross : Cursors.Pen));
	}

	private Point InkPoint(Point screen)
	{
		PointD pointD = View.ToCanvas(ToCore(screen));
		return new Point(Math.Clamp(pointD.X, 0.0, _page.Width), Math.Clamp(pointD.Y, 0.0, _page.Height));
	}

	private void BeginInk(Point screen, PointerSource source, float? pressure, double time, bool pan = false)
	{
		PointerSource? inkSource = _inkSource;
		if (inkSource.HasValue)
		{
			return;
		}
		_inkSource = source;
		_lastInkScreen = screen;
		_lastInkTime = time;
		_inkPanning = pan || Tool == AnnotationTool.Move;
		if (_inkPanning)
		{
			return;
		}
		string pressureDescription;
		if (pressure.HasValue)
		{
			pressureDescription = "设备压力";
		}
		else
		{
			pressureDescription = ((InkSettings.Kind == BrushKind.Soft) ? "速度模拟压力" : "无压硬笔");
		}
		PressureDescription = pressureDescription;
		if (Tool == AnnotationTool.Pen)
		{
			DpiScale dpi = VisualTreeHelper.GetDpi((Visual)(object)this);
			double dpiScaleX = dpi.DpiScaleX;
			BrushSettings settings = InkSettings with
			{
				Width = InkMetrics.CanvasWidth(InkSettings.Width, View.Scale, dpiScaleX)
			};
			_inkBuilder = new InkBuilder(settings, source, 1.0 / View.Scale, dpiScaleX);
			DrawingContext val = _liveInk.RenderOpen();
			try
			{
				if (!_inkLayer.IsGpuBacked)
				{
					val.DrawDrawing((Drawing)(object)_inkBuilder.Drawing);
				}
			}
			finally
			{
				((IDisposable)val)?.Dispose();
			}
			AppendInk(screen, pressure, time);
			if (_inkBuilder.ModelFailure != null)
			{
				PressureDescription = "基础平滑（Google 墨迹模型未加载）";
			}
		}
		else if (Tool == AnnotationTool.Eraser)
		{
			_eraserDynamics.Reset(screen, time);
			_eraserRadius = _eraserDynamics.Radius;
			_annotationDocument?.BeginErase();
			Point val2 = InkPoint(screen);
			_annotationDocument?.Erase(val2, val2, _eraserRadius / View.Scale);
			DrawEraser(screen);
		}
		AnnotationStateChanged?.Invoke();
	}

	private void AppendInkBatch(List<InkSample> samples)
	{
		if (samples.Count == 0)
		{
			return;
		}
		PointerSource? inkSource = _inkSource;
		if (!inkSource.HasValue)
		{
			return;
		}
		InkSample lastSample = samples[samples.Count - 1];
		if (_inkPanning)
		{
			View.Pan(new PointD(lastSample.ScreenPosition.X - _lastInkScreen.X, lastSample.ScreenPosition.Y - _lastInkScreen.Y));
			Changed();
			_lastInkScreen = lastSample.ScreenPosition;
			_lastInkTime = lastSample.TimeMs;
			return;
		}
		if (_inkBuilder != null)
		{
			// 同一输入事件里的中间点合并成一次提交：只在末尾重建一次实时尾段几何，避免中间点逐个触发 DrawTail。
			_inkBuilder.Append(CollectionsMarshal.AsSpan(samples));
			StartInkAnimation();
			SyncInkGpuLive();
			_lastInkScreen = lastSample.ScreenPosition;
			_lastInkTime = lastSample.TimeMs;
			return;
		}
		if (Tool == AnnotationTool.Eraser)
		{
			for (int i = 0; i < samples.Count; i++)
			{
				InkSample sample = samples[i];
				double eraserRadius = _eraserRadius;
				_eraserDynamics.Observe(sample.ScreenPosition, sample.TimeMs);
				_eraserRadius = _eraserDynamics.Advance(sample.TimeMs);
				_annotationDocument?.Erase(InkPoint(_lastInkScreen), InkPoint(sample.ScreenPosition), Math.Max(eraserRadius, _eraserRadius) / View.Scale);
				DrawEraser(sample.ScreenPosition);
				_lastInkScreen = sample.ScreenPosition;
				_lastInkTime = sample.TimeMs;
			}
			StartInkAnimation();
		}
		_lastInkScreen = lastSample.ScreenPosition;
		_lastInkTime = lastSample.TimeMs;
	}

	private void AppendInk(Point screen, float? pressure, double time)
	{
		PointerSource? inkSource = _inkSource;
		if (inkSource.HasValue)
		{
			if (_inkPanning)
			{
				View.Pan(new PointD(screen.X - _lastInkScreen.X, screen.Y - _lastInkScreen.Y));
				Changed();
			}
			else if (_inkBuilder != null)
			{
				InkSample inkSample = new InkSample(InkPoint(screen), screen, time, pressure);
				_inkBuilder.Append(new InkSample[] { inkSample });
				StartInkAnimation();
				SyncInkGpuLive();
			}
			else if (Tool == AnnotationTool.Eraser)
			{
				double eraserRadius = _eraserRadius;
				_eraserDynamics.Observe(screen, time);
				_eraserRadius = _eraserDynamics.Advance(time);
				_annotationDocument?.Erase(InkPoint(_lastInkScreen), InkPoint(screen), Math.Max(eraserRadius, _eraserRadius) / View.Scale);
				DrawEraser(screen);
				StartInkAnimation();
			}
			_lastInkScreen = screen;
			_lastInkTime = time;
		}
	}

	private void EndInk(bool commit)
	{
		StopInkAnimation();
		InkBuilder inkBuilder = _inkBuilder;
		_inkBuilder = null;
		_inkSource = null;
		_inkPanning = false;
		try
		{
			if (commit && inkBuilder != null && inkBuilder.Count > 0)
			{
				inkBuilder.Complete(Math.Max(_lastInkTime, InkTime));
				_annotationDocument?.Add(inkBuilder.Finish());
			}
			else if (inkBuilder != null)
			{
				CancelledInkOperations++;
			}
		}
		finally
		{
			inkBuilder?.Dispose();
		}
		_annotationDocument?.EndErase(commit);
		ClearInkGpuLive();
		DrawingContext val = _liveInk.RenderOpen();
		try
		{
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
		val = _eraserCursor.RenderOpen();
		try
		{
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
		AnnotationStateChanged?.Invoke();
	}

	private void StartInkAnimation()
	{
		if (_inkAnimationAttached || _inkPanning)
		{
			return;
		}
		PointerSource? inkSource = _inkSource;
		if (inkSource.HasValue)
		{
			InkBuilder? inkBuilder = _inkBuilder;
			if ((inkBuilder != null && inkBuilder.NeedsAnimation) || _eraserDynamics.NeedsAnimation)
			{
				_inkAnimationAttached = true;
				CompositionTarget.Rendering += AdvanceInkAnimation;
			}
		}
	}

	private void StopInkAnimation()
	{
		if (_inkAnimationAttached)
		{
			CompositionTarget.Rendering -= AdvanceInkAnimation;
			_inkAnimationAttached = false;
		}
	}

	private void AdvanceInkAnimation(object? sender, EventArgs e)
	{
		PointerSource? inkSource = _inkSource;
		if (!inkSource.HasValue)
		{
			StopInkAnimation();
			return;
		}
		double inkTime = InkTime;
		if (_inkBuilder != null)
		{
			if (_inkBuilder.Advance(inkTime))
			{
				SyncInkGpuLive();
			}
			if (!_inkBuilder.NeedsAnimation)
			{
				StopInkAnimation();
			}
		}
		else if (Tool == AnnotationTool.Eraser && !_inkPanning)
		{
			double eraserRadius = _eraserRadius;
			_eraserRadius = _eraserDynamics.Advance(inkTime);
			if (_eraserRadius > eraserRadius + 0.05)
			{
				Point val = InkPoint(_lastInkScreen);
				_annotationDocument?.Erase(val, val, _eraserRadius / View.Scale);
			}
			if (Math.Abs(_eraserRadius - eraserRadius) > 0.02)
			{
				DrawEraser(_lastInkScreen);
			}
			if (!_eraserDynamics.NeedsAnimation)
			{
				StopInkAnimation();
			}
		}
		else
		{
			StopInkAnimation();
		}
	}

	private void DrawEraser(Point point)
	{
		DrawingContext val = _eraserCursor.RenderOpen();
		try
		{
			val.DrawEllipse((Brush)new SolidColorBrush(Color.FromArgb((byte)32, (byte)160, (byte)190, byte.MaxValue)), new Pen((Brush)(object)Brushes.White, 1.5), point, _eraserRadius, _eraserRadius);
			val.DrawEllipse((Brush)null, new Pen((Brush)(object)Brushes.SlateGray, 0.7), point, _eraserRadius + 1.5, _eraserRadius + 1.5);
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
	}

	private static bool IsPalmContact(TouchPoint point)
	{
		PalmEraserPreference current = PalmEraserSettings.Current;
		if (!current.Enabled)
		{
			return false;
		}
		Size size = point.Size;
		double contact = Math.Max(size.Width, size.Height);
		return contact > 0.0 && contact >= current.TriggerThresholdDip;
	}

	private void EndPalmErase(bool commit)
	{
		if (!_palmTouch.HasValue)
		{
			return;
		}
		_palmTouch = null;
		_annotationDocument?.EndErase(commit);
		DrawingContext val = _eraserCursor.RenderOpen();
		try
		{
		}
		finally
		{
			((IDisposable)val)?.Dispose();
		}
		_eraserRadius = _eraserDynamics.Radius;
		AnnotationStateChanged?.Invoke();
	}

	internal void CancelAnnotationInput()
	{
		StopNavigation();
		if (_resettingInk)
		{
			return;
		}
		PointerSource? inkSource = _inkSource;
		if (!inkSource.HasValue && _inkBuilder == null && _inkTouches.Count == 0 && _capturedPen == null && !_palmTouch.HasValue && _palmSuppressed.Count == 0)
		{
			AnnotationDocument? annotationDocument = _annotationDocument;
			if (annotationDocument == null || !annotationDocument.IsErasing)
			{
				return;
			}
		}
		_resettingInk = true;
		try
		{
			EndInk(commit: false);
			EndPalmErase(commit: false);
			_palmSuppressed.Clear();
			_inkTouches.Clear();
			_inkTouchOrigins.Clear();
			_primaryInkTouch = null;
			_inkGesture = false;
			StylusDevice capturedPen = _capturedPen;
			if (capturedPen != null)
			{
				_capturedPen = null;
				if ((object)capturedPen.Captured == this)
				{
					capturedPen.Capture((IInputElement)null);
				}
			}
			TouchDevice[] array = TouchesCaptured.ToArray();
			for (int i = 0; i < array.Length; i++)
			{
				array[i].Capture((IInputElement)null);
			}
			if (IsMouseCaptured)
			{
				Point? lastMouse = _lastMouse;
				if (!lastMouse.HasValue)
				{
					ReleaseMouseCapture();
				}
			}
		}
		finally
		{
			_resettingInk = false;
		}
	}

	private bool HandleInkMouseDown(MouseButtonEventArgs e)
	{
		if (_dxOverlayActive)
		{
			// DX 画布接管期间输入与绘制/擦除全部归原生画布，托管旧墨迹层不得再落笔（否则两套墨迹并存）
			((RoutedEventArgs)e).Handled = true;
			return true;
		}
		if (_annotationDocument == null || !InkInputEnabled || Tool == AnnotationTool.Move)
		{
			return false;
		}
		if (((MouseEventArgs)e).StylusDevice == null && _inkTouches.Count <= 0)
		{
			PointerSource? inkSource = _inkSource;
			if (!inkSource.HasValue)
			{
				MouseButton changedButton = e.ChangedButton;
				if ((int)changedButton > 1)
				{
					return false;
				}
				Focus();
				if (CaptureMouse())
				{
					BeginInk(((MouseEventArgs)e).GetPosition((IInputElement)(object)this), PointerSource.Mouse, null, InkTime, (int)e.ChangedButton == 1);
				}
				((RoutedEventArgs)e).Handled = true;
				return true;
			}
		}
		((RoutedEventArgs)e).Handled = true;
		return true;
	}

	private bool HandleInkMouseMove(MouseEventArgs e)
	{
		if (_dxOverlayActive)
		{
			return true;
		}
		if (_inkSource != PointerSource.Mouse)
		{
			if (e.StylusDevice != null)
			{
				return Tool != AnnotationTool.Move;
			}
			return false;
		}
		if (e.StylusDevice != null)
		{
			((RoutedEventArgs)e).Handled = true;
			return true;
		}
		if ((int)e.LeftButton == 0 && (int)e.MiddleButton == 0)
		{
			EndInk(commit: false);
			ReleaseMouseCapture();
		}
		else
		{
			AppendInk(e.GetPosition((IInputElement)(object)this), null, InkTime);
		}
		((RoutedEventArgs)e).Handled = true;
		return true;
	}

	private bool HandleInkMouseUp(MouseButtonEventArgs e)
	{
		if (_dxOverlayActive)
		{
			return true;
		}
		bool flag = _inkSource != PointerSource.Mouse || ((MouseEventArgs)e).StylusDevice != null;
		if (!flag)
		{
			MouseButton changedButton = e.ChangedButton;
			bool flag2 = (int)changedButton <= 1;
			flag = !flag2;
		}
		if (flag)
		{
			return false;
		}
		AppendInk(((MouseEventArgs)e).GetPosition((IInputElement)(object)this), null, InkTime);
		EndInk(commit: true);
		ReleaseMouseCapture();
		((RoutedEventArgs)e).Handled = true;
		return true;
	}

	private void CancelMouseInk()
	{
		if (_inkSource == PointerSource.Mouse)
		{
			EndInk(commit: false);
		}
	}

	private bool HandleInkTouchDown(TouchEventArgs e)
	{
		if (_dxOverlayActive)
		{
			((RoutedEventArgs)e).Handled = true;
			return true;
		}
		if (_annotationDocument == null || !InkInputEnabled || Tool == AnnotationTool.Move)
		{
			return false;
		}
		Focus();
		bool flag;
		switch (_inkSource)
		{
		case PointerSource.Mouse:
		case PointerSource.Pen:
			flag = true;
			break;
		default:
			flag = false;
			break;
		}
		if (flag)
		{
			((RoutedEventArgs)e).Handled = true;
			return true;
		}
		TouchPoint touchPoint = e.GetTouchPoint((IInputElement)(object)this);
		Point position = touchPoint.Position;
		bool palm = IsPalmContact(touchPoint);
		if (palm && !_palmTouch.HasValue && !_inkGesture && !_inkSource.HasValue && _inkBuilder == null)
		{
			if (e.TouchDevice.Capture((IInputElement)(object)this))
			{
				_palmTouch = e.TouchDevice.Id;
				_palmLastScreen = position;
				_palmRadius = Math.Max(8.0, PalmEraserSettings.Current.DefaultSizeDip / 2.0);
				_eraserRadius = _palmRadius;
				_annotationDocument?.BeginErase();
				_annotationDocument?.Erase(InkPoint(position), InkPoint(position), _palmRadius / View.Scale);
				DrawEraser(position);
				AnnotationStateChanged?.Invoke();
			}
			((RoutedEventArgs)e).Handled = true;
			return true;
		}
		if (palm || _palmTouch.HasValue)
		{
			if (e.TouchDevice.Capture((IInputElement)(object)this))
			{
				_palmSuppressed.Add(e.TouchDevice.Id);
			}
			((RoutedEventArgs)e).Handled = true;
			return true;
		}
		if (_inkGesture)
		{
			FlushNavigation();
		}
		_inkTouches[e.TouchDevice.Id] = position;
		_inkTouchOrigins[e.TouchDevice.Id] = position;
		if (!e.TouchDevice.Capture((IInputElement)(object)this))
		{
			_inkTouches.Remove(e.TouchDevice.Id);
			_inkTouchOrigins.Remove(e.TouchDevice.Id);
			((RoutedEventArgs)e).Handled = true;
			return true;
		}
		if (_inkGesture)
		{
			AnchorNavigation(_inkTouches);
		}
		else if (_inkTouches.Count == 1)
		{
			_primaryInkTouch = e.TouchDevice.Id;
			_touchInkStarted = InkTime;
			_touchInkDistance = 0.0;
			_earlyTwoFingerStart = false;
			BeginInk(position, PointerSource.Touch, null, InkTime);
		}
		else if (_inkTouches.Count == 2)
		{
			_earlyTwoFingerStart = InkTime - _touchInkStarted <= 180.0 && _touchInkDistance <= 24.0;
		}
		((RoutedEventArgs)e).Handled = true;
		return true;
	}

	private bool HandleInkTouchMove(TouchEventArgs e)
	{
		if (_dxOverlayActive)
		{
			((RoutedEventArgs)e).Handled = true;
			return true;
		}
		if (_palmSuppressed.Contains(e.TouchDevice.Id))
		{
			((RoutedEventArgs)e).Handled = true;
			return true;
		}
		if (_palmTouch == e.TouchDevice.Id)
		{
			Point palmPoint = e.GetTouchPoint((IInputElement)(object)this).Position;
			_annotationDocument?.Erase(InkPoint(_palmLastScreen), InkPoint(palmPoint), _palmRadius / View.Scale);
			_palmLastScreen = palmPoint;
			_eraserRadius = _palmRadius;
			DrawEraser(palmPoint);
			((RoutedEventArgs)e).Handled = true;
			return true;
		}
		if (!_inkTouches.TryGetValue(e.TouchDevice.Id, out var value))
		{
			return false;
		}
		Point position = e.GetTouchPoint((IInputElement)(object)this).Position;
		bool flag = _inkTouches.Count >= 2;
		_inkTouches[e.TouchDevice.Id] = position;
		Vector val;
		if (flag && !_inkGesture)
		{
			int? primaryInkTouch = _primaryInkTouch;
			if (primaryInkTouch.HasValue)
			{
				int valueOrDefault = primaryInkTouch.GetValueOrDefault();
				if (_inkTouches.TryGetValue(valueOrDefault, out var value2) && _inkTouchOrigins.TryGetValue(valueOrDefault, out var value3))
				{
					if (!_earlyTwoFingerStart)
					{
						val = value2 - value3;
						if (!(val.Length >= 8.0))
						{
							goto IL_00ed;
						}
					}
					if (ConfirmNavigation(valueOrDefault))
					{
						_inkGesture = true;
						EndInk(!_earlyTwoFingerStart);
						AnchorNavigation(_inkTouches);
					}
				}
			}
		}
		goto IL_00ed;
		IL_00ed:
		if (_inkGesture & flag)
		{
			QueueNavigation(_inkTouches);
		}
		else if (!_inkGesture && e.TouchDevice.Id == _primaryInkTouch)
		{
			double touchInkDistance = _touchInkDistance;
			val = position - value;
			_touchInkDistance = touchInkDistance + val.Length;
			if (_earlyTwoFingerStart & flag)
			{
				((RoutedEventArgs)e).Handled = true;
				return true;
			}
			TouchPointCollection intermediateTouchPoints = e.GetIntermediateTouchPoints((IInputElement)(object)this);
			double inkTime = InkTime;
			double lastInkTime = _lastInkTime;
			int intermediateCount = ((Collection<TouchPoint>)(object)intermediateTouchPoints).Count;
			List<InkSample> batch = new List<InkSample>(intermediateCount + 1);
			for (int i = 0; i < intermediateCount; i++)
			{
				Point intermediate = ((Collection<TouchPoint>)(object)intermediateTouchPoints)[i].Position;
				double time = ((intermediateCount > 0) ? (lastInkTime + (inkTime - lastInkTime) * (double)(i + 1) / (double)intermediateCount) : inkTime);
				batch.Add(new InkSample(InkPoint(intermediate), intermediate, time, null));
			}
			batch.Add(new InkSample(InkPoint(position), position, inkTime, null));
			AppendInkBatch(batch);
		}
		((RoutedEventArgs)e).Handled = true;
		return true;
	}

	private bool ConfirmNavigation(int primary)
	{
		int num = 0;
		foreach (KeyValuePair<int, Point> inkTouch in _inkTouches)
		{
			if (_earlyTwoFingerStart || inkTouch.Key != primary)
			{
				Vector val = inkTouch.Value - _inkTouchOrigins[inkTouch.Key];
				double length = val.Length;
				if (length >= 18.0)
				{
					return true;
				}
				if (_earlyTwoFingerStart && length >= 4.0 && ++num >= 2)
				{
					return true;
				}
			}
		}
		return false;
	}

	private bool HandleInkTouchUp(TouchEventArgs e)
	{
		if (_dxOverlayActive)
		{
			((RoutedEventArgs)e).Handled = true;
			return true;
		}
		if (_palmSuppressed.Remove(e.TouchDevice.Id))
		{
			e.TouchDevice.Capture((IInputElement)null);
			((RoutedEventArgs)e).Handled = true;
			return true;
		}
		if (_palmTouch == e.TouchDevice.Id)
		{
			Point palmPoint = e.GetTouchPoint((IInputElement)(object)this).Position;
			_annotationDocument?.Erase(InkPoint(_palmLastScreen), InkPoint(palmPoint), _palmRadius / View.Scale);
			EndPalmErase(commit: true);
			e.TouchDevice.Capture((IInputElement)null);
			((RoutedEventArgs)e).Handled = true;
			return true;
		}
		if (!_inkTouches.ContainsKey(e.TouchDevice.Id))
		{
			return false;
		}
		if (_inkGesture)
		{
			LiftContact(_inkTouches, e.TouchDevice.Id);
		}
		else
		{
			_inkTouches.Remove(e.TouchDevice.Id);
		}
		_inkTouchOrigins.Remove(e.TouchDevice.Id);
		if (_inkTouches.Count < 2)
		{
			_earlyTwoFingerStart = false;
		}
		if (!_inkGesture && e.TouchDevice.Id == _primaryInkTouch && _inkSource == PointerSource.Touch)
		{
			AppendInk(e.GetTouchPoint((IInputElement)(object)this).Position, null, InkTime);
			EndInk(commit: true);
			_primaryInkTouch = null;
			_inkGesture = _inkTouches.Count > 0;
		}
		e.TouchDevice.Capture((IInputElement)null);
		if (_inkTouches.Count == 0)
		{
			_inkGesture = false;
			_primaryInkTouch = null;
			_inkTouchOrigins.Clear();
		}
		((RoutedEventArgs)e).Handled = true;
		return true;
	}

	protected override void OnPreviewStylusDown(StylusDownEventArgs e)
	{
		if (_dxOverlayActive)
		{
			((RoutedEventArgs)e).Handled = true;
			return;
		}
		if ((int)((StylusEventArgs)e).StylusDevice.TabletDevice.Type == 1 || _annotationDocument == null || !InkInputEnabled)
		{
			return;
		}
		StopCoasting();
		PointerSource? inkSource = _inkSource;
		if (inkSource.HasValue || _inkTouches.Count > 0)
		{
			((RoutedEventArgs)e).Handled = true;
			return;
		}
		Focus();
		if (((StylusEventArgs)e).StylusDevice.Capture((IInputElement)(object)this))
		{
			_capturedPen = ((StylusEventArgs)e).StylusDevice;
			StylusPointCollection stylusPoints = ((StylusEventArgs)e).GetStylusPoints((IInputElement)(object)this);
			if (((Collection<StylusPoint>)(object)stylusPoints).Count > 0)
			{
				BeginInk((Point)((Collection<StylusPoint>)(object)stylusPoints)[0], PointerSource.Pen, PenPressure((StylusEventArgs)(object)e, ((Collection<StylusPoint>)(object)stylusPoints)[0]), InkTime);
			}
		}
		((RoutedEventArgs)e).Handled = true;
	}

	protected override void OnPreviewStylusMove(StylusEventArgs e)
	{
		if (_dxOverlayActive)
		{
			((RoutedEventArgs)e).Handled = true;
			return;
		}
		if (_capturedPen == e.StylusDevice)
		{
			StylusPointCollection stylusPoints = e.GetStylusPoints((IInputElement)(object)this);
			double inkTime = InkTime;
			double lastInkTime = _lastInkTime;
			int stylusCount = ((Collection<StylusPoint>)(object)stylusPoints).Count;
			List<InkSample> batch = new List<InkSample>(stylusCount);
			for (int i = 0; i < stylusCount; i++)
			{
				StylusPoint stylusPoint = ((Collection<StylusPoint>)(object)stylusPoints)[i];
				Point stylusPosition = (Point)stylusPoint;
				double time = ((stylusCount > 0) ? (lastInkTime + (inkTime - lastInkTime) * (double)(i + 1) / (double)stylusCount) : inkTime);
				batch.Add(new InkSample(InkPoint(stylusPosition), stylusPosition, time, PenPressure(e, stylusPoint)));
			}
			AppendInkBatch(batch);
			((RoutedEventArgs)e).Handled = true;
		}
	}

	protected override void OnPreviewStylusUp(StylusEventArgs e)
	{
		if (_dxOverlayActive)
		{
			((RoutedEventArgs)e).Handled = true;
			return;
		}
		if (_capturedPen == e.StylusDevice)
		{
			OnPreviewStylusMove(e);
			EndInk(commit: true);
			_capturedPen = null;
			e.StylusDevice.Capture((IInputElement)null);
			((RoutedEventArgs)e).Handled = true;
		}
	}

	protected override void OnLostStylusCapture(StylusEventArgs e)
	{
		if (_dxOverlayActive)
		{
			return;
		}
		if (!_resettingInk && _capturedPen == e.StylusDevice)
		{
			CancelAnnotationInput();
		}
	}

	protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
	{
		CancelAnnotationInput();
		base.OnDpiChanged(oldDpi, newDpi);
		NotifyInkLayerView();
		_inkLayer.NotifyFullDirty();
		FlushInkLayer();
	}

	private static float? PenPressure(StylusEventArgs e, StylusPoint point)
	{
		if (((int)e.StylusDevice.TabletDevice.TabletHardwareCapabilities & 0x40000000) == 0)
		{
			return null;
		}
		return point.PressureFactor;
	}

	internal (DrawingGroup Drawing, Size Size) CreateAnnotationExport()
	{
		RectD imageBounds = _page.ImageBounds;
		Rect val = new Rect(imageBounds.X, imageBounds.Y, imageBounds.Width, imageBounds.Height);
		if (_annotationDocument != null)
		{
			foreach (CachedInkStroke item in ((IEnumerable)_annotationDocument.Strokes).Cast<CachedInkStroke>())
			{
				val.Union(item.InkBounds);
			}
		}
		val.Intersect(new Rect(0.0, 0.0, _page.Width, _page.Height));
		double val2 = Math.Min(_page.PixelWidth / imageBounds.Width, Math.Min(12000.0 / val.Width, 12000.0 / val.Height));
		val2 = Math.Min(val2, Math.Sqrt(24000000.0 / (val.Width * val.Height)));
		Size val3 = new Size(Math.Max(1.0, Math.Ceiling(val.Width * val2)), Math.Max(1.0, Math.Ceiling(val.Height * val2)));
		DrawingGroup val4 = new DrawingGroup();
		DrawingContext val5 = val4.Open();
		try
		{
			val5.DrawRectangle((Brush)(object)Brushes.White, (Pen)null, new Rect(val3));
			val5.PushTransform((Transform)new MatrixTransform(val2, 0.0, 0.0, val2, (0.0 - val.X) * val2, (0.0 - val.Y) * val2));
			val5.PushClip((Geometry)new RectangleGeometry(val));
			val5.DrawImage(Preview, new Rect(imageBounds.X, imageBounds.Y, imageBounds.Width, imageBounds.Height));
			if (_annotationDocument != null)
			{
				foreach (CachedInkStroke item2 in ((IEnumerable)_annotationDocument.Strokes).Cast<CachedInkStroke>())
				{
					((Stroke)item2).Draw(val5);
				}
			}
			val5.Pop();
			val5.Pop();
		}
		finally
		{
			((IDisposable)val5)?.Dispose();
		}
		((Freezable)val4).Freeze();
		return (Drawing: val4, Size: val3);
	}

	static ZoomCanvas()
	{
	}
}
