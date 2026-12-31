using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Exhibit.App.Annotations;
using Exhibit.App.Compare;
using Exhibit.App.Pages;
using Exhibit.Core;

namespace Exhibit.App.Canvas.Dx;

/// <summary>
/// 阶段② 对比模式 DX 单窗口多窗格自检：--wsdraw-compare &lt;report.json&gt;。
/// 真实 MainWindow + WS_INK_DX=1：进入 3 图对比 → 单一 DX 子窗口接管（覆盖层 + 透明浮层携带隔框/标题条/工具栏）→
/// 按窗格命中注入笔迹落到各自文档并只出现在对应窗格 → 两指手势只改所在窗格视图 → 切橡皮回退 / 切回硬笔重接管 →
/// 点击浮层「退出对比」退出并清理。
/// </summary>
internal static class WsDrawCompareChecks
{
	[StructLayout(LayoutKind.Sequential)]
	private struct POINT
	{
		public int X;
		public int Y;
	}

	[StructLayout(LayoutKind.Sequential)]
	private struct RECT
	{
		public int Left;
		public int Top;
		public int Right;
		public int Bottom;
	}

	[DllImport("user32.dll")]
	private static extern IntPtr WindowFromPoint(POINT pt);

	[DllImport("user32.dll")]
	private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

	private static POINT ScreenPoint(Visual v, Point p)
	{
		Point s = v.PointToScreen(p);
		return new POINT { X = (int)Math.Round(s.X), Y = (int)Math.Round(s.Y) };
	}

	private static T? FindVisual<T>(DependencyObject root) where T : DependencyObject
	{
		int n = VisualTreeHelper.GetChildrenCount(root);
		for (int i = 0; i < n; i++)
		{
			DependencyObject ch = VisualTreeHelper.GetChild(root, i);
			if (ch is T hit)
			{
				return hit;
			}
			T? sub = FindVisual<T>(ch);
			if (sub != null)
			{
				return sub;
			}
		}
		return null;
	}

	private static void SavePng(byte[] bgra, int w, int h, string path)
	{
		BitmapSource src = BitmapSource.Create(w, h, 96.0, 96.0, PixelFormats.Bgra32, null, bgra, w * 4);
		PngBitmapEncoder enc = new PngBitmapEncoder();
		enc.Frames.Add(BitmapFrame.Create(src));
		using FileStream fs = new FileStream(path, FileMode.Create, FileAccess.Write);
		enc.Save(fs);
	}

	private static void WritePagePng(string path, int w, int h, Color fill, Color band)
	{
		byte[] buf = new byte[w * h * 4];
		for (int y = 0; y < h; y++)
		{
			for (int x = 0; x < w; x++)
			{
				bool inBand = x > w / 4 && x < w * 3 / 4 && y > h / 3 && y < h / 3 + 40;
				Color c = inBand ? band : fill;
				int i = (y * w + x) * 4;
				buf[i] = c.B;
				buf[i + 1] = c.G;
				buf[i + 2] = c.R;
				buf[i + 3] = 255;
			}
		}
		SavePng(buf, w, h, path);
	}

	private static int CountDark(byte[] bgra, int w, int h, int x0, int y0, int x1, int y1)
	{
		if (x0 < 0) x0 = 0;
		if (y0 < 0) y0 = 0;
		if (x1 > w) x1 = w;
		if (y1 > h) y1 = h;
		int n = 0;
		for (int y = y0; y < y1; y++)
		{
			int row = y * w * 4;
			for (int x = x0; x < x1; x++)
			{
				int i = row + x * 4;
				int sum = bgra[i] + bgra[i + 1] + bgra[i + 2];
				if (sum < 240)
				{
					n++;
				}
			}
		}
		return n;
	}

