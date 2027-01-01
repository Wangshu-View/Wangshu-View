using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Exhibit.App.Annotations;
using Exhibit.App.Diagnostics;
using Exhibit.App.Preferences;
using Exhibit.Core;

namespace Exhibit.App.Canvas.Dx;

/// <summary>
/// 阶段② D5：单页 DX 覆盖层。挂在 ZoomCanvas 同一布局格上方，实验开关 WS_INK_DX=1 + 硬件适配器 + 批注笔（硬笔）时接管：
///   背景（纸面矩形 + 图片四边形）、已提交墨迹（StrokeCollection 增量同步到原生实例缓冲）、实时笔画（原生输入直绘）、视图同步
///   （ZoomCanvas 的视图矩阵推给原生；原生两指手势/滚轮改视图后回推 ZoomCanvas）。条件不满足或启动失败时自动回退托管墨迹层。
/// 空气域已知限制：覆盖期间该矩形内的 WPF 浮层工具条会被原生子窗口盖住（托盘化改造属阶段② 第二周）。
/// </summary>
internal sealed class WsDrawZoomHost : WsDrawCanvasHost
{
	private ZoomCanvas? _canvas;

	private StrokeCollection? _docStrokes;

	private AnnotationDocument? _doc;

	private bool _active;

	private int _hwState; // 0 未探测 1 可用 -1 不可用

	private readonly List<WsDrawInputEvent> _events = new List<WsDrawInputEvent>(256);

	private readonly List<float> _floatScratch = new List<float>(4096);

	private float[] _dxView = new float[6] { 1f, 0f, 0f, 1f, 0f, 0f };

	private float[] _lastNativeView = new float[6] { float.NaN, 0f, 0f, float.NaN, 0f, 0f };

	private ulong _ackedNativeVer;

	private CanvasPage? _scenePage;

	private BitmapSource? _sceneImage;

	private int _sceneRotation = -1;

	private long _sceneFrameVer = -1;

	private uint _scenePaper;

	private uint _sceneBackdrop;

	private byte[]? _bgraCache;

	private int _bgraW;

	private int _bgraH;

	// 场景看门狗：宿主认为已同步，但原生渲染线程实际未生效（停/启渲染线程、脏标记丢失、设备重建等）时强制重传
	private readonly double[] _sceneState = new double[9];
	private int _sceneMismatchFrames;
	private int _sceneResendCooldown;
	internal int SceneWatchdogResends { get; private set; }

	private Color? _liveColor;

	private double _liveRadius = -1;

	private readonly List<InkNode> _liveNodes = new List<InkNode>();

	private readonly List<float> _liveFloats = new List<float>();

	private InkBuilder? _builder;

	private WsDrawPointerKind _activeKind;

	private int _activePid = -1;

	private double _lastEventTime;

	private readonly HashSet<int> _downIds = new HashSet<int>();

	private bool _gestureBlock;

	// 橡皮/掌托（原生化）：擦除交易走 AnnotationDocument.BeginErase/Erase/EndErase（按页面坐标切段，可撤销）
	private AnnotationDocument? _eraseDoc;

	private bool _erasePending;

	private bool _erasePalm;

	private int _erasePid = -1;

	private Point _eraseLastPage;

	private double _eraseRadiusDip = 24.0;

	private SpeedEraserDynamics? _eraseDyn;

	private float _lastPalmThreshold = -1f;

	private float _hoverRadiusPx = -1f;

	private bool _crosshairOn;
	private bool _navigationMode;
	private bool _liveEnabledSet = true;

	// 诊断/自检
	internal bool IsActive => _active;

	/// <summary>接管状态变化（true=DX 画布开始接管，false=回退托管路径）。</summary>
	internal event Action<bool>? ActiveChanged;

	internal string LastError { get; private set; } = "";

	internal long Commits { get; private set; }

	internal long StrokeSyncCount { get; private set; }

	internal double LastRebuildMs { get; private set; }

	internal int LastInstances { get; private set; }

	internal void Attach(ZoomCanvas canvas)
	{
		Detach();
		_canvas = canvas;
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
		_canvas = null;
	}

