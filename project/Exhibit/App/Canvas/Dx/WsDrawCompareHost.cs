using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Exhibit.App.Annotations;
using Exhibit.App.Compare;
using Exhibit.App.Preferences;
using Exhibit.Core;

namespace Exhibit.App.Canvas.Dx;

/// <summary>
/// 阶段② 对比模式 DX 覆盖层：一个 DX 子窗口覆盖整个窗格网格，原生侧按窗格矩形渲染 2–9 个独立视图
/// （各自场景四边形/背景纹理/已提交墨迹/实时笔画/视图矩阵，scissor 裁剪）。
/// 激活条件：WS_INK_DX=1 + 硬件适配器 + 对比区可见且 ≥2 个窗格就绪 + 全部窗格为批注硬笔 + 输入可用。
/// 任一条件不满足或启动失败即回退到各窗格的托管墨迹层。输入由原生 WM_POINTER 捕获，按窗格命中路由到对应文档。
/// </summary>
internal sealed class WsDrawCompareHost : WsDrawCanvasHost
{
	private sealed class PaneRt
	{
		public ZoomCanvas? Canvas;

		public AnnotationDocument? Doc;

		public StrokeCollection? Strokes;

		public StrokeCollectionChangedEventHandler? Handler;

		public readonly List<float> Scratch = new List<float>(4096);

		public float[] DxView = new float[6] { 1f, 0f, 0f, 1f, 0f, 0f };

		public float[] LastNativeView = new float[6] { float.NaN, 0f, 0f, float.NaN, 0f, 0f };

		public CanvasPage? ScenePage;

		public BitmapSource? SceneImage;

		public int SceneRotation = -1;

		public uint ScenePaper;

		public uint SceneBackdrop;

		public byte[]? BgraCache;

		public int BgraW;

		public int BgraH;

		public Color? LiveColor;

		public double LiveRadius = -1;

		public int RectX;

		public int RectY;

		public int RectW;

		public int RectH;

		public int Instances;
	}

	private CompareView? _view;

	private readonly PaneRt[] _panes = new PaneRt[9];

	private readonly List<WsDrawInputEvent> _events = new List<WsDrawInputEvent>(256);

	private bool _active;

	private int _hwState;

	private int _paneCount;

	private InkBuilder? _builder;

	private readonly List<InkNode> _liveNodes = new List<InkNode>();

	private readonly List<float> _liveFloats = new List<float>();

	private int _builderPane = -1;

	private WsDrawPointerKind _activeKind;

	private int _activePid = -1;

	private double _lastEventTime;

	private readonly HashSet<int> _downIds = new HashSet<int>();

	private bool _gestureBlock;

	// 橡皮/掌托（原生化）
	private AnnotationDocument? _eraseDoc;

	private bool _erasePalm;

	private int _erasePid = -1;

	private int _erasePane = -1;

	private int _eraseDirtyPane = -1;

	private Point _eraseLastPage;

	private double _eraseRadiusDip = 24.0;

	private SpeedEraserDynamics? _eraseDyn;

	private float _lastPalmThreshold = -1f;

	private float _hoverRadiusPx = -1f;

	private bool _crosshairOn;
	private bool _liveEnabledSet = true;

	internal bool IsActive => _active;

	/// <summary>接管状态变化（true=DX 接管对比区，false=回退托管路径）。</summary>
	internal event Action<bool>? ActiveChanged;

	internal string LastError { get; private set; } = "";

	internal long Commits { get; private set; }

	internal long StrokeSyncCount { get; private set; }

	internal double LastRebuildMs { get; private set; }

	internal bool TryGetPaneRect(int index, out int x, out int y, out int w, out int h)
	{
		x = y = w = h = 0;
		if (index < 0 || index >= _paneCount || _panes[index] == null)
		{
			return false;
		}
		x = _panes[index].RectX;
		y = _panes[index].RectY;
		w = _panes[index].RectW;
		h = _panes[index].RectH;
		return w > 0 && h > 0;
	}

	internal int PaneInstances(int index)
	{
		return index >= 0 && index < _paneCount && _panes[index] != null ? _panes[index].Instances : 0;
	}

	internal int PaneIndexAtClient(double x, double y)
	{
		for (int i = 0; i < _paneCount; i++)
		{
			PaneRt p = _panes[i];
			if (p != null && p.RectW > 0 && p.RectH > 0 && x >= p.RectX && x < p.RectX + p.RectW && y >= p.RectY && y < p.RectY + p.RectH)
			{
				return i;
			}
		}
		return -1;
	}

	internal void Attach(CompareView view)
	{
		Detach();
		_view = view;
		for (int i = 0; i < _panes.Length; i++)
		{
			_panes[i] = new PaneRt();
		}
		Visibility = Visibility.Collapsed;
		IsHitTestVisible = false;
		HorizontalAlignment = HorizontalAlignment.Stretch;
		VerticalAlignment = VerticalAlignment.Stretch;
		CompositionTarget.Rendering += OnRendering;
	}

	internal void Detach()
	{
		CompositionTarget.Rendering -= OnRendering;
		if (_active)
		{
			Deactivate();
		}
		_view = null;
	}

