using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Exhibit.App.Annotations;
using Exhibit.Core;

namespace Exhibit.App.Canvas.Dx;

/// <summary>
/// WSDraw 绘制引擎（D3D11 独立画布后端，WSDraw 0.3.0-dev）的托管宿主。
/// 通过 HwndHost 承载原生子窗口，渲染与输入都在原生侧完成，不经过 WPF 合成器。
/// draw3 版默认走 InkDraw3Layer；本旧 DX 覆盖层仅在显式设置环境变量 WS_INK_DX=1 且硬件适配器可用时接管，否则回退托管墨迹层。
/// </summary>
internal class WsDrawCanvasHost : HwndHost
{
	internal const string Dll = "WSDrawDx.dll";

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern IntPtr wsd_engine_name();

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern IntPtr wsd_engine_version();

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern uint wsd_last_error();

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern int wsd_available();

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern IntPtr wsd_create(IntPtr parent, int x, int y, int w, int h);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_destroy(IntPtr canvas);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern int wsd_start(IntPtr canvas);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_stop(IntPtr canvas);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern int wsd_status(IntPtr canvas);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern int wsd_set_background(IntPtr canvas, IntPtr bgra, int width, int height);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_set_view(IntPtr canvas, float[] m6);

	/// <summary>同步原生手势/滚轮缩放上下限（客户区物理像素/页面像素）。</summary>
	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_set_view_limits(IntPtr canvas, float minScale, float maxScale);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_set_clear_color(IntPtr canvas, uint argb);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern int wsd_stats(IntPtr canvas, double[] output, int count);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern int wsd_set_ink(IntPtr canvas, IntPtr instances, int count);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern int wsd_append_ink(IntPtr canvas, IntPtr instances, int count);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_clear_ink(IntPtr canvas);

	/// <summary>按笔设置全部墨迹：strokeFloatCounts 为每笔的 float 数（实例数×14），用于维护笔迹偏移以支持单笔移除。</summary>
	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_ink_set_strokes(IntPtr canvas, IntPtr instances, int floatCount, [In] int[] strokeFloatCounts, int strokeCount);

	/// <summary>追加单笔墨迹（floatCount 为该笔的 float 数）。</summary>
	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_ink_append_stroke(IntPtr canvas, IntPtr instances, int floatCount);

	/// <summary>按索引移除单笔墨迹并紧凑后续实例（撤销/擦除增量）。</summary>
	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_ink_remove_stroke(IntPtr canvas, int index);

	/// <summary>查询适配器能力：out[0]=是否硬件，out[1]=专用显存MB，out[2]=专用系统内存MB，out[3]=共享系统内存MB。</summary>
	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_get_caps(IntPtr canvas, double[] output, int count);

	/// <summary>查询首选硬件适配器能力（无需画布句柄）：out[0]=是否硬件 out[1]=专用显存MB out[2]=专用系统内存MB out[3]=共享系统内存MB out[4]=是否强制WARP。</summary>
	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern int wsd_adapter_info(double[] output, int count);

	/// <summary>强制 WARP（自检模拟无硬件路径用；生产勿调）。</summary>
	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_force_warp(int on);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_request_capture(IntPtr canvas);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern int wsd_take_capture(IntPtr canvas, IntPtr output, int width, int height, int timeoutMs);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_set_vsync(IntPtr canvas, int on);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_reset_stats(IntPtr canvas);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern int wsd_poll_input(IntPtr canvas, float[] output, int maxEvents);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern int wsd_input_pending(IntPtr canvas);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern int wsd_input_stats(IntPtr canvas, double[] output, int count);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern int wsd_client_origin(IntPtr canvas, int[] output);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_set_live_style(IntPtr canvas, float r, float g, float b, float a, float radiusPage);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_set_live_enable(IntPtr canvas, int on);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_set_navigation_mode(IntPtr canvas, int on);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_live_set_instances(IntPtr canvas, int pane, float[]? instances, int count);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_live_update_instances(IntPtr canvas, int pane, IntPtr instances, int totalCount, int firstChanged, double sampleMs);

	[UnmanagedFunctionPointer(CallingConvention.StdCall)]
	internal delegate void NativeInputCallback(IntPtr user);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_set_input_callback(IntPtr canvas, NativeInputCallback? callback, IntPtr user);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_live_clear(IntPtr canvas);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern int wsd_live_stats(IntPtr canvas, double[] output, int count);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern int wsd_live_trace(IntPtr canvas, float[] output, int maxSamples);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern int wsd_live_input_trace(IntPtr canvas, float[] output, int maxEvents);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern int wsd_get_view(IntPtr canvas, float[] output);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern ulong wsd_view_version(IntPtr canvas);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern int wsd_gesture_stats(IntPtr canvas, double[] output, int count);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_set_scene(IntPtr canvas, float[] paperQuad, uint paperArgb, float[] imageQuad, int flags);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern int wsd_scene_state(IntPtr canvas, double[] output, int count);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_sim_event(IntPtr canvas, int type, int kind, uint pointerId, int flags, float x, float y, float pressure);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_set_palm_threshold(IntPtr canvas, float px);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_set_eraser_cursor(IntPtr canvas, int pane, float x, float y, float radius);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_set_crosshair(IntPtr canvas, int on);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_set_eraser_hover(IntPtr canvas, float radiusPx);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_simulate_device_lost(IntPtr canvas);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern int wsd_device_lost(IntPtr canvas);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern int wsd_render_offscreen(IntPtr canvas, int w, int h, float[] view6, int flags, uint paperArgb,
		float[]? paperQuad, float[]? imageQuad, IntPtr bgBgra, int bgW, int bgH,
		IntPtr inkInst, int inkCount, IntPtr outBgra, int timeoutMs);