	private bool ComputeWant()
	{
		ZoomCanvas? c = _canvas;
		if (c == null || !c.IsLoaded || c.ActualWidth < 8.0 || c.ActualHeight < 8.0)
		{
			return false;
		}
		if (!WsDrawCanvasHost.IsExperimentEnabled)
		{
			return false;
		}
		if (c.IsLivePlaceholder)
		{
			return false;
		}
		// 移动/批注/橡皮共用同一张常驻 DX 画布：工具切换只改输入模式，
		// 不再显隐原生子窗口、拆建墨迹层或搬移工具条，从机制上消除交接闪屏与视频跳帧。
		// 接管迟滞：页面切换间隙（ShowPage 先置空文档/关输入，再异步挂新页）保持接管，
		// 避免隐藏子窗口+浮层再重开造成闪屏；新文档挂上后由 SyncFrame 换绑路径自动重建。
		if (_active)
		{
			return true;
		}
		if (c.AnnotationDocument == null || !c.InkInputEnabled)
		{
			return false;
		}
		if (_hwState == 0)
		{
			try
			{
				_hwState = WsDrawCanvasHost.IsHardwareAvailable ? 1 : -1;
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
		ZoomCanvas? c = _canvas;
		if (c == null)
		{
			return;
		}
		try
		{
			bool want = ComputeWant();
			if (!want)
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
				// 引擎保温：渲染线程未停时先把内容同步好再显示子窗口，避免陈旧/空白帧闪烁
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
					if (!Activate())
					{
						return;
					}
				}
				else
				{
					if (!Activate())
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
			SyncFrame(c);
		}
		catch (Exception ex)
		{
			LastError = ex.Message;
			AppLog.Error("wsdraw", "zoom host fallback: " + ex.Message);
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
				_hwState = -1; // 设备丢失：本会话内回退托管路径，不再尝试接管
				LastError = "设备丢失：" + ex.Message;
			}
		}
	}

	private bool Activate()
	{
		ZoomCanvas c = _canvas!;
		bool fresh = !IsStarted;
		if (fresh && !Start())
		{
			LastError = "wsd_start 失败";
			return false;
		}
		_doc = c.AnnotationDocument;
		if (_doc == null)
		{
			return false;
		}
		_active = true;
		_commitsAtActivate = Commits;
		c.SetDxOverlayActive(true);
		_docStrokes = _doc.Strokes;
		_docStrokes.StrokesChanged += OnStrokesChanged;
		if (fresh)
		{
			// 冷启动才清场景缓存；保温重启时原生仍持有场景与墨迹，避免全量重传造成的闪屏
			_scenePage = null;
			_sceneImage = null;
			_sceneRotation = -1;
			_sceneFrameVer = -1;
		}
		_liveColor = null;
		_liveRadius = -1;
		_lastNativeView = new float[6] { float.NaN, 0f, 0f, float.NaN, 0f, 0f };
		_ackedNativeVer = 0;
		_dxView = new float[6] { 1f, 0f, 0f, 1f, 0f, 0f };
		_builder?.Dispose();
		_builder = null;
		_downIds.Clear();
		_gestureBlock = false;
		_eraseDoc = null;
		_erasePending = false;
		_erasePalm = false;
		_erasePid = -1;
		_eraseDyn = null;
		_lastPalmThreshold = -1f;
		_hoverRadiusPx = -1f;
		_crosshairOn = false;
		ClearLive();
		SetVsync(true);
		// 丢弃接管前的陈旧输入
		_events.Clear();
		PollInput(_events);
		_events.Clear();
		SyncScene(c);
		PushInitialView(c);
		SyncStyle(c);
		_crosshairOn = false;
		// 绘制与橡皮共用同一份几何：实时预览一律由托管 InkBuilder 的渲染节点驱动（wsd_live_set_instances），
		// 原生 LiveInputInner 自画原始点停用（详见 SyncCursorMode 注释）
		_liveEnabledSet = false;
		SetLiveEnabled(false);
		_navigationMode = false;
		SetNavigationMode(false);
		SyncCursorMode(c);
		RebuildInkFull();
		AppLog.Debug("wsdraw", "zoom host activated");
		ActiveChanged?.Invoke(true);
		return true;
	}

	private long _commitsAtActivate;

	private void Deactivate(bool keepEngine = true)
	{
		bool was = _active;
		_active = false;
		_builder?.Dispose();
		_builder = null;
		CancelErase();
		_downIds.Clear();
		_gestureBlock = false;
		_lastPalmThreshold = -1f;
		_hoverRadiusPx = -1f;
		_crosshairOn = false;
		if (_docStrokes != null)
		{
			_docStrokes.StrokesChanged -= OnStrokesChanged;
			_docStrokes = null;
		}
		_doc = null;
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
		Visibility = Visibility.Collapsed;
		if (_canvas != null && _canvas.DxOverlayActive)
		{
			_canvas.SetDxOverlayActive(false);
		}
		if (was)
		{
			AppLog.Debug("wsdraw", "zoom host deactivated");
			ActiveChanged?.Invoke(false);
		}
	}

	private void SyncFrame(ZoomCanvas c)
	{
		if (IsDeviceLost)
		{
			throw new InvalidOperationException("设备丢失");
		}
		// 文档可能被外部换绑（实况→拍照、原图↔处理图切换）：宿主必须跟到当前文档，
		// 否则新笔画会提交进旧文档（清空/撤销/橡皮管不着），原生墨迹也与当前文档脱节。
		if (!ReferenceEquals(_doc, c.AnnotationDocument))
		{
			if (_docStrokes != null)
			{
				_docStrokes.StrokesChanged -= OnStrokesChanged;
				_docStrokes = null;
			}
			if (_eraseDoc != null)
			{
				CancelErase();
			}
			_builder?.Dispose();
			_builder = null;
			_doc = c.AnnotationDocument;
			_docStrokes = _doc?.Strokes;
			if (_docStrokes != null)
			{
				_docStrokes.StrokesChanged += OnStrokesChanged;
			}
			RebuildInkFull();
		}
		SyncView(c);
		SyncScene(c);
		CheckSceneWatchdog(c);
		SyncStyle(c);
		SyncCursorMode(c);
		// 输入
		_events.Clear();
		PollInput(_events);
		for (int i = 0; i < _events.Count; i++)
		{
			ProcessEvent(_events[i]);
		}
		// 擦除过程中也即时重建已提交墨迹层，拖动时就能看到被擦掉的部分（多条事件在批末合并成一次重建）
		FlushEraseRebuild();
	}

	private static bool SameView(float[] a, float[] b, float eps)
	{
		return Math.Abs(a[0] - b[0]) <= eps && Math.Abs(a[1] - b[1]) <= eps && Math.Abs(a[2] - b[2]) <= eps
			&& Math.Abs(a[3] - b[3]) <= eps && Math.Abs(a[4] - b[4]) <= eps && Math.Abs(a[5] - b[5]) <= eps;
	}

	/// <summary>
	/// 接管初始：以 ZoomCanvas 当前视图（页面→控件 DIP）换算成客户区像素推给原生，
	/// 并把它记为"已同步的原生视图"。不能在首次同步时反向拉取原生视图——新画布的原生视图是默认单位矩阵，
	/// 会通过 ApplyExternalView 把画布刚 Fit 好的视图覆盖掉（实况模式下表现为画面消失只剩深色底）。
	/// </summary>
	private void PushInitialView(ZoomCanvas c)
	{
		DpiScale dpi = VisualTreeHelper.GetDpi(c);
		double dx = dpi.DpiScaleX;
		double dy = dpi.DpiScaleY;
		if (dx <= 0.0 || dy <= 0.0)
		{
			return;
		}
		Matrix cm = c.CanvasViewMatrix;
		float[] dxM = new float[6]
		{
			(float)(cm.M11 * dx), (float)(cm.M21 * dx), (float)(cm.M12 * dy), (float)(cm.M22 * dy),
			(float)(cm.OffsetX * dx), (float)(cm.OffsetY * dy)
		};
		_dxView = dxM;
		SetView(dxM);
		_lastNativeView = (float[])dxM.Clone();
		_ackedNativeVer = ViewVersion;
	}

	private void SyncView(ZoomCanvas c)
	{
		DpiScale dpi = VisualTreeHelper.GetDpi(c);
		double dx = dpi.DpiScaleX;
		double dy = dpi.DpiScaleY;
		if (dx <= 0.0 || dy <= 0.0)
		{
			return;
		}
		ulong nv = ViewVersion;
		if (nv != _ackedNativeVer)
		{
			// 原生侧被手势/滚轮改了视图：换算回控件 DIP 推给 ZoomCanvas（ZoomCanvas 会做边界约束）
			float[] nat = GetView();
			if (!SameView(nat, _lastNativeView, 0.01f))
			{
				Matrix dip = new Matrix(nat[0] / dx, nat[2] / dy, nat[1] / dx, nat[3] / dy, nat[4] / dx, nat[5] / dy);
				c.ApplyExternalView(dip);
			}
			_lastNativeView = nat;
			_ackedNativeVer = nv;
		}
		Matrix cm = c.CanvasViewMatrix;
		float[] dxM = new float[6]
		{
			(float)(cm.M11 * dx), (float)(cm.M21 * dx), (float)(cm.M12 * dy), (float)(cm.M22 * dy),
			(float)(cm.OffsetX * dx), (float)(cm.OffsetY * dy)
		};
		_dxView = dxM;
		if (!SameView(dxM, _lastNativeView, 0.01f))
		{
			SetView(dxM);
			_lastNativeView = (float[])dxM.Clone();
			_ackedNativeVer = ViewVersion;
		}
	}

	private void SyncScene(ZoomCanvas c)
	{
		CanvasPage page = c.CurrentPage;
		BitmapSource? img = c.CurrentImage;
		int rot = c.CurrentImageRotation;
		uint paper = c.PaperArgb;
		uint backdrop = c.BackdropArgb;
		long frameVer = c.LiveFrameVersion;
		if (ReferenceEquals(page, _scenePage) && ReferenceEquals(img, _sceneImage) && rot == _sceneRotation && paper == _scenePaper && backdrop == _sceneBackdrop && frameVer == _sceneFrameVer)
		{
			return;
		}
		bool imageChanged = !ReferenceEquals(img, _sceneImage) || frameVer != _sceneFrameVer;
		_scenePage = page;
		_sceneImage = img;
		_sceneRotation = rot;
		_scenePaper = paper;
		_sceneBackdrop = backdrop;
		_sceneFrameVer = frameVer;
		SetClearColor(backdrop);
		int flags = 1;
		if (img != null)
		{
			if (imageChanged || _bgraCache == null)
			{
				_bgraCache = ToBgra(img, out _bgraW, out _bgraH);
			}
			if (_bgraCache != null && _bgraW > 0 && _bgraH > 0)
			{
				SetBackgroundBytes(_bgraCache, _bgraW, _bgraH);
				flags |= 2;
			}
		}
		if (img == null || _bgraCache == null)
		{
			_bgraCache = null;
		}
		float[] paperQuad = BuildPaperQuad(page);
		float[] imageQuad = BuildImageQuad(page, rot);
		SetScene(paperQuad, paper, imageQuad, flags);
	}

	/// <summary>
	/// 校验原生渲染线程是否真的拿到了当前场景（请求字段对了不代表渲染线程画得出来：停启渲染线程后
	/// RenderCtx 会回到初始态而请求侧脏标记已消耗）。连续不一致就清空宿主场景缓存并重传。
	/// </summary>
	private void CheckSceneWatchdog(ZoomCanvas c)
	{
		if (_sceneResendCooldown > 0)
		{
			_sceneResendCooldown--;
			return;
		}
		BitmapSource? img = c.CurrentImage;
		if (!IsStarted || _sceneImage == null)
		{
			_sceneMismatchFrames = 0;
			return;
		}
		if (!GetSceneState(_sceneState))
		{
			return;
		}
		int reqMode = (int)_sceneState[0];
		int reqFlags = (int)_sceneState[1];
		int reqBgW = (int)_sceneState[3];
		int reqBgH = (int)_sceneState[4];
		int renMode = (int)_sceneState[5];
		int renFlags = (int)_sceneState[6];
		int renBgW = (int)_sceneState[7];
		int renBgH = (int)_sceneState[8];
		bool wantImage = img != null && _bgraW > 0 && _bgraH > 0;
		bool ok = reqMode >= 1 && renMode >= 1 && reqFlags == renFlags
			&& (reqFlags & renFlags) == reqFlags
			&& renBgW == reqBgW && renBgH == reqBgH
			&& (!wantImage || ((renFlags & 2) != 0 && renBgW > 0 && renBgH > 0));
		if (ok)
		{
			_sceneMismatchFrames = 0;
			return;
		}
		_sceneMismatchFrames++;
		if (_sceneMismatchFrames >= 6)
		{
			// 清缓存逼 SyncScene 重新上传背景与场景；冷却若干帧等渲染线程生效
			_sceneMismatchFrames = 0;
			_sceneResendCooldown = 12;
			_scenePage = null;
			_sceneImage = null;
			_sceneRotation = -1;
			_sceneFrameVer = -1;
			SceneWatchdogResends++;
			SyncScene(c);
		}
	}

	private byte[]? ToBgra(BitmapSource src, out int w, out int h)
	{
		BitmapSource b = src;
		if (b.Format != PixelFormats.Bgra32 && b.Format != PixelFormats.Bgr32)
		{
			b = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
		}
		w = b.PixelWidth;
		h = b.PixelHeight;
		int bytes = w * h * 4;
		// 复用缓冲区：实况帧逐帧更新时避免每帧分配数 MB 数组
		byte[] buf = _bgraCache != null && _bgraCache.Length == bytes ? _bgraCache : new byte[bytes];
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

	private void SyncStyle(ZoomCanvas c)
	{
		Color col = c.InkSettings.Color;
		double scale = c.CanvasViewMatrix.M11;
		if (scale <= 0.0)
		{
			return;
		}
		DpiScale dpi = VisualTreeHelper.GetDpi(c);
		double radiusPage = InkMetrics.CanvasWidth(c.InkSettings.Width, scale, dpi.DpiScaleX) / 2.0;
		if (col == _liveColor && Math.Abs(radiusPage - _liveRadius) < 1e-4)
		{
			return;
		}
		_liveColor = col;
		_liveRadius = radiusPage;
		SetLiveStyle(col.R / 255f, col.G / 255f, col.B / 255f, col.A / 255f, (float)radiusPage);
	}

	private void OnStrokesChanged(object? sender, StrokeCollectionChangedEventArgs e)
	{
		if (!_active)
		{
			return;
		}
		if (_eraseDoc != null)
		{
			// 擦除事务中（BeginErase/Erase/EndErase 每步都会改笔画集合）：合并到事务结束后一次重建
			_erasePending = true;
			StrokeSyncCount++;
			return;
		}
		try
		{
			if (e.Removed.Count == 0 && e.Added.Count > 0)
			{
				_floatScratch.Clear();
				int added = 0;
				foreach (Stroke s in e.Added)
				{
					if (s is CachedInkStroke cs)
					{
						added += WsDrawInkBridge.AppendStroke(cs, _floatScratch);
					}
				}
				if (added > 0)
				{
					AppendInk(_floatScratch.ToArray(), _floatScratch.Count);
					LastInstances += added;
				}
			}
			else
			{
				RebuildInkFull();
			}
			StrokeSyncCount++;
		}
		catch (Exception ex)
		{
			LastError = ex.Message;
		}
	}

	internal void RebuildInkFull()
	{
		ZoomCanvas? c = _canvas;
		if (c == null)
		{
			return;
		}
		System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
		_floatScratch.Clear();
		int n = 0;
		AnnotationDocument? doc = _doc ?? c.AnnotationDocument;
		if (doc != null)
		{
			foreach (Stroke s in doc.Strokes)
			{
				if (s is CachedInkStroke cs)
				{
					n += WsDrawInkBridge.AppendStroke(cs, _floatScratch);
				}
			}
		}
		if (n > 0)
		{
			SetInk(_floatScratch.ToArray(), _floatScratch.Count);
		}
		else
		{
			ClearInk();
		}
		LastInstances = n;
		sw.Stop();
		LastRebuildMs = sw.Elapsed.TotalMilliseconds;
	}

	// ---------------------------------------------------------------- 输入处理（与原生实时层并行：托管负责产出正式笔迹）
	private Point PageFromClient(float cx, float cy)
	{
		float[] m = _dxView;
		double det = (double)m[0] * m[3] - (double)m[1] * m[2];
		if (Math.Abs(det) < 1e-12)
		{
			return new Point(0.0, 0.0);
		}
		double x = cx - m[4];
		double y = cy - m[5];
		double px = (x * m[3] - y * m[1]) / det;
		double py = (-x * m[2] + y * m[0]) / det;
		return new Point(px, py);
	}

	private static double ViewScaleOf(ZoomCanvas c)
	{
		double s = c.CanvasViewMatrix.M11;
		return s > 1e-6 ? s : 1.0;
	}

	private Point ClampPage(ZoomCanvas c, Point p)
	{
		CanvasPage pg = c.CurrentPage;
		return new Point(Math.Clamp(p.X, 0.0, pg.Width), Math.Clamp(p.Y, 0.0, pg.Height));
	}

	private void HideRing()
	{
		SetEraserCursor(-2, 0f, 0f, 0f);
	}

	private void ShowRing(double clientX, double clientY, double radiusDip)
	{
		ZoomCanvas? c = _canvas;
		if (c == null)
		{
			return;
		}
		DpiScale dpi = VisualTreeHelper.GetDpi(c);
		SetEraserCursor(-1, (float)clientX, (float)clientY, (float)(radiusDip * dpi.DpiScaleX));
	}

	private void SyncCursorMode(ZoomCanvas c)
	{
		bool navigation = c.Tool == AnnotationTool.Move;
		if (navigation != _navigationMode)
		{
			_navigationMode = navigation;
			SetNavigationMode(navigation);
		}
		bool eraser = c.Tool == AnnotationTool.Eraser;
		if (eraser != _crosshairOn)
		{
			_crosshairOn = eraser;
			SetCrosshair(eraser);
		}
		// 实时预览与橡皮必须基于同一份节点几何：
		// 原生自动实时层用输入原始点 + 固定半径画（不做 InkPositionFilter 平滑、不做 InkModeler 收笔），
		// 而提交后的 CachedInkStroke / 橡皮切段用的是 InkBuilder 滤波后的节点，两者错位会出现“两套墨迹”。
		// 因此原生自动实时层恒关，所有笔刷的实时预览都由托管 InkBuilder 的 CopyRenderedNodes 推到实时层。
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
			DpiScale dpi = VisualTreeHelper.GetDpi(c);
			th = (float)(palm.TriggerThresholdDip * dpi.DpiScaleX);
		}
		if (Math.Abs(th - _lastPalmThreshold) > 0.5f)
		{
			_lastPalmThreshold = th;
			SetPalmThreshold(th);
		}
		float hoverR = eraser ? (float)(24.0 * VisualTreeHelper.GetDpi(c).DpiScaleX) : 0f;
		if (Math.Abs(hoverR - _hoverRadiusPx) > 0.25f)
		{
			_hoverRadiusPx = hoverR;
			SetEraserHover(hoverR);
		}
	}

	private bool IsEraseInput(WsDrawInputEvent e)
	{
		ZoomCanvas? c = _canvas;
		return e.IsEraser || (c != null && c.Tool == AnnotationTool.Eraser);
	}

	private void ClearEraseState()
	{
		_eraseDoc = null;
		_erasePalm = false;
		_erasePid = -1;
		HideRing();
	}

	private void FlushEraseRebuild()
	{
		if (_erasePending)
		{
			_erasePending = false;
			RebuildInkFull();
		}
	}

	private void CancelErase()
	{
		if (_eraseDoc != null)
		{
			_eraseDoc.EndErase(false);
		}
		ClearEraseState();
		FlushEraseRebuild();
	}

	private void ProcessErase(ZoomCanvas c, WsDrawInputEvent e)
	{
		switch (e.Type)
		{
		case WsDrawInputType.Down:
			_downIds.Add(e.PointerId);
			if (_gestureBlock)
			{
				return;
			}
			ClearLiveSafe();
			if (_builder != null)
			{
				// 书写中途按下橡皮：先取消这笔书写
				_builder.Dispose();
				_builder = null;
				_activePid = -1;
				ClearLiveSafe();
			}
			if (_eraseDoc != null)
			{
				if (e.Kind == WsDrawPointerKind.Touch && e.PointerId != _erasePid)
				{
					CancelErase();
					_gestureBlock = true;
				}
				return;
			}
			{
				AnnotationDocument? doc = c.AnnotationDocument;
				if (doc == null)
				{
					return;
				}
				double scale = ViewScaleOf(c);
				DpiScale dpi = VisualTreeHelper.GetDpi(c);
				Point pt = ClampPage(c, PageFromClient(e.X, e.Y));
				_eraseDoc = doc;
				_erasePalm = false;
				_erasePid = e.PointerId;
				_eraseLastPage = pt;
				_eraseDyn ??= new SpeedEraserDynamics();
				_eraseDyn.Reset(new Point(e.X / dpi.DpiScaleX, e.Y / dpi.DpiScaleY), e.TimeMs);
				_eraseRadiusDip = SpeedEraserSettings.Current.Enabled ? _eraseDyn.Radius : 24.0;
				doc.BeginErase();
				doc.Erase(pt, pt, _eraseRadiusDip / scale);
				ShowRing(e.X, e.Y, _eraseRadiusDip);
				_lastEventTime = e.TimeMs;
			}
			break;
		case WsDrawInputType.Move:
			if (_eraseDoc != null && !_erasePalm && e.PointerId == _erasePid && !_gestureBlock)
			{
				double scale = ViewScaleOf(c);
				DpiScale dpi = VisualTreeHelper.GetDpi(c);
				double prev = _eraseRadiusDip;
				if (!SpeedEraserSettings.Current.Enabled)
				{
					_eraseRadiusDip = 24.0;
					prev = 24.0;
				}
				else if (_eraseDyn != null)
				{
					// 速度橡皮必须先把本点喂给动态模型（Observe），Advance 才会按移动速度放大/收缩半径
					_eraseDyn.Observe(new Point(e.X / dpi.DpiScaleX, e.Y / dpi.DpiScaleY), e.TimeMs);
					_eraseRadiusDip = _eraseDyn.Advance(e.TimeMs);
				}
				double use = Math.Max(prev, _eraseRadiusDip);
				Point pt = ClampPage(c, PageFromClient(e.X, e.Y));
				_eraseDoc.Erase(_eraseLastPage, pt, use / scale);
				_eraseLastPage = pt;
				ShowRing(e.X, e.Y, _eraseRadiusDip);
				FlushEraseRebuild();
				_lastEventTime = e.TimeMs;
			}
			break;
		case WsDrawInputType.Up:
			_downIds.Remove(e.PointerId);
			if (_eraseDoc != null && !_erasePalm && e.PointerId == _erasePid)
			{
				double scale = ViewScaleOf(c);
				Point pt = ClampPage(c, PageFromClient(e.X, e.Y));
				_eraseDoc.Erase(_eraseLastPage, pt, _eraseRadiusDip / scale);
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

	private void ProcessPalm(ZoomCanvas c, WsDrawInputEvent e)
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
				AnnotationDocument? doc = c.AnnotationDocument;
				if (doc == null)
				{
					return;
				}
				double scale = ViewScaleOf(c);
				Point pt = ClampPage(c, PageFromClient(e.X, e.Y));
				_eraseDoc = doc;
				_erasePalm = true;
				_erasePid = e.PointerId;
				_eraseLastPage = pt;
				_eraseRadiusDip = Math.Max(8.0, pref.DefaultSizeDip / 2.0);
				doc.BeginErase();
				doc.Erase(pt, pt, _eraseRadiusDip / scale);
				ShowRing(e.X, e.Y, _eraseRadiusDip);
			}
			break;
		case WsDrawInputType.Move:
			if (_eraseDoc != null && _erasePalm && e.PointerId == _erasePid)
			{
				double scale = ViewScaleOf(c);
				Point pt = ClampPage(c, PageFromClient(e.X, e.Y));
				_eraseDoc.Erase(_eraseLastPage, pt, _eraseRadiusDip / scale);
				_eraseLastPage = pt;
				ShowRing(e.X, e.Y, _eraseRadiusDip);
				FlushEraseRebuild();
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

	private void ProcessEvent(WsDrawInputEvent e)
	{
		ZoomCanvas? c = _canvas;
		if (c == null || c.Tool == AnnotationTool.Move)
		{
			// 移动模式由原生导航路径直接改视图；输入队列仍需正常排空，但不能落成笔画。
			return;
		}
		if (e.IsPalm)
		{
			ProcessPalm(c, e);
			return;
		}
		if (IsEraseInput(e))
		{
			ProcessErase(c, e);
			return;
		}
		switch (e.Type)
		{
		case WsDrawInputType.Down:
			_downIds.Add(e.PointerId);
			if (_gestureBlock)
			{
				return;
			}
			if (_builder != null)
			{
				// 两指触摸：第二指落下 → 原生已取消实时笔迹并进入手势，托管这半也取消并屏蔽到全部抬起
				if (e.Kind == WsDrawPointerKind.Touch && _activeKind == WsDrawPointerKind.Touch && e.PointerId != _activePid)
				{
					_builder.Dispose();
					_builder = null;
					_activePid = -1;
					_gestureBlock = true;
					ClearLiveSafe();
				}
				return;
			}
			StartBuilder(c, e);
			break;
		case WsDrawInputType.Move:
			if (!_gestureBlock && _builder != null && e.PointerId == _activePid)
			{
				AppendSample(c, e);
			}
			break;
		case WsDrawInputType.Up:
			_downIds.Remove(e.PointerId);
			if (_builder != null && e.PointerId == _activePid && !_gestureBlock)
			{
				AppendSample(c, e);
				CommitBuilder(c);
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
				_builder.Dispose();
				_builder = null;
				_activePid = -1;
				ClearLiveSafe();
			}
			if (_downIds.Count == 0)
			{
				_gestureBlock = false;
			}
			break;
		}
	}

	private void StartBuilder(ZoomCanvas c, WsDrawInputEvent e)
	{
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
		_activeKind = e.Kind;
		_activePid = e.PointerId;
		AppendSample(c, e);
	}

	private void AppendSample(ZoomCanvas c, WsDrawInputEvent e)
	{
		if (_builder == null)
		{
			return;
		}
		CanvasPage page = c.CurrentPage;
		Point p = PageFromClient(e.X, e.Y);
		p = new Point(Math.Clamp(p.X, 0.0, page.Width), Math.Clamp(p.Y, 0.0, page.Height));
		DpiScale dpi = VisualTreeHelper.GetDpi(c);
		Point screen = new Point(e.X / dpi.DpiScaleX, e.Y / dpi.DpiScaleY);
		float? pressure = e.Kind == WsDrawPointerKind.Pen ? e.Pressure : (float?)null;
		_builder.Append(new InkSample[] { new InkSample(p, screen, e.TimeMs, pressure) });
		_lastEventTime = e.TimeMs;
		PushLive(-1);
	}

	private void PushLive(int pane)
	{
		if (_builder == null)
		{
			return;
		}
		_liveNodes.Clear();
		_builder.CopyRenderedNodes(_liveNodes);
		_liveFloats.Clear();
		WsDrawInkBridge.AppendNodes(_liveNodes.ToArray(), _builder.Settings.Color, _liveFloats);
		SetLiveInstances(pane, _liveFloats.ToArray(), _liveFloats.Count);
	}

	private void CommitBuilder(ZoomCanvas c)
	{
		InkBuilder b = _builder!;
		_builder = null;
		_activePid = -1;
		try
		{
			if (b.Count > 0)
			{
				b.Complete(_lastEventTime);
				CachedInkStroke stroke = b.Finish();
				// 永远提交进画布当前文档：_doc 只是接管时刻的快照，换绑后用它会把笔画写进旧文档
				AnnotationDocument? doc = c.AnnotationDocument;
				if (doc != null)
				{
					Commits++;
					doc.Add(stroke); // → StrokesChanged → 追加实例到原生已提交层
				}
			}
		}
		finally
		{
			b.Dispose();
			ClearLiveSafe(); // 原生实时笔迹在提交层到位后再撤，避免闪断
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