	private bool ComputeWant()
	{
		CompareView? v = _view;
		if (v == null || !v.IsLoaded || !v.IsVisible || v.Visibility != Visibility.Visible || v.ActualWidth < 8.0 || v.ActualHeight < 8.0)
		{
			return false;
		}
		if (!IsExperimentEnabled)
		{
			return false;
		}
		int n = v.Count;
		if (n < 2 || n > 9)
		{
			return false;
		}
		for (int i = 0; i < n; i++)
		{
			ZoomCanvas? c = v.CanvasAt(i);
			if (c == null || !v.IsReady(i) || c.AnnotationDocument == null)
			{
				return false;
			}
			if (!c.InkInputEnabled || c.IsLivePlaceholder)
			{
				return false;
			}
			if (c.Tool != AnnotationTool.Pen && c.Tool != AnnotationTool.Eraser)
			{
				return false;
			}
			if (v.CanvasBoundsAt(i).IsEmpty)
			{
				return false;
			}
		}
		if (_hwState == 0)
		{
			try
			{
				_hwState = IsHardwareAvailable ? 1 : -1;
			}
			catch (Exception)
			{
				_hwState = -1;
			}
		}
		return _hwState == 1;
	}

	private void OnRendering(object? sender, EventArgs e)
	{
		CompareView? v = _view;
		if (v == null)
		{
			return;
		}
		try
		{
			if (!ComputeWant())
			{
				if (_active)
				{
					Deactivate();
				}
				else if (Visibility != Visibility.Collapsed)
				{
					Visibility = Visibility.Collapsed;
				}
				return;
			}
			if (!_active)
			{
				// 引擎保温：渲染线程未停时先重建窗格状态再显示子窗口，避免空白帧闪烁
				bool warm = IsStarted && CanvasHandle != IntPtr.Zero;
				if (!warm)
				{
					if (Visibility != Visibility.Visible)
					{
						Visibility = Visibility.Visible;
						(VisualTreeHelper.GetParent(this) as UIElement)?.UpdateLayout();
						if (CanvasHandle == IntPtr.Zero)
						{
							return; // 等下一帧窗口建好
						}
					}
					if (!Activate(v))
					{
						return;
					}
				}
				else
				{
					if (!Activate(v))
					{
						return;
					}
					if (Visibility != Visibility.Visible)
					{
						Visibility = Visibility.Visible;
						(VisualTreeHelper.GetParent(this) as UIElement)?.UpdateLayout();
					}
				}
			}
			SyncFrame(v);
		}
		catch (Exception ex)
		{
			LastError = ex.Message;
			bool lost = false;
			try
			{
				lost = IsDeviceLost;
			}
			catch (Exception)
			{
			}
			try
			{
				Deactivate(false);
			}
			catch (Exception)
			{
			}
			if (lost)
			{
				_hwState = -1; // 设备丢失：本会话内回退托管路径
				LastError = "设备丢失：" + ex.Message;
			}
		}
	}

	private static uint ToArgb(Color c)
	{
		return ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
	}

	private uint DividerArgb(CompareView v)
	{
		return v.DividerBrush is SolidColorBrush sb ? ToArgb(sb.Color) : 0xFF8E98A8u;
	}

	private bool Activate(CompareView v)
	{
		int n = v.Count;
		if (n < 2 || n > 9)
		{
			return false;
		}
		// 绑定窗格（文档与笔画集合）
		for (int i = 0; i < _panes.Length; i++)
		{
			_panes[i] = new PaneRt();
		}
		for (int i = 0; i < n; i++)
		{
			PaneRt p = _panes[i];
			ZoomCanvas? c = v.CanvasAt(i);
			if (c == null || c.AnnotationDocument == null)
			{
				return false;
			}
			p.Canvas = c;
			p.Doc = c.AnnotationDocument;
			p.Strokes = p.Doc.Strokes;
			int idx = i;
			p.Handler = delegate(object? s, StrokeCollectionChangedEventArgs ev)
			{
				OnPaneStrokesChanged(idx, ev);
			};
			p.Strokes.StrokesChanged += p.Handler;
		}
		_paneCount = n;
		_builder = null;
		_builderPane = -1;
		_activePid = -1;
		_downIds.Clear();
		_gestureBlock = false;
		_eraseDoc = null;
		_erasePalm = false;
		_erasePid = -1;
		_erasePane = -1;
		_eraseDirtyPane = -1;
		_eraseDyn = null;
		_lastPalmThreshold = -1f;
		_hoverRadiusPx = -1f;
		_crosshairOn = false;

		// 引擎（尚未启动也可先配置状态，启动即按正确状态渲染）
		SetPaneCount(n);
		SetDividerColor(DividerArgb(v));
		SetVsync(true);
		// 丢弃接管前的陈旧输入
		_events.Clear();
		PollInput(_events);
		_events.Clear();

		// 推窗格矩形 / 视图 / 背景 / 场景 / 样式 / 墨迹
		for (int i = 0; i < n; i++)
		{
			PushPaneRect(i, v);
		}
		for (int i = 0; i < n; i++)
		{
			PushInitialView(i);
		}
		for (int i = 0; i < n; i++)
		{
			SyncPaneScene(i);
			SyncPaneStyle(i);
			RebuildPaneInk(i);
		}
		_crosshairOn = false;
		_liveEnabledSet = false;
		SetLiveEnabled(false);
		SyncCursorMode(v);
		ClearLive();
		if (!IsStarted && !Start())
		{
			LastError = "wsd_start 失败";
			UnbindPanes();
			return false;
		}
		_active = true;
		for (int i = 0; i < n; i++)
		{
			_panes[i].Canvas?.SetDxOverlayActive(true);
		}
		ActiveChanged?.Invoke(true);
		return true;
	}