	private IntPtr _canvas;

	// 复用缓冲：避免每次轮询输入/取客户区原点都分配新数组
	private readonly float[] _pollBuffer = new float[256 * WsDrawInputEvent.FloatsPerEvent];

	private readonly int[] _originBuffer = new int[2];

	public bool IsStarted { get; private set; }

	public bool Failed { get; private set; }

	/// <summary>WSDraw 引擎选型：0=强制关闭（走 Draw3/托管层），1=强制开启（需硬件可用），未设置/auto=按硬件能力自动判定。</summary>
	public static bool IsExperimentEnabled => WsDrawEnginePolicy.ShouldUseWsd();

	/// <summary>引擎选型决策入口（自动/显式开关）。</summary>
	public static bool ShouldUseWsd() => WsDrawEnginePolicy.ShouldUseWsd();

	/// <summary>是否强制回退托管路径（WS_INK_DX=0 或硬件不可用/慢机自动回退时为真）。</summary>
	public static bool IsExperimentForcedOff
	{
		get
		{
			string? v = Environment.GetEnvironmentVariable("WS_INK_DX");
			return string.Equals(v, "0", StringComparison.OrdinalIgnoreCase);
		}
	}

	/// <summary>本会话是否已判定应回退托管路径（供 ZoomCanvas 查询，避免重复探测）。</summary>
	public static bool ShouldFallbackToDraw3 => WsDrawEnginePolicy.ShouldFallback();

	/// <summary>当前选定的引擎名称（用于日志与自检）。</summary>
	public static string SelectedEngineName => WsDrawEnginePolicy.SelectedEngineName;

	/// <summary>强制 WARP（自检模拟无硬件路径用）；调用后清空选型缓存。生产勿调。</summary>
	public static void ForceWarp(bool on)
	{
		wsd_force_warp(on ? 1 : 0);
		WsDrawEnginePolicy.Reset();
	}

	public static bool IsHardwareAvailable
	{
		get
		{
			try
			{
				return wsd_available() == 1;
			}
			catch (Exception)
			{
				return false;
			}
		}
	}

	public static string EngineName
	{
		get
		{
			try
			{
				return Marshal.PtrToStringAnsi(wsd_engine_name()) ?? "WSDraw";
			}
			catch (Exception)
			{
				return "WSDraw";
			}
		}
	}

	public static string EngineVersion
	{
		get
		{
			try
			{
				return Marshal.PtrToStringAnsi(wsd_engine_version()) ?? "";
			}
			catch (Exception)
			{
				return "";
			}
		}
	}

	protected override HandleRef BuildWindowCore(HandleRef hwndParent)
	{
		_canvas = wsd_create(hwndParent.Handle, 0, 0, 640, 480);
		if (_canvas == IntPtr.Zero)
		{
			throw new InvalidOperationException("wsd_create 失败，Win32 错误码 " + wsd_last_error());
		}
		return new HandleRef(this, _canvas);
	}

	protected override void DestroyWindowCore(HandleRef hwnd)
	{
		if (_canvas != IntPtr.Zero)
		{
			wsd_destroy(_canvas);
			_canvas = IntPtr.Zero;
		}
		IsStarted = false;
	}

	public bool Start()
	{
		if (_canvas == IntPtr.Zero)
		{
			return false;
		}
		IsStarted = wsd_start(_canvas) == 1;
		return IsStarted;
	}

	public void Stop()
	{
		if (_canvas != IntPtr.Zero && IsStarted)
		{
			wsd_stop(_canvas);
			IsStarted = false;
		}
	}

	/// <summary>等待渲染线程就绪；返回 -1 失败 / 0 超时 / 1 就绪。</summary>
	public int WaitReady(int timeoutMs)
	{
		Stopwatch watch = Stopwatch.StartNew();
		while (_canvas != IntPtr.Zero && watch.ElapsedMilliseconds <= timeoutMs)
		{
			int status = wsd_status(_canvas);
			if (status != 0)
			{
				Failed = status < 0;
				return status;
			}
			Thread.Sleep(15);
		}
		return 0;
	}

	public int Status => _canvas == IntPtr.Zero ? -1 : wsd_status(_canvas);

	/// <summary>上传背景位图（BGRA32，对应页面原始像素尺寸）。</summary>
	public bool SetBackground(uint[] bgra, int width, int height)
	{
		if (_canvas == IntPtr.Zero || bgra == null || bgra.Length < width * height)
		{
			return false;
		}
		GCHandle pin = GCHandle.Alloc(bgra, GCHandleType.Pinned);
		try
		{
			return wsd_set_background(_canvas, pin.AddrOfPinnedObject(), width, height) == 1;
		}
		finally
		{
			pin.Free();
		}
	}

	/// <summary>上传背景位图（BGRA32 字节数组）。</summary>
	public bool SetBackgroundBytes(byte[] bgra, int width, int height)
	{
		if (_canvas == IntPtr.Zero || bgra == null || bgra.Length < width * height * 4)
		{
			return false;
		}
		GCHandle pin = GCHandle.Alloc(bgra, GCHandleType.Pinned);
		try
		{
			return wsd_set_background(_canvas, pin.AddrOfPinnedObject(), width, height) == 1;
		}
		finally
		{
			pin.Free();
		}
	}

