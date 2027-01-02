using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Exhibit.App.Canvas.Dx;

/// <summary>
/// WSDraw 阶段② D4 自检：--wsdraw-input &lt;report.json&gt;。
/// 验证原生子窗口的输入捕获：鼠标（PostMessage）、触摸 / 笔（InjectSyntheticPointerInput 合成注入）。
/// </summary>
internal static class WsDrawInputChecks
{
	private const uint WM_MOUSEMOVE = 0x0200;
	private const uint WM_LBUTTONDOWN = 0x0201;
	private const uint WM_LBUTTONUP = 0x0202;
	private const int MK_LBUTTON = 0x0001;

	[DllImport("user32.dll", SetLastError = true)]
	private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

	private static IntPtr MakeLParam(int x, int y)
	{
		return (IntPtr)(((y & 0xFFFF) << 16) | (x & 0xFFFF));
	}

	private sealed class StrokeCheck
	{
		public bool attempted;
		public bool pass;
		public string error = "";
		public int events;
		public int downs;
		public int moves;
		public int ups;
		public int cancels;
		public int history;
		public float downX = -1f;
		public float downY = -1f;
		public float upX = -1f;
		public float upY = -1f;
		public float minPressure = -1f;
		public float maxPressure = -1f;
		public float maxContact = 0f;
		public int maxAbsError;

		public string ToJson()
		{
			return string.Format("{{\"attempted\": {0}, \"pass\": {1}, \"error\": \"{2}\", \"events\": {3}, \"downs\": {4}, \"moves\": {5}, \"ups\": {6}, \"cancels\": {7}, \"history\": {8}, \"downX\": {9:0.0}, \"downY\": {10:0.0}, \"upX\": {11:0.0}, \"upY\": {12:0.0}, \"minPressure\": {13:0.000}, \"maxPressure\": {14:0.000}, \"maxContact\": {15:0.0}, \"maxAbsError\": {16}}}",
				attempted ? "true" : "false", pass ? "true" : "false", error.Replace("\\", "\\\\").Replace("\"", "\\\""), events, downs, moves, ups, cancels, history, downX, downY, upX, upY, minPressure, maxPressure, maxContact, maxAbsError);
		}
	}

	/// <summary>检查一条从 (x0,y0) 到 (x1,y1) 的递增笔画。</summary>
	private static StrokeCheck CheckStroke(List<WsDrawInputEvent> evs, float x0, float y0, float x1, float y1, bool checkPressure, float expectDownPressure, float expectUpPressure)
	{
		StrokeCheck r = new StrokeCheck();
		r.events = evs.Count;
		if (evs.Count < 2)
		{
			r.error = "事件不足";
			return r;
		}
		WsDrawInputEvent first = evs[0];
		WsDrawInputEvent last = evs[evs.Count - 1];
		r.downX = first.X;
		r.downY = first.Y;
		r.upX = last.X;
		r.upY = last.Y;
		int maxErr = Math.Max(Math.Abs((int)Math.Round(first.X - x0)), Math.Abs((int)Math.Round(first.Y - y0)));
		maxErr = Math.Max(maxErr, Math.Max(Math.Abs((int)Math.Round(last.X - x1)), Math.Abs((int)Math.Round(last.Y - y1))));
		float minP = 10f;
		float maxP = -10f;
		foreach (WsDrawInputEvent e in evs)
		{
			if (e.Type == WsDrawInputType.Down) r.downs++;
			else if (e.Type == WsDrawInputType.Move) r.moves++;
			else if (e.Type == WsDrawInputType.Up) r.ups++;
			else r.cancels++;
			if (e.IsHistory) r.history++;
			if (e.Pressure < minP) minP = e.Pressure;
			if (e.Pressure > maxP) maxP = e.Pressure;
			if (e.ContactW > r.maxContact) r.maxContact = e.ContactW;
			// 笔画单调向右下：检查所有点落在外接矩形内（容差 3px）
			if (e.X < x0 - 3 || e.X > x1 + 3 || e.Y < y0 - 3 || e.Y > y1 + 3)
			{
				maxErr = Math.Max(maxErr, 99);
			}
		}
		r.minPressure = minP;
		r.maxPressure = maxP;
		r.maxAbsError = maxErr;
		List<string> errs = new List<string>();
		if (r.downs != 1) errs.Add("downs=" + r.downs);
		if (r.ups != 1) errs.Add("ups=" + r.ups);
		if (r.cancels != 0) errs.Add("cancels=" + r.cancels);
		if (first.Type != WsDrawInputType.Down) errs.Add("首事件不是 Down");
		if (last.Type != WsDrawInputType.Up) errs.Add("末事件不是 Up");
		if (r.moves < 1) errs.Add("moves=" + r.moves);
		if (maxErr > 3) errs.Add("坐标偏差 " + maxErr);
		if (checkPressure)
		{
			if (Math.Abs(minP - expectDownPressure) > 0.08f) errs.Add("最小压感 " + minP + " 偏离 " + expectDownPressure);
			if (Math.Abs(maxP - expectUpPressure) > 0.08f) errs.Add("最大压感 " + maxP + " 偏离 " + expectUpPressure);
		}
		r.error = string.Join("; ", errs);
		r.pass = errs.Count == 0;
		return r;
	}