	private void UnbindPanes()
	{
		for (int i = 0; i < _panes.Length; i++)
		{
			PaneRt? p = _panes[i];
			if (p != null && p.Strokes != null && p.Handler != null)
			{
				p.Strokes.StrokesChanged -= p.Handler;
			}
		}
	}

	private void Deactivate(bool keepEngine = true)
	{
		bool was = _active;
		_active = false;
		CancelBuilder();
		CancelErase();
		_downIds.Clear();
		_gestureBlock = false;
		_lastPalmThreshold = -1f;
		_hoverRadiusPx = -1f;
		_crosshairOn = false;
		try
		{
			if (IsStarted)
			{
				ClearLive();
				HideRing();
				SetEraserHover(0f);
				SetCrosshair(false);
				SetVsync(true);
				if (!keepEngine)
				{
					// 仅设备丢失等致命场景才真正停引擎；常规停用保温（杀线程+重启是闪屏主源）
					Stop();
				}
			}
		}
		catch (Exception)
		{
		}
		UnbindPanes();
		for (int i = 0; i < _panes.Length; i++)
		{
			PaneRt? p = _panes[i];
			if (p?.Canvas != null && p.Canvas.DxOverlayActive)
			{
				p.Canvas.SetDxOverlayActive(false);
			}
			_panes[i] = new PaneRt();
		}
		if (!keepEngine)
		{
			try
			{
				if (CanvasHandle != IntPtr.Zero)
				{
					SetPaneCount(0);
				}
			}
			catch (Exception)
			{
			}
			_paneCount = 0;
		}
		Visibility = Visibility.Collapsed;
		if (was)
		{
			ActiveChanged?.Invoke(false);
		}
	}

	private void SyncFrame(CompareView v)
	{
		if (IsDeviceLost)
		{
			throw new InvalidOperationException("设备丢失");
		}
		if (v.Count != _paneCount)
		{
			Deactivate();
			return;
		}
		for (int i = 0; i < _paneCount; i++)
		{
			PushPaneRect(i, v);
		}
		for (int i = 0; i < _paneCount; i++)
		{
			SyncPaneView(i);
			SyncPaneScene(i);
			SyncPaneStyle(i);
		}
		SyncCursorMode(v);
		_events.Clear();
		PollInput(_events);
		for (int i = 0; i < _events.Count; i++)
		{
			ProcessEvent(_events[i], v);
		}
		// 擦除过程中即时重建当前窗格墨迹，拖动时即可见被擦掉的部分
		FlushEraseRebuild();
	}

	private void PushPaneRect(int index, CompareView v)
	{
		PaneRt p = _panes[index];
		Rect b = v.CanvasBoundsAt(index);
		if (b.IsEmpty)
		{
			return;
		}
		DpiScale dpi = VisualTreeHelper.GetDpi(v);
		int x = (int)Math.Round(b.X * dpi.DpiScaleX);
		int y = (int)Math.Round(b.Y * dpi.DpiScaleY);
		int w = (int)Math.Round(b.Width * dpi.DpiScaleX);
		int h = (int)Math.Round(b.Height * dpi.DpiScaleY);
		if (x == p.RectX && y == p.RectY && w == p.RectW && h == p.RectH)
		{
			return;
		}
		p.RectX = x;
		p.RectY = y;
		p.RectW = w;
		p.RectH = h;
		SetPaneRect(index, x, y, w, h);
	}

	private static bool SameView(float[] a, float[] b, float eps)
	{
		return Math.Abs(a[0] - b[0]) <= eps && Math.Abs(a[1] - b[1]) <= eps && Math.Abs(a[2] - b[2]) <= eps
			&& Math.Abs(a[3] - b[3]) <= eps && Math.Abs(a[4] - b[4]) <= eps && Math.Abs(a[5] - b[5]) <= eps;
	}

	private static float[] CanvasToClient(ZoomCanvas c, DpiScale dpi)
	{
		Matrix cm = c.CanvasViewMatrix;
		return new float[6]
		{
			(float)(cm.M11 * dpi.DpiScaleX), (float)(cm.M21 * dpi.DpiScaleX),
			(float)(cm.M12 * dpi.DpiScaleY), (float)(cm.M22 * dpi.DpiScaleY),
			(float)(cm.OffsetX * dpi.DpiScaleX), (float)(cm.OffsetY * dpi.DpiScaleY)
		};
	}