	/// <summary>场景模式（单页集成）：纸面/图片四边形各 24 float（6 顶点 × x,y,u,v，页面坐标）；flags 0 关闭场景模式。</summary>
	public void SetScene(float[]? paperQuad, uint paperArgb, float[]? imageQuad, int flags)
	{
		if (_canvas != IntPtr.Zero)
		{
			wsd_set_scene(_canvas, paperQuad, paperArgb, imageQuad, flags);
		}
	}

	/// <summary>设置页面像素到窗口像素的仿射变换 [m00 m01 m10 m11 tx ty]。</summary>
	public void SetView(float[] m6)
	{
		if (_canvas != IntPtr.Zero && m6 != null && m6.Length >= 6)
		{
			wsd_set_view(_canvas, m6);
		}
	}

	public void SetClearColor(uint argb)
	{
		if (_canvas != IntPtr.Zero)
		{
			wsd_set_clear_color(_canvas, argb);
		}
	}

	/// <summary>读取统计：fps, avgMs, maxGapMs, frames, width, height, hardware, inkInstances, inkVersion, inkUploadMs。</summary>
	public double[] GetStats()
	{
		double[] output = new double[10];
		if (_canvas != IntPtr.Zero)
		{
			wsd_stats(_canvas, output, output.Length);
		}
		return output;
	}

	/// <summary>整层替换已提交墨迹（胶囊实例，每实例 14 float，floatCount = 实例数 * 14）。</summary>
	public bool SetInk(float[] instances, int floatCount)
	{
		if (_canvas == IntPtr.Zero)
		{
			return false;
		}
		if (floatCount <= 0)
		{
			wsd_clear_ink(_canvas);
			return true;
		}
		if (instances == null)
		{
			return false;
		}
		if (floatCount > instances.Length)
		{
			floatCount = instances.Length;
		}
		unsafe
		{
			fixed (float* p = instances)
			{
				return wsd_set_ink(_canvas, (IntPtr)p, floatCount / WsDrawInkBridge.FloatsPerInstance) == 1;
			}
		}
	}

	/// <summary>追加已提交墨迹（新落笔的一笔）。</summary>
	public bool AppendInk(float[] instances, int floatCount)
	{
		if (_canvas == IntPtr.Zero)
		{
			return false;
		}
		if (floatCount <= 0)
		{
			return true;
		}
		if (instances == null)
		{
			return false;
		}
		if (floatCount > instances.Length)
		{
			floatCount = instances.Length;
		}
		unsafe
		{
			fixed (float* p = instances)
			{
				return wsd_append_ink(_canvas, (IntPtr)p, floatCount / WsDrawInkBridge.FloatsPerInstance) == 1;
			}
		}
	}

	public void ClearInk()
	{
		if (_canvas != IntPtr.Zero)
		{
			wsd_clear_ink(_canvas);
		}
	}

	/// <summary>按笔设置全部墨迹（每实例 14 float，strokeFloatCounts 为每笔 float 数）。</summary>
	public bool SetInkStrokes(float[] instances, int floatCount, int[] strokeFloatCounts, int strokeCount)
	{
		if (_canvas == IntPtr.Zero || instances == null || floatCount <= 0)
		{
			return false;
		}
		if (floatCount > instances.Length) floatCount = instances.Length;
		floatCount = (floatCount / WsDrawInkBridge.FloatsPerInstance) * WsDrawInkBridge.FloatsPerInstance;
		if (floatCount <= 0) return false;
		if (strokeFloatCounts == null || strokeCount <= 0)
		{
			return false;
		}
		unsafe
		{
			fixed (float* p = instances)
			{
				wsd_ink_set_strokes(_canvas, (IntPtr)p, floatCount, strokeFloatCounts, strokeCount);
			}
		}
		return true;
	}

	/// <summary>追加单笔墨迹（每实例 14 float）。</summary>
	public bool AppendInkStroke(float[] instances, int floatCount)
	{
		if (_canvas == IntPtr.Zero || instances == null || floatCount <= 0)
		{
			return false;
		}
		if (floatCount > instances.Length) floatCount = instances.Length;
		unsafe
		{
			fixed (float* p = instances)
			{
				wsd_ink_append_stroke(_canvas, (IntPtr)p, floatCount);
			}
		}
		return true;
	}

	/// <summary>按索引移除单笔墨迹并紧凑后续实例（撤销/擦除增量）。</summary>
	public void RemoveInkStroke(int index)
	{
		if (_canvas != IntPtr.Zero && index >= 0)
		{
			wsd_ink_remove_stroke(_canvas, index);
		}
	}

	/// <summary>查询适配器能力，out[0]=是否硬件，out[1]=专用显存MB，out[2]=专用系统内存MB，out[3]=共享系统内存MB。</summary>
	public bool GetCaps(double[] output)
	{
		if (_canvas == IntPtr.Zero || output == null || output.Length < 4) return false;
		wsd_get_caps(_canvas, output, output.Length);
		return true;
	}

	/// <summary>请求渲染线程回读下一帧（用于自检逐像素比对）。</summary>
	public void RequestCapture()
	{
		if (_canvas != IntPtr.Zero)
		{
			wsd_request_capture(_canvas);
		}
	}

	/// <summary>原生子窗口句柄（HWND）。</summary>
	internal IntPtr CanvasHandle => _canvas;

