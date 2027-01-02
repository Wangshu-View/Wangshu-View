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

namespace Exhibit.App.Canvas.Dx;

/// <summary>
/// WSDraw 阶段② D4 实时层自检：--wsdraw-live &lt;report.json&gt;。
/// 合成注入触摸 / 笔，验证：原生实时绘制、位置正确、压感笔迹、收笔保留、视图变换后跟随页面、清理后消失、
/// 提交延迟。截帧（回读后缓冲）会短暂卡渲染线程，所以延迟在单独的一笔（笔，全程不截帧）上测。
/// </summary>
internal static class WsDrawLiveChecks
{
	private const int PageW = 1600;

	private const int PageH = 1000;

	private const float InkR = 0.10f;

	private const float InkG = 0.12f;

	private const float InkB = 0.16f;

	private const float LiveRadiusPage = 6.0f;

	private const int Steps = 5;

	public static async Task<int> RunAsync(string reportPath)
	{
		Application? app = Application.Current;
		Window window = new Window
		{
			Width = 980,
			Height = 640,
			Title = "WSDraw 0.3.0-dev 实时层自检",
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
				Text = "WSDraw 0.3.0-dev D4：原生实时层（输入 → 实时胶囊绘制 → 截图验证 / 视图跟随 / 延迟）",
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
			pixels[i] = 0xFFF2F0ECu; // 浅色纸面
		}

		string error = "";
		string basePath = Path.ChangeExtension(Path.GetFullPath(reportPath), null);
		int px0 = 300, py0 = 180, px1 = 500, py1 = 330; // 笔（干净延迟测量 + 墨迹），视图 1 下
		int tx0 = 250, ty0 = 150, tx1 = 550, ty1 = 350; // 触摸（中途截帧），视图 1 下
		int expectInst = Steps + 1; // 单点圆点 1 + Steps 段
		bool penErr = false;
		int penErrno = 0;
		bool touchErr = false;
		int touchErrno = 0;
		bool penFinished = false;
		int penInstances = 0;
		double penLatMax = 0;
		double penLatArrMax = 0;
		double penLatArrLast = 0;
		double penLatFrames = 0;
		string traceJson = "[]";
		string inputTraceJson = "[]";
		int penInk = -1;
		double penMaxDist = -1;
		int penClearInk = -1;
		bool midActive = false;
		int midInstances = 0;
		int midInk = -1;
		double midMaxDist = -1;
		int finInstances = 0;
		bool finFinished = false;
		double touchLatMaxInfo = 0;
		int finInk = -1;
		double finMaxDist = -1;
		int view2Ink = -1;
		double view2MaxDist = -1;
		int clearInk = -1;
		bool livePass = false;
		string pngPen = basePath + "_live_pen.png";
		string pngPenClear = basePath + "_live_pen_clear.png";
		string pngMid = basePath + "_live_mid.png";
		string pngFin = basePath + "_live_fin.png";
		string pngView2 = basePath + "_live_view2.png";
		string pngClear = basePath + "_live_clear.png";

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
			await Task.Delay(160);

			// ---- 1) 笔：干净的一笔（后台注入，全程不截帧），测真实提交延迟 ----
			Task penTask = Task.Run(async () =>
			{
				IntPtr dev = WsDrawSyntheticInput.CreatePenDevice();
				if (dev == IntPtr.Zero)
				{
					penErrno = Marshal.GetLastWin32Error();
					penErr = true;
					return;
				}
				uint id = 0x3002;
				uint[] press = new uint[] { 358u, 512u, 666u, 820u, 922u };
				bool ok = WsDrawSyntheticInput.InjectPen(dev, id, WsDrawSyntheticInput.DownFlags, ox + px0, oy + py0, press[0]);
				for (int i = 1; ok && i < Steps; i++)
				{
					await Task.Delay(35);
					int x = px0 + (px1 - px0) * i / Steps;
					int y = py0 + (py1 - py0) * i / Steps;
					ok = WsDrawSyntheticInput.InjectPen(dev, id, WsDrawSyntheticInput.MoveFlags, ox + x, oy + y, press[i]);
				}
				if (ok)
				{
					await Task.Delay(35);
					ok = WsDrawSyntheticInput.InjectPen(dev, id, WsDrawSyntheticInput.UpFlags, ox + px1, oy + py1, press[4]);
				}
				WsDrawSyntheticInput.Destroy(dev);
				if (!ok)
				{
					penErrno = Marshal.GetLastWin32Error();
					penErr = true;
				}
			});
			await penTask;
			await Task.Delay(170);
			if (!penErr)
			{
				WsDrawLiveStats pl = host.GetLiveStats();
				penInstances = pl.Instances;
				penFinished = pl.Finished;
				penLatMax = pl.LatMaxMs;
				penLatArrMax = pl.LatArrMaxMs;
				penLatArrLast = pl.LatArrLastMs;
				penLatFrames = pl.Frames;
				float[] trBuf = new float[1024];
				int trN = host.TakeLiveTrace(trBuf);
				StringBuilder tb = new StringBuilder("[");
				for (int ti = 0; ti < trN; ti++)
				{
					if (ti > 0) tb.Append(", ");
					tb.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, "{{\"latArr\": {0:0.00}, \"latSample\": {1:0.00}, \"gap\": {2:0.00}, \"inst\": {3}}}", trBuf[ti * 4], trBuf[ti * 4 + 1], trBuf[ti * 4 + 2], (int)trBuf[ti * 4 + 3]);
				}
				tb.Append("]");
				traceJson = tb.ToString();
				float[] itBuf = new float[1536];
				int itN = host.TakeLiveInputTrace(itBuf);
				StringBuilder ib = new StringBuilder("[");
				for (int ii = 0; ii < itN; ii++)
				{
					if (ii > 0) ib.Append(", ");
					ib.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, "{{\"type\": {0}, \"kind\": {1}, \"pid\": {2}, \"inst\": {3}, \"pend\": {4:0.0}, \"ver\": {5}}}", (int)itBuf[ii * 6], (int)itBuf[ii * 6 + 1], (int)itBuf[ii * 6 + 2], (int)itBuf[ii * 6 + 3], itBuf[ii * 6 + 4], (int)itBuf[ii * 6 + 5]);
				}
				ib.Append("]");
				inputTraceJson = ib.ToString();
				var shotP = await CaptureAsync();
				SavePng(shotP.data, shotP.w, shotP.h, pngPen);
				double dist;
				penInk = MeasureInk(shotP.data, shotP.w, shotP.h, px0, py0, px1, py1, out dist);
				penMaxDist = dist;
			}

			// ---- 2) 清理实时层：笔迹消失 ----
			host.ClearLive();
			await Task.Delay(150);
			{
				var shotC = await CaptureAsync();
				SavePng(shotC.data, shotC.w, shotC.h, pngPenClear);
				double dist;
				penClearInk = MeasureInk(shotC.data, shotC.w, shotC.h, px0, py0, px1, py1, out dist);
			}

			// ---- 3) 触摸笔画：后台注入，中途截帧，验证实时可见与完工保留 ----
			Task touchTask = Task.Run(async () =>
			{
				IntPtr dev = WsDrawSyntheticInput.CreateTouchDevice();
				if (dev == IntPtr.Zero)
				{
					touchErrno = Marshal.GetLastWin32Error();
					touchErr = true;
					return;
				}
				uint id = 0x3001;
				bool ok = WsDrawSyntheticInput.InjectTouch(dev, id, WsDrawSyntheticInput.DownFlags, ox + tx0, oy + ty0, 512);
				for (int i = 1; ok && i < Steps; i++)
				{
					await Task.Delay(40);
					int x = tx0 + (tx1 - tx0) * i / Steps;
					int y = ty0 + (ty1 - ty0) * i / Steps;
					ok = WsDrawSyntheticInput.InjectTouch(dev, id, WsDrawSyntheticInput.MoveFlags, ox + x, oy + y, 512);
				}
				if (ok)
				{
					await Task.Delay(40);
					ok = WsDrawSyntheticInput.InjectTouch(dev, id, WsDrawSyntheticInput.UpFlags, ox + tx1, oy + ty1, 512);
				}
				WsDrawSyntheticInput.Destroy(dev);
				if (!ok)
				{
					touchErrno = Marshal.GetLastWin32Error();
					touchErr = true;
				}
			});
			await Task.Delay(110);
			WsDrawLiveStats mid = host.GetLiveStats();
			midActive = mid.Active;
			midInstances = mid.Instances;
			var shotMid = await CaptureAsync();
			SavePng(shotMid.data, shotMid.w, shotMid.h, pngMid);
			double midDist;
			midInk = MeasureInk(shotMid.data, shotMid.w, shotMid.h, tx0, ty0, tx1, ty1, out midDist);
			midMaxDist = midDist;
			await touchTask;
			await Task.Delay(160);
			if (!touchErr)
			{
				WsDrawLiveStats fin = host.GetLiveStats();
				finInstances = fin.Instances;
				finFinished = fin.Finished;
				touchLatMaxInfo = fin.LatMaxMs;
				var shotFin = await CaptureAsync();
				SavePng(shotFin.data, shotFin.w, shotFin.h, pngFin);
				double finDist;
				finInk = MeasureInk(shotFin.data, shotFin.w, shotFin.h, tx0, ty0, tx1, ty1, out finDist);
				finMaxDist = finDist;
			}

			// ---- 4) 视图变换：实时笔迹跟随页面 ----
			float s2 = m1[0] * 0.8f;
			float tx2 = m1[4] + 70f;
			float ty2 = m1[5] - 25f;
			float[] m2 = new float[6] { s2, 0f, 0f, s2, tx2, ty2 };
			host.SetView(m2);
			await Task.Delay(150);
			{
				PointD a = ToClient(m2, ToPage(m1, tx0, ty0));
				PointD b = ToClient(m2, ToPage(m1, tx1, ty1));
				var shotV = await CaptureAsync();
				SavePng(shotV.data, shotV.w, shotV.h, pngView2);
				double dist;
				view2Ink = MeasureInk(shotV.data, shotV.w, shotV.h, (float)a.X, (float)a.Y, (float)b.X, (float)b.Y, out dist);
				view2MaxDist = dist;
			}

			// ---- 5) 清理：消失 ----
			host.ClearLive();
			await Task.Delay(150);
			{
				PointD a = ToClient(m2, ToPage(m1, tx0, ty0));
				PointD b = ToClient(m2, ToPage(m1, tx1, ty1));
				var shotC = await CaptureAsync();
				SavePng(shotC.data, shotC.w, shotC.h, pngClear);
				double dist;
				clearInk = MeasureInk(shotC.data, shotC.w, shotC.h, (float)a.X, (float)a.Y, (float)b.X, (float)b.Y, out dist);
			}

			// ---- 判定 ----
			List<string> errs = new List<string>();
			if (penErr) errs.Add("笔注入失败 errno=" + penErrno);
			else
			{
				if (penInstances != expectInst) errs.Add("笔：实例数 " + penInstances + " ≠ " + expectInst);
				if (!penFinished) errs.Add("笔：收笔后未标记 finished");
				if (penInk < 150) errs.Add("笔：墨迹像素不足 " + penInk);
				if (penMaxDist > 7.0) errs.Add("笔：墨迹偏离 " + penMaxDist.ToString("0.0"));
				if (penLatArrMax <= 0 || penLatArrMax > 40.0) errs.Add("到达→成帧延迟超阈值 " + penLatArrMax.ToString("0.0") + "ms");
				if (penLatFrames < 3) errs.Add("实时帧数过少 " + penLatFrames);
				if (penClearInk != 0) errs.Add("笔：清理后仍有墨迹像素 " + penClearInk);
			}
			if (touchErr) errs.Add("触摸注入失败 errno=" + touchErrno);
			else
			{
				if (midInk < 120) errs.Add("中途截帧几乎无墨迹像素 midInk=" + midInk);
				if (midMaxDist > 7.0) errs.Add("中途墨迹偏离笔画 " + midMaxDist.ToString("0.0"));
				if (finInstances != expectInst) errs.Add("触摸：实例数 " + finInstances + " ≠ " + expectInst);
				if (!finFinished) errs.Add("触摸：收笔后未标记 finished");
				if (finInk < 200) errs.Add("触摸：墨迹像素不足 " + finInk);
				if (finMaxDist > 7.0) errs.Add("触摸：墨迹偏离笔画 " + finMaxDist.ToString("0.0"));
				if (view2Ink < 150) errs.Add("视图变换后墨迹像素不足 " + view2Ink);
				if (view2MaxDist > 7.0) errs.Add("视图变换后墨迹偏离 " + view2MaxDist.ToString("0.0"));
				if (clearInk != 0) errs.Add("清理后仍有墨迹像素 " + clearInk);
			}
			error = string.Join("; ", errs);
			livePass = errs.Count == 0;
		}
		catch (Exception ex)
		{
			error = ex.Message;
		}

		StringBuilder json = new StringBuilder();
		json.Append("{\n");
		json.Append("  \"error\": \"" + error.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\",\n");
		json.Append($"  \"pass\": {(livePass ? "true" : "false")},\n");
		json.Append($"  \"pen\": {{\"ok\": {((!penErr) ? "true" : "false")}, \"instances\": {penInstances}, \"finished\": {(penFinished ? "true" : "false")}, \"inkPixels\": {penInk}, \"maxDist\": {penMaxDist:0.00}, \"latMaxMs\": {penLatMax:0.00}, \"latArrMaxMs\": {penLatArrMax:0.00}, \"latArrLastMs\": {penLatArrLast:0.00}, \"latFrames\": {(long)penLatFrames}, \"clearInk\": {penClearInk}}},\n");
		json.Append($"  \"touch\": {{\"midActive\": {(midActive ? "true" : "false")}, \"midInstances\": {midInstances}, \"midInk\": {midInk}, \"midMaxDist\": {midMaxDist:0.00}, \"instances\": {finInstances}, \"finished\": {(finFinished ? "true" : "false")}, \"inkPixels\": {finInk}, \"maxDist\": {finMaxDist:0.00}, \"latMaxDuringCaptureMs\": {touchLatMaxInfo:0.00}}},\n");
		json.Append($"  \"viewChange\": {{\"inkPixels\": {view2Ink}, \"maxDist\": {view2MaxDist:0.00}}},\n");
		json.Append($"  \"afterClear\": {{\"inkPixels\": {clearInk}}},\n");
		json.Append($"  \"penLatencyTrace\": {traceJson},\n");
		json.Append($"  \"penInputTrace\": {inputTraceJson},\n");
		json.Append($"  \"png\": {{\"pen\": \"{Esc(pngPen)}\", \"penClear\": \"{Esc(pngPenClear)}\", \"mid\": \"{Esc(pngMid)}\", \"fin\": \"{Esc(pngFin)}\", \"view2\": \"{Esc(pngView2)}\", \"clear\": \"{Esc(pngClear)}\"}}\n");
		json.Append("}\n");
		Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath)) ?? ".");
		File.WriteAllText(reportPath, json.ToString(), Encoding.UTF8);
		host.Stop();
		window.Close();
		return livePass ? 0 : 1;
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

	private struct PointD
	{
		public double X;
		public double Y;
	}

	private static PointD ToPage(float[] m, double cx, double cy)
	{
		double det = (double)m[0] * m[3] - (double)m[1] * m[2];
		double dx = cx - m[4];
		double dy = cy - m[5];
		return new PointD { X = (dx * m[3] - dy * m[1]) / det, Y = (-dx * m[2] + dy * m[0]) / det };
	}

	private static PointD ToClient(float[] m, PointD p)
	{
		return new PointD { X = m[0] * p.X + m[1] * p.Y + m[4], Y = m[2] * p.X + m[3] * p.Y + m[5] };
	}

	/// <summary>统计线段附近的墨迹像素数（亮度 &lt; 120）及离线段最远距离。</summary>
	private static int MeasureInk(byte[] bgra, int w, int h, float ax, float ay, float bx, float by, out double maxDist)
	{
		int x0 = Math.Max(0, (int)Math.Floor(Math.Min(ax, bx) - 18.0));
		int x1 = Math.Min(w - 1, (int)Math.Ceiling(Math.Max(ax, bx) + 18.0));
		int y0 = Math.Max(0, (int)Math.Floor(Math.Min(ay, by) - 18.0));
		int y1 = Math.Min(h - 1, (int)Math.Ceiling(Math.Max(ay, by) + 18.0));
		double vx = bx - ax;
		double vy = by - ay;
		double len2 = vx * vx + vy * vy;
		int count = 0;
		double maxD = 0;
		for (int y = y0; y <= y1; y++)
		{
			for (int x = x0; x <= x1; x++)
			{
				int o = (y * w + x) * 4;
				double lum = 0.114 * bgra[o] + 0.587 * bgra[o + 1] + 0.299 * bgra[o + 2];
				if (lum >= 120.0)
				{
					continue;
				}
				count++;
				double t = len2 > 1e-9 ? ((x - ax) * vx + (y - ay) * vy) / len2 : 0.0;
				t = Math.Max(0.0, Math.Min(1.0, t));
				double qx = ax + vx * t;
				double qy = ay + vy * t;
				double d = Math.Sqrt((x - qx) * (x - qx) + (y - qy) * (y - qy));
				if (d > maxD) maxD = d;
			}
		}
		maxDist = maxD;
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