	/// <summary>接管初始：以 ZoomCanvas 当前视图为准推给原生（不反向拉取，避免旧身份视图覆盖 Fit 结果）。</summary>
	private void PushInitialView(int index)
	{
		PaneRt p = _panes[index];
		ZoomCanvas? c = p.Canvas;
		if (c == null)
		{
			return;
		}
		DpiScale dpi = VisualTreeHelper.GetDpi(c);
		if (dpi.DpiScaleX <= 0.0 || dpi.DpiScaleY <= 0.0)
		{
			return;
		}
		float[] dxM = CanvasToClient(c, dpi);
		p.DxView = dxM;
		SetPaneView(index, dxM);
		p.LastNativeView = (float[])dxM.Clone();
	}

	private void SyncPaneView(int index)
	{
		PaneRt p = _panes[index];
		ZoomCanvas? c = p.Canvas;
		if (c == null)
		{
			return;
		}
		DpiScale dpi = VisualTreeHelper.GetDpi(c);
		double dx = dpi.DpiScaleX;
		double dy = dpi.DpiScaleY;
		if (dx <= 0.0 || dy <= 0.0)
		{
			return;
		}
		// 原生侧被手势/滚轮改了视图：换算回控件 DIP 推给该窗格 ZoomCanvas（其会做边界约束）
		float[] nat = GetPaneView(index);
		if (!SameView(nat, p.LastNativeView, 0.01f))
		{
			Matrix dip = new Matrix(nat[0] / dx, nat[2] / dy, nat[1] / dx, nat[3] / dy, nat[4] / dx, nat[5] / dy);
			p.LastNativeView = nat;
			c.ApplyExternalView(dip);
		}
		float[] dxM = CanvasToClient(c, dpi);
		p.DxView = dxM;
		if (!SameView(dxM, p.LastNativeView, 0.01f))
		{
			SetPaneView(index, dxM);
			p.LastNativeView = (float[])dxM.Clone();
		}
	}

	private void SyncPaneScene(int index)
	{
		PaneRt p = _panes[index];
		ZoomCanvas? c = p.Canvas;
		if (c == null)
		{
			return;
		}
		CanvasPage page = c.CurrentPage;
		BitmapSource? img = c.CurrentImage;
		int rot = c.CurrentImageRotation;
		uint paper = c.PaperArgb;
		uint backdrop = c.BackdropArgb;
		if (ReferenceEquals(page, p.ScenePage) && ReferenceEquals(img, p.SceneImage) && rot == p.SceneRotation && paper == p.ScenePaper && backdrop == p.SceneBackdrop)
		{
			return;
		}
		bool imageChanged = !ReferenceEquals(img, p.SceneImage);
		p.ScenePage = page;
		p.SceneImage = img;
		p.SceneRotation = rot;
		p.ScenePaper = paper;
		p.SceneBackdrop = backdrop;
		SetPaneBackdrop(index, backdrop);
		int flags = 1;
		if (img != null)
		{
			if (imageChanged || p.BgraCache == null)
			{
				p.BgraCache = ToBgra(img, out p.BgraW, out p.BgraH);
			}
			if (p.BgraCache != null && p.BgraW > 0 && p.BgraH > 0)
			{
				SetPaneBackground(index, p.BgraCache, p.BgraW, p.BgraH);
				flags |= 2;
			}
		}
		if (img == null || p.BgraCache == null)
		{
			p.BgraCache = null;
		}
		float[] paperQuad = BuildPaperQuad(page);
		float[] imageQuad = BuildImageQuad(page, rot);
		SetPaneScene(index, paperQuad, paper, flags != 0 && img != null ? imageQuad : null, flags);
	}

	private static byte[]? ToBgra(BitmapSource src, out int w, out int h)
	{
		BitmapSource b = src;
		if (b.Format != PixelFormats.Bgra32)
		{
			b = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
		}
		w = b.PixelWidth;
		h = b.PixelHeight;
		byte[] buf = new byte[w * h * 4];
		b.CopyPixels(buf, w * 4, 0);
		return buf;
	}

	private static float[] BuildPaperQuad(CanvasPage page)
	{
		float w = (float)page.Width;
		float h = (float)page.Height;
		return new float[24]
		{
			0f, 0f, 0f, 0f, w, 0f, 1f, 0f, w, h, 1f, 1f,
			0f, 0f, 0f, 0f, w, h, 1f, 1f, 0f, h, 0f, 1f
		};
	}

	private static float[] BuildImageQuad(CanvasPage page, int rotation)
	{
		RectD b = page.ImageBounds;
		double l = b.X, t = b.Y, r = b.X + b.Width, btm = b.Y + b.Height;
		double x0, y0, x1, y1, x2, y2, x3, y3;
		switch (((rotation % 360) + 360) % 360)
		{
		case 90:
			x0 = r; y0 = t; x1 = r; y1 = btm; x2 = l; y2 = btm; x3 = l; y3 = t;
			break;
		case 180:
			x0 = r; y0 = btm; x1 = l; y1 = btm; x2 = l; y2 = t; x3 = r; y3 = t;
			break;
		case 270:
			x0 = l; y0 = btm; x1 = l; y1 = t; x2 = r; y2 = t; x3 = r; y3 = btm;
			break;
		default:
			x0 = l; y0 = t; x1 = r; y1 = t; x2 = r; y2 = btm; x3 = l; y3 = btm;
			break;
		}
		return new float[24]
		{
			(float)x0, (float)y0, 0f, 0f, (float)x1, (float)y1, 1f, 0f, (float)x2, (float)y2, 1f, 1f,
			(float)x0, (float)y0, 0f, 0f, (float)x2, (float)y2, 1f, 1f, (float)x3, (float)y3, 0f, 1f
		};
	}