	/// <summary>掌托接触尺寸阈值（物理像素，0 关闭判定）。触摸接触尺寸超过阈值时原生不再画墨/进手势，事件带 IsPalm 标志。</summary>
	public void SetPalmThreshold(float px)
	{
		if (_canvas != IntPtr.Zero)
		{
			wsd_set_palm_threshold(_canvas, px);
		}
	}

	/// <summary>橡皮光标环：pane=-1 单页 / >=0 窗格；radiusPx<=0 隐藏；坐标为客户区物理像素。</summary>
	public void SetEraserCursor(int pane, float x, float y, float radiusPx)
	{
		if (_canvas != IntPtr.Zero)
		{
			wsd_set_eraser_cursor(_canvas, pane, x, y, radiusPx);
		}
	}

	public void SetCrosshair(bool on)
	{
		if (_canvas != IntPtr.Zero)
		{
			wsd_set_crosshair(_canvas, on ? 1 : 0);
		}
	}

	/// <summary>移动导航模式：单指针拖动直接平移视图，双指与滚轮沿用原生手势。</summary>
	public void SetNavigationMode(bool on)
	{
		if (_canvas != IntPtr.Zero)
		{
			wsd_set_navigation_mode(_canvas, on ? 1 : 0);
		}
	}

	/// <summary>橡皮悬停环半径（物理像素；&lt;=0 关闭）。开启后原生在鼠标移动/笔悬停时自动跟随绘制圆环。</summary>
	public void SetEraserHover(float radiusPx)
	{
		if (_canvas != IntPtr.Zero)
		{
			wsd_set_eraser_hover(_canvas, radiusPx);
		}
	}

	/// <summary>自检专用：模拟显卡设备丢失（渲染线程退出并置失败态）。</summary>
	internal void SimulateDeviceLost()
	{
		if (_canvas != IntPtr.Zero)
		{
			wsd_simulate_device_lost(_canvas);
		}
	}

	public bool IsDeviceLost => _canvas != IntPtr.Zero && wsd_device_lost(_canvas) != 0;

	/// <summary>
	/// 离屏渲染（引擎直出位图）：白底 + 可选纸面/图片/墨迹实例，按 view6（页面→目标图像素）渲染到 w×h BGRA32。
	/// 阻塞等待渲染线程处理（超时返回 false）。
	/// </summary>
	public bool RenderOffscreen(int w, int h, float[] view6, int flags, uint paperArgb,
		float[]? paperQuad, float[]? imageQuad, byte[]? bgBgra, int bgW, int bgH,
		float[]? inkInstances, int inkFloatCount, byte[] output, int timeoutMs)
	{
		if (_canvas == IntPtr.Zero || output == null || output.Length < w * h * 4)
		{
			return false;
		}
		GCHandle gBg = default;
		GCHandle gInk = default;
		GCHandle gOut = GCHandle.Alloc(output, GCHandleType.Pinned);
		try
		{
			IntPtr pBg = IntPtr.Zero;
			if (bgBgra != null && bgW > 0 && bgH > 0)
			{
				gBg = GCHandle.Alloc(bgBgra, GCHandleType.Pinned);
				pBg = gBg.AddrOfPinnedObject();
			}
			IntPtr pInk = IntPtr.Zero;
			int inst = inkFloatCount / WsDrawInkBridge.FloatsPerInstance;
			if (inkInstances != null && inst > 0)
			{
				gInk = GCHandle.Alloc(inkInstances, GCHandleType.Pinned);
				pInk = gInk.AddrOfPinnedObject();
			}
			return wsd_render_offscreen(_canvas, w, h, view6, flags, paperArgb, paperQuad, imageQuad, pBg, bgW, bgH, pInk, inst, gOut.AddrOfPinnedObject(), timeoutMs) == 1;
		}
		finally
		{
			gOut.Free();
			if (gBg.IsAllocated)
			{
				gBg.Free();
			}
			if (gInk.IsAllocated)
			{
				gInk.Free();
			}
		}
	}

	/// <summary>取走原生输入队列里的所有事件，追加到 output，返回取到的事件数。</summary>
	public int PollInput(List<WsDrawInputEvent> output)
	{
		if (_canvas == IntPtr.Zero)
		{
			return 0;
		}
		const int batch = 256;
		float[] buffer = _pollBuffer;
		int total = 0;
		while (true)
		{
			int n = wsd_poll_input(_canvas, buffer, batch);
			if (n <= 0)
			{
				break;
			}
			for (int i = 0; i < n; i++)
			{
				output.Add(new WsDrawInputEvent(buffer, i));
			}
			total += n;
			if (n < batch)
			{
				break;
			}
		}
		return total;
	}

	public int InputPending()
	{
		return _canvas == IntPtr.Zero ? 0 : wsd_input_pending(_canvas);
	}

	/// <summary>输入统计：down, move, up, cancel, history, mouse, touch, pen, dropped, pending。</summary>
	public double[] GetInputStats()
	{
		double[] output = new double[10];
		if (_canvas != IntPtr.Zero)
		{
			wsd_input_stats(_canvas, output, output.Length);
		}
		return output;
	}

	/// <summary>子窗口客户区原点在屏幕上的物理像素坐标。</summary>
	public bool TryGetClientOrigin(out int screenX, out int screenY)
	{
		screenX = 0;
		screenY = 0;
		int[] output = _originBuffer;
		if (_canvas == IntPtr.Zero || wsd_client_origin(_canvas, output) != 1)
		{
			return false;
		}
		screenX = output[0];
		screenY = output[1];
		return true;
	}

