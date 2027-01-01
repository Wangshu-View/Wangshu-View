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

namespace Exhibit.App.Canvas.Dx;

/// <summary>
/// WSDraw 绘制引擎（D3D11 独立画布后端，WSDraw 0.2.0-dev）的托管宿主。
/// 通过 HwndHost 承载原生子窗口，渲染与输入都在原生侧完成，不经过 WPF 合成器。
/// 默认启用（硬件适配器可用时自动接管，条件不满足或失败自动回退托管墨迹层）；设置环境变量 WS_INK_DX=0 可强制关闭。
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

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_set_pane_count(IntPtr canvas, int count);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_set_divider_color(IntPtr canvas, uint argb);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_pane_set_rect(IntPtr canvas, int index, int x, int y, int w, int h);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_pane_set_view(IntPtr canvas, int index, float[] m6);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern int wsd_pane_get_view(IntPtr canvas, int index, float[] out6);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_pane_set_backdrop(IntPtr canvas, int index, uint argb);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_pane_set_scene(IntPtr canvas, int index, float[]? paperQuad, uint paperArgb, float[]? imageQuad, int flags);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern int wsd_pane_set_background(IntPtr canvas, int index, IntPtr bgra, int w, int h);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern int wsd_pane_set_ink(IntPtr canvas, int index, IntPtr instances, int count);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern int wsd_pane_append_ink(IntPtr canvas, int index, IntPtr instances, int count);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_pane_clear_ink(IntPtr canvas, int index);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern int wsd_pane_ink_count(IntPtr canvas, int index);

	[DllImport(Dll, CallingConvention = CallingConvention.StdCall)]
	private static extern void wsd_pane_set_live_style(IntPtr canvas, int index, float r, float g, float b, float a, float radiusPage);

	private IntPtr _canvas;

	public bool IsStarted { get; private set; }

	public bool Failed { get; private set; }

	/// <summary>WSDraw 引擎开关：默认启用（硬件适配器 + 支持场景才真正接管，否则回退旧引擎）；WS_INK_DX=0 可强制关闭。</summary>
	public static bool IsExperimentEnabled
	{
		get
		{
			string? v = Environment.GetEnvironmentVariable("WS_INK_DX");
			return !string.Equals(v, "0", StringComparison.Ordinal);
		}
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

	/// <summary>整层替换已提交墨迹（胶囊实例，每实例 10 float，floatCount = 实例数 * 10）。</summary>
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
		GCHandle pin = GCHandle.Alloc(instances, GCHandleType.Pinned);
		try
		{
			return wsd_set_ink(_canvas, pin.AddrOfPinnedObject(), floatCount / WsDrawInkBridge.FloatsPerInstance) == 1;
		}
		finally
		{
			pin.Free();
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
		GCHandle pin = GCHandle.Alloc(instances, GCHandleType.Pinned);
		try
		{
			return wsd_append_ink(_canvas, pin.AddrOfPinnedObject(), floatCount / WsDrawInkBridge.FloatsPerInstance) == 1;
		}
		finally
		{
			pin.Free();
		}
	}

	public void ClearInk()
	{
		if (_canvas != IntPtr.Zero)
		{
			wsd_clear_ink(_canvas);
		}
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

	// ---------------------------------------------------------------- 多窗格（对比模式）
	public void SetPaneCount(int count)
	{
		if (_canvas != IntPtr.Zero)
		{
			wsd_set_pane_count(_canvas, count);
		}
	}

	public void SetDividerColor(uint argb)
	{
		if (_canvas != IntPtr.Zero)
		{
			wsd_set_divider_color(_canvas, argb);
		}
	}

	public void SetPaneRect(int index, int x, int y, int w, int h)
	{
		if (_canvas != IntPtr.Zero)
		{
			wsd_pane_set_rect(_canvas, index, x, y, w, h);
		}
	}

	public void SetPaneView(int index, float[] m6)
	{
		if (_canvas != IntPtr.Zero && m6 != null && m6.Length >= 6)
		{
			wsd_pane_set_view(_canvas, index, m6);
		}
	}

	public float[] GetPaneView(int index)
	{
		float[] output = new float[6] { 1f, 0f, 0f, 1f, 0f, 0f };
		if (_canvas != IntPtr.Zero)
		{
			wsd_pane_get_view(_canvas, index, output);
		}
		return output;
	}

	public void SetPaneBackdrop(int index, uint argb)
	{
		if (_canvas != IntPtr.Zero)
		{
			wsd_pane_set_backdrop(_canvas, index, argb);
		}
	}

	public void SetPaneScene(int index, float[]? paperQuad, uint paperArgb, float[]? imageQuad, int flags)
	{
		if (_canvas != IntPtr.Zero)
		{
			wsd_pane_set_scene(_canvas, index, paperQuad, paperArgb, imageQuad, flags);
		}
	}

	public bool SetPaneBackground(int index, byte[] bgra, int width, int height)
	{
		if (_canvas == IntPtr.Zero || bgra == null || bgra.Length < width * height * 4)
		{
			return false;
		}
		GCHandle pin = GCHandle.Alloc(bgra, GCHandleType.Pinned);
		try
		{
			return wsd_pane_set_background(_canvas, index, pin.AddrOfPinnedObject(), width, height) == 1;
		}
		finally
		{
			pin.Free();
		}
	}

	public bool SetPaneInk(int index, float[] instances, int floatCount)
	{
		if (_canvas == IntPtr.Zero)
		{
			return false;
		}
		if (floatCount <= 0)
		{
			wsd_pane_clear_ink(_canvas, index);
			return true;
		}
		GCHandle pin = GCHandle.Alloc(instances, GCHandleType.Pinned);
		try
		{
			return wsd_pane_set_ink(_canvas, index, pin.AddrOfPinnedObject(), floatCount / WsDrawInkBridge.FloatsPerInstance) == 1;
		}
		finally
		{
			pin.Free();
		}
	}

	public bool AppendPaneInk(int index, float[] instances, int floatCount)
	{
		if (_canvas == IntPtr.Zero)
		{
			return false;
		}
		if (floatCount <= 0)
		{
			return true;
		}
		GCHandle pin = GCHandle.Alloc(instances, GCHandleType.Pinned);
		try
		{
			return wsd_pane_append_ink(_canvas, index, pin.AddrOfPinnedObject(), floatCount / WsDrawInkBridge.FloatsPerInstance) == 1;
		}
		finally
		{
			pin.Free();
		}
	}

	public void ClearPaneInk(int index)
	{
		if (_canvas != IntPtr.Zero)
		{
			wsd_pane_clear_ink(_canvas, index);
		}
	}

	public int PaneInkCount(int index)
	{
		return _canvas == IntPtr.Zero ? 0 : wsd_pane_ink_count(_canvas, index);
	}

	public void SetPaneLiveStyle(int index, float r, float g, float b, float a, float radiusPage)
	{
		if (_canvas != IntPtr.Zero)
		{
			wsd_pane_set_live_style(_canvas, index, r, g, b, a, radiusPage);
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
		float[] buffer = new float[batch * WsDrawInputEvent.FloatsPerEvent];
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
		int[] output = new int[2];
		if (_canvas == IntPtr.Zero || wsd_client_origin(_canvas, output) != 1)
		{
			return false;
		}
		screenX = output[0];
		screenY = output[1];
		return true;
	}

	/// <summary>启用原生实时层并设置画笔：颜色未预乘 0..1，半径单位页面像素。</summary>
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

	/// <summary>托管驱动的实时层（软笔变半径）：用胶囊实例整体替换实时层，pane>=0 指定对比窗格。</summary>
	public void SetLiveInstances(int pane, float[] data, int floatCount)
	{
		if (_canvas != IntPtr.Zero)
		{
			wsd_live_set_instances(_canvas, pane, floatCount > 0 ? data : null, floatCount / 10);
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

	/// <summary>读取原生当前视图矩阵（两指手势会直接在原生侧修改它）。</summary>
	public float[] GetView()
	{
		float[] output = new float[6];
		if (_canvas == IntPtr.Zero || wsd_get_view(_canvas, output) != 1)
		{
			return new float[6] { 1f, 0f, 0f, 1f, 0f, 0f };
		}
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
/// WSDraw 墨迹桥接：把生产管线的 CachedInkStroke（InkNode 序列 + 颜色）转成 GPU 胶囊实例。
/// 每实例 10 float：Ax Ay Bx By r0 r1 R G B A；坐标为页面像素，半径为页面像素，颜色未预乘 0..1。
/// </summary>
internal static class WsDrawInkBridge
{
	public const int FloatsPerInstance = 10;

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

	public static int AppendNodes(InkNode[] nodes, Color color, List<float> output)
	{
		if (nodes == null || nodes.Length == 0)
		{
			return 0;
		}
		float r = color.R / 255f;
		float g = color.G / 255f;
		float b = color.B / 255f;
		float a = color.A / 255f;
		int added = 0;
		if (nodes.Length == 1)
		{
			InkNode only = nodes[0];
			if (only.Radius > 0.01)
			{
				Push(output, only.Position.X, only.Position.Y, only.Position.X, only.Position.Y, only.Radius, only.Radius, r, g, b, a);
				added++;
			}
			return added;
		}
		for (int i = 0; i < nodes.Length - 1; i++)
		{
			InkNode n0 = nodes[i];
			InkNode n1 = nodes[i + 1];
			if (n0.Radius <= 0.01 && n1.Radius <= 0.01)
			{
				continue;
			}
			Push(output, n0.Position.X, n0.Position.Y, n1.Position.X, n1.Position.Y, Math.Max(0.0, n0.Radius), Math.Max(0.0, n1.Radius), r, g, b, a);
			added++;
		}
		return added;
	}

	/// <summary>单节点（圆点）或整段列表的通用追加。</summary>
	private static void Push(List<float> output, double ax, double ay, double bx, double by, double r0, double r1, float r, float g, float b, float a)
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
	}

	public static float[] ToArray(List<float> output)
	{
		return output.ToArray();
	}
}