	private void SyncPaneStyle(int index)
	{
		PaneRt p = _panes[index];
		ZoomCanvas? c = p.Canvas;
		if (c == null)
		{
			return;
		}
		Color col = c.InkSettings.Color;
		double scale = c.CanvasViewMatrix.M11;
		if (scale <= 0.0)
		{
			return;
		}
		DpiScale dpi = VisualTreeHelper.GetDpi(c);
		double radiusPage = InkMetrics.CanvasWidth(c.InkSettings.Width, scale, dpi.DpiScaleX) / 2.0;
		if (col == p.LiveColor && Math.Abs(radiusPage - p.LiveRadius) < 1e-4)
		{
			return;
		}
		p.LiveColor = col;
		p.LiveRadius = radiusPage;
		SetPaneLiveStyle(index, col.R / 255f, col.G / 255f, col.B / 255f, col.A / 255f, (float)radiusPage);
	}

	private void OnPaneStrokesChanged(int index, StrokeCollectionChangedEventArgs e)
	{
		if (!_active || index < 0 || index >= _paneCount)
		{
			return;
		}
		try
		{
			if (_eraseDoc != null && index == _erasePane)
			{
				_eraseDirtyPane = index;
				StrokeSyncCount++;
				return;
			}
			PaneRt p = _panes[index];
			if (e.Removed.Count == 0 && e.Added.Count > 0)
			{
				p.Scratch.Clear();
				int added = 0;
				foreach (Stroke stroke in e.Added)
				{
					if (stroke is CachedInkStroke cs)
					{
						added += WsDrawInkBridge.AppendStroke(cs, p.Scratch);
					}
				}
				if (added > 0)
				{
					AppendPaneInk(index, p.Scratch.ToArray(), p.Scratch.Count);
				}
				p.Instances += added;
			}
			else
			{
				RebuildPaneInk(index);
			}
			StrokeSyncCount++;
		}
		catch (Exception ex)
		{
			LastError = ex.Message;
		}
	}

	internal void RebuildPaneInk(int index)
	{
		if (index < 0 || index >= _panes.Length)
		{
			return;
		}
		Stopwatch sw = Stopwatch.StartNew();
		PaneRt p = _panes[index];
		if (p == null || p.Canvas == null)
		{
			return;
		}
		p.Scratch.Clear();
		int n = 0;
		AnnotationDocument? doc = p.Doc ?? p.Canvas.AnnotationDocument;
		if (doc != null)
		{
			foreach (Stroke s in doc.Strokes)
			{
				if (s is CachedInkStroke cs)
				{
					n += WsDrawInkBridge.AppendStroke(cs, p.Scratch);
				}
			}
		}
		if (n > 0)
		{
			SetPaneInk(index, p.Scratch.ToArray(), p.Scratch.Count);
		}
		else
		{
			ClearPaneInk(index);
		}
		p.Instances = n;
		sw.Stop();
		if (sw.Elapsed.TotalMilliseconds > LastRebuildMs)
		{
			LastRebuildMs = sw.Elapsed.TotalMilliseconds;
		}
	}

	// ---------------------------------------------------------------- 输入处理（原生实时层并行绘制；托管产出正式笔迹）
	private static Point PageFromPane(PaneRt p, double lx, double ly)
	{
		float[] m = p.DxView;
		double det = (double)m[0] * m[3] - (double)m[1] * m[2];
		if (Math.Abs(det) < 1e-12)
		{
			return new Point(0.0, 0.0);
		}
		double x = lx - m[4];
		double y = ly - m[5];
		return new Point((x * m[3] - y * m[1]) / det, (-x * m[2] + y * m[0]) / det);
	}

	private static double ViewScaleOf(ZoomCanvas c)
	{
		double s = c.CanvasViewMatrix.M11;
		return s > 1e-6 ? s : 1.0;
	}

	private void HideRing()
	{
		SetEraserCursor(-2, 0f, 0f, 0f);
	}

	private void ShowRing(int pane, double clientX, double clientY, double radiusDip)
	{
		CompareView? v = _view;
		if (v == null)
		{
			return;
		}
		DpiScale dpi = VisualTreeHelper.GetDpi(v);
		SetEraserCursor(pane, (float)clientX, (float)clientY, (float)(radiusDip * dpi.DpiScaleX));
	}