	public static async Task<int> RunAsync(string reportPath)
	{
		Environment.SetEnvironmentVariable("WS_INK_DX", "1");
		Application? app = Application.Current;
		string basePath = Path.ChangeExtension(Path.GetFullPath(reportPath), null);
		string imgDir = basePath + "_cmp_imgs";
		if (Directory.Exists(imgDir))
		{
			Directory.Delete(imgDir, true);
		}
		Directory.CreateDirectory(imgDir);
		string error = "";
		bool pass = false;
		bool active0 = false;
		bool popup0 = false;
		bool chromeAttached = false;
		bool layerInPopup = false;
		bool paneHitsDx = false;
		bool buttonHitsPopup = false;
		bool dividerGray = false;
		bool penPane0 = false;
		bool penPane2 = false;
		bool isoDocs = false;
		int paneInk0 = 0;
		int paneInk1 = 0;
		int paneInk2 = 0;
		int inkPixels0 = 0;
		int inkPixels2 = 0;
		bool activeFollow = false;
		bool undoPass = false;
		bool redoPass = false;
		int inkUndo = -1;
		int inkRedo = -1;
		bool gestureOnlyPane0 = false;
		double zoom0Before = 0;
		double zoom0After = 0;
		double zoom1Before = 0;
		double zoom1After = 0;
		double viewSyncErr = -1;
		bool fallbackOk = false;
		bool layerBackOnFallback = false;
		bool reactivated = false;
		bool eraserStays = false;
		bool eraserCut = false;
		bool eraserUndo = false;
		bool palmEraseOk = false;
		bool palmUndoOk = false;
		int eraseCount = -1;
		int eraseInk = -1;
		int palmCount = -1;
		int palmInk = -1;
		bool exitByButton = false;
		bool cleanupOk = false;
		bool phase2 = false;
		bool phase3 = false;
		string p2Info = "";
		string p3Info = "";
		string debug = "";
		MainWindow? window = null;

		async Task<bool> WaitUntil(Func<bool> cond, int timeoutMs)
		{
			Stopwatch sw = Stopwatch.StartNew();
			while (sw.ElapsedMilliseconds < timeoutMs)
			{
				if (cond())
				{
					return true;
				}
				await Task.Delay(30);
			}
			return cond();
		}

		async Task<(byte[] data, int w, int h)> CaptureAsync(WsDrawCanvasHost host)
		{
			double[] st = host.GetStats();
			int w = (int)st[4];
			int h = (int)st[5];
			byte[] buf = new byte[w * h * 4];
			host.RequestCapture();
			bool ok = await Task.Run(() => host.TakeCapture(buf, w, h, 3000));
			if (!ok)
			{
				throw new InvalidOperationException("TakeCapture 失败");
			}
			return (buf, w, h);
		}

		try
		{
			await app!.Dispatcher.InvokeAsync((Action)(() =>
			{
			}), DispatcherPriority.Loaded);
			window = new MainWindow(false);
			window.Topmost = true;
			window.Show();
			window.Activate();
			await Task.Delay(300);
			CompareView cmp = window.CompareHost;
			WsDrawCompareHost? host = window.DxCompareHost;
			if (host == null)
			{
				throw new InvalidOperationException("对比覆盖层未创建（WS_INK_DX 未生效？）");
			}
			// 准备 3 张不同底色的测试图片与页面
			List<PageDocument> pages = new List<PageDocument>();
			(Color fill, Color band)[] pal =
			{
				(Color.FromRgb(198, 220, 242), Color.FromRgb(230, 120, 120)),
				(Color.FromRgb(200, 238, 204), Color.FromRgb(120, 180, 230)),
				(Color.FromRgb(244, 238, 196), Color.FromRgb(160, 140, 220))
			};
			for (int i = 0; i < 3; i++)
			{
				string png = Path.Combine(imgDir, "cmp-" + (i + 1) + ".png");
				WritePagePng(png, 640, 480, pal[i].fill, pal[i].band);
				BitmapSource thumb = BitmapSource.Create(640, 480, 96.0, 96.0, PixelFormats.Bgra32, null, ReadBgra(png), 640 * 4);
				thumb.Freeze();
				PageDocument doc = new PageDocument($"对比样本 {i + 1}", png, new CanvasPage(640.0, 480.0), thumb, imgDir);
				pages.Add(doc);
			}
			bool entered = await window.EnterCompareForTestAsync(pages.ToArray());
			if (!entered)
			{
				throw new InvalidOperationException("进入对比失败");
			}
			BrushSettings hard = new BrushSettings(BrushKind.Hard, Color.FromRgb(24, 26, 34), 5.0);
			cmp.ApplyTool(AnnotationTool.Pen, hard);
			cmp.SetInputEnabled(true);
			// 等各窗格文档就绪
			if (!await WaitUntil(() => cmp.IsReady(0) && cmp.IsReady(1) && cmp.IsReady(2), 12000))
			{
				throw new InvalidOperationException("对比窗格未就绪 count=" + cmp.Count);
			}
			active0 = await WaitUntil(() => host.IsActive && window.DxPopupActiveForTest, 8000);
			if (!active0)
			{
				throw new InvalidOperationException("对比覆盖层未激活 active=" + host.IsActive + " popup=" + window.DxPopupActiveForTest + " err=" + host.LastError);
			}
			await Task.Delay(350);
			popup0 = window.DxPopupActiveForTest;
			if (window.DxCompareChrome != null && window.DxCompareChrome.ActualWidth > 10.0)
			{
				try
				{
					SaveChromePreview(window.DxCompareChrome, basePath + "_cmp_chrome.png");
				}
				catch (Exception)
				{
				}
			}
			chromeAttached = window.DxPopupForTest?.ExtraLayer != null && ReferenceEquals(window.DxPopupForTest?.ExtraLayer, window.DxCompareChrome) && window.DxCompareChrome != null;
			layerInPopup = window.InterfaceLayer.Parent is Grid && window.InterfaceLayer.Parent != window.HostLayout;
			if (!host.TryGetClientOrigin(out int ox, out int oy))
			{
				throw new InvalidOperationException("取对比覆盖层客户区原点失败");
			}
			int[] rx = new int[3], ry = new int[3], rw = new int[3], rh = new int[3];
			for (int i = 0; i < 3; i++)
			{
				if (!host.TryGetPaneRect(i, out rx[i], out ry[i], out rw[i], out rh[i]))
				{
					throw new InvalidOperationException("窗格矩形未就绪 " + i);
				}
			}
			debug += $"rects=[{rx[0]},{ry[0]},{rw[0]}x{rh[0]}] [{rx[1]},{ry[1]},{rw[1]}x{rh[1]}] [{rx[2]},{ry[2]},{rw[2]}x{rh[2]}] origin={ox},{oy}; ";
			// 1) 命中测试：窗格内部命中 DX 子窗口；浮层标题条按钮命中浮层窗口
			{
				POINT p0 = new POINT { X = ox + rx[0] + rw[0] / 2, Y = oy + ry[0] + rh[0] / 2 };
				POINT p1 = new POINT { X = ox + rx[1] + rw[1] / 2, Y = oy + ry[1] + rh[1] / 2 };
				POINT p2 = new POINT { X = ox + rx[2] + rw[2] / 2, Y = oy + ry[2] + rh[2] / 2 };
				IntPtr h0 = WindowFromPoint(p0);
				IntPtr h1 = WindowFromPoint(p1);
				IntPtr h2 = WindowFromPoint(p2);
				paneHitsDx = h0 == host.CanvasHandle && h1 == host.CanvasHandle && h2 == host.CanvasHandle;
				debug += $"hitPanes={h0 == host.CanvasHandle},{h1 == host.CanvasHandle},{h2 == host.CanvasHandle} canvas={host.CanvasHandle}; ";
				Button? exit = window.DxCompareChrome != null ? FindVisual<Button>(window.DxCompareChrome) : null;
				if (exit != null && exit.ActualWidth > 0.0)
				{
					POINT pb = ScreenPoint(exit, new Point(exit.ActualWidth / 2.0, exit.ActualHeight / 2.0));
					IntPtr hb = WindowFromPoint(pb);
					PresentationSource? ps = PresentationSource.FromVisual(window.InterfaceLayer);
					IntPtr popH = (ps as HwndSource)?.Handle ?? IntPtr.Zero;
					buttonHitsPopup = hb != host.CanvasHandle && hb != IntPtr.Zero && (popH == IntPtr.Zero || hb == popH);
					debug += $"exitBtn={pb.X},{pb.Y} hit={hb} popup={popH} exitVisible={exit.IsVisible}; ";
					// 2) 退出按钮可点击（真实路由触发 RequestExit → CloseCompare）→ 放到后面统一验证
				}
				else
				{
					debug += "exitButton=notfound; ";
				}
			}
			// 3) 笔注入：窗格 0 与窗格 2 各写一笔
			async Task<bool> InjectPenAsync(int pane, int pid)
			{
				int x0 = rx[pane] + rw[pane] / 2 - 30, y0 = ry[pane] + rh[pane] / 2 - 20;
				int x1 = x0 + 60, y1 = y0 + 40;
				IntPtr dev = WsDrawSyntheticInput.CreatePenDevice();
				if (dev == IntPtr.Zero)
				{
					return false;
				}
				bool ok = WsDrawSyntheticInput.InjectPen(dev, (uint)pid, WsDrawSyntheticInput.DownFlags, ox + x0, oy + y0, 512);
				for (int i = 1; ok && i <= 4; i++)
				{
					await Task.Delay(24);
					int x = x0 + (x1 - x0) * i / 4;
					int y = y0 + (y1 - y0) * i / 4;
					uint fl = i == 4 ? WsDrawSyntheticInput.UpFlags : WsDrawSyntheticInput.MoveFlags;
					ok = WsDrawSyntheticInput.InjectPen(dev, (uint)pid, fl, ox + x, oy + y, 512);
				}
				WsDrawSyntheticInput.Destroy(dev);
				await Task.Delay(350);
				return ok;
			}
			bool ok0 = await InjectPenAsync(0, 0x6A01);
			bool ok2 = await InjectPenAsync(2, 0x6A02);
			AnnotationDocument d0 = cmp.DocumentAt(0)!;
			AnnotationDocument d1 = cmp.DocumentAt(1)!;
			AnnotationDocument d2 = cmp.DocumentAt(2)!;
			penPane0 = ok0 && d0.Strokes.Count == 1 && host.Commits >= 1;
			penPane2 = ok2 && d2.Strokes.Count == 1 && host.Commits >= 2;
			isoDocs = d1.Strokes.Count == 0 && d0.Strokes.Count == 1 && d2.Strokes.Count == 1;
			paneInk0 = host.PaneInstances(0);
			paneInk1 = host.PaneInstances(1);
			paneInk2 = host.PaneInstances(2);
			activeFollow = cmp.ActiveIndex == 2;
			WsDrawLiveStats live = host.GetLiveStats();
			if (!(live.Instances == 0 && !live.Finished))
			{
				debug += $"liveNotClean={live.Instances}/{live.Finished}; ";
			}
			{
				var shot = await CaptureAsync(host);
				SavePng(shot.data, shot.w, shot.h, basePath + "_cmp_ink.png");
				inkPixels0 = CountDark(shot.data, shot.w, shot.h, rx[0] + rw[0] / 2 - 50, ry[0] + rh[0] / 2 - 40, rx[0] + rw[0] / 2 + 50, ry[0] + rh[0] / 2 + 50);
				inkPixels2 = CountDark(shot.data, shot.w, shot.h, rx[2] + rw[2] / 2 - 50, ry[2] + rh[2] / 2 - 40, rx[2] + rw[2] / 2 + 50, ry[2] + rh[2] / 2 + 50);
				// 分割线：窗格 0 右边缘与窗格 1 左边缘之间的中点
				int gx = (rx[0] + rw[0] + rx[1]) / 2;
				int gy = ry[0] + rh[0] / 2;
				if (gx >= 0 && gx < shot.w && gy >= 0 && gy < shot.h)
				{
					int gi = (gy * shot.w + gx) * 4;
					int b = shot.data[gi], g = shot.data[gi + 1], r = shot.data[gi + 2];
					dividerGray = Math.Abs(r - 142) <= 6 && Math.Abs(g - 152) <= 6 && Math.Abs(b - 168) <= 6;
					debug += $"dividerRGB={r},{g},{b} at {gx},{gy}; ";
				}
			}
			// 3b) 窗格 0 撤销 → 该窗格墨迹清空（整层重建）；重做 → 墨迹恢复（追加）
			{
				d0.Undo();
				await Task.Delay(220);
				int instU = host.PaneInstances(0);
				var shotU = await CaptureAsync(host);
				inkUndo = CountDark(shotU.data, shotU.w, shotU.h, rx[0] + rw[0] / 2 - 50, ry[0] + rh[0] / 2 - 40, rx[0] + rw[0] / 2 + 50, ry[0] + rh[0] / 2 + 50);
				undoPass = d0.Strokes.Count == 0 && instU == 0 && inkUndo == 0 && d2.Strokes.Count == 1;
				d0.Redo();
				await Task.Delay(220);
				int instR = host.PaneInstances(0);
				var shotR = await CaptureAsync(host);
				inkRedo = CountDark(shotR.data, shotR.w, shotR.h, rx[0] + rw[0] / 2 - 50, ry[0] + rh[0] / 2 - 40, rx[0] + rw[0] / 2 + 50, ry[0] + rh[0] / 2 + 50);
				redoPass = d0.Strokes.Count == 1 && instR == paneInk0 && inkRedo > 60 && d2.Strokes.Count == 1;
				debug += $"undo inst={instU} ink={inkUndo} redo inst={instR} ink={inkRedo}; ";
			}
			// 4) 两指手势只作用于所在窗格（窗格 0）
			{
				zoom0Before = cmp.CanvasAt(0)!.CanvasViewMatrix.M11;
				zoom1Before = cmp.CanvasAt(1)!.CanvasViewMatrix.M11;
				int cx = rx[0] + rw[0] / 2, cy = ry[0] + rh[0] / 2;
				uint pidA = 0x6B01, pidB = 0x6B02;
				void ST(int type, uint pid, int flags, float x, float y)
				{
					host!.SimEvent(type, 1, pid, flags, x, y, 0.5f);
				}
				ST(0, pidA, 4, cx - 50f, cy);
				await Task.Delay(40);
				ST(0, pidB, 4, cx + 50f, cy);
				int ax = cx - 50, bx = cx + 50;
				for (int i = 1; i <= 4; i++)
				{
					await Task.Delay(22);
					ax = cx - 50 - i * 12;
					bx = cx + 50 + i * 12;
					ST(1, pidA, 4, ax, cy);
					ST(1, pidB, 4, bx, cy);
				}
				await Task.Delay(22);
				ST(2, pidA, 0, ax, cy);
				ST(2, pidB, 0, bx, cy);
				await Task.Delay(400);
				zoom0After = cmp.CanvasAt(0)!.CanvasViewMatrix.M11;
				zoom1After = cmp.CanvasAt(1)!.CanvasViewMatrix.M11;
				// 窗格 0 视图同步误差
				ZoomCanvas c0 = cmp.CanvasAt(0)!;
				DpiScale dpi = VisualTreeHelper.GetDpi(c0);
				float[] nat = host.GetPaneView(0);
				Matrix cm = c0.CanvasViewMatrix;
				double err = 0;
				err = Math.Max(err, Math.Abs(nat[0] - cm.M11 * dpi.DpiScaleX));
				err = Math.Max(err, Math.Abs(nat[3] - cm.M22 * dpi.DpiScaleY));
				err = Math.Max(err, Math.Abs(nat[4] - cm.OffsetX * dpi.DpiScaleX));
				err = Math.Max(err, Math.Abs(nat[5] - cm.OffsetY * dpi.DpiScaleY));
				viewSyncErr = err;
				gestureOnlyPane0 = zoom0After > zoom0Before * 1.15 && Math.Abs(zoom1After - zoom1Before) < 1e-6 && err < 1.0 && d0.Strokes.Count == 1 && d1.Strokes.Count == 0 && d2.Strokes.Count == 1;
				debug += $"zoom0 {zoom0Before:0.000}→{zoom0After:0.000} zoom1 {zoom1Before:0.000}→{zoom1After:0.000} syncErr={err:0.00}; ";
			}
			// 5) 橡皮/掌托原生化：切橡皮仍接管 → 橡皮端沿窗格 0 笔迹擦除 → 撤销恢复 → 掌托擦窗格 2 笔迹 → 撤销恢复
			{
				cmp.ApplyTool(AnnotationTool.Eraser, hard);
				await Task.Delay(450);
				eraserStays = host.IsActive && window.DxPopupActiveForTest && cmp.CanvasAt(0)!.DxOverlayActive && d0.Strokes.Count == 1 && d2.Strokes.Count == 1;
				int ex0 = rx[0] + rw[0] / 2 - 46, ey0 = ry[0] + rh[0] / 2 - 32;
				int ex1 = rx[0] + rw[0] / 2 + 46, ey1 = ry[0] + rh[0] / 2 + 32;
				host.SimEvent(0, 2, 0x6C01u, 1 | 4, ex0, ey0, 0.5f);
				for (int i = 1; i <= 4; i++)
				{
					await Task.Delay(24);
					host.SimEvent(1, 2, 0x6C01u, 1 | 4, ex0 + (ex1 - ex0) * i / 4, ey0 + (ey1 - ey0) * i / 4, 0.5f);
				}
				await Task.Delay(24);
				host.SimEvent(2, 2, 0x6C01u, 1, ex1, ey1, 0.5f);
				await Task.Delay(380);
				var shotE = await CaptureAsync(host);
				int inkAfterErase = CountDark(shotE.data, shotE.w, shotE.h, rx[0] + rw[0] / 2 - 50, ry[0] + rh[0] / 2 - 40, rx[0] + rw[0] / 2 + 50, ry[0] + rh[0] / 2 + 50);
				eraseCount = d0.Strokes.Count;
				eraseInk = inkAfterErase;
				eraserCut = host.IsActive && d0.Strokes.Count == 0 && host.PaneInstances(0) == 0 && inkAfterErase == 0 && d2.Strokes.Count == 1;
				d0.Undo();
				await Task.Delay(280);
				var shotEU = await CaptureAsync(host);
				int inkAfterUndo = CountDark(shotEU.data, shotEU.w, shotEU.h, rx[0] + rw[0] / 2 - 50, ry[0] + rh[0] / 2 - 40, rx[0] + rw[0] / 2 + 50, ry[0] + rh[0] / 2 + 50);
				eraserUndo = d0.Strokes.Count == 1 && host.PaneInstances(0) == paneInk0 && inkAfterUndo > 60;
				// 掌托擦除（触摸事件带掌托标志 8；默认设置 启用/阈值 90/尺寸 120）
				int px0 = rx[2] + rw[2] / 2 - 34, py0 = ry[2] + rh[2] / 2 - 22;
				int px1 = rx[2] + rw[2] / 2 + 34, py1 = ry[2] + rh[2] / 2 + 22;
				host.SimEvent(0, 1, 0x6C02u, 8 | 4, px0, py0, 0.5f);
				await Task.Delay(24);
				host.SimEvent(1, 1, 0x6C02u, 8 | 4, (px0 + px1) / 2, (py0 + py1) / 2, 0.5f);
				await Task.Delay(24);
				host.SimEvent(1, 1, 0x6C02u, 8 | 4, px1, py1, 0.5f);
				await Task.Delay(24);
				host.SimEvent(2, 1, 0x6C02u, 8, px1, py1, 0.5f);
				await Task.Delay(380);
				var shotP = await CaptureAsync(host);
				int inkP = CountDark(shotP.data, shotP.w, shotP.h, rx[2] + rw[2] / 2 - 50, ry[2] + rh[2] / 2 - 40, rx[2] + rw[2] / 2 + 50, ry[2] + rh[2] / 2 + 50);
				palmCount = d2.Strokes.Count;
				palmInk = inkP;
				palmEraseOk = host.IsActive && d2.Strokes.Count == 0 && host.PaneInstances(2) == 0 && inkP == 0 && d0.Strokes.Count == 1;
				d2.Undo();
				await Task.Delay(280);
				var shotPU = await CaptureAsync(host);
				int inkPU = CountDark(shotPU.data, shotPU.w, shotPU.h, rx[2] + rw[2] / 2 - 50, ry[2] + rh[2] / 2 - 40, rx[2] + rw[2] / 2 + 50, ry[2] + rh[2] / 2 + 50);
				palmUndoOk = d2.Strokes.Count == 1 && host.PaneInstances(2) == paneInk2 && inkPU > 60;
				debug += $"eraser stays={eraserStays} cut={eraserCut} undo={eraserUndo} palm={palmEraseOk} palmUndo={palmUndoOk} eraseCount={eraseCount} eraseInk={eraseInk} palmCount={palmCount} inkP={inkP} inkPU={inkPU} lastErr={host.LastError}; ";
			}
			// 软笔才回退；切回硬笔重接管
			cmp.ApplyTool(AnnotationTool.Pen, hard with { Kind = BrushKind.Soft });
			fallbackOk = await WaitUntil(() => !host.IsActive && !window.DxPopupActiveForTest && !cmp.CanvasAt(0)!.DxOverlayActive, 3000);
			layerBackOnFallback = window.InterfaceLayer.Parent == window.HostLayout;
			await Task.Delay(150);
			cmp.ApplyTool(AnnotationTool.Pen, hard);
			reactivated = await WaitUntil(() => host.IsActive && window.DxPopupActiveForTest && cmp.CanvasAt(0)!.DxOverlayActive, 6000);
			await Task.Delay(250);
			{
				int inst0 = host.PaneInstances(0);
				debug += $"afterReactivate ink0={inst0} popupExtra={(window.DxPopupForTest?.ExtraLayer != null)}; ";
			}
			// 6) 点击浮层「退出对比」按钮 → 退出对比并清理
			{
				Button? exit = window.DxCompareChrome != null ? FindVisual<Button>(window.DxCompareChrome) : null;
				if (exit != null)
				{
					exit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
				}
			}
			exitByButton = await WaitUntil(() => !window.CompareActive && cmp.Count == 0, 3000);
			cleanupOk = await WaitUntil(() => !host.IsActive && !window.DxPopupActiveForTest && window.InterfaceLayer.Parent == window.HostLayout, 3000);
			// 7) 第二轮：2 张进入 → 运行中再拖入第 3 张（窗格数变化触发回退并重新接管）→ 新窗格书写
			{
				bool e2 = cleanupOk && await window.EnterCompareForTestAsync(pages[0], pages[1]);
				if (e2)
				{
					cmp.ApplyTool(AnnotationTool.Pen, hard);
					cmp.SetInputEnabled(true);
				}
				bool a2 = e2 && await WaitUntil(() => host.IsActive && window.DxPopupActiveForTest && cmp.Count == 2 && cmp.IsReady(0) && cmp.IsReady(1), 8000);
				bool addOk = false;
				bool re3 = false;
				bool write2 = false;
				string p2dbg = "";
				if (a2)
				{
					await Task.Delay(250);
					int inst0Before = host.PaneInstances(0);
					await window.HandlePhotoDraggedOutForTestAsync(pages[2]);
					addOk = cmp.Count == 3;
					// 拖入新图后主窗口会按 Surface 的工具/笔刷重设对比区（示例页默认软笔）→ 先回退，再切回硬笔重新接管
					bool fell = await WaitUntil(() => !host.IsActive, 2000);
					cmp.ApplyTool(AnnotationTool.Pen, hard);
					re3 = await WaitUntil(() => cmp.IsReady(2) && host.IsActive && host.TryGetPaneRect(2, out _, out _, out int tw3, out _) && tw3 > 0 && host.PaneInstances(0) == inst0Before, 10000);
					p2dbg = $"inst0Before={inst0Before} count={cmp.Count} ready2={cmp.IsReady(2)} fell={fell} active={host.IsActive} ";
					if (re3)
					{
						await Task.Delay(300);
						if (host.TryGetPaneRect(2, out int x2, out int y2, out int w2, out int h2))
						{
							int x0 = x2 + w2 / 2 - 25, y0 = y2 + h2 / 2 - 15;
							int x1 = x0 + 50, y1 = y0 + 30;
							IntPtr dev = WsDrawSyntheticInput.CreatePenDevice();
							if (dev != IntPtr.Zero)
							{
								bool ok = WsDrawSyntheticInput.InjectPen(dev, 0x6A03u, WsDrawSyntheticInput.DownFlags, ox + x0, oy + y0, 512);
								for (int i = 1; ok && i <= 3; i++)
								{
									await Task.Delay(24);
									uint fl = i == 3 ? WsDrawSyntheticInput.UpFlags : WsDrawSyntheticInput.MoveFlags;
									ok = WsDrawSyntheticInput.InjectPen(dev, 0x6A03u, fl, ox + x0 + (x1 - x0) * i / 3, oy + y0 + (y1 - y0) * i / 3, 512);
								}
								WsDrawSyntheticInput.Destroy(dev);
								await Task.Delay(350);
								write2 = ok && d2.Strokes.Count == 2 && host.PaneInstances(2) > 0 && host.PaneInstances(0) == inst0Before;
								p2dbg += $"ok={ok} d2={d2.Strokes.Count} inst2={host.PaneInstances(2)} inst0={host.PaneInstances(0)} ";
							}
						}
					}
				}
				phase2 = a2 && addOk && re3 && write2;
				p2Info = p2dbg;
				window.CloseCompare();
				await WaitUntil(() => !host.IsActive && !window.DxPopupActiveForTest, 3000);
			}
			// 8) 第三阶段：9 图 3×3 大网格接管 + 新窗格（第 9 格）书写
			{
				List<PageDocument> nine = new List<PageDocument>(pages);
				for (int i = 3; i < 9; i++)
				{
					string png = Path.Combine(imgDir, "cmp-" + (i + 1) + ".png");
					WritePagePng(png, 320, 240, pal[i % pal.Length].fill, pal[i % pal.Length].band);
					BitmapSource thumb = BitmapSource.Create(320, 240, 96.0, 96.0, PixelFormats.Bgra32, null, ReadBgra(png), 320 * 4);
					thumb.Freeze();
					nine.Add(new PageDocument($"对比样本 {i + 1}", png, new CanvasPage(320.0, 240.0), thumb, imgDir));
				}
				bool e9 = await window.EnterCompareForTestAsync(nine.ToArray());
				if (e9)
				{
					cmp.ApplyTool(AnnotationTool.Pen, hard);
					cmp.SetInputEnabled(true);
				}
				bool a9 = e9 && await WaitUntil(() => host.IsActive && window.DxPopupActiveForTest && cmp.Count == 9 && host.TryGetPaneRect(8, out _, out _, out int w8, out _) && w8 > 0, 12000);
				bool grid9 = cmp.GridRows == 3 && cmp.GridColumns == 3 && cmp.GridChildren == 9;
				bool allRects = false;
				bool hit9 = false;
				bool write9 = false;
				if (a9)
				{
					await Task.Delay(350);
					allRects = true;
					for (int i = 0; i < 9; i++)
					{
						if (!host.TryGetPaneRect(i, out _, out _, out int wi, out int hi) || wi <= 0 || hi <= 0)
						{
							allRects = false;
						}
					}
					if (host.TryGetPaneRect(8, out int x8, out int y8, out int w8b, out int h8b))
					{
						POINT p9 = new POINT { X = ox + x8 + w8b / 2, Y = oy + y8 + h8b / 2 };
						hit9 = WindowFromPoint(p9) == host.CanvasHandle;
						int sx0 = x8 + w8b / 2 - 20, sy0 = y8 + h8b / 2 - 14;
						int sx1 = sx0 + 40, sy1 = sy0 + 28;
						IntPtr dev = WsDrawSyntheticInput.CreatePenDevice();
						if (dev != IntPtr.Zero)
						{
							bool ok = WsDrawSyntheticInput.InjectPen(dev, 0x6D01u, WsDrawSyntheticInput.DownFlags, ox + sx0, oy + sy0, 512);
							for (int i = 1; ok && i <= 3; i++)
							{
								await Task.Delay(24);
								uint fl = i == 3 ? WsDrawSyntheticInput.UpFlags : WsDrawSyntheticInput.MoveFlags;
								ok = WsDrawSyntheticInput.InjectPen(dev, 0x6D01u, fl, ox + sx0 + (sx1 - sx0) * i / 3, oy + sy0 + (sy1 - sy0) * i / 3, 512);
							}
							WsDrawSyntheticInput.Destroy(dev);
							await Task.Delay(420);
							AnnotationDocument d8 = cmp.DocumentAt(8)!;
							write9 = ok && d8.Strokes.Count >= 1 && host.PaneInstances(8) > 0 && host.PaneInstances(1) == 0 && cmp.ActiveIndex == 8;
						}
					}
				}
				phase3 = a9 && grid9 && allRects && hit9 && write9;
				p3Info = $"a9={a9} grid={cmp.GridRows}x{cmp.GridColumns}/{cmp.GridChildren} rects={allRects} hit9={hit9} write9={write9} inst8={(a9 ? host.PaneInstances(8) : -1)}";
				if (phase3)
				{
					var shot9 = await CaptureAsync(host);
					SavePng(shot9.data, shot9.w, shot9.h, basePath + "_cmp_nine.png");
				}
				window.CloseCompare();
				await WaitUntil(() => !host.IsActive && !window.DxPopupActiveForTest, 3000);
			}
			pass = active0 && popup0 && chromeAttached && layerInPopup && paneHitsDx && buttonHitsPopup && dividerGray
				&& penPane0 && penPane2 && isoDocs && activeFollow && inkPixels0 > 60 && inkPixels2 > 60 && paneInk0 > 0 && paneInk1 == 0 && paneInk2 > 0
				&& undoPass && redoPass && gestureOnlyPane0 && eraserStays && eraserCut && eraserUndo && palmEraseOk && palmUndoOk
				&& fallbackOk && layerBackOnFallback && reactivated && exitByButton && cleanupOk && phase2 && phase3;
			if (!pass)
			{
				error = debug + $"active0={active0} popup0={popup0} chrome={chromeAttached} layerInPopup={layerInPopup} paneHitsDx={paneHitsDx} buttonHitsPopup={buttonHitsPopup} divider={dividerGray} "
					+ $"penPane0={penPane0} penPane2={penPane2} isoDocs={isoDocs} activeFollow={activeFollow} ink0={inkPixels0} ink2={inkPixels2} inst={paneInk0}/{paneInk1}/{paneInk2} "
					+ $"undo={undoPass}({inkUndo}) redo={redoPass}({inkRedo}) gesture={gestureOnlyPane0} eraser={eraserStays}/{eraserCut}/{eraserUndo}/{palmEraseOk}/{palmUndoOk} fallback={fallbackOk} layerBack={layerBackOnFallback} reactivated={reactivated} exit={exitByButton} cleanup={cleanupOk} phase2={phase2}({p2Info}) phase3={phase3}({p3Info}) err={host.LastError}";
			}
		}
		catch (Exception ex)
		{
			error = ex.Message + " | " + debug;
			pass = false;
		}

		StringBuilder json = new StringBuilder();
		json.Append("{\n");
		json.Append("  \"error\": \"" + error.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", " ").Replace("\n", " ") + "\",\n");
		json.Append($"  \"pass\": {(pass ? "true" : "false")},\n");
		json.Append($"  \"active0\": {(active0 ? "true" : "false")}, \"popup0\": {(popup0 ? "true" : "false")}, \"chromeAttached\": {(chromeAttached ? "true" : "false")}, \"layerInPopup\": {(layerInPopup ? "true" : "false")},\n");
		json.Append($"  \"paneHitsDx\": {(paneHitsDx ? "true" : "false")}, \"buttonHitsPopup\": {(buttonHitsPopup ? "true" : "false")}, \"dividerGray\": {(dividerGray ? "true" : "false")},\n");
		json.Append($"  \"penPane0\": {(penPane0 ? "true" : "false")}, \"penPane2\": {(penPane2 ? "true" : "false")}, \"isoDocs\": {(isoDocs ? "true" : "false")}, \"activeFollow\": {(activeFollow ? "true" : "false")},\n");
		json.Append($"  \"inkPixels0\": {inkPixels0}, \"inkPixels2\": {inkPixels2}, \"paneInstances\": [{paneInk0}, {paneInk1}, {paneInk2}],\n");
		json.Append($"  \"undoPass\": {(undoPass ? "true" : "false")}, \"redoPass\": {(redoPass ? "true" : "false")}, \"inkUndo\": {inkUndo}, \"inkRedo\": {inkRedo},\n");
		json.Append($"  \"gestureOnlyPane0\": {(gestureOnlyPane0 ? "true" : "false")}, \"zoom0Before\": {zoom0Before.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture)}, \"zoom0After\": {zoom0After.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture)}, \"zoom1Before\": {zoom1Before.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture)}, \"zoom1After\": {zoom1After.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture)}, \"viewSyncErr\": {viewSyncErr.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture)},\n");
		json.Append($"  \"fallbackOk\": {(fallbackOk ? "true" : "false")}, \"layerBackOnFallback\": {(layerBackOnFallback ? "true" : "false")}, \"reactivated\": {(reactivated ? "true" : "false")}, \"exitByButton\": {(exitByButton ? "true" : "false")}, \"cleanupOk\": {(cleanupOk ? "true" : "false")},\n");
		json.Append($"  \"eraseCount\": {eraseCount}, \"eraseInk\": {eraseInk}, \"palmCount\": {palmCount}, \"palmInk\": {palmInk},\n");
		json.Append($"  \"eraserStays\": {(eraserStays ? "true" : "false")}, \"eraserCut\": {(eraserCut ? "true" : "false")}, \"eraserUndo\": {(eraserUndo ? "true" : "false")}, \"palmErase\": {(palmEraseOk ? "true" : "false")}, \"palmUndo\": {(palmUndoOk ? "true" : "false")},\n");
		json.Append($"  \"phase2\": {(phase2 ? "true" : "false")}, \"phase3\": {(phase3 ? "true" : "false")}\n");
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

	private static void SaveChromePreview(FrameworkElement chrome, string path)
	{
		int w = (int)Math.Ceiling(chrome.ActualWidth);
		int h = (int)Math.Ceiling(chrome.ActualHeight);
		if (w <= 0 || h <= 0)
		{
			return;
		}
		DrawingVisual dv = new DrawingVisual();
		using (DrawingContext dc = dv.RenderOpen())
		{
			dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(60, 68, 82)), null, new Rect(0.0, 0.0, w, h));
			dc.DrawRectangle(new VisualBrush(chrome), null, new Rect(0.0, 0.0, w, h));
		}
		RenderTargetBitmap rtb = new RenderTargetBitmap(w, h, 96.0, 96.0, PixelFormats.Pbgra32);
		rtb.Render(dv);
		PngBitmapEncoder enc = new PngBitmapEncoder();
		enc.Frames.Add(BitmapFrame.Create(rtb));
		using FileStream fs = new FileStream(path, FileMode.Create, FileAccess.Write);
		enc.Save(fs);
	}

	private static byte[] ReadBgra(string pngPath)
	{
		using FileStream fs = new FileStream(pngPath, FileMode.Open, FileAccess.Read);
		BitmapDecoder dec = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
		FormatConvertedBitmap b = new FormatConvertedBitmap(dec.Frames[0], PixelFormats.Bgra32, null, 0);
		byte[] buf = new byte[b.PixelWidth * b.PixelHeight * 4];
		b.CopyPixels(buf, b.PixelWidth * 4, 0);
		return buf;
	}
}