	/// <summary>启用原生实时层并设置画笔：颜色未预乘 0..1，半径单位页面像素。</summary>
	/// <summary>同步原生手势/滚轮缩放上下限（客户区物理像素/页面像素）。</summary>
	public void SetViewLimits(float minScale, float maxScale)
	{
		if (_canvas != IntPtr.Zero)
		{
			wsd_set_view_limits(_canvas, minScale, maxScale);
		}
	}

	/// <summary>实时层落墨开关；橡皮等非落墨工具下必须关闭并清空残留实时笔迹。</summary>
	public void SetLiveEnabled(bool on)
	{
		if (_canvas != IntPtr.Zero)
		{
			wsd_set_live_enable(_canvas, on ? 1 : 0);
		}
	}

	public void SetLiveStyle(float r, float g, float b, float a, float radiusPage)
	{
		if (_canvas != IntPtr.Zero)
		{
			wsd_set_live_style(_canvas, r, g, b, a, radiusPage);
		}
	}

	/// <summary>托管驱动的实时层（软笔变半径）：用胶囊实例整体替换实时层，pane 为窗格索引。</summary>
	public void SetLiveInstances(int pane, float[] data, int floatCount)
	{
		if (_canvas != IntPtr.Zero)
		{
			wsd_live_set_instances(_canvas, pane, floatCount > 0 ? data : null, floatCount / WsDrawInkBridge.FloatsPerInstance);
		}
	}

	/// <summary>托管侧提交完工笔迹后清理实时层。</summary>
	public void ClearLive()
	{
		if (_canvas != IntPtr.Zero)
		{
			wsd_live_clear(_canvas);
		}
	}

	/// <summary>
	/// 实时层尾段增量更新：只把 [firstChanged, totalCount) 的实例传给原生（旧前缀保留，GPU 尾段上传 + 脏矩形重绘）。
	/// data 为完整实例列表（totalCount*14 float）；sampleMs 用原生输入时间轴，令延迟统计覆盖完整链路。
	/// </summary>
	public void UpdateLiveInstances(int pane, List<float> data, int totalCount, int firstChanged, double sampleMs)
	{
		if (_canvas == IntPtr.Zero || data == null || totalCount <= 0)
		{
			return;
		}
		Span<float> span = CollectionsMarshal.AsSpan(data);
		unsafe
		{
			fixed (float* p = span)
			{
				wsd_live_update_instances(_canvas, pane, (IntPtr)p, totalCount, firstChanged, sampleMs);
			}
		}
	}

	/// <summary>实时层尾段增量更新（数组缓冲版，避免 List 包装）。</summary>
	public void UpdateLiveInstances(int pane, float[] data, int totalCount, int firstChanged, double sampleMs)
	{
		if (_canvas == IntPtr.Zero || data == null || totalCount <= 0)
		{
			return;
		}
		unsafe
		{
			fixed (float* p = data)
			{
				wsd_live_update_instances(_canvas, pane, (IntPtr)p, totalCount, firstChanged, sampleMs);
			}
		}
	}

	/// <summary>注册原生输入通知回调（原生子窗口 UI 线程同步调用；传 null 解除）。</summary>
	internal void SetInputCallback(NativeInputCallback? callback)
	{
		if (_canvas != IntPtr.Zero)
		{
			wsd_set_input_callback(_canvas, callback, IntPtr.Zero);
		}
	}

	/// <summary>
	/// 场景状态：out[0..4]=请求侧 sceneMode/sceneFlags/paperArgb/bgW/bgH；
	/// out[5..8]=渲染线程实际生效的 sceneMode/sceneFlags/bgW/bgH。返回 false 表示未就绪。
	/// </summary>
	public bool GetSceneState(double[] output)
	{
		return _canvas != IntPtr.Zero && output.Length >= 9 && wsd_scene_state(_canvas, output, output.Length) != 0;
	}

	/// <summary>取走实时层每帧跟踪样本（4 float/帧：latArr, latSample, frameGap, liveInstances）。</summary>
	public int TakeLiveTrace(float[] output)
	{
		return _canvas == IntPtr.Zero ? 0 : wsd_live_trace(_canvas, output, output.Length / 4);
	}

	public int TakeLiveInputTrace(float[] output)
	{
		return _canvas == IntPtr.Zero ? 0 : wsd_live_input_trace(_canvas, output, output.Length / 6);
	}

	/// <summary>读取原生当前视图矩阵（两指手势会直接在原生侧修改它），写入调用方缓冲（长度至少 6）。</summary>
	public bool GetView(float[] output)
	{
		if (output == null || output.Length < 6)
		{
			return false;
		}
		if (_canvas == IntPtr.Zero || wsd_get_view(_canvas, output) != 1)
		{
			output[0] = 1f;
			output[1] = 0f;
			output[2] = 0f;
			output[3] = 1f;
			output[4] = 0f;
			output[5] = 0f;
			return false;
		}
		return true;
	}

	/// <summary>读取原生当前视图矩阵（新数组，测试/自检用）。</summary>
	public float[] GetView()
	{
		float[] output = new float[6];
		GetView(output);
		return output;
	}

	public ulong ViewVersion
	{
		get
		{
			return _canvas == IntPtr.Zero ? 0UL : wsd_view_version(_canvas);
		}
	}

	/// <summary>自检专用：绕过系统消息直接向原生输入/实时层/手势状态机送一条事件（x,y 为客户区像素）。</summary>
	internal void SimEvent(int type, int kind, uint pointerId, int flags, float x, float y, float pressure)
	{
		if (_canvas != IntPtr.Zero)
		{
			wsd_sim_event(_canvas, type, kind, pointerId, flags, x, y, pressure);
		}
	}

