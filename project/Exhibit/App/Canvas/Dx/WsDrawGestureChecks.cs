using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Exhibit.App.Annotations;

namespace Exhibit.App.Canvas.Dx;

/// <summary>
/// WSDraw 阶段② D4 手势与橡皮端自检：--wsdraw-gesture &lt;report.json&gt;。
/// 覆盖：两指捏合缩放 + 平移（原生改 view，数学核对）、手势取消第一指墨点、余指不落墨、手势后渲染对齐（提交墨点落点）、
/// 单指仍可正常书写、橡皮端事件（wsd_sim_event）不画墨。
/// </summary>
internal static class WsDrawGestureChecks
{
	private const int PageW = 1600;

	private const int PageH = 1000;

	private const float InkR = 0.10f;

	private const float InkG = 0.12f;

	private const float InkB = 0.16f;

	private const float LiveRadiusPage = 6.0f;

	public static async Task<int> RunAsync(string reportPath)
	{
		Application? app = Application.Current;
		Window window = new Window
		{
			Width = 980,
			Height = 640,
			Title = "WSDraw 0.2.0-dev 手势自检",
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
				Text = "WSDraw 0.2.0-dev D4：两指平移/缩放、手势取消墨点、视图对齐、单指书写、橡皮端",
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

		uint[] pixels = new uint[PageW * PageH];
		for (int i = 0; i < pixels.Length; i++)
		{
			pixels[i] = 0xFFF2F0ECu;
		}

		string error = "";
		string basePath = Path.ChangeExtension(Path.GetFullPath(reportPath), null);
		bool eraserPass = false;
		int eraserInk = -1;
		int eraserEventsWithFlag = 0;
		bool gesturePass = false;
		double viewMaxDiff = -1;
		bool gestureActiveMid = false;
		long gesturesCount = 0;
		bool gestureActiveEnd = false;
		int activeTouchesEnd = -1;
		long touchCancels = 0;
		int strayInkPixels = -1;
		bool strayLiveClean = false;
		double dotErrX = -1, dotErrY = -1;
		int dotPixels = -1;
		bool leftoverPass = false;
		int leftoverInk = -1;
		int leftoverGestures = 0;
		int leftoverActiveTouches = -1;
		bool singlePass = false;
		int singleInk = -1;
		int singleInstances = 0;
		bool singleFinished = false;
		bool pass = false;
		string pngGesture = basePath + "_gesture_after.png";
		string pngDot = basePath + "_gesture_dot.png";
		string pngSingle = basePath + "_gesture_single.png";
		string touchDump = "[]";

		async Task<(byte[] data, int w, int h)> CaptureAsync()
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
			host.SetBackground(pixels, PageW, PageH);
			await Task.Delay(160);
			if (!host.TryGetClientOrigin(out int ox, out int oy))
			{
				throw new InvalidOperationException("取客户区原点失败");
			}
			double dpiX = 1.0, dpiY = 1.0;
			try
			{
				DpiScale d = VisualTreeHelper.GetDpi(host);
				dpiX = d.DpiScaleX;
				dpiY = d.DpiScaleY;
			}
			catch (Exception)
			{
			}
			double hw = host.ActualWidth * dpiX;
			double hh = host.ActualHeight * dpiY;
			float[] m1 = FitMatrixFor((int)Math.Round(hw), (int)Math.Round(hh));
			host.SetView(m1);
			host.SetLiveStyle(InkR, InkG, InkB, 1f, LiveRadiusPage);
			await Task.Delay(200);

			// ---- A) 橡皮端（wsd_sim_event）：flags 带橡皮位 → 不画墨 ----
			host.SimEvent(0, 2, 0x5001, 1 | 4, 120f, 120f, 0.5f);
			host.SimEvent(1, 2, 0x5001, 1 | 4, 150f, 140f, 0.5f);
			host.SimEvent(1, 2, 0x5001, 1 | 4, 180f, 160f, 0.5f);
			host.SimEvent(2, 2, 0x5001, 1, 190f, 170f, 0.5f);
			await Task.Delay(120);
			{
				List<WsDrawInputEvent> evEr = new List<WsDrawInputEvent>();
				host.PollInput(evEr);
				eraserEventsWithFlag = 0;
				foreach (WsDrawInputEvent e in evEr)
				{
					if (e.Kind == WsDrawPointerKind.Pen && e.IsEraser)
					{
						eraserEventsWithFlag++;
					}
				}
				WsDrawLiveStats ls = host.GetLiveStats();
				var shotE = await CaptureAsync();
				SavePng(shotE.data, shotE.w, shotE.h, basePath + "_gesture_eraser.png");
				eraserInk = CountInkInRect(shotE.data, shotE.w, shotE.h, 100, 100, 210, 190);
				eraserPass = eraserEventsWithFlag == 4 && ls.Instances == 0 && !ls.Finished && eraserInk == 0;
				if (!eraserPass)
				{
					error += "橡皮端: flagged=" + eraserEventsWithFlag + " inst=" + ls.Instances + " finished=" + ls.Finished + " ink=" + eraserInk + "; ";
				}
			}

			// ---- B) 两指捏合缩放（距离 100→200）+ 平移（+40,+20）：驱动原生手势状态机 ----
			// 注：本机 Windows 合成注入的多接触帧协议（同帧多指、UP 语义）不可靠，逻辑层用 wsd_sim_event 确定性驱动；
			// OS 单接触路径已由 --wsdraw-input 覆盖，多指真机行为留待真机调优阶段复验。
			double[] exp = new double[6] { m1[0], m1[1], m1[2], m1[3], m1[4], m1[5] };
			double ax = 350, ay = 250, bx = 450, by = 250;
			double prevCx = 400, prevCy = 250, prevDist = 100;
			uint pidA = 0x6001, pidB = 0x6002;
			Action<bool, double, double> SimMove = (isA, nx, ny) =>
			{
				if (isA) { ax = nx; ay = ny; } else { bx = nx; by = ny; }
				double cx = (ax + bx) * 0.5, cy = (ay + by) * 0.5;
				double dist = Math.Sqrt((bx - ax) * (bx - ax) + (by - ay) * (by - ay));
				double k = dist / prevDist;
				double panX = cx - prevCx, panY = cy - prevCy;
				exp[0] *= k; exp[1] *= k; exp[2] *= k; exp[3] *= k;
				exp[4] = k * (exp[4] - prevCx) + prevCx + panX;
				exp[5] = k * (exp[5] - prevCy) + prevCy + panY;
				prevCx = cx; prevCy = cy;
				if (dist > 4.0) prevDist = dist;
			};
			void ST(int type, uint pid, int flags, double x, double y)
			{
				host.SimEvent(type, 1, pid, flags, (float)x, (float)y, 0.5f);
			}
			// 第一指按下：起一个墨点
			ST(0, pidA, 4, 350, 250);
			bool liveStartedByFirstFinger = host.GetLiveStats().Active;
			// 第二指按下：取消第一指墨点并进入手势
			ST(0, pidB, 4, 450, 250);
			WsDrawGestureStats gsMid = host.GetGestureStats();
			gestureActiveMid = gsMid.Active && gsMid.Gestures == 1 && gestureActiveMid == false;
			touchCancels = gsMid.TouchCancels;
			int curAx = 350, curAy = 250, curBx = 450, curBy = 250;
			int[] aMoves = { 337, 325, 312, 300 };
			int[] bMoves = { 463, 475, 488, 500 };
			for (int i = 0; i < 4; i++)
			{
				curAx = aMoves[i];
				ST(1, pidA, 4, curAx, curAy);
				SimMove(true, curAx, curAy);
				curBx = bMoves[i];
				ST(1, pidB, 4, curBx, curBy);
				SimMove(false, curBx, curBy);
			}
			int[] panAx = { 320, 340 }, panAy = { 260, 270 }, panBx = { 520, 540 }, panBy = { 260, 270 };
			for (int i = 0; i < 2; i++)
			{
				curAx = panAx[i]; curAy = panAy[i];
				ST(1, pidA, 4, curAx, curAy);
				SimMove(true, curAx, curAy);
				curBx = panBx[i]; curBy = panBy[i];
				ST(1, pidB, 4, curBx, curBy);
				SimMove(false, curBx, curBy);
			}
			ST(2, pidA, 0, curAx, curAy);
			ST(2, pidB, 0, curBx, curBy);
			await Task.Delay(180);
			{
				float[] actual = host.GetView();
				double maxDiff = 0;
				for (int i = 0; i < 4; i++) maxDiff = Math.Max(maxDiff, Math.Abs(actual[i] - exp[i]));
				maxDiff = Math.Max(maxDiff, Math.Abs(actual[4] - exp[4]));
				maxDiff = Math.Max(maxDiff, Math.Abs(actual[5] - exp[5]));
				viewMaxDiff = maxDiff;
				WsDrawGestureStats gs = host.GetGestureStats();
				gesturesCount = gs.Gestures;
				gestureActiveEnd = gs.Active;
				activeTouchesEnd = gs.ActiveTouches;
				WsDrawLiveStats ls = host.GetLiveStats();
				strayLiveClean = ls.Instances == 0 && !ls.Finished;
				// 页面区域（按新视图）内不应有任何墨迹像素
				float s = actual[0];
				double px0 = actual[4], py0 = actual[5];
				double px1 = px0 + PageW * s, py1 = py0 + PageH * s;
				var shotG = await CaptureAsync();
				SavePng(shotG.data, shotG.w, shotG.h, pngGesture);
				strayInkPixels = CountInkInRect(shotG.data, shotG.w, shotG.h, (int)Math.Ceiling(px0) + 3, (int)Math.Ceiling(py0) + 3, (int)Math.Floor(px1) - 3, (int)Math.Floor(py1) - 3);
				gesturePass = liveStartedByFirstFinger && gestureActiveMid && gesturesCount == 1 && !gestureActiveEnd && activeTouchesEnd == 0 && touchCancels >= 1 && viewMaxDiff < 0.01 && strayInkPixels == 0 && strayLiveClean;
				if (!gesturePass)
				{
					error += "手势: liveStart=" + liveStartedByFirstFinger + " midActive=" + gestureActiveMid + " gestures=" + gesturesCount + " endActive=" + gestureActiveEnd + " touches=" + activeTouchesEnd + " cancels=" + touchCancels + " viewDiff=" + viewMaxDiff.ToString("0.0000") + " strayInk=" + strayInkPixels + " liveClean=" + strayLiveClean + "; ";
				}
			}

			// ---- C) 手势后渲染对齐：提交一个页面点 (400,500) 的墨点，落点应等于 视图*页面 ----
			{
				float[] v = host.GetView();
				double ex = v[0] * 400.0 + v[1] * 500.0 + v[4];
				double ey = v[2] * 400.0 + v[3] * 500.0 + v[5];
				CachedInkStroke dot = BuildDot(400.0, 500.0, 8.0, Color.FromRgb(24, 26, 34));
				List<float> fl = new List<float>(16);
				int n = WsDrawInkBridge.BuildInstances(new List<CachedInkStroke> { dot }, fl);
				host.SetInk(fl.ToArray(), fl.Count);
				await Task.Delay(180);
				var shotD = await CaptureAsync();
				SavePng(shotD.data, shotD.w, shotD.h, pngDot);
				int sx0 = Math.Max(0, (int)ex - 28), sx1 = Math.Min(shotD.w - 1, (int)ex + 28);
				int sy0 = Math.Max(0, (int)ey - 28), sy1 = Math.Min(shotD.h - 1, (int)ey + 28);
				double sumX = 0, sumY = 0, wsum = 0;
				int cnt = 0;
				for (int y = sy0; y <= sy1; y++)
				{
					for (int x = sx0; x <= sx1; x++)
					{
						int o = (y * shotD.w + x) * 4;
						double lum = 0.114 * shotD.data[o] + 0.587 * shotD.data[o + 1] + 0.299 * shotD.data[o + 2];
						if (lum < 120.0)
						{
							double wgt = 120.0 - lum;
							sumX += x * wgt;
							sumY += y * wgt;
							wsum += wgt;
							cnt++;
						}
					}
				}
				dotPixels = cnt;
				if (wsum > 0)
				{
					dotErrX = Math.Abs(sumX / wsum - ex);
					dotErrY = Math.Abs(sumY / wsum - ey);
				}
				if (!(n == 1 && dotPixels > 20 && dotErrX <= 1.5 && dotErrY <= 1.5))
				{
					error += "落点: inst=" + n + " pixels=" + dotPixels + " errX=" + dotErrX.ToString("0.00") + " errY=" + dotErrY.ToString("0.00") + "; ";
				}
				host.ClearInk();
				await Task.Delay(120);
			}

			// ---- D) 手势后余指不落墨；单指仍能正常书写 ----
			{
				uint pidC = 0x6003, pidD = 0x6004;
				ST(0, pidC, 4, 350, 400);
				ST(0, pidD, 4, 420, 400);
				ST(1, pidC, 4, 340, 400);
				ST(1, pidD, 4, 430, 400);
				ST(2, pidC, 0, 340, 400); // C 抬起：手势结束，D 仍按着
				ST(1, pidD, 4, 445, 405); // D 余指继续移动 → 不得起笔
				ST(1, pidD, 4, 460, 410);
				ST(2, pidD, 0, 460, 410);
				await Task.Delay(160);
				WsDrawGestureStats gs = host.GetGestureStats();
				leftoverGestures = (int)gs.Gestures;
				leftoverActiveTouches = gs.ActiveTouches;
				WsDrawLiveStats ls = host.GetLiveStats();
				var shotL = await CaptureAsync();
				SavePng(shotL.data, shotL.w, shotL.h, basePath + "_gesture_leftover.png");
				float[] v = host.GetView();
				float s = v[0];
				leftoverInk = CountInkInRect(shotL.data, shotL.w, shotL.h, (int)Math.Ceiling(v[4]) + 3, (int)Math.Ceiling(v[5]) + 3, (int)Math.Floor(v[4] + PageW * s) - 3, (int)Math.Floor(v[5] + PageH * s) - 3);
				leftoverPass = leftoverGestures == 2 && leftoverActiveTouches == 0 && ls.Instances == 0 && !ls.Finished && leftoverInk == 0;
				if (!leftoverPass)
				{
					error += "余指: gestures=" + leftoverGestures + " touches=" + leftoverActiveTouches + " inst=" + ls.Instances + " finished=" + ls.Finished + " ink=" + leftoverInk + "; ";
				}

				// 单指书写仍正常（OS 合成注入单接触帧）
				IntPtr dev = WsDrawSyntheticInput.CreateTouchDevice(4);
				if (dev == IntPtr.Zero)
				{
					throw new InvalidOperationException("CreateTouchDevice 失败 errno=" + Marshal.GetLastWin32Error());
				}
				uint idS = 3;
				WsDrawSyntheticInput.TouchContact CS(uint flags, int x, int y) => new WsDrawSyntheticInput.TouchContact { PointerId = idS, Flags = flags, ScreenX = ox + x, ScreenY = oy + y, Pressure = 512 };
				async Task FrameS(uint flags, int x, int y, int delayMs)
				{
					if (!WsDrawSyntheticInput.InjectTouchFrame(dev, new[] { CS(flags, x, y) }))
					{
						throw new InvalidOperationException("触摸帧注入失败 errno=" + Marshal.GetLastWin32Error());
					}
					await Task.Delay(delayMs);
				}
				await FrameS(WsDrawSyntheticInput.DownFlags, 200, 350, 30);
				await FrameS(WsDrawSyntheticInput.MoveFlags, 240, 375, 22);
				await FrameS(WsDrawSyntheticInput.MoveFlags, 280, 400, 22);
				await FrameS(WsDrawSyntheticInput.UpFlags, 300, 415, 20);
				WsDrawSyntheticInput.Destroy(dev);
				await Task.Delay(200);
				WsDrawLiveStats ls2 = host.GetLiveStats();
				singleInstances = ls2.Instances;
				singleFinished = ls2.Finished;
				var shotS = await CaptureAsync();
				SavePng(shotS.data, shotS.w, shotS.h, pngSingle);
				singleInk = CountInkInRect(shotS.data, shotS.w, shotS.h, 180, 330, 320, 435);
				singlePass = singleFinished && singleInstances >= 3 && singleInk > 100;
				if (!singlePass)
				{
					error += "单指: inst=" + singleInstances + " finished=" + singleFinished + " ink=" + singleInk + "; ";
				}
			}

			pass = string.IsNullOrEmpty(error) && eraserPass && gesturePass && leftoverPass && singlePass && dotPixels > 20 && dotErrX <= 1.5 && dotErrY <= 1.5;
			{
				List<WsDrawInputEvent> evAll = new List<WsDrawInputEvent>();
				host.PollInput(evAll);
				StringBuilder db = new StringBuilder("[");
				bool firstT = true;
				foreach (WsDrawInputEvent e in evAll)
				{
					if (e.Kind != WsDrawPointerKind.Touch) continue;
					if (!firstT) db.Append(", ");
					firstT = false;
					db.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, "{{\"t\": {0}, \"pid\": {1}, \"x\": {2:0.0}, \"y\": {3:0.0}, \"f\": {4}}}", (int)e.Type, e.PointerId, e.X, e.Y, e.FrameId);
				}
				db.Append("]");
				touchDump = db.ToString();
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
		json.Append($"  \"eraser\": {{\"pass\": {(eraserPass ? "true" : "false")}, \"flaggedEvents\": {eraserEventsWithFlag}, \"inkPixels\": {eraserInk}}},\n");
		json.Append($"  \"gesture\": {{\"pass\": {(gesturePass ? "true" : "false")}, \"activeMid\": {(gestureActiveMid ? "true" : "false")}, \"gestures\": {gesturesCount}, \"activeEnd\": {(gestureActiveEnd ? "true" : "false")}, \"activeTouchesEnd\": {activeTouchesEnd}, \"touchCancels\": {touchCancels}, \"viewMaxAbsDiff\": {viewMaxDiff:0.000000}, \"strayInkPixels\": {strayInkPixels}, \"liveClean\": {(strayLiveClean ? "true" : "false")}}},\n");
		json.Append($"  \"dotAlign\": {{\"pixels\": {dotPixels}, \"errX\": {dotErrX:0.00}, \"errY\": {dotErrY:0.00}}},\n");
		json.Append($"  \"leftover\": {{\"pass\": {(leftoverPass ? "true" : "false")}, \"gestures\": {leftoverGestures}, \"activeTouches\": {leftoverActiveTouches}, \"inkPixels\": {leftoverInk}}},\n");
		json.Append($"  \"singleTouch\": {{\"pass\": {(singlePass ? "true" : "false")}, \"instances\": {singleInstances}, \"finished\": {(singleFinished ? "true" : "false")}, \"inkPixels\": {singleInk}}},\n");
		json.Append($"  \"touchDump\": {touchDump},\n");
		json.Append($"  \"png\": {{\"after\": \"{Esc(pngGesture)}\", \"dot\": \"{Esc(pngDot)}\", \"single\": \"{Esc(pngSingle)}\"}}\n");
		json.Append("}\n");
		Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath)) ?? ".");
		File.WriteAllText(reportPath, json.ToString(), Encoding.UTF8);
		host.Stop();
		window.Close();
		return pass ? 0 : 1;
	}

	private static string Esc(string s)
	{
		return (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
	}

	private static float[] FitMatrixFor(int w, int h)
	{
		double scale = Math.Min((double)w / PageW, (double)h / PageH) * 0.92;
		float tx = (float)((w - PageW * scale) / 2.0);
		float ty = (float)((h - PageH * scale) / 2.0);
		return new float[6] { (float)scale, 0f, 0f, (float)scale, tx, ty };
	}

	private static CachedInkStroke BuildDot(double x, double y, double radius, Color color)
	{
		BrushSettings settings = new BrushSettings(BrushKind.Hard, color, radius * 2.0);
		Point pt = new Point(x, y);
		InkNode[] nodes = new InkNode[] { new InkNode(pt, radius, 0.5f) };
		InkSample[] samples = new InkSample[] { new InkSample(pt, pt, 0, null) };
		RecordedInk record = new RecordedInk(settings, PointerSource.Pen, samples, nodes, 1, 0, null);
		DrawingGroup drawing = new DrawingGroup();
		drawing.Freeze();
		return new CachedInkStroke(record, drawing);
	}

	/// <summary>统计矩形内亮度 &lt; 120 的像素数。</summary>
	private static int CountInkInRect(byte[] bgra, int w, int h, int x0, int y0, int x1, int y1)
	{
		x0 = Math.Max(0, x0);
		y0 = Math.Max(0, y0);
		x1 = Math.Min(w - 1, x1);
		y1 = Math.Min(h - 1, y1);
		int count = 0;
		for (int y = y0; y <= y1; y++)
		{
			for (int x = x0; x <= x1; x++)
			{
				int o = (y * w + x) * 4;
				double lum = 0.114 * bgra[o] + 0.587 * bgra[o + 1] + 0.299 * bgra[o + 2];
				if (lum < 120.0)
				{
					count++;
				}
			}
		}
		return count;
	}

	private static void SavePng(byte[] bgra, int w, int h, string path)
	{
		BitmapSource src = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, bgra, w * 4);
		PngBitmapEncoder enc = new PngBitmapEncoder();
		enc.Frames.Add(BitmapFrame.Create(src));
		using FileStream fs = File.Create(path);
		enc.Save(fs);
	}
}