	private void SyncCursorMode(CompareView v)
	{
		bool eraser = false;
		for (int i = 0; i < _paneCount; i++)
		{
			ZoomCanvas? c = _panes[i].Canvas;
			if (c != null && c.Tool == AnnotationTool.Eraser)
			{
				eraser = true;
			}
		}
		if (eraser != _crosshairOn)
		{
			_crosshairOn = eraser;
			SetCrosshair(eraser);
		}
		// 与单页一致：原生自动实时层恒关，所有笔刷的实时预览都由托管 InkBuilder 渲染节点推到实时层，
		// 保证实时几何、提交几何、橡皮切段几何是同一份（绘制与橡皮同一张画布）
		const bool wantLive = false;
		if (wantLive != _liveEnabledSet)
		{
			_liveEnabledSet = wantLive;
			SetLiveEnabled(wantLive);
		}
		PalmEraserPreference palm = PalmEraserSettings.Current;
		float th = 0f;
		if (palm.Enabled)
		{
			DpiScale dpi = VisualTreeHelper.GetDpi(v);
			th = (float)(palm.TriggerThresholdDip * dpi.DpiScaleX);
		}
		if (Math.Abs(th - _lastPalmThreshold) > 0.5f)
		{
			_lastPalmThreshold = th;
			SetPalmThreshold(th);
		}
		float hoverR = eraser ? (float)(24.0 * VisualTreeHelper.GetDpi(v).DpiScaleX) : 0f;
		if (Math.Abs(hoverR - _hoverRadiusPx) > 0.25f)
		{
			_hoverRadiusPx = hoverR;
			SetEraserHover(hoverR);
		}
	}

	private Point ClampPane(ZoomCanvas c, Point p)
	{
		CanvasPage pg = c.CurrentPage;
		return new Point(Math.Clamp(p.X, 0.0, pg.Width), Math.Clamp(p.Y, 0.0, pg.Height));
	}

	private Point PanePagePoint(int pane, WsDrawInputEvent e)
	{
		PaneRt p = _panes[pane];
		return ClampPane(p.Canvas!, PageFromPane(p, e.X - p.RectX, e.Y - p.RectY));
	}

	private void ClearEraseState()
	{
		_eraseDoc = null;
		_erasePalm = false;
		_erasePid = -1;
		_erasePane = -1;
		HideRing();
	}

	private void CancelErase()
	{
		int dp = -1;
		if (_eraseDoc != null)
		{
			_eraseDoc.EndErase(false);
			dp = _eraseDirtyPane;
		}
		ClearEraseState();
		_eraseDirtyPane = dp;
		FlushEraseRebuild();
	}

	private void FlushEraseRebuild()
	{
		int dp = _eraseDirtyPane;
		_eraseDirtyPane = -1;
		if (dp >= 0)
		{
			RebuildPaneInk(dp);
		}
	}

	private void ProcessEraseDown(CompareView v, int hitPane, WsDrawInputEvent e)
	{
		_downIds.Add(e.PointerId);
		if (_eraseDoc != null)
		{
			if (e.Kind == WsDrawPointerKind.Touch && e.PointerId != _erasePid)
			{
				CancelErase();
				_gestureBlock = true;
			}
			return;
		}
		if (_gestureBlock || hitPane < 0)
		{
			return;
		}
		if (_builder != null)
		{
			CancelBuilder();
		}
		PaneRt p = _panes[hitPane];
		ZoomCanvas? c = p.Canvas;
		AnnotationDocument? doc = p.Doc ?? c?.AnnotationDocument;
		if (c == null || doc == null)
		{
			return;
		}
		double scale = ViewScaleOf(c);
		DpiScale dpi = VisualTreeHelper.GetDpi(v);
		Point pt = PanePagePoint(hitPane, e);
		_eraseDoc = doc;
		_erasePalm = false;
		_erasePid = e.PointerId;
		_erasePane = hitPane;
		_eraseDirtyPane = -1;
		_eraseLastPage = pt;
		_eraseDyn ??= new SpeedEraserDynamics();
		_eraseDyn.Reset(new Point(e.X / dpi.DpiScaleX, e.Y / dpi.DpiScaleY), e.TimeMs);
		_eraseRadiusDip = SpeedEraserSettings.Current.Enabled ? _eraseDyn.Radius : 24.0;
		doc.BeginErase();
		doc.Erase(pt, pt, _eraseRadiusDip / scale);
		ShowRing(hitPane, e.X, e.Y, _eraseRadiusDip);
		_lastEventTime = e.TimeMs;
	}

