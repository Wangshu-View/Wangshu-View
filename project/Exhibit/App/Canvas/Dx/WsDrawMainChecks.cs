using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Exhibit.App.Annotations;

namespace Exhibit.App.Canvas.Dx;

/// <summary>
/// 阶段② 主窗口集成自检：--wsdraw-main &lt;report.json&gt;。
/// 真实 MainWindow + WS_INK_DX=1：演示页批注硬笔 → DX 覆盖层接管 & 浮层搬入 Popup（空区穿透、按钮可见）→
/// 合成笔注入落到真实 AnnotationDocument → 切橡皮回退（Popup 关闭、浮层还原）→ 切回硬笔再次接管。
/// </summary>
internal static class WsDrawMainChecks
{
	[StructLayout(LayoutKind.Sequential)]
	private struct POINT
	{
		public int X;
		public int Y;
	}

	[DllImport("user32.dll")]
	private static extern IntPtr WindowFromPoint(POINT pt);

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	private static extern int GetClassNameW(IntPtr hwnd, StringBuilder sb, int max);

	[DllImport("user32.dll", CharSet = CharSet.Unicode)]
	private static extern int GetWindowTextW(IntPtr hwnd, StringBuilder sb, int max);

	[DllImport("user32.dll")]
	private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

	[DllImport("user32.dll")]
	private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

	private struct RECT
	{
		public int Left;
		public int Top;
		public int Right;
		public int Bottom;
	}

	private static int CountColorful(byte[] bgra)
	{
		int n = 0;
		for (int i = 0; i + 3 < bgra.Length; i += 16)
		{
			int b = bgra[i], g = bgra[i + 1], r = bgra[i + 2];
			if (Math.Abs(r - 27) + Math.Abs(g - 32) + Math.Abs(b - 48) > 40)
			{
				n++;
			}
		}
		return n;
	}

	private static void SavePng(byte[] bgra, int w, int h, string path)
	{
		BitmapSource src = BitmapSource.Create(w, h, 96.0, 96.0, PixelFormats.Bgra32, null, bgra, w * 4);
		PngBitmapEncoder enc = new PngBitmapEncoder();
		enc.Frames.Add(BitmapFrame.Create(src));
		using System.IO.FileStream fs = new System.IO.FileStream(path, System.IO.FileMode.Create, System.IO.FileAccess.Write);
		enc.Save(fs);
	}

	private static string Describe(IntPtr hwnd)
	{
		StringBuilder cls = new StringBuilder(128);
		StringBuilder txt = new StringBuilder(128);
		GetClassNameW(hwnd, cls, 128);
		GetWindowTextW(hwnd, txt, 128);
		GetWindowRect(hwnd, out RECT r);
		return hwnd + "[" + cls + "|" + txt + "|" + r.Left + "," + r.Top + "," + r.Right + "," + r.Bottom + "]";
	}

	private static POINT ScreenPoint(Visual v, Point p)
	{
		Point s = v.PointToScreen(p);
		return new POINT { X = (int)Math.Round(s.X), Y = (int)Math.Round(s.Y) };
	}