	public WsDrawGestureStats GetGestureStats()
	{
		double[] output = new double[8];
		if (_canvas != IntPtr.Zero)
		{
			wsd_gesture_stats(_canvas, output, output.Length);
		}
		return new WsDrawGestureStats(output);
	}

	public WsDrawLiveStats GetLiveStats()
	{
		double[] output = new double[10];
		if (_canvas != IntPtr.Zero)
		{
			wsd_live_stats(_canvas, output, output.Length);
		}
		return new WsDrawLiveStats(output);
	}

	/// <summary>开关垂直同步；自检测真实帧耗时时关闭（Present(0,0)）。</summary>
	public void SetVsync(bool on)
	{
		if (_canvas != IntPtr.Zero)
		{
			wsd_set_vsync(_canvas, on ? 1 : 0);
		}
	}

	/// <summary>复位帧率统计窗口（下一段 120 帧重新统计）。</summary>
	public void ResetStats()
	{
		if (_canvas != IntPtr.Zero)
		{
			wsd_reset_stats(_canvas);
		}
	}

	public bool TakeCapture(byte[] bgra, int width, int height, int timeoutMs)
	{
		if (_canvas == IntPtr.Zero || bgra == null || bgra.Length < width * height * 4)
		{
			return false;
		}
		GCHandle pin = GCHandle.Alloc(bgra, GCHandleType.Pinned);
		try
		{
			return wsd_take_capture(_canvas, pin.AddrOfPinnedObject(), width, height, timeoutMs) == 1;
		}
		finally
		{
			pin.Free();
		}
	}
}

/// <summary>
/// WSDraw 引擎选型策略。默认不再强制要求 WS_INK_DX=1：有可用硬件适配器且非远程/虚拟机场景时自动接管，
/// 否则回退 Draw3/托管墨迹层。显式环境变量 WS_INK_DX=0/1 可覆盖自动判定。
/// </summary>
internal static class WsDrawEnginePolicy
{
	private const int SM_REMOTESESSION = 0x1000;
	private const int SM_REMOTECONTROL = 0x2001;

	[DllImport("user32.dll", SetLastError = false, CharSet = CharSet.Auto)]
	private static extern int GetSystemMetrics(int nIndex);

	[DllImport("kernel32.dll", SetLastError = false, CharSet = CharSet.Auto)]
	private static extern int GetModuleFileName(IntPtr hModule, [Out] char[] lpFilename, int nSize);

	private static readonly Lazy<bool> _isRemoteOrVm = new Lazy<bool>(DetectRemoteOrVm);

	private static bool? _shouldUseWsd;
	private static string _selectedEngineName = "Draw3/托管层";

	public static bool ShouldUseWsd()
	{
		if (_shouldUseWsd.HasValue) return _shouldUseWsd.Value;

		string? v = Environment.GetEnvironmentVariable("WS_INK_DX");
		bool forceOff = string.Equals(v, "0", StringComparison.OrdinalIgnoreCase);
		bool forceOn = string.Equals(v, "1", StringComparison.OrdinalIgnoreCase);

		bool hw = WsDrawCanvasHost.IsHardwareAvailable;

		bool use;
		if (forceOff)
		{
			use = false;
			_selectedEngineName = "Draw3/托管层（WS_INK_DX=0 强制关闭）";
		}
		else if (forceOn)
		{
			use = hw;
			_selectedEngineName = hw ? "WSDraw（WS_INK_DX=1 强制开启）" : "Draw3/托管层（WS_INK_DX=1 但无硬件，回退）";
		}
		else
		{
			// auto：远程会话/虚拟机直接回退；显存过小（<512MB 专用）也回退；有硬件则接管
			if (_isRemoteOrVm.Value)
			{
				use = false;
				_selectedEngineName = "Draw3/托管层（远程/虚拟机，回退）";
			}
			else if (!hw)
			{
				use = false;
				_selectedEngineName = "Draw3/托管层（无可用硬件适配器）";
			}
			else if (IsLowVram)
			{
				use = false;
				_selectedEngineName = "Draw3/托管层（专用显存 < 256MB，慢机回退）";
			}
			else
			{
				use = true;
				_selectedEngineName = "WSDraw（自动接管）";
			}
		}
		_shouldUseWsd = use;
		return use;
	}

	/// <summary>专用显存是否过小（&lt;256MB，极贫瘠核显才回退；UHD 630 约 128MB 但共享内存充足仍接管）。</summary>
	public static bool IsLowVram
	{
		get
		{
			try
			{
				double[] info = new double[5];
				if (AdapterInfo(info, info.Length) == 1 && info[0] == 1.0)
				{
					// 专用显存 < 256MB 判定慢机回退；UHD 630 的 DedicatedVideoMemory 通常 128MB，
					// 但配合 SharedSystemMemory 仍可跑 2K 下采样背景，因此 512MB 阈值过严，取 256MB
					return info[1] < 256.0;
				}
				return false;
			}
			catch (Exception)
			{
				return false;
			}
		}
	}