	private void ProcessEraseContinue(CompareView v, WsDrawInputEvent e)
	{
		switch (e.Type)
		{
		case WsDrawInputType.Move:
			if (_eraseDoc != null && !_erasePalm && e.PointerId == _erasePid && !_gestureBlock && _erasePane >= 0)
			{
				ZoomCanvas? c = _panes[_erasePane].Canvas;
				if (c == null)
				{
					return;
				}
				double scale = ViewScaleOf(c);
				DpiScale dpi = VisualTreeHelper.GetDpi(v);
				double prev = _eraseRadiusDip;
				if (!SpeedEraserSettings.Current.Enabled)
				{
					_eraseRadiusDip = 24.0;
					prev = 24.0;
				}
				else if (_eraseDyn != null)
				{
					// 速度橡皮：先 Observe 再 Advance，半径才随移动速度变化
					_eraseDyn.Observe(new Point(e.X / dpi.DpiScaleX, e.Y / dpi.DpiScaleY), e.TimeMs);
					_eraseRadiusDip = _eraseDyn.Advance(e.TimeMs);
				}
				double use = Math.Max(prev, _eraseRadiusDip);
				Point pt = PanePagePoint(_erasePane, e);
				_eraseDoc.Erase(_eraseLastPage, pt, use / scale);
				_eraseLastPage = pt;
				ShowRing(_erasePane, e.X, e.Y, _eraseRadiusDip);
				FlushEraseRebuild();
				_lastEventTime = e.TimeMs;
			}
			break;
		case WsDrawInputType.Up:
			_downIds.Remove(e.PointerId);
			if (_eraseDoc != null && !_erasePalm && e.PointerId == _erasePid && _erasePane >= 0)
			{
				ZoomCanvas? c = _panes[_erasePane].Canvas;
				if (c != null)
				{
					double scale = ViewScaleOf(c);
					Point pt = PanePagePoint(_erasePane, e);
					_eraseDoc.Erase(_eraseLastPage, pt, _eraseRadiusDip / scale);
				}
				_eraseDoc.EndErase(true);
				ClearEraseState();
				FlushEraseRebuild();
			}
			if (_downIds.Count == 0)
			{
				_gestureBlock = false;
			}
			break;
		case WsDrawInputType.Cancel:
			_downIds.Remove(e.PointerId);
			if (_eraseDoc != null && e.PointerId == _erasePid)
			{
				CancelErase();
			}
			if (_downIds.Count == 0)
			{
				_gestureBlock = false;
			}
			break;
		}
	}

	private void ProcessPalm(CompareView v, WsDrawInputEvent e)
	{
		PalmEraserPreference pref = PalmEraserSettings.Current;
		switch (e.Type)
		{
		case WsDrawInputType.Down:
			_downIds.Add(e.PointerId);
			if (!pref.Enabled || _builder != null || _eraseDoc != null || _gestureBlock)
			{
				return;
			}
			{
				int hitPane = PaneIndexAtClient(e.X, e.Y);
				if (hitPane < 0)
				{
					return;
				}
				v.SetActivePaneAt(hitPane);
				PaneRt p = _panes[hitPane];
				ZoomCanvas? c = p.Canvas;
				AnnotationDocument? doc = p.Doc ?? c?.AnnotationDocument;
				if (c == null || doc == null)
				{
					return;
				}
				double scale = ViewScaleOf(c);
				Point pt = PanePagePoint(hitPane, e);
				_eraseDoc = doc;
				_erasePalm = true;
				_erasePid = e.PointerId;
				_erasePane = hitPane;
				_eraseDirtyPane = -1;
				_eraseLastPage = pt;
				_eraseRadiusDip = Math.Max(8.0, pref.DefaultSizeDip / 2.0);
				doc.BeginErase();
				doc.Erase(pt, pt, _eraseRadiusDip / scale);
				ShowRing(hitPane, e.X, e.Y, _eraseRadiusDip);
			}
			break;
		case WsDrawInputType.Move:
			if (_eraseDoc != null && _erasePalm && e.PointerId == _erasePid && _erasePane >= 0)
			{
				ZoomCanvas? c = _panes[_erasePane].Canvas;
				if (c != null)
				{
					double scale = ViewScaleOf(c);
					Point pt = PanePagePoint(_erasePane, e);
					_eraseDoc.Erase(_eraseLastPage, pt, _eraseRadiusDip / scale);
					_eraseLastPage = pt;
					ShowRing(_erasePane, e.X, e.Y, _eraseRadiusDip);
					FlushEraseRebuild();
				}
			}
			break;
		case WsDrawInputType.Up:
			_downIds.Remove(e.PointerId);
			if (_eraseDoc != null && _erasePalm && e.PointerId == _erasePid)
			{
				_eraseDoc.EndErase(true);
				ClearEraseState();
				FlushEraseRebuild();
			}
			break;
		case WsDrawInputType.Cancel:
			_downIds.Remove(e.PointerId);
			if (_eraseDoc != null && e.PointerId == _erasePid)
			{
				CancelErase();
			}
			break;
		}
	}