	public static async Task<int> RunAsync(string reportPath)
	{
		Environment.SetEnvironmentVariable("WS_INK_DX", "1");
		Application? app = Application.Current;
		string error = "";
		bool activated = false;
		bool popupActive = false;
		bool layerInPopup = false;
		bool transparentHitsDx = false;
		bool popupCoversToolbar = false;
		bool strokeCommitted = false;
		int strokesBefore = 0;
		int strokesAfter = 0;
		int liveClean = 0;
		bool fallback = false;
		bool eraserStays = false;
		bool eraserSceneOk = false;
		int colorfulBefore = -1;
		int colorfulAfter = -1;
		string geo = "";
		bool fallbackLayerBack = false;
		bool reactivated = false;
		bool popupAgain = false;
		bool pass = false;
		string debug = "";
		int inputEvents = 0;

		MainWindow? window = null;
		try
		{
			await app.Dispatcher.InvokeAsync((Action)(() =>
			{
			}), DispatcherPriority.Loaded);
			window = new MainWindow(false);
			window.Topmost = true; // 自检期间置顶，避免被桌面上的其它窗口（浏览器等）挡住命中测试
			window.Show();
			window.Activate();
			await window.PrepareAnnotationReviewAsync();
			// 演示页默认软笔；DX 覆盖层只在硬笔时接管
			window.Surface.SelectAnnotationTool(AnnotationTool.Pen, window.Surface.InkSettings with { Kind = BrushKind.Hard });
			Stopwatch sw = Stopwatch.StartNew();
			while (sw.ElapsedMilliseconds < 6000)
			{
				if (window.DxOverlayActiveForTest && window.DxPopupActiveForTest)
				{
					break;
				}
				await Task.Delay(30);
			}
			await Task.Delay(250);
			activated = window.DxOverlayActiveForTest;
			popupActive = window.DxPopupActiveForTest;
			layerInPopup = window.InterfaceLayer.Parent is Grid && window.InterfaceLayer.Parent != window.HostLayout;
			if (!activated || !popupActive || !layerInPopup)
			{
				throw new InvalidOperationException("主窗口未进入接管态 active=" + activated + " popup=" + popupActive + " layerInPopup=" + layerInPopup + " err=" + (window.DxOverlayHost?.LastError ?? ""));
			}
			WsDrawZoomHost host = window.DxOverlayHost!;
			if (!host.TryGetClientOrigin(out int ox, out int oy))
			{
				throw new InvalidOperationException("取覆盖层客户区原点失败");
			}
			// 1) 空区（画布中部）应穿透到 DX 子窗口
			Point mid = window.HostLayout.PointToScreen(new Point(window.HostLayout.ActualWidth * 0.42, window.HostLayout.ActualHeight * 0.42));
			IntPtr hit = WindowFromPoint(new POINT { X = (int)Math.Round(mid.X), Y = (int)Math.Round(mid.Y) });
			transparentHitsDx = hit == host.CanvasHandle;
			IntPtr mainHwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
			debug += "ptMid=" + (int)mid.X + "," + (int)mid.Y + " hit=" + Describe(hit) + " dx=" + Describe(host.CanvasHandle) + " main=" + Describe(mainHwnd) + " win=" + window.Left + "," + window.Top + "," + window.ActualWidth + "x" + window.ActualHeight + " state=" + window.WindowState + " scale=" + window.InterfaceLayer.LayoutTransform.Value.ToString() + " origin=" + ox + "," + oy + " layerParent=" + window.InterfaceLayer.Parent.GetType().Name + "; ";
			// 2) 工具栏（底部居中 PenButton 等）应命中 Popup 窗口而不是 DX
			Point penPt = window.PenButton.PointToScreen(new Point(window.PenButton.ActualWidth / 2.0, window.PenButton.ActualHeight / 2.0));
			IntPtr hitPen = WindowFromPoint(new POINT { X = (int)Math.Round(penPt.X), Y = (int)Math.Round(penPt.Y) });
			popupCoversToolbar = hitPen != host.CanvasHandle && hitPen != IntPtr.Zero;
			debug += "ptPen=" + (int)penPt.X + "," + (int)penPt.Y + " hitPen=" + Describe(hitPen) + "; ";
			{
				System.Windows.PresentationSource? ps = System.Windows.PresentationSource.FromVisual(window.InterfaceLayer);
				IntPtr popH = (ps as System.Windows.Interop.HwndSource)?.Handle ?? IntPtr.Zero;
				Point lay00 = window.InterfaceLayer.PointToScreen(new Point(0, 0));
				Point tbPt = window.LeftToolbar.PointToScreen(new Point(window.LeftToolbar.ActualWidth / 2.0, window.LeftToolbar.ActualHeight / 2.0));
				IntPtr hitTb = WindowFromPoint(new POINT { X = (int)Math.Round(tbPt.X), Y = (int)Math.Round(tbPt.Y) });
				DpiScale dw = VisualTreeHelper.GetDpi(window);
				DpiScale dl = VisualTreeHelper.GetDpi(window.InterfaceLayer);
				Point hbr = window.HostLayout.PointToScreen(new Point(window.HostLayout.ActualWidth, window.HostLayout.ActualHeight));
				Point lbr = window.InterfaceLayer.PointToScreen(new Point(window.InterfaceLayer.ActualWidth, window.InterfaceLayer.ActualHeight));
				debug += "dpiWin=" + dw.DpiScaleX.ToString("0.000") + " dpiLayer=" + dl.DpiScaleX.ToString("0.000") + " hostBR=" + (int)hbr.X + "," + (int)hbr.Y + " layerBR=" + (int)lbr.X + "," + (int)lbr.Y + " workArea=" + SystemParameters.WorkArea + " primary=" + SystemParameters.PrimaryScreenWidth + "x" + SystemParameters.PrimaryScreenHeight + "; ";
				window.DxPopupForTest?.ForcePlaceNow();
								debug += "diag=[" + (window.DxPopupForTest?.Diag ?? "") + "] popupHwnd=" + Describe(popH) + " layer00=" + (int)lay00.X + "," + (int)lay00.Y + " layerSize=" + window.InterfaceLayer.ActualWidth.ToString("0") + "x" + window.InterfaceLayer.ActualHeight.ToString("0") + " tbPt=" + (int)tbPt.X + "," + (int)tbPt.Y + " hitTb=" + Describe(hitTb) + " penVisible=" + window.PenButton.IsVisible + " penSize=" + window.PenButton.ActualWidth.ToString("0") + "x" + window.PenButton.ActualHeight.ToString("0") + "; ";
			}

			// 3) 合成笔注入：穿过 DX 覆盖层写一笔 → 文档应出现 CachedInkStroke
			strokesBefore = window.Surface.AnnotationDocument?.Strokes.Count ?? 0;
			{
				int x0 = 420, y0 = 200, x1 = 560, y1 = 320;
				IntPtr dev = WsDrawSyntheticInput.CreatePenDevice();
				if (dev == IntPtr.Zero)
				{
					throw new InvalidOperationException("CreatePenDevice 失败 errno=" + Marshal.GetLastWin32Error());
				}
				uint pid = 0x7801;
				bool ok = WsDrawSyntheticInput.InjectPen(dev, pid, WsDrawSyntheticInput.DownFlags, ox + x0, oy + y0, 512);
				for (int i = 1; ok && i <= 4; i++)
				{
					await Task.Delay(24);
					int x = x0 + (x1 - x0) * i / 4;
					int y = y0 + (y1 - y0) * i / 4;
					uint fl = i == 4 ? WsDrawSyntheticInput.UpFlags : WsDrawSyntheticInput.MoveFlags;
					ok = WsDrawSyntheticInput.InjectPen(dev, pid, fl, ox + x, oy + y, 512);
				}
				WsDrawSyntheticInput.Destroy(dev);
				if (!ok)
				{
					throw new InvalidOperationException("笔注入失败 errno=" + Marshal.GetLastWin32Error());
				}
			}
			await Task.Delay(450);
			{
				List<WsDrawInputEvent> evChk = new List<WsDrawInputEvent>();
				inputEvents = host.PollInput(evChk);
				debug += "inputEv=" + inputEvents + " lastErr=" + host.LastError + "; ";
			}
			strokesAfter = window.Surface.AnnotationDocument?.Strokes.Count ?? 0;
			WsDrawLiveStats ls = host.GetLiveStats();
			liveClean = (ls.Instances == 0 && !ls.Finished) ? 1 : 0;
			strokeCommitted = strokesAfter == strokesBefore + 1 && host.Commits >= 1 && liveClean == 1;

			// 4a) 切橡皮：橡皮已原生化（仍由 DX 接管、浮层保持，画面场景不丢失）
			window.SetFullScreen(true);
			await Task.Delay(700);
			{
				double[] st0 = host.GetStats();
				int cw0 = (int)st0[4], ch0 = (int)st0[5];
				byte[] f0 = new byte[cw0 * ch0 * 4];
				host.RequestCapture();
				await Task.Run(() => host.TakeCapture(f0, cw0, ch0, 3000));
				colorfulBefore = CountColorful(f0);
			}
			window.Surface.SelectAnnotationTool(AnnotationTool.Eraser);
			await Task.Delay(450);
			eraserStays = window.DxOverlayActiveForTest && window.DxPopupActiveForTest && window.Surface.DxOverlayActive;
			{
				double[] st1 = host.GetStats();
				int cw1 = (int)st1[4], ch1 = (int)st1[5];
				byte[] f1 = new byte[cw1 * ch1 * 4];
				host.RequestCapture();
				bool capOk = await Task.Run(() => host.TakeCapture(f1, cw1, ch1, 3000));
				colorfulAfter = capOk ? CountColorful(f1) : -1;
				eraserSceneOk = colorfulAfter > Math.Max(50, colorfulBefore / 2);
				geo = "win=" + window.ActualWidth.ToString("0") + "x" + window.ActualHeight.ToString("0") + " host=" + host.ActualWidth.ToString("0") + "x" + host.ActualHeight.ToString("0")
					+ " stats=" + cw1 + "x" + ch1 + " main=" + Describe(new System.Windows.Interop.WindowInteropHelper(window).Handle)
					+ " canvas=" + Describe(host.CanvasHandle) + " before=" + colorfulBefore + " after=" + colorfulAfter + " cap=" + capOk + "; ";
				if (!eraserSceneOk)
				{
					SavePng(f1, cw1, ch1, "D:/wb_test/main_eraser_scene.png");
				}
			}
			// 4b) 切软笔：DX 停用、Popup 关闭、浮层回到 HostLayout
			window.Surface.SelectAnnotationTool(AnnotationTool.Pen, window.Surface.InkSettings with { Kind = BrushKind.Soft });
			sw.Restart();
			while (sw.ElapsedMilliseconds < 2500)
			{
				if (!window.DxOverlayActiveForTest && !window.DxPopupActiveForTest)
				{
					break;
				}
				await Task.Delay(30);
			}
			await Task.Delay(150);
			fallback = !window.DxOverlayActiveForTest && !window.DxPopupActiveForTest && !window.Surface.DxOverlayActive;
			fallbackLayerBack = window.InterfaceLayer.Parent == window.HostLayout;
			// 5) 切回硬笔：再次接管且 Popup 重新生效
			window.Surface.SelectAnnotationTool(AnnotationTool.Pen, window.Surface.InkSettings with { Kind = BrushKind.Hard });
			sw.Restart();
			while (sw.ElapsedMilliseconds < 5000)
			{
				if (window.DxOverlayActiveForTest && window.DxPopupActiveForTest)
				{
					break;
				}
				await Task.Delay(30);
			}
			await Task.Delay(250);
			reactivated = window.DxOverlayActiveForTest;
			popupAgain = window.DxPopupActiveForTest && window.InterfaceLayer.Parent is Grid && window.InterfaceLayer.Parent != window.HostLayout;
			pass = activated && popupActive && layerInPopup && transparentHitsDx && popupCoversToolbar && strokeCommitted && eraserStays && eraserSceneOk && fallback && fallbackLayerBack && reactivated && popupAgain;
			if (!pass)
			{
				error = debug + geo + "activated=" + activated + " popup=" + popupActive + " layerInPopup=" + layerInPopup + " transparentHitsDx=" + transparentHitsDx + " popupCoversToolbar=" + popupCoversToolbar + " stroke=" + strokesBefore + "→" + strokesAfter + " commits=" + host.Commits + " liveClean=" + liveClean + " eraserStays=" + eraserStays + " eraserScene=" + eraserSceneOk + " before=" + colorfulBefore + " after=" + colorfulAfter + " fallback=" + fallback + " layerBack=" + fallbackLayerBack + " reactivated=" + reactivated + " popupAgain=" + popupAgain;
			}
		}
		catch (Exception ex)
		{
			error = ex.Message;
			pass = false;
		}

		StringBuilder json = new StringBuilder();
		json.Append("{\n");
		json.Append("  \"error\": \"" + error.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\",\n");
		json.Append($"  \"pass\": {(pass ? "true" : "false")},\n");
		json.Append($"  \"activated\": {(activated ? "true" : "false")}, \"popupActive\": {(popupActive ? "true" : "false")}, \"layerInPopup\": {(layerInPopup ? "true" : "false")},\n");
		json.Append($"  \"transparentHitsDx\": {(transparentHitsDx ? "true" : "false")}, \"popupCoversToolbar\": {(popupCoversToolbar ? "true" : "false")},\n");
		json.Append($"  \"strokeCommitted\": {(strokeCommitted ? "true" : "false")}, \"strokesBefore\": {strokesBefore}, \"strokesAfter\": {strokesAfter},\n");
		json.Append($"  \"eraserStays\": {(eraserStays ? "true" : "false")},\n");
		json.Append($"  \"fallback\": {(fallback ? "true" : "false")}, \"fallbackLayerBack\": {(fallbackLayerBack ? "true" : "false")},\n");
		json.Append($"  \"reactivated\": {(reactivated ? "true" : "false")}, \"popupAgain\": {(popupAgain ? "true" : "false")}\n");
		json.Append("}\n");
		Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath)) ?? ".");
		File.WriteAllText(reportPath, json.ToString(), Encoding.UTF8);
		try
		{
			window?.Close();
		}
		catch (Exception)
		{
		}
		return pass ? 0 : 1;
	}
}