	[DllImport(WsDrawCanvasHost.Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern int AdapterInfo(double[] output, int count);

	public static bool ShouldFallback()
	{
		_ = ShouldUseWsd(); // 确保已初始化
		return !_shouldUseWsd.Value;
	}

	public static string SelectedEngineName
	{
		get
		{
			_ = ShouldUseWsd();
			return _selectedEngineName;
		}
	}

	/// <summary>清空选型缓存（自检强制 WARP 后重判；生产勿调）。</summary>
	public static void Reset()
	{
		_shouldUseWsd = null;
		_selectedEngineName = "Draw3/托管层";
	}

	private static bool DetectRemoteOrVm()
	{
		try
		{
			if (GetSystemMetrics(SM_REMOTESESSION) != 0) return true;
			if (GetSystemMetrics(SM_REMOTECONTROL) != 0) return true;
		}
		catch (Exception) { }
		// 通过模块名粗略判断常见虚拟化/远程组件
		try
		{
			char[] buf = new char[260];
			int len = GetModuleFileName(IntPtr.Zero, buf, buf.Length);
			if (len > 0)
			{
				string exe = new string(buf, 0, len).ToLowerInvariant();
				if (exe.Contains("vmware") || exe.Contains("virtualbox") || exe.Contains("qemu") || exe.Contains("hyperv") || exe.Contains("xen"))
					return true;
			}
		}
		catch (Exception) { }
		return false;
	}
}

/// <summary>
/// WSDraw 墨迹桥接：把生产管线的 CachedInkStroke（InkNode 序列 + 颜色）转成 GPU 胶囊实例。
/// 每实例 14 float：Ax Ay Bx By r0 r1 R G B A n0x n0y n1x n1y；坐标为页面像素，半径为页面像素，
/// 颜色未预乘 0..1；起止切分法线为页面空间单位向量（零向量表示笔画端点/圆点，不裁剪）。
/// 相邻段在公共端点按角平分线互补切分（法线 normalize(前段方向+后段方向)，近回折取新段方向），
/// 使像素只落在其中一段内，消除圆帽重叠导致的细笔节点叠色小点。
/// </summary>
internal static class WsDrawInkBridge
{
	public const int FloatsPerInstance = 14;

	/// <summary>整层重建：清空 output 并把所有笔迹转成实例，返回实例数。</summary>
	public static int BuildInstances(IEnumerable<CachedInkStroke> strokes, List<float> output)
	{
		output.Clear();
		int count = 0;
		foreach (CachedInkStroke stroke in strokes)
		{
			count += AppendStroke(stroke, output);
		}
		return count;
	}

	/// <summary>把一笔追加为胶囊实例（连续节点两两成段，单节点退化为圆点），返回新增实例数。</summary>
	public static int AppendStroke(CachedInkStroke stroke, List<float> output)
	{
		BrushSettings settings = stroke.Record.Settings;
		Color color = settings.Color;
		return AppendNodes(stroke.Record.Nodes, color, output);
	}

	public static int AppendNodes(IReadOnlyList<InkNode> nodes, Color color, List<float> output)
	{
		return AppendRange(nodes, 0, nodes?.Count ?? 0, color, output);
	}

	public static int AppendNodes(InkNode[] nodes, Color color, List<float> output)
	{
		if (nodes == null || nodes.Length == 0)
		{
			return 0;
		}
		return AppendRange(nodes, 0, nodes.Length, color, output);
	}

	public static int AppendRange(IReadOnlyList<InkNode> nodes, int start, int end, Color color, List<float> output)
	{
		if (nodes == null || start >= end || end > nodes.Count)
		{
			return 0;
		}
		int count = end - start;
		float r = color.R / 255f;
		float g = color.G / 255f;
		float b = color.B / 255f;
		float a = color.A / 255f;
		int added = 0;
		if (count == 1)
		{
			InkNode only = nodes[start];
			if (only.Radius > 0.01)
			{
				Push(output, only.Position.X, only.Position.Y, only.Position.X, only.Position.Y, only.Radius, only.Radius, r, g, b, a, 0.0, 0.0, 0.0, 0.0);
				added++;
			}
			return added;
		}
		for (int i = start; i < end - 1; i++)
		{
			InkNode n0 = nodes[i];
			InkNode n1 = nodes[i + 1];
			if (n0.Radius <= 0.01 && n1.Radius <= 0.01)
			{
				continue;
			}
			SegmentNormals(nodes, i, out double n0x, out double n0y, out double n1x, out double n1y);
			Push(output, n0.Position.X, n0.Position.Y, n1.Position.X, n1.Position.Y, Math.Max(0.0, n0.Radius), Math.Max(0.0, n1.Radius), r, g, b, a, n0x, n0y, n1x, n1y);
			added++;
		}
		return added;
	}

	/// <summary>数组缓冲版：把一笔追加为胶囊实例，返回新增实例数。</summary>
	public static int AppendStroke(CachedInkStroke stroke, ref float[] buf, ref int count)
	{
		BrushSettings settings = stroke.Record.Settings;
		InkNode[] nodes = stroke.Record.Nodes;
		return AppendRange(nodes, 0, nodes != null ? nodes.Length : 0, settings.Color, ref buf, ref count);
	}

	public static int AppendNodes(InkNode[] nodes, Color color, ref float[] buf, ref int count)
	{
		if (nodes == null || nodes.Length == 0)
		{
			return 0;
		}
		return AppendRange(nodes, 0, nodes.Length, color, ref buf, ref count);
	}

	public static int AppendRange(IReadOnlyList<InkNode> nodes, int start, int end, Color color, ref float[] buf, ref int count)
	{
		if (nodes == null || start >= end || end > nodes.Count)
		{
			return 0;
		}
		int n = end - start;
		float r = color.R / 255f;
		float g = color.G / 255f;
		float b = color.B / 255f;
		float a = color.A / 255f;
		if (n == 1)
		{
			InkNode only = nodes[start];
			if (only.Radius > 0.01)
			{
				EnsureBuffer(ref buf, count + FloatsPerInstance);
				Push(buf, ref count, only.Position.X, only.Position.Y, only.Position.X, only.Position.Y, only.Radius, only.Radius, r, g, b, a, 0.0, 0.0, 0.0, 0.0);
				return 1;
			}
			return 0;
		}
		EnsureBuffer(ref buf, count + (n - 1) * FloatsPerInstance);
		int before = count;
		for (int i = start; i < end - 1; i++)
		{
			InkNode n0 = nodes[i];
			InkNode n1 = nodes[i + 1];
			if (n0.Radius <= 0.01 && n1.Radius <= 0.01)
			{
				continue;
			}
			SegmentNormals(nodes, i, out double n0x, out double n0y, out double n1x, out double n1y);
			Push(buf, ref count, n0.Position.X, n0.Position.Y, n1.Position.X, n1.Position.Y, Math.Max(0.0, n0.Radius), Math.Max(0.0, n1.Radius), r, g, b, a, n0x, n0y, n1x, n1y);
		}
		return (count - before) / FloatsPerInstance;
	}

	private static void SegmentDirection(IReadOnlyList<InkNode> nodes, int index, out double dx, out double dy)
	{
		InkNode a = nodes[index];
		InkNode b = nodes[index + 1];
		dx = b.Position.X - a.Position.X;
		dy = b.Position.Y - a.Position.Y;
		double len = Math.Sqrt(dx * dx + dy * dy);
		if (len > 1e-6)
		{
			dx /= len;
			dy /= len;
			return;
		}
		dx = 0.0;
		dy = 0.0;
	}

	/// <summary>
	/// 相邻段在公共端点的切分法线：角平分线方向 normalize(u+v)；转角 ≤ 90°（|u+v| ≥ √2）才切分。
	/// 转角 &gt; 90° 时半平面会切掉只属于本段、邻段不覆盖的外侧区域（单像素白洞），故返回零向量 = 不裁剪。
	/// 任一段为零长度方向时同样不裁剪。
	/// </summary>
	private static void Bisector(double ux, double uy, double vx, double vy, out double mx, out double my)
	{
		double sx = ux + vx;
		double sy = uy + vy;
		double sl = Math.Sqrt(sx * sx + sy * sy);
		if (sl >= 1.4142)
		{
			mx = sx / sl;
			my = sy / sl;
			return;
		}
		mx = 0.0;
		my = 0.0;
	}

	/// <summary>段 i（nodes[i]→nodes[i+1]）的起止切分法线；邻居方向取自完整 nodes 列表（需包含 i-1 与 i+2）。</summary>
	private static void SegmentNormals(IReadOnlyList<InkNode> nodes, int i, out double n0x, out double n0y, out double n1x, out double n1y)
	{
		n0x = 0.0;
		n0y = 0.0;
		n1x = 0.0;
		n1y = 0.0;
		if (i > 0)
		{
			SegmentDirection(nodes, i - 1, out double ux, out double uy);
			SegmentDirection(nodes, i, out double vx, out double vy);
			Bisector(ux, uy, vx, vy, out n0x, out n0y);
		}
		if (i + 2 < nodes.Count)
		{
			SegmentDirection(nodes, i, out double vx2, out double vy2);
			SegmentDirection(nodes, i + 1, out double wx, out double wy);
			Bisector(vx2, vy2, wx, wy, out n1x, out n1y);
		}
	}

	private static void EnsureBuffer(ref float[] buf, int required)
	{
		if (buf != null && buf.Length >= required)
		{
			return;
		}
		int cap = buf != null && buf.Length >= 64 ? buf.Length : 64;
		while (cap < required)
		{
			cap *= 2;
		}
		float[] next = new float[cap];
		if (buf != null && buf.Length > 0)
		{
			Array.Copy(buf, next, buf.Length);
		}
		buf = next;
	}

	private static void Push(float[] buf, ref int count, double ax, double ay, double bx, double by, double r0, double r1, float r, float g, float b, float a, double n0x, double n0y, double n1x, double n1y)
	{
		int i = count;
		buf[i] = (float)ax;
		buf[i + 1] = (float)ay;
		buf[i + 2] = (float)bx;
		buf[i + 3] = (float)by;
		buf[i + 4] = (float)r0;
		buf[i + 5] = (float)r1;
		buf[i + 6] = r;
		buf[i + 7] = g;
		buf[i + 8] = b;
		buf[i + 9] = a;
		buf[i + 10] = (float)n0x;
		buf[i + 11] = (float)n0y;
		buf[i + 12] = (float)n1x;
		buf[i + 13] = (float)n1y;
		count = i + FloatsPerInstance;
	}

	/// <summary>单节点（圆点）或整段列表的通用追加。</summary>
	private static void Push(List<float> output, double ax, double ay, double bx, double by, double r0, double r1, float r, float g, float b, float a, double n0x, double n0y, double n1x, double n1y)
	{
		output.Add((float)ax);
		output.Add((float)ay);
		output.Add((float)bx);
		output.Add((float)by);
		output.Add((float)r0);
		output.Add((float)r1);
		output.Add(r);
		output.Add(g);
		output.Add(b);
		output.Add(a);
		output.Add((float)n0x);
		output.Add((float)n0y);
		output.Add((float)n1x);
		output.Add((float)n1y);
	}

	public static float[] ToArray(List<float> output)
	{
		return output.ToArray();
	}
}