	private void ProcessEvent(WsDrawInputEvent e, CompareView v)
	{
		if (e.IsPalm)
		{
			ProcessPalm(v, e);
			return;
		}
		if (e.Type != WsDrawInputType.Down && _eraseDoc != null)
		{
			ProcessEraseContinue(v, e);
			return;
		}
		switch (e.Type)
		{
		case WsDrawInputType.Down:
		{
			_downIds.Add(e.PointerId);
			int hitPane = PaneIndexAtClient(e.X, e.Y);
			if (hitPane >= 0)
			{
				v.SetActivePaneAt(hitPane);
			}
			if (hitPane >= 0)
			{
				ZoomCanvas? hc = v.CanvasAt(hitPane);
				bool eraserTool = hc != null && hc.Tool == AnnotationTool.Eraser;
				if (e.IsEraser || eraserTool)
				{
					ProcessEraseDown(v, hitPane, e);
					return;
				}
			}
			if (_gestureBlock || hitPane < 0)
			{
				return;
			}
			if (_builder != null)
			{
				// 两指触摸：第二指落下 → 原生已撤销实时笔画并进入手势，托管半成品同样作废并屏蔽到全部抬起
				if (e.Kind == WsDrawPointerKind.Touch && _activeKind == WsDrawPointerKind.Touch && e.PointerId != _activePid)
				{
					CancelBuilder();
					_gestureBlock = true;
				}
				return;
			}
			StartBuilder(hitPane, e);
			break;
		}
		case WsDrawInputType.Move:
			if (!_gestureBlock && _builder != null && e.PointerId == _activePid && _builderPane >= 0)
			{
				AppendSample(_builderPane, e);
			}
			break;
		case WsDrawInputType.Up:
			_downIds.Remove(e.PointerId);
			if (_builder != null && e.PointerId == _activePid && !_gestureBlock && _builderPane >= 0)
			{
				AppendSample(_builderPane, e);
				CommitBuilder(_builderPane);
			}
			if (_downIds.Count == 0)
			{
				_gestureBlock = false;
			}
			break;
		case WsDrawInputType.Cancel:
			_downIds.Remove(e.PointerId);
			if (_builder != null && e.PointerId == _activePid)
			{
				CancelBuilder();
			}
			if (_downIds.Count == 0)
			{
				_gestureBlock = false;
			}
			break;
		}
	}

	private void StartBuilder(int paneIndex, WsDrawInputEvent e)
	{
		PaneRt p = _panes[paneIndex];
		ZoomCanvas? c = p.Canvas;
		if (c == null)
		{
			return;
		}
		double scale = c.CanvasViewMatrix.M11;
		if (scale <= 0.0)
		{
			return;
		}
		DpiScale dpi = VisualTreeHelper.GetDpi(c);
		double width = InkMetrics.CanvasWidth(c.InkSettings.Width, scale, dpi.DpiScaleX);
		BrushSettings settings = c.InkSettings with
		{
			Width = width
		};
		PointerSource src = e.Kind == WsDrawPointerKind.Pen ? PointerSource.Pen : (e.Kind == WsDrawPointerKind.Touch ? PointerSource.Touch : PointerSource.Mouse);
		_builder = new InkBuilder(settings, src, 1.0 / scale, dpi.DpiScaleX);
		_builderPane = paneIndex;
		_activeKind = e.Kind;
		_activePid = e.PointerId;
		AppendSample(paneIndex, e);
	}

	private void AppendSample(int paneIndex, WsDrawInputEvent e)
	{
		if (_builder == null || paneIndex < 0 || paneIndex >= _paneCount)
		{
			return;
		}
		PaneRt p = _panes[paneIndex];
		ZoomCanvas? c = p.Canvas;
		if (c == null)
		{
			return;
		}
		CanvasPage page = c.CurrentPage;
		Point pt = PageFromPane(p, e.X - p.RectX, e.Y - p.RectY);
		pt = new Point(Math.Clamp(pt.X, 0.0, page.Width), Math.Clamp(pt.Y, 0.0, page.Height));
		DpiScale dpi = VisualTreeHelper.GetDpi(c);
		Point screen = new Point((e.X - p.RectX) / dpi.DpiScaleX, (e.Y - p.RectY) / dpi.DpiScaleY);
		float? pressure = e.Kind == WsDrawPointerKind.Pen ? e.Pressure : (float?)null;
		_builder.Append(new InkSample[] { new InkSample(pt, screen, e.TimeMs, pressure) });
		_lastEventTime = e.TimeMs;
		PushLive(paneIndex);
	}

	private void PushLive(int paneIndex)
	{
		if (_builder == null)
		{
			return;
		}
		_liveNodes.Clear();
		_builder.CopyRenderedNodes(_liveNodes);
		_liveFloats.Clear();
		WsDrawInkBridge.AppendNodes(_liveNodes.ToArray(), _builder.Settings.Color, _liveFloats);
		SetLiveInstances(paneIndex, _liveFloats.ToArray(), _liveFloats.Count);
	}

	private void CommitBuilder(int paneIndex)
	{
		InkBuilder b = _builder!;
		_builder = null;
		_builderPane = -1;
		_activePid = -1;
		try
		{
			if (b.Count > 0)
			{
				b.Complete(_lastEventTime);
				CachedInkStroke stroke = b.Finish();
				PaneRt p = _panes[paneIndex];
				AnnotationDocument? doc = p.Doc ?? p.Canvas?.AnnotationDocument;
				if (doc != null)
				{
					Commits++;
					doc.Add(stroke); // → StrokesChanged → 追加实例到该窗格原生已提交层
				}
			}
		}
		finally
		{
			b.Dispose();
			ClearLiveSafe(); // 原生实时笔迹在提交层到位后再撤，避免闪断
		}
	}

	private void CancelBuilder()
	{
		if (_builder != null)
		{
			_builder.Dispose();
			_builder = null;
			_activePid = -1;
			_builderPane = -1;
			ClearLiveSafe();
		}
	}

	private void ClearLiveSafe()
	{
		try
		{
			if (IsStarted && CanvasHandle != IntPtr.Zero)
			{
				ClearLive();
			}
		}
		catch (Exception)
		{
		}
	}
}