	public static async Task<int> RunAsync(string reportPath)
	{
		Application? app = Application.Current;
		Window window = new Window
		{
			Width = 980,
			Height = 620,
			Title = "WSDraw 0.3.0-dev 输入自检",
			Background = Brushes.WhiteSmoke,
			Topmost = true,
			WindowStartupLocation = WindowStartupLocation.CenterScreen
		};
		DockPanel root = new DockPanel();
		Border top = new Border
		{
			Height = 48,
			Background = new SolidColorBrush(Color.FromRgb(244, 246, 250)),
			BorderBrush = new SolidColorBrush(Color.FromRgb(220, 226, 235)),
			BorderThickness = new Thickness(0, 0, 0, 1),
			Child = new TextBlock
			{
				Text = "WSDraw 0.3.0-dev D4：原生输入捕获（鼠标 PostMessage / 触摸·笔 合成注入）",
				FontSize = 14,
				Margin = new Thickness(16, 0, 0, 0),
				VerticalAlignment = VerticalAlignment.Center
			}
		};
		DockPanel.SetDock(top, Dock.Top);
		root.Children.Add(top);
		WsDrawCanvasHost host = new WsDrawCanvasHost();
		root.Children.Add(host);
		window.Content = root;
		window.Show();
		window.Activate();

		string error = "";
		bool touchInjected = false;
		bool penInjected = false;
		int touchInjectErrno = 0;
		int penInjectErrno = 0;
		List<WsDrawInputEvent> events = new List<WsDrawInputEvent>();
		StrokeCheck mouse = new StrokeCheck();
		StrokeCheck touch = new StrokeCheck();
		StrokeCheck pen = new StrokeCheck();
		StrokeCheck eraser = new StrokeCheck();
		StrokeCheck burst = new StrokeCheck();
		bool eraserInjected = false;
		bool eraserFlagsRecognized = false;
		int eraserErrno = 0;
		bool burstInjected = false;
		int burstErrno = 0;
		double[] stats = new double[10];
		string burstDump = "[]";
		string eraserDump = "[]";

		try
		{
			await app.Dispatcher.InvokeAsync((Action)(() =>
			{
			}), DispatcherPriority.Loaded);
			host.SetClearColor(0xFF1B2030u);
			if (!host.Start())
			{
				throw new InvalidOperationException("wsd_start 失败");
			}
			int status = await Task.Run(() => host.WaitReady(3000));
			if (status != 1)
			{
				throw new InvalidOperationException("渲染线程未就绪：status=" + status);
			}
			await Task.Delay(250);
			IntPtr hwnd = host.CanvasHandle;
			if (!host.TryGetClientOrigin(out int ox, out int oy))
			{
				throw new InvalidOperationException("取客户区原点失败");
			}

			// ---- 1) 鼠标：直接往子窗口投递消息（不动真实光标）----
			mouse.attempted = true;
			PostMessageW(hwnd, WM_LBUTTONDOWN, (IntPtr)MK_LBUTTON, MakeLParam(120, 90));
			await Task.Delay(15);
			int[,] mMoves = { { 150, 110 }, { 180, 140 }, { 210, 170 } };
			for (int i = 0; i < mMoves.GetLength(0); i++)
			{
				PostMessageW(hwnd, WM_MOUSEMOVE, (IntPtr)MK_LBUTTON, MakeLParam(mMoves[i, 0], mMoves[i, 1]));
				await Task.Delay(15);
			}
			PostMessageW(hwnd, WM_LBUTTONUP, IntPtr.Zero, MakeLParam(240, 200));
			await Task.Delay(120);

			// ---- 2) 触摸：合成注入（系统按屏幕坐标命中子窗口）----
			touch.attempted = true;
			uint touchId = 0x2001;
			IntPtr touchDev = WsDrawSyntheticInput.CreateTouchDevice();
			if (touchDev == IntPtr.Zero)
			{
				touchInjectErrno = Marshal.GetLastWin32Error();
				touch.attempted = true;
			}
			uint downFlags = WsDrawSyntheticInput.DownFlags;
			uint moveFlags = WsDrawSyntheticInput.MoveFlags;
			uint upFlags = WsDrawSyntheticInput.UpFlags;
			int[,] tPts = { { 300, 200 }, { 330, 220 }, { 360, 240 }, { 390, 260 } };
			uint[] tPress = { 200u, 500u, 900u, 900u };
			bool ok = touchDev != IntPtr.Zero && WsDrawSyntheticInput.InjectTouch(touchDev, touchId, downFlags, ox + tPts[0, 0], oy + tPts[0, 1], tPress[0]);
			if (!ok)
			{
				if (touchInjectErrno == 0) touchInjectErrno = Marshal.GetLastWin32Error();
			}
			else
			{
				for (int i = 1; i < tPts.GetLength(0) - 1; i++)
				{
					await Task.Delay(12);
					if (!WsDrawSyntheticInput.InjectTouch(touchDev, touchId, moveFlags, ox + tPts[i, 0], oy + tPts[i, 1], tPress[i]))
					{
						touchInjectErrno = Marshal.GetLastWin32Error();
						ok = false;
						break;
					}
				}
				if (ok)
				{
					await Task.Delay(12);
					int lastIdx = tPts.GetLength(0) - 1;
					if (!WsDrawSyntheticInput.InjectTouch(touchDev, touchId, upFlags, ox + tPts[lastIdx, 0], oy + tPts[lastIdx, 1], tPress[lastIdx]))
					{
						touchInjectErrno = Marshal.GetLastWin32Error();
						ok = false;
					}
				}
				touchInjected = ok;
			}
			if (touchDev != IntPtr.Zero) WsDrawSyntheticInput.Destroy(touchDev);
			await Task.Delay(200);

			// ---- 3) 笔：合成注入 + 压感变化 358/1024 → 922/1024 ----
			pen.attempted = true;
			uint penId = 0x2002;
			int[,] pPts = { { 520, 120 }, { 560, 160 }, { 600, 200 } };
			uint[] pPress = { 358u, 614u, 922u };
			IntPtr penDev = WsDrawSyntheticInput.CreatePenDevice();
			if (penDev == IntPtr.Zero)
			{
				penInjectErrno = Marshal.GetLastWin32Error();
			}
			ok = penDev != IntPtr.Zero && WsDrawSyntheticInput.InjectPen(penDev, penId, downFlags, ox + pPts[0, 0], oy + pPts[0, 1], pPress[0]);
			if (!ok)
			{
				if (penInjectErrno == 0) penInjectErrno = Marshal.GetLastWin32Error();
			}
			else
			{
				await Task.Delay(12);
				if (!WsDrawSyntheticInput.InjectPen(penDev, penId, moveFlags, ox + pPts[1, 0], oy + pPts[1, 1], pPress[1]))
				{
					penInjectErrno = Marshal.GetLastWin32Error();
					ok = false;
				}
				if (ok)
				{
					await Task.Delay(12);
					if (!WsDrawSyntheticInput.InjectPen(penDev, penId, upFlags, ox + pPts[2, 0], oy + pPts[2, 1], pPress[2]))
					{
						penInjectErrno = Marshal.GetLastWin32Error();
						ok = false;
					}
				}
				penInjected = ok;
			}
			if (penDev != IntPtr.Zero) WsDrawSyntheticInput.Destroy(penDev);
			await Task.Delay(300);

			// ---- 4) 笔反向/橡皮端：penFlags 应回传为 flags 位 1 ----
			uint eraserId = 0x2003;
			int[,] ePts = { { 600, 300 }, { 625, 320 }, { 650, 340 } };
			IntPtr eDev = WsDrawSyntheticInput.CreatePenDevice();
			if (eDev == IntPtr.Zero)
			{
				eraserErrno = Marshal.GetLastWin32Error();
			}
			uint eraserPenFlags = WsDrawSyntheticInput.PEN_FLAG_INVERTED | WsDrawSyntheticInput.PEN_FLAG_ERASER;
			ok = eDev != IntPtr.Zero && WsDrawSyntheticInput.InjectPen(eDev, eraserId, downFlags, ox + ePts[0, 0], oy + ePts[0, 1], 512, eraserPenFlags);
			if (!ok)
			{
				if (eraserErrno == 0) eraserErrno = Marshal.GetLastWin32Error();
			}
			else
			{
				await Task.Delay(12);
				ok = WsDrawSyntheticInput.InjectPen(eDev, eraserId, moveFlags, ox + ePts[1, 0], oy + ePts[1, 1], 512, eraserPenFlags);
				if (ok)
				{
					await Task.Delay(12);
					ok = WsDrawSyntheticInput.InjectPen(eDev, eraserId, upFlags, ox + ePts[2, 0], oy + ePts[2, 1], 512, eraserPenFlags);
				}
				if (!ok) eraserErrno = Marshal.GetLastWin32Error();
				eraserInjected = ok;
			}
			if (eDev != IntPtr.Zero) WsDrawSyntheticInput.Destroy(eDev);
			await Task.Delay(120);

			// ---- 5) 历史帧合并：阻塞 UI 线程，后台连发一串笔移动，恢复后一个消息应带回多帧历史 ----
			uint burstId = 0x2004;
			IntPtr bDev = WsDrawSyntheticInput.CreatePenDevice();
			if (bDev == IntPtr.Zero)
			{
				burstErrno = Marshal.GetLastWin32Error();
			}
			else
			{
				Task burstTask = Task.Run(() =>
				{
					bool bok = WsDrawSyntheticInput.InjectPen(bDev, burstId, downFlags, ox + 700, oy + 300, 512);
					Thread.Sleep(4);
					for (int bi = 1; bok && bi < 7; bi++)
					{
						bok = WsDrawSyntheticInput.InjectPen(bDev, burstId, moveFlags, ox + 700 + bi * 8, oy + 300 + bi * 8, 512);
						Thread.Sleep(3);
					}
					if (bok)
					{
						Thread.Sleep(4);
						bok = WsDrawSyntheticInput.InjectPen(bDev, burstId, upFlags, ox + 756, oy + 356, 512);
					}
					if (!bok) burstErrno = Marshal.GetLastWin32Error();
					burstInjected = bok;
				});
				Thread.Sleep(140); // 卡住 UI 线程，让指针消息在队列里合并
				await burstTask;
				WsDrawSyntheticInput.Destroy(bDev);
				await Task.Delay(200);
			}
			if (bDev == IntPtr.Zero)
			{
				burstInjected = false;
				burstErrno = Marshal.GetLastWin32Error();
			}

			// ---- 收集事件并校验 ----
			host.PollInput(events);
			stats = host.GetInputStats();
			{
				StringBuilder db = new StringBuilder("[");
				bool firstE = true;
				foreach (WsDrawInputEvent e in events)
				{
					if (e.Kind != WsDrawPointerKind.Pen || e.X < 680f) continue;
					if (!firstE) db.Append(", ");
					firstE = false;
					db.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, "{{\"t\": {0}, \"x\": {1:0.0}, \"y\": {2:0.0}, \"f\": {3}, \"h\": {4}, \"fl\": {5}, \"p\": {6:0.000}}}", (int)e.Type, e.X, e.Y, e.FrameId, e.IsHistory ? 1 : 0, e.Flags, e.Pressure);
				}
				db.Append("]");
				burstDump = db.ToString();
				db.Clear();
				db.Append("[");
				firstE = true;
				foreach (WsDrawInputEvent e in events)
				{
					if (e.Kind != WsDrawPointerKind.Pen || e.Y < 250f || e.X >= 680f) continue;
					if (!firstE) db.Append(", ");
					firstE = false;
					db.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, "{{\"t\": {0}, \"x\": {1:0.0}, \"y\": {2:0.0}, \"f\": {3}, \"fl\": {4}, \"cw\": {5:0.0}, \"ch\": {6:0.0}}}", (int)e.Type, e.X, e.Y, e.FrameId, e.Flags, e.ContactW, e.ContactH);
				}
				db.Append("]");
				eraserDump = db.ToString();
			}
			List<WsDrawInputEvent> mEvs = events.Where((WsDrawInputEvent e) => e.Kind == WsDrawPointerKind.Mouse).ToList();
			List<WsDrawInputEvent> tEvs = events.Where((WsDrawInputEvent e) => e.Kind == WsDrawPointerKind.Touch).ToList();
			List<WsDrawInputEvent> pEvs = events.Where((WsDrawInputEvent e) => e.Kind == WsDrawPointerKind.Pen && e.Y < 250f).ToList();
			List<WsDrawInputEvent> eEvs = events.Where((WsDrawInputEvent e) => e.Kind == WsDrawPointerKind.Pen && e.Y >= 250f && e.X < 680f).ToList();
			List<WsDrawInputEvent> bEvs = events.Where((WsDrawInputEvent e) => e.Kind == WsDrawPointerKind.Pen && e.X >= 680f).ToList();
			mouse = CheckStroke(mEvs, 120f, 90f, 240f, 200f, checkPressure: false, 0f, 0f);
			mouse.attempted = true;
			if (touchInjected)
			{
				touch = CheckStroke(tEvs, 300f, 200f, 390f, 260f, checkPressure: true, 200f / 1024f, 900f / 1024f);
				touch.attempted = true;
			}
			else
			{
				touch.error = "注入失败 errno=" + touchInjectErrno;
				touch.pass = false;
			}
			if (penInjected)
			{
				pen = CheckStroke(pEvs, 520f, 120f, 600f, 200f, checkPressure: true, 358f / 1024f, 922f / 1024f);
				pen.attempted = true;
			}
			else
			{
				pen.error = "注入失败 errno=" + penInjectErrno;
				pen.pass = false;
			}
			if (eraserInjected)
			{
				eraser = CheckStroke(eEvs, 600f, 300f, 650f, 340f, checkPressure: false, 0f, 0f);
				eraser.attempted = true;
				// 实测本机系统合成注入不保留 penFlags（原生读到的 raw penFlags 恒为 0），
				// 所以这里只验证几何与事件完整；橡皮端标志与"不画墨"改用 wsd_sim_event 在 --wsdraw-gesture 里验证。
				eraserFlagsRecognized = eEvs.Count > 0 && eEvs.All((WsDrawInputEvent e) => e.IsEraser);
			}
			else
			{
				eraser.error = "注入失败 errno=" + eraserErrno;
				eraser.pass = false;
			}
			if (burstInjected)
			{
				burst = CheckStroke(bEvs, 700f, 300f, 756f, 356f, checkPressure: false, 0f, 0f);
				burst.attempted = true;
				// 注入 8 个位置（按下 + 6 移动 + 抬起）；合成抬起的帧本身会多产生一个同位置移动帧，所以事件数 8 或 9
				if (burst.events != 8 && burst.events != 9)
				{
					burst.pass = false;
					burst.error = (burst.error + "; ").TrimStart(';', ' ') + "事件总数 " + burst.events + " 不在 8..9";
				}
				// 历史帧必须按时间顺序还原：去重后 X 序列应为 700,708,...,756 共 8 点严格递增
				List<int> xs = new List<int>();
				foreach (WsDrawInputEvent e in bEvs)
				{
					int rx = (int)Math.Round(e.X);
					if (xs.Count == 0 || xs[xs.Count - 1] != rx) xs.Add(rx);
				}
				bool allPts = xs.Count == 8;
				for (int bi = 0; allPts && bi < 8; bi++)
				{
					if (Math.Abs(xs[bi] - (700 + bi * 8)) > 1)
					{
						allPts = false;
					}
				}
				if (!allPts)
				{
					burst.pass = false;
					burst.error = (burst.error + "; ").TrimStart(';', ' ') + "坐标序列不正确(" + string.Join(",", xs) + ")";
				}
			}
			else
			{
				burst.error = "注入失败 errno=" + burstErrno;
				burst.pass = false;
			}
		}
		catch (Exception ex)
		{
			error = ex.Message;
		}

		StringBuilder json = new StringBuilder();
		json.Append("{\n");
		json.Append("  \"error\": \"" + error.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\",\n");
		json.Append($"  \"injected\": {{\"touch\": {(touchInjected ? "true" : "false")}, \"touchErrno\": {touchInjectErrno}, \"pen\": {(penInjected ? "true" : "false")}, \"penErrno\": {penInjectErrno}}},\n");
		json.Append("  \"checks\": {\"mouse\": " + mouse.ToJson() + ", \"touch\": " + touch.ToJson() + ", \"pen\": " + pen.ToJson() + ", \"eraser\": " + eraser.ToJson() + ", \"historyBurst\": " + burst.ToJson() + "},\n");
		json.Append(string.Format("  \"stats\": {{\"down\": {0}, \"move\": {1}, \"up\": {2}, \"cancel\": {3}, \"history\": {4}, \"mouse\": {5}, \"touch\": {6}, \"pen\": {7}, \"dropped\": {8}, \"pending\": {9}}},\n",
			(long)stats[0], (long)stats[1], (long)stats[2], (long)stats[3], (long)stats[4], (long)stats[5], (long)stats[6], (long)stats[7], (long)stats[8], (long)stats[9]));
		json.Append($"  \"eraserFlagsRecognized\": {(eraserFlagsRecognized ? "true" : "false")},\n");
		json.Append($"  \"events\": {events.Count},\n");
		json.Append($"  \"burstDump\": {burstDump},\n");
		json.Append($"  \"eraserDump\": {eraserDump}\n");
		json.Append("}\n");
		Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath)) ?? ".");
		File.WriteAllText(reportPath, json.ToString(), Encoding.UTF8);
		host.Stop();
		window.Close();
		bool allOk = string.IsNullOrEmpty(error) && mouse.pass && touch.pass && pen.pass && eraser.pass && burst.pass;
		return allOk ? 0 : 1;
	}
}
