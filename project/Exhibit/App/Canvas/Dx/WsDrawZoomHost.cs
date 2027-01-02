using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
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

	// 已提交墨迹实例缓冲（数组复用，避免每次重建/追加都分配大数组）
	private float[] _inkBuffer = new float[4096];

	private int _inkFloatCount;

	private float[] _dxView = new float[6] { 1f, 0f, 0f, 1f, 0f, 0f };

	private float[] _lastNativeView = new float[6] { float.NaN, 0f, 0f, float.NaN, 0f, 0f };

	private readonly float[] _nativeViewBuf = new float[6];

	private readonly float[] _paperQuad = new float[24];

	private readonly float[] _imageQuad = new float[24];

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
	private int _watchdogTick;
	internal int SceneWatchdogResends { get; private set; }

	private Color? _liveColor;

	private double _liveRadius = -1;

	private readonly List<InkNode> _liveNodes = new List<InkNode>();

	private float[] _liveFloats = new float[1024];

	private int _liveFloatCount;

	private InkBuilder? _builder;

	private NativeInputCallback? _inputCallback;

	private bool _inNativeCallback;

	private readonly List<InkNode> _stableNodes = new List<InkNode>();

	private float[] _stableFloats = new float[1024];

	private int _stableFloatCount;

	private int _stableCount = 0;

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

	// 背景上传限流：4K 实况/图片不每帧全量 CopyPixels+上传，≤2K 下采样并最多 30fps 刷新纹理。
	private const int KMaxBgDim = 2048;
	private static readonly TimeSpan KBgMinInterval = TimeSpan.FromMilliseconds(33);
	private DateTime _lastBgUpload = DateTime.MinValue;
	private bool _bgraDirty;

	// 诊断/自检
	internal bool IsActive => _active;

	/// <summary>接管状态变化（true=DX 画布开始接管，false=回退托管路径）。</summary>
	internal event Action<bool>? ActiveChanged;

	internal string LastError { get; private set; } = "";

	internal long Commits { get; private set; }

	internal long StrokeSyncCount { get; private set; }

	internal double LastRebuildMs { get; private set; }

	internal int LastInstances { get; private set; }

	// 后台异步重建：避免整层墨迹重建阻塞 WPF 渲染线程（撤销/清空/擦除事务结束时触发）
	private CancellationTokenSource? _rebuildCts;

	private long _rebuildGeneration;

	// 文档笔迹版本号：每次 StrokesChanged 递增。后台重建用它判断“快照之后文档是否又变过”，
	// 比比较笔迹条数可靠——一条被另一条顶掉时条数不变，但内容已经不同。
	private long _strokesVersion;

	// 按笔墨迹索引映射（与原生 inkStrokes 一一对应，支持单笔增量追加/移除）
	private readonly List<CachedInkStroke> _strokeList = new List<CachedInkStroke>();
	private readonly Dictionary<CachedInkStroke, int> _strokeIndexMap = new Dictionary<CachedInkStroke, int>();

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
		// 引擎选型：WS_INK_DX=0 强制关闭；远程/虚拟机/无硬件自动回退 Draw3；否则自动接管 WSDraw
		if (!WsDrawCanvasHost.ShouldUseWsd())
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
		_inputCallback ??= OnNativeInput;
		SetInputCallback(_inputCallback);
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
		ResetLiveCaches();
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
		SyncStyle(c, c.CanvasViewMatrix, VisualTreeHelper.GetDpi(c));
		_crosshairOn = false;
		// 绘制与橡皮共用同一份几何：实时预览一律由托管 InkBuilder 的渲染节点驱动（wsd_live_set_instances），
		// 原生 LiveInputInner 自画原始点停用（详见 SyncCursorMode 注释）
		_liveEnabledSet = false;
		SetLiveEnabled(false);
		_navigationMode = false;
		SetNavigationMode(false);
		SyncCursorMode(c, VisualTreeHelper.GetDpi(c));
		RebuildInkFull();
		SyncStrokeIndexMap();
		AppLog.Debug("wsdraw", "zoom host activated");
		ActiveChanged?.Invoke(true);
		return true;
	}

	private long _commitsAtActivate;

	private void Deactivate(bool keepEngine = true)
	{
		bool was = _active;
		_active = false;
		SetInputCallback(null);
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
		// 闲置释放大缓存，降低回退托管路径后的工作集占用
		_bgraCache = null;
		_bgraW = _bgraH = 0;
		_bgraDirty = false;
		// 清空按笔索引映射（原生 inkStrokes 在保温期间保留；重激活由 RebuildInkFull 重建）
		_strokeList.Clear();
		_strokeIndexMap.Clear();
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
			// 换绑后重建托管索引映射，与原生笔迹列表保持一致
			SyncStrokeIndexMap();
		}
		DpiScale dpi = VisualTreeHelper.GetDpi(c);
		SyncView(c, dpi);
		SyncScene(c);
		CheckSceneWatchdog(c);
		SyncStyle(c, c.CanvasViewMatrix, dpi);
		SyncCursorMode(c, dpi);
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
		_dxView[0] = (float)(cm.M11 * dx);
		_dxView[1] = (float)(cm.M21 * dx);
		_dxView[2] = (float)(cm.M12 * dy);
		_dxView[3] = (float)(cm.M22 * dy);
		_dxView[4] = (float)(cm.OffsetX * dx);
		_dxView[5] = (float)(cm.OffsetY * dy);
		SetView(_dxView);
		Array.Copy(_dxView, _lastNativeView, 6);
		_ackedNativeVer = ViewVersion;
	}

	private void SyncView(ZoomCanvas c, DpiScale dpi)
	{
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
			float[] nat = _nativeViewBuf;
			GetView(nat);
			if (!SameView(nat, _lastNativeView, 0.01f))
			{
				Matrix dip = new Matrix(nat[0] / dx, nat[2] / dy, nat[1] / dx, nat[3] / dy, nat[4] / dx, nat[5] / dy);
				c.ApplyExternalView(dip);
			}
			Array.Copy(nat, _lastNativeView, 6);
			_ackedNativeVer = nv;
		}
		Matrix cm = c.CanvasViewMatrix;
		_dxView[0] = (float)(cm.M11 * dx);
		_dxView[1] = (float)(cm.M21 * dx);
		_dxView[2] = (float)(cm.M12 * dy);
		_dxView[3] = (float)(cm.M22 * dy);
		_dxView[4] = (float)(cm.OffsetX * dx);
		_dxView[5] = (float)(cm.OffsetY * dy);
		if (!SameView(_dxView, _lastNativeView, 0.01f))
		{
			SetView(_dxView);
			Array.Copy(_dxView, _lastNativeView, 6);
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
		bool imageRefChanged = !ReferenceEquals(img, _sceneImage);
		bool frameVerChanged = frameVer != _sceneFrameVer;
		bool imageChanged = imageRefChanged || frameVerChanged;
		if (ReferenceEquals(page, _scenePage) && ReferenceEquals(img, _sceneImage) && rot == _sceneRotation && paper == _scenePaper && backdrop == _sceneBackdrop && frameVer == _sceneFrameVer)
		{
			return;
		}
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
			// 图片实例换了或同一 WriteableBitmap 原地刷新（frameVer 跳变）都需要重新解码；
			// 上传仍限流：解码缓存就绪时首次必传，之后最多 KBgMinInterval 一次，避免 4K 实况 CopyPixels 风暴。
			if (imageChanged || _bgraCache == null)
			{
				_bgraCache = ToBgra(img, out _bgraW, out _bgraH);
				_bgraDirty = _bgraCache != null;
			}
			if (_bgraCache != null && _bgraW > 0 && _bgraH > 0 && (_bgraDirty || DateTime.UtcNow - _lastBgUpload >= KBgMinInterval))
			{
				SetBackgroundBytes(_bgraCache, _bgraW, _bgraH);
				_bgraDirty = false;
				_lastBgUpload = DateTime.UtcNow;
			}
			if (_bgraCache != null && _bgraW > 0 && _bgraH > 0)
			{
				flags |= 2; // 原生已持有纹理，本帧直接复用（未本帧上传也继续使用旧纹理）
			}
		}
		if (img == null || _bgraCache == null)
		{
			_bgraCache = null;
		}
		BuildPaperQuad(page, _paperQuad);
		BuildImageQuad(page, rot, _imageQuad);
		SetScene(_paperQuad, paper, _imageQuad, flags);
	}

	/// <summary>
	/// 校验原生渲染线程是否真的拿到了当前场景（请求字段对了不代表渲染线程画得出来：停启渲染线程后
	/// RenderCtx 会回到初始态而请求侧脏标记已消耗）。连续不一致就清空宿主场景缓存并重传。
	/// </summary>
	private void CheckSceneWatchdog(ZoomCanvas c)
	{
		// 每 2 帧检查一次，降低每帧开销（恢复检测仍在约 0.6s 内完成）
		if ((_watchdogTick++ & 1) != 0)
		{
			return;
		}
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
		// 4K 背景不常驻全分辨率纹理：最长边超过 2K 时下采样，大幅减少 CopyPixels + 显存占用，
		// 批注预览在 4K 屏上不可感知，低端核显获益显著。
		double scale = 1.0;
		if (src.PixelWidth > KMaxBgDim || src.PixelHeight > KMaxBgDim)
		{
			scale = Math.Min((double)KMaxBgDim / src.PixelWidth, (double)KMaxBgDim / src.PixelHeight);
		}
		if (scale < 1.0)
		{
			b = new TransformedBitmap(b, new ScaleTransform(scale, scale));
		}
		if (b.Format != PixelFormats.Bgra32 && b.Format != PixelFormats.Bgr32)
		{
			b = new FormatConvertedBitmap(b, PixelFormats.Bgra32, null, 0);
		}
		w = b.PixelWidth;
		h = b.PixelHeight;
		int bytes = w * h * 4;
		// 复用缓冲区：实况帧逐帧更新时避免每帧分配数 MB 数组；但若缓存远超当前需求（如 4K→2K 下采样后），
		// 放弃复用并重新分配，避免大缓存长期占用工作集。
		byte[] buf;
		if (_bgraCache != null && _bgraCache.Length == bytes)
		{
			buf = _bgraCache;
		}
		else if (_bgraCache != null && _bgraCache.Length > bytes * 4)
		{
			buf = new byte[bytes]; // 缓存过大（4K 残留），不复用，让旧数组被 GC
		}
		else
		{
			buf = _bgraCache ?? new byte[bytes];
		}
		b.CopyPixels(buf, w * 4, 0);
		return buf;
	}

	private static void BuildPaperQuad(CanvasPage page, float[] q)
	{
		float w = (float)page.Width;
		float h = (float)page.Height;
		q[0] = 0f; q[1] = 0f; q[2] = 0f; q[3] = 0f;
		q[4] = w; q[5] = 0f; q[6] = 1f; q[7] = 0f;
		q[8] = w; q[9] = h; q[10] = 1f; q[11] = 1f;
		q[12] = 0f; q[13] = 0f; q[14] = 0f; q[15] = 0f;
		q[16] = w; q[17] = h; q[18] = 1f; q[19] = 1f;
		q[20] = 0f; q[21] = h; q[22] = 0f; q[23] = 1f;
	}

	private static void BuildImageQuad(CanvasPage page, int rotation, float[] q)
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
		q[0] = (float)x0; q[1] = (float)y0; q[2] = 0f; q[3] = 0f;
		q[4] = (float)x1; q[5] = (float)y1; q[6] = 1f; q[7] = 0f;
		q[8] = (float)x2; q[9] = (float)y2; q[10] = 1f; q[11] = 1f;
		q[12] = (float)x0; q[13] = (float)y0; q[14] = 0f; q[15] = 0f;
		q[16] = (float)x2; q[17] = (float)y2; q[18] = 1f; q[19] = 1f;
		q[20] = (float)x3; q[21] = (float)y3; q[22] = 0f; q[23] = 1f;
	}

	private void SyncStyle(ZoomCanvas c, Matrix cm, DpiScale dpi)
	{
		Color col = c.InkSettings.Color;
		double scale = cm.M11;
		if (scale <= 0.0)
		{
			return;
		}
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
		// 先记版本再做任何判断：即便本次因未激活/擦除事务而提前返回，也要让在飞的后台重建失效，
		// 否则它会用陈旧快照覆盖较新的状态。
		Interlocked.Increment(ref _strokesVersion);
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
				// 单笔追加：每笔独立调用 AppendInkStroke，原生按笔维护偏移，撤销时可单笔移除不重烘焙全层
				int added = 0;
				bool appendFailed = false;
				foreach (Stroke s in e.Added)
				{
					if (s is CachedInkStroke cs)
					{
						_inkFloatCount = 0;
						int n = WsDrawInkBridge.AppendStroke(cs, ref _inkBuffer, ref _inkFloatCount);
						// 只有原生真的追加成功才登记索引：登记了却没进原生，
						// 后续所有索引都会相对原生整体偏移 → 移除落到错误笔或越界空操作。
						if (n > 0)
						{
							if (AppendInkStroke(_inkBuffer, _inkFloatCount))
							{
								_strokeList.Add(cs);
								_strokeIndexMap[cs] = _strokeList.Count - 1;
								added += n;
							}
							else
							{
								appendFailed = true;
							}
						}
					}
				}
				LastInstances += added;
				if (appendFailed)
				{
					// 有笔没进原生：整层重建一次，让原生与文档重新对齐
					RebuildInkFull();
					SyncStrokeIndexMap();
				}
			}
			else if (e.Added.Count == 0 && e.Removed.Count > 0)
			{
				// 单笔移除：按索引降序移除，避免后续索引失效；每笔调用一次 RemoveInkStroke（原生 memmove 紧凑）
				var removedCached = e.Removed.OfType<CachedInkStroke>().ToList();
				var removedSorted = removedCached
					.Select(cs => _strokeIndexMap.TryGetValue(cs, out int idx) ? (idx: idx, cs: cs) : (idx: -1, cs: cs))
					.Where(t => t.idx >= 0)
					.OrderByDescending(t => t.idx)
					.ToList();
				if (removedSorted.Count != removedCached.Count)
				{
					// 索引映射与原生笔迹列表失配（映射里根本没有这笔）：跳过增量删除会让原生墨迹永远留着，
					// 表现为“已清空当前页笔迹”但画面纹丝不动。退回整层重建，绝不能静默吞掉。
					RebuildInkFull();
					SyncStrokeIndexMap();
				}
				else
				{
					foreach (var (idx, cs) in removedSorted)
					{
						RemoveInkStroke(idx);
						_strokeList.RemoveAt(idx);
						_strokeIndexMap.Clear();
						for (int i = 0; i < _strokeList.Count; i++) _strokeIndexMap[_strokeList[i]] = i;
					}
					LastInstances = Math.Max(0, LastInstances - removedSorted.Count);
				}
			}
			else
			{
				RebuildInkFull();
				// 重建后同步托管索引映射与原生笔迹列表
				SyncStrokeIndexMap();
			}
			StrokeSyncCount++;
		}
		catch (Exception ex)
		{
			LastError = ex.Message;
		}
	}

	private void SyncStrokeIndexMap()
	{
		_strokeList.Clear();
		_strokeIndexMap.Clear();
		AnnotationDocument? doc = _doc ?? _canvas?.AnnotationDocument;
		if (doc != null)
		{
			int i = 0;
			foreach (Stroke s in doc.Strokes)
			{
				if (s is CachedInkStroke cs)
				{
					_strokeList.Add(cs);
					_strokeIndexMap[cs] = i++;
				}
			}
		}
	}

	internal void RebuildInkFull()
	{
		ZoomCanvas? c = _canvas;
		if (c == null)
		{
			return;
		}

		// 取消上一次尚未完成的重建，避免旧结果覆盖新结果；仅最新一代会真正上传
		_rebuildCts?.Cancel();
		_rebuildCts = new CancellationTokenSource();
		var cts = _rebuildCts;
		long generation = Interlocked.Increment(ref _rebuildGeneration);
		System.Diagnostics.Stopwatch rw = System.Diagnostics.Stopwatch.StartNew();

		// 在后台线程快照笔迹并生成实例，避免 O(笔迹数) 的 C# 遍历阻塞 WPF 渲染线程
		Task.Run(() =>
		{
			// 快照前的文档版本号：上传前若版本已变（期间又发生过增删），说明本次快照已过期，
			// 必须回退同步全量重建，绝不能用陈旧快照覆盖较新的状态。
			long snapshotVersion = Interlocked.Read(ref _strokesVersion);
			bool aborted = false;
			AnnotationDocument? doc = _doc ?? c.AnnotationDocument;

			float[] localBuf = _inkBuffer.Length > 0 ? new float[_inkBuffer.Length] : new float[4096];
			int localCount = 0;
			int n = 0;
			// 每笔的 float 数（供原生按笔维护偏移，与 AppendInkStroke/RemoveInkStroke 一致）
			List<int> strokeFloats = new List<int>();
			if (doc != null)
			{
				try
				{
					foreach (Stroke s in doc.Strokes)
					{
						if (cts.Token.IsCancellationRequested) return;
						if (s is CachedInkStroke cs)
						{
							int before = localCount;
							n += WsDrawInkBridge.AppendStroke(cs, ref localBuf, ref localCount);
							strokeFloats.Add(localCount - before);
						}
					}
				}
				catch
				{
					// 笔迹集合并发改动导致枚举失败：不能就此丢弃（否则原生墨迹停在旧状态，
					// 且 _erasePending 已被消费，没人会再触发重建）。标记中止，稍后回退同步全量重建。
					aborted = true;
				}
			}
			if (cts.Token.IsCancellationRequested) return;

			// UI 线程上传：串行化，避免与并发的 AppendInk 交错
			try
			{
				c.Dispatcher.InvokeAsync(() =>
				{
					if (cts.Token.IsCancellationRequested || generation != _rebuildGeneration) return;

					// 并发安全：快照期间文档又变过（或后台枚举失败），回退到同步全量重建，绝不丢笔
					if (aborted || Interlocked.Read(ref _strokesVersion) != snapshotVersion)
					{
						RebuildInkFullSync();
						SyncStrokeIndexMap();
						return;
					}

					_inkBuffer = localBuf;
					_inkFloatCount = localCount;
					LastInstances = n;
					if (n > 0)
					{
						SetInkStrokes(_inkBuffer, localCount, strokeFloats.ToArray(), strokeFloats.Count);
					}
					else
					{
						ClearInk();
					}
					// 关键：原生已按文档整层重建，托管按笔索引必须同步对齐。
					// 擦除事务期间 OnStrokesChanged 提前返回、完全不更新索引，全靠这里补上；
					// 漏掉会导致后续增量 RemoveInkStroke 用陈旧索引 → 越界空操作 → “已清空”但笔迹不消失。
					SyncStrokeIndexMap();
					LastRebuildMs = rw.Elapsed.TotalMilliseconds;
				}, DispatcherPriority.Render);
			}
			catch (Exception)
			{
			}
		}, cts.Token);
	}

	/// <summary>同步全量重建（后台重建并发失败时的回退，或初次激活等非并发场景）。</summary>
	private void RebuildInkFullSync()
	{
		ZoomCanvas? c = _canvas;
		if (c == null) return;
		System.Diagnostics.Stopwatch rw = System.Diagnostics.Stopwatch.StartNew();
		_inkFloatCount = 0;
		int n = 0;
		List<int> strokeFloats = new List<int>();
		AnnotationDocument? doc = _doc ?? c.AnnotationDocument;
		if (doc != null)
		{
			foreach (Stroke s in doc.Strokes)
			{
				if (s is CachedInkStroke cs)
				{
					int before = _inkFloatCount;
					n += WsDrawInkBridge.AppendStroke(cs, ref _inkBuffer, ref _inkFloatCount);
					strokeFloats.Add(_inkFloatCount - before);
				}
			}
		}
		if (n > 0) SetInkStrokes(_inkBuffer, _inkFloatCount, strokeFloats.ToArray(), strokeFloats.Count);
		else ClearInk();
		rw.Stop();
		LastInstances = n;
		LastRebuildMs = rw.Elapsed.TotalMilliseconds;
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

	private void SyncCursorMode(ZoomCanvas c, DpiScale dpi)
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
			th = (float)(palm.TriggerThresholdDip * dpi.DpiScaleX);
		}
		if (Math.Abs(th - _lastPalmThreshold) > 0.5f)
		{
			_lastPalmThreshold = th;
			SetPalmThreshold(th);
		}
		float hoverR = eraser ? (float)(24.0 * dpi.DpiScaleX) : 0f;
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

	private void OnNativeInput(IntPtr user)
	{
		if (!_active || _canvas == null || _inNativeCallback)
		{
			return;
		}
		try
		{
			_inNativeCallback = true;
			// 原生子窗口 UI 线程：立即排空输入并处理，消除等待下一次 WPF Rendering 的一帧延迟。
			_events.Clear();
			PollInput(_events);
			for (int i = 0; i < _events.Count; i++)
			{
				ProcessEvent(_events[i]);
			}
		}
		catch (Exception ex)
		{
			LastError = ex.Message;
			AppLog.Error("wsdraw", "native input callback: " + ex.Message);
		}
		finally
		{
			_inNativeCallback = false;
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
		ResetLiveCaches();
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
		Span<InkSample> one = stackalloc InkSample[1];
		one[0] = new InkSample(p, screen, e.TimeMs, pressure);
		_builder.Append(one);
		_lastEventTime = e.TimeMs;
		PushLive(-1, e.TimeMs);
	}

	private void ResetLiveCaches()
	{
		_stableNodes.Clear();
		_stableFloatCount = 0;
		_liveFloatCount = 0;
		_stableCount = 0;
	}

	private void PushLive(int pane, double sampleMs)
	{
		if (_builder == null)
		{
			return;
		}
		_liveNodes.Clear();
		_builder.CopyRenderedNodes(_liveNodes);
		int stable = _builder.RenderedStableCount;
		if (stable < _stableCount)
		{
			ResetLiveCaches();
		}
		int prevStable = _stableCount;
		int oldStableFloats = _stableFloatCount;
		if (stable > _stableCount)
		{
			// 稳定前缀扩展：只把新增稳定节点补进缓存（稳定节点一经确定不再改变），
			// 实例侧只追加新产生的段 [max(0, 旧稳定数-1), 新稳定数)（含跨边界段）。
			_stableNodes.Capacity = Math.Max(_stableNodes.Capacity, stable);
			for (int i = _stableCount; i < stable; i++)
			{
				_stableNodes.Add(_liveNodes[i]);
			}
			int from = prevStable > 0 ? prevStable - 1 : 0;
			WsDrawInkBridge.AppendRange(_stableNodes, from, stable, _builder.Settings.Color, ref _stableFloats, ref _stableFloatCount);
			_stableCount = stable;
			if (_stableFloatCount > oldStableFloats)
			{
				// 稳定前缀在实时层中的前缀同步扩展（旧前缀内容不变）
				int need = _stableFloatCount;
				if (_liveFloats.Length < need)
				{
					int cap = _liveFloats.Length < 64 ? 64 : _liveFloats.Length;
					while (cap < need)
					{
						cap *= 2;
					}
					float[] next = new float[cap];
					Array.Copy(_liveFloats, next, oldStableFloats);
					_liveFloats = next;
				}
				Array.Copy(_stableFloats, oldStableFloats, _liveFloats, oldStableFloats, _stableFloatCount - oldStableFloats);
			}
		}
		_liveFloatCount = _stableFloatCount;
		if (stable < _liveNodes.Count)
		{
			WsDrawInkBridge.AppendRange(_liveNodes, stable, _liveNodes.Count, _builder.Settings.Color, ref _liveFloats, ref _liveFloatCount);
		}
		int firstChanged = Math.Max(0, Math.Min(prevStable, stable) - 1);
		UpdateLiveInstances(pane, _liveFloats, _liveFloatCount / WsDrawInkBridge.FloatsPerInstance, firstChanged, sampleMs);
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
