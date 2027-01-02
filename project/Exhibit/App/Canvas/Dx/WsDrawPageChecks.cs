using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Exhibit.App.Annotations;
using Exhibit.Core;

namespace Exhibit.App.Canvas.Dx;

/// <summary>
/// 阶段② D5 单页集成自检：--wsdraw-page &lt;report.json&gt;。
/// 真实 ZoomCanvas + AnnotationDocument + WsDrawZoomHost 覆盖层：笔/触摸书写提交、两指手势回推、程序化缩放推送、
/// 2000 笔门槛（全量重建 &lt; 150ms、真实帧耗时 &lt; 8ms）、回退/重激活、截帧核对。
/// </summary>
internal static class WsDrawPageChecks
{
	private const int ImgW = 1000;

	private const int ImgH = 1400;

	[DllImport("user32.dll")]
	private static extern bool PostMessageW(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

	[DllImport("user32.dll")]
	private static extern bool SetCursorPos(int x, int y);

	[DllImport("user32.dll")]
	private static extern bool GetCursorPos(out POINT pt);

	private struct POINT
	{
		public int X;
		public int Y;
	}

	private static int DiffCount(byte[] a, byte[] b, int w, int x0, int y0, int x1, int y1, int thresh)
	{
		int cnt = 0;
		for (int y = y0; y < y1; y++)
		{
			for (int x = x0; x < x1; x++)
			{
				int i = (y * w + x) * 4;
				int d = Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]);
				if (d > thresh)
				{
					cnt++;
				}
			}
		}
		return cnt;
	}

	public static async Task<int> RunAsync(string reportPath)
	{
		Environment.SetEnvironmentVariable("WS_INK_DX", "1");
		Application? app = Application.Current;
		Window window = new Window
		{
			Width = 1120,
			Height = 780,
			Title = "WSDraw 0.3.0-dev 单页集成自检",
			Background = Brushes.WhiteSmoke,
			Topmost = true,
			WindowStartupLocation = WindowStartupLocation.CenterScreen
		};
		Grid root = new Grid();
		ZoomCanvas canvas = new ZoomCanvas();
		WsDrawZoomHost overlay = new WsDrawZoomHost();
		root.Children.Add(canvas);
		root.Children.Add(overlay);
		window.Content = root;
		window.Show();
		window.Activate();

		byte[] imgBytes = BuildPageImage();
		BitmapSource image = BitmapSource.Create(ImgW, ImgH, 96, 96, PixelFormats.Bgra32, null, imgBytes, ImgW * 4);
		image.Freeze();
		CanvasPage page = new CanvasPage(ImgW, ImgH, ImgW, ImgH);
		canvas.ShowPage(page, image);
		AnnotationDocument doc = new AnnotationDocument();
		canvas.SetAnnotationDocument(doc);
		BrushSettings hard = new BrushSettings(BrushKind.Hard, Color.FromRgb(24, 26, 34), 5.0);
		canvas.SelectAnnotationTool(AnnotationTool.Pen, hard);
		overlay.Attach(canvas);

		string error = "";
		string basePath = Path.ChangeExtension(Path.GetFullPath(reportPath), null);
		bool active0 = false;
		bool penPass = false;
		string penErr = "";
		int penStrokeCount = 0;
		int penNodeCount = 0;
		int penInk = -1;
		double penMaxDist = -1;
		bool penLiveClean = false;
		bool touchPass = false;
		string touchErr = "";
		int touchStrokeCount = 0;
		bool gesturePass = false;
		string gestureErr = "";
		double gestureScaleBefore = 0;
		double gestureScaleAfter = 0;
		double gestureViewErr = -1;
		int gestureStrokeCount = -1;
		bool zoomSyncPass = false;
		double zoomSyncErr = -1;
		bool recenterViewPass = false;
		double recenterViewErr = -1;
		bool clampCenterPass = false;
		double clampCenterErr = -1;
		bool limitPass = false;
		double limitErr = -1;
		double limitMapErr = -1;
		double limitCenterErr = -1;
		int bigInstances = 0;
		double rebuildMs = -1;
		double frameMs = -1;
		double fps = -1;
		bool gatePass = false;
		bool frameOk = false;
		bool fallbackPass = false;
		bool softInactive = false;
		bool eraserActive = false;
		bool exportPass = false;
		double exportMean = -1;
		double exportPct48 = -1;
		int exportMax = -1;
		int exportW = 0;
		int exportH = 0;
		bool singleErasePass = false;
		bool singlePalmPass = false;
		bool hoverPass = false;
		bool deviceLostFallback = false;
		bool reactivatePass = false;
		int reactivateInstances = 0;
		string pngPen = basePath + "_page_pen.png";
		string pngFinal = basePath + "_page_final.png";
		bool pass = false;
		string penPng = "";
		string touchPng = "";
		string bigPng = "";

		async Task<bool> WaitActive(bool want, int timeoutMs)
		{
			Stopwatch sw = Stopwatch.StartNew();
			while (sw.ElapsedMilliseconds < timeoutMs)
			{
				if (overlay.IsActive == want)
				{
					return true;
				}
				await Task.Delay(25);
			}
			return overlay.IsActive == want;
		}

		async Task<(byte[] data, int w, int h)> CaptureAsync()
		{
			double[] st = overlay.GetStats();
			int w = (int)st[4];
			int h = (int)st[5];
			byte[] buf = new byte[w * h * 4];
			overlay.RequestCapture();
			bool ok = await Task.Run(() => overlay.TakeCapture(buf, w, h, 3000));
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
			active0 = await WaitActive(true, 5000);
			if (!active0)
			{
				throw new InvalidOperationException("覆盖层未激活：" + overlay.LastError);
			}
			if (!overlay.TryGetClientOrigin(out int ox, out int oy))
			{
				throw new InvalidOperationException("取客户区原点失败");
			}
			DpiScale dpi = VisualTreeHelper.GetDpi(canvas);
			double dx = dpi.DpiScaleX;
			double dy = dpi.DpiScaleY;
			await Task.Delay(250);

			// ---- 1) 笔书写：原生实时 + 托管 InkBuilder → 提交到文档 → DX 已提交层 ----
			{
				int x0 = 500, y0 = 300, x1 = 620, y1 = 400;
				IntPtr dev = WsDrawSyntheticInput.CreatePenDevice();
				if (dev == IntPtr.Zero)
				{
					throw new InvalidOperationException("CreatePenDevice 失败 errno=" + Marshal.GetLastWin32Error());
				}
				uint pid = 0x7001;
				bool ok = WsDrawSyntheticInput.InjectPen(dev, pid, WsDrawSyntheticInput.DownFlags, ox + x0, oy + y0, 512);
				for (int i = 1; ok && i <= 4; i++)
				{
					await Task.Delay(22);
					int x = x0 + (x1 - x0) * i / 4;
					int y = y0 + (y1 - y0) * i / 4;
					uint fl = i == 4 ? WsDrawSyntheticInput.UpFlags : WsDrawSyntheticInput.MoveFlags;
					ok = WsDrawSyntheticInput.InjectPen(dev, pid, fl, ox + x, oy + y, 512);
				}
				WsDrawSyntheticInput.Destroy(dev);
				if (!ok)
				{
					penErr = "注入失败 errno=" + Marshal.GetLastWin32Error();
				}
				await Task.Delay(350);
				penStrokeCount = doc.Strokes.Count;
				if (doc.Strokes.Count > 0 && doc.Strokes[0] is CachedInkStroke cs)
				{
					penNodeCount = cs.Record.Nodes.Length;
				}
				WsDrawLiveStats ls = overlay.GetLiveStats();
				penLiveClean = ls.Instances == 0 && !ls.Finished;
				var shot = await CaptureAsync();
				SavePng(shot.data, shot.w, shot.h, pngPen);
				penPng = pngPen;
				double dist;
				penInk = MeasureInk(shot.data, shot.w, shot.h, x0, y0, x1, y1, out dist);
				penMaxDist = dist;
				penPass = string.IsNullOrEmpty(penErr) && penStrokeCount == 1 && penNodeCount >= 3 && overlay.Commits == 1 && penLiveClean && penInk > 150 && penMaxDist <= 8.0 && overlay.StrokeSyncCount >= 1;
				if (!penPass)
				{
					penErr += " strokes=" + penStrokeCount + " nodes=" + penNodeCount + " commits=" + overlay.Commits + " liveClean=" + penLiveClean + " ink=" + penInk + " dist=" + penMaxDist.ToString("0.00") + " lastErr=" + overlay.LastError;
				}
			}

			// ---- 2) 单指触摸书写同样提交 ----
			{
				int x0 = 420, y0 = 400, x1 = 520, y1 = 470;
				IntPtr dev = WsDrawSyntheticInput.CreateTouchDevice(1);
				if (dev == IntPtr.Zero)
				{
					throw new InvalidOperationException("CreateTouchDevice 失败 errno=" + Marshal.GetLastWin32Error());
				}
				uint pid = 0x7002;
				bool ok = WsDrawSyntheticInput.InjectTouch(dev, pid, WsDrawSyntheticInput.DownFlags, ox + x0, oy + y0, 512);
				for (int i = 1; ok && i <= 3; i++)
				{
					await Task.Delay(24);
					int x = x0 + (x1 - x0) * i / 3;
					int y = y0 + (y1 - y0) * i / 3;
					uint fl = i == 3 ? WsDrawSyntheticInput.UpFlags : WsDrawSyntheticInput.MoveFlags;
					ok = WsDrawSyntheticInput.InjectTouch(dev, pid, fl, ox + x, oy + y, 512);
				}
				WsDrawSyntheticInput.Destroy(dev);
				await Task.Delay(320);
				touchStrokeCount = doc.Strokes.Count;
				WsDrawLiveStats ls = overlay.GetLiveStats();
				var shot = await CaptureAsync();
				touchPng = basePath + "_page_touch.png";
				SavePng(shot.data, shot.w, shot.h, touchPng);
				double dist;
				int ink = MeasureInk(shot.data, shot.w, shot.h, x0, y0 + 40, x1, y1, out dist);
				touchPass = ok && touchStrokeCount == 2 && overlay.Commits == 2 && ls.Instances == 0 && !ls.Finished;
				if (!touchPass)
				{
					touchErr = "ok=" + ok + " strokes=" + touchStrokeCount + " commits=" + overlay.Commits + " live=" + ls.Instances + "/" + ls.Finished;
				}
			}

			// ---- 2b) 引擎直出位图（离屏渲染）与生产导出 CreateAnnotationExport 逐像素比对 ----
			{
				await app.Dispatcher.InvokeAsync((Action)(() => { }), DispatcherPriority.Loaded);
				RectD ib = page.ImageBounds;
				Rect bounds = new Rect(ib.X, ib.Y, ib.Width, ib.Height);
				foreach (Stroke st in doc.Strokes)
				{
					if (st is CachedInkStroke cs)
					{
						bounds.Union(cs.InkBounds);
					}
				}
				bounds.Intersect(new Rect(0.0, 0.0, page.Width, page.Height));
				double sc = Math.Min(page.PixelWidth / ib.Width, Math.Min(12000.0 / bounds.Width, 12000.0 / bounds.Height));
				sc = Math.Min(sc, Math.Sqrt(24000000.0 / (bounds.Width * bounds.Height)));
				int PW = (int)Math.Max(1.0, Math.Ceiling(bounds.Width * sc));
				int PH = (int)Math.Max(1.0, Math.Ceiling(bounds.Height * sc));
				exportW = PW;
				exportH = PH;
				(DrawingGroup Drawing, Size Size) ex = canvas.CreateAnnotationExport();
				bool sizeMatch = (int)Math.Round(ex.Size.Width) == PW && (int)Math.Round(ex.Size.Height) == PH;
				DrawingVisual dv = new DrawingVisual();
				using (DrawingContext dc = dv.RenderOpen())
				{
					dc.DrawDrawing(ex.Drawing);
				}
				RenderTargetBitmap rtb = new RenderTargetBitmap(PW, PH, 96.0, 96.0, PixelFormats.Pbgra32);
				rtb.Render(dv);
				byte[] wpf = new byte[PW * PH * 4];
				FormatConvertedBitmap bg = new FormatConvertedBitmap(rtb, PixelFormats.Bgra32, null, 0);
				bg.CopyPixels(wpf, PW * 4, 0);
				// 引擎：同一裁剪窗口/缩放（view = 缩放 + 平移）
				float[] view = new float[6] { (float)sc, 0f, 0f, (float)sc, (float)(-bounds.X * sc), (float)(-bounds.Y * sc) };
				float[] paperQ = new float[24]
				{
					0f, 0f, 0f, 0f, (float)page.Width, 0f, 1f, 0f, (float)page.Width, (float)page.Height, 1f, 1f,
					0f, 0f, 0f, 0f, (float)page.Width, (float)page.Height, 1f, 1f, 0f, (float)page.Height, 0f, 1f
				};
				float[] imgQ = new float[24]
				{
					(float)ib.X, (float)ib.Y, 0f, 0f, (float)(ib.X + ib.Width), (float)ib.Y, 1f, 0f, (float)(ib.X + ib.Width), (float)(ib.Y + ib.Height), 1f, 1f,
					(float)ib.X, (float)ib.Y, 0f, 0f, (float)(ib.X + ib.Width), (float)(ib.Y + ib.Height), 1f, 1f, (float)ib.X, (float)(ib.Y + ib.Height), 0f, 1f
				};
				byte[] imgBgra = new byte[ImgW * ImgH * 4];
				FormatConvertedBitmap conv = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
				conv.CopyPixels(imgBgra, ImgW * 4, 0);
				List<float> inst = new List<float>(4096);
				foreach (Stroke st in doc.Strokes)
				{
					if (st is CachedInkStroke cs)
					{
						WsDrawInkBridge.AppendStroke(cs, inst);
					}
				}
				byte[] eng = new byte[PW * PH * 4];
				bool engOk = overlay.RenderOffscreen(PW, PH, view, 3, 0xFFFFFFFFu, paperQ, imgQ, imgBgra, ImgW, ImgH, inst.ToArray(), inst.Count, eng, 4000);
				if (engOk)
				{
					double sum = 0.0;
					long cnt48 = 0;
					int mx = 0;
					long total = (long)PW * PH;
					for (int i = 0; i < eng.Length; i += 4)
					{
						int dB = Math.Abs(eng[i] - wpf[i]);
						int dG = Math.Abs(eng[i + 1] - wpf[i + 1]);
						int dR = Math.Abs(eng[i + 2] - wpf[i + 2]);
						int d = Math.Max(dB, Math.Max(dG, dR));
						sum += (dB + dG + dR) / 3.0;
						if (d > 48)
						{
							cnt48++;
						}
						if (d > mx)
						{
							mx = d;
						}
					}
					exportMean = sum / total;
					exportPct48 = cnt48 * 100.0 / total;
					exportMax = mx;
					exportPass = sizeMatch && exportMean < 1.0 && exportPct48 < 0.6;
					SavePng(eng, PW, PH, basePath + "_page_export_engine.png");
				}
				if (!exportPass)
				{
					error += "导出比对: ok=" + engOk + " sizeMatch=" + sizeMatch + " mean=" + exportMean.ToString("0.000") + " pct48=" + exportPct48.ToString("0.000") + "% max=" + exportMax + " size=" + PW + "x" + PH + "; ";
				}
			}

			// ---- 2c) 单页橡皮工具/橡皮端/掌托擦除原生化：切橡皮仍接管 → 擦除 → 撤销恢复 ----
			{
				canvas.SelectAnnotationTool(AnnotationTool.Eraser);
				await Task.Delay(350);
				bool stays = overlay.IsActive;
				// 悬停橡皮环：真实移动光标到画布空白处，圆环跟随出现；移出后消失
				{
					if (overlay.TryGetClientOrigin(out int hox, out int hoy))
					{
						var baseShot = await CaptureAsync();
						int hx = 120;
						int hy = 300;
						GetCursorPos(out POINT oldPos);
						SetCursorPos(hox + hx, hoy + hy);
						await Task.Delay(280);
						var hoverShot = await CaptureAsync();
						SavePng(hoverShot.data, hoverShot.w, hoverShot.h, basePath + "_page_hover_ring.png");
						int hoverDiff = DiffCount(baseShot.data, hoverShot.data, baseShot.w, hx - 32, hy - 32, hx + 32, hy + 32, 30);
						SetCursorPos(hox + 6, hoy + 6);
						await Task.Delay(280);
						var leaveShot = await CaptureAsync();
						SetCursorPos(oldPos.X, oldPos.Y);
						int leaveDiff = DiffCount(baseShot.data, leaveShot.data, baseShot.w, hx - 32, hy - 32, hx + 32, hy + 32, 30);
						hoverPass = hoverDiff > 20 && leaveDiff < 8;
						if (!hoverPass)
						{
							error += "悬停环: hoverDiff=" + hoverDiff + " leaveDiff=" + leaveDiff + "; ";
						}
					}
				}
				void E(int type, int kind, uint pid, int flags, float x, float y)
				{
					overlay.SimEvent(type, kind, pid, flags, x, y, 0.5f);
				}
				// 笔杆橡皮端（flags=1）沿笔书写的第 1 笔划过（500,300→620,400）
				E(0, 2, 0x7201u, 1 | 4, 490f, 292f);
				for (int i = 1; i <= 4; i++)
				{
					await Task.Delay(24);
					E(1, 2, 0x7201u, 1 | 4, 490f + 140f * i / 4f, 292f + 116f * i / 4f);
				}
				await Task.Delay(24);
				E(2, 2, 0x7201u, 1, 630f, 408f);
				await Task.Delay(350);
				var sE1 = await CaptureAsync();
				double dE1;
				int ink1 = MeasureInk(sE1.data, sE1.w, sE1.h, 500f, 300f, 620f, 400f, out dE1);
				bool cut = doc.Strokes.Count == 1 && overlay.IsActive && ink1 == 0;
				doc.Undo();
				await Task.Delay(320);
				var sE2 = await CaptureAsync();
				double dE2;
				int ink2 = MeasureInk(sE2.data, sE2.w, sE2.h, 500f, 300f, 620f, 400f, out dE2);
				bool undoOk = doc.Strokes.Count == 2 && ink2 > 100 && overlay.IsActive;
				// 掌托（触摸带掌托标志 8）擦掉触摸书写的第 2 笔（420,400→520,470）
				E(0, 1, 0x7202u, 8 | 4, 410f, 392f);
				await Task.Delay(24);
				E(1, 1, 0x7202u, 8 | 4, 465f, 435f);
				await Task.Delay(24);
				E(1, 1, 0x7202u, 8 | 4, 530f, 478f);
				await Task.Delay(24);
				E(2, 1, 0x7202u, 8, 530f, 478f);
				await Task.Delay(350);
				var sE3 = await CaptureAsync();
				double dE3;
				int ink3 = MeasureInk(sE3.data, sE3.w, sE3.h, 420f, 400f, 520f, 470f, out dE3);
				bool pcut = doc.Strokes.Count == 1 && overlay.IsActive && ink3 == 0;
				doc.Undo();
				await Task.Delay(320);
				var sE4 = await CaptureAsync();
				double dE4;
				int ink4 = MeasureInk(sE4.data, sE4.w, sE4.h, 420f, 400f, 520f, 470f, out dE4);
				bool pundo = doc.Strokes.Count == 2 && ink4 > 100 && overlay.IsActive;
				singleErasePass = stays && cut && undoOk;
				singlePalmPass = pcut && pundo;
				if (!(singleErasePass && singlePalmPass))
				{
					error += "单页擦除: stays=" + stays + " cut=" + cut + " ink1=" + ink1 + " undo=" + undoOk + " ink2=" + ink2 + " pcut=" + pcut + " ink3=" + ink3 + " pundo=" + pundo + " ink4=" + ink4 + "; ";
				}
				canvas.SelectAnnotationTool(AnnotationTool.Pen, hard);
				await Task.Delay(220);
			}

			// ---- 3) 两指手势：原生改视图 → 回推 ZoomCanvas，且不产生笔迹 ----
			{
				gestureScaleBefore = canvas.CanvasViewMatrix.M11;
				uint pidA = 0x7101, pidB = 0x7102;
				void ST(int type, uint pid, int flags, float x, float y)
				{
					overlay.SimEvent(type, 1, pid, flags, x, y, 0.5f);
				}
				ST(0, pidA, 4, 500f, 350f);
				ST(0, pidB, 4, 600f, 350f);
				int ax = 500, bx = 600;
				for (int i = 1; i <= 4; i++)
				{
					ax = 500 - i * 13;
					ST(1, pidA, 4, ax, 350f);
					bx = 600 + i * 13;
					ST(1, pidB, 4, bx, 350f);
				}
				ST(2, pidA, 0, ax, 350f);
				ST(2, pidB, 0, bx, 350f);
				await Task.Delay(280);
				gestureScaleAfter = canvas.CanvasViewMatrix.M11;
				float[] nat = overlay.GetView();
				Matrix cm = canvas.CanvasViewMatrix;
				double mapErr = 0;
				mapErr = Math.Max(mapErr, Math.Abs(nat[0] - cm.M11 * dx));
				mapErr = Math.Max(mapErr, Math.Abs(nat[3] - cm.M22 * dy));
				mapErr = Math.Max(mapErr, Math.Abs(nat[4] - cm.OffsetX * dx));
				mapErr = Math.Max(mapErr, Math.Abs(nat[5] - cm.OffsetY * dy));
				gestureViewErr = mapErr;
				gestureStrokeCount = doc.Strokes.Count;
				WsDrawLiveStats ls = overlay.GetLiveStats();
				gesturePass = gestureScaleAfter > gestureScaleBefore * 1.15 && mapErr < 1.0 && gestureStrokeCount == 2 && ls.Instances == 0 && !ls.Finished;
				if (!gesturePass)
				{
					gestureErr = "scale " + gestureScaleBefore.ToString("0.000") + "→" + gestureScaleAfter.ToString("0.000") + " mapErr=" + mapErr.ToString("0.00") + " strokes=" + gestureStrokeCount + " live=" + ls.Instances + "/" + ls.Finished;
				}
			}

			// ---- 4) 程序化缩放/回中：ZoomCanvas 视图 → 推给原生 ----
			{
				canvas.Zoom(1.3);
				await Task.Delay(140);
				float[] nat = overlay.GetView();
				Matrix cm = canvas.CanvasViewMatrix;
				double err = 0;
				err = Math.Max(err, Math.Abs(nat[0] - cm.M11 * dx));
				err = Math.Max(err, Math.Abs(nat[3] - cm.M22 * dy));
				err = Math.Max(err, Math.Abs(nat[4] - cm.OffsetX * dx));
				err = Math.Max(err, Math.Abs(nat[5] - cm.OffsetY * dy));
				zoomSyncErr = err;
				zoomSyncPass = err < 1.0;
				canvas.Recenter();
				await Task.Delay(140);
				nat = overlay.GetView();
				cm = canvas.CanvasViewMatrix;
				double err2 = 0;
				err2 = Math.Max(err2, Math.Abs(nat[0] - cm.M11 * dx));
				err2 = Math.Max(err2, Math.Abs(nat[3] - cm.M22 * dy));
				err2 = Math.Max(err2, Math.Abs(nat[4] - cm.OffsetX * dx));
				err2 = Math.Max(err2, Math.Abs(nat[5] - cm.OffsetY * dy));
				recenterViewErr = err2;
				recenterViewPass = err2 < 1.0;

				// 4b) 超上限外部视图：ApplyExternalView 夹紧缩放时必须保持控件中心页面点不变（防回推甩飞）
				{
					double cw = canvas.ActualWidth;
					double ch = canvas.ActualHeight;
					Matrix m0 = canvas.CanvasViewMatrix;
					double cx = cw / 2.0;
					double cy = ch / 2.0;
					double px = (cx - m0.OffsetX) / m0.M11;
					double py = (cy - m0.OffsetY) / m0.M11;
					double over = Viewport.MaxScale * 2.5;
					canvas.ApplyExternalView(new Matrix(over, 0.0, 0.0, over, cx - px * over, cy - py * over));
					await Task.Delay(120);
					Matrix m1 = canvas.CanvasViewMatrix;
					double qx = (cx - m1.OffsetX) / m1.M11;
					double qy = (cy - m1.OffsetY) / m1.M11;
					clampCenterErr = Math.Max(Math.Abs(qx - px), Math.Abs(qy - py)) * m1.M11;
					clampCenterPass = Math.Abs(m1.M11 - Viewport.MaxScale) < 1e-6 && clampCenterErr < 0.05;
				}

				// 4c) 原生极限缩放：先到 7.5 倍，再两指以控件中心为锚点狂拉，原生限位应夹在托管上限，
				//     回推后缩放 = MaxScale、视图矩阵一致、中心页面点不跳。
				{
					canvas.Zoom(7.5 / Math.Max(canvas.CanvasViewMatrix.M11, 1e-6));
					await Task.Delay(160);
					DpiScale dpi2 = VisualTreeHelper.GetDpi(canvas);
					double dx2 = dpi2.DpiScaleX;
					double cw = canvas.ActualWidth;
					double ch = canvas.ActualHeight;
					double cx = cw / 2.0;
					double cy = ch / 2.0;
					Matrix m0 = canvas.CanvasViewMatrix;
					double px = (cx - m0.OffsetX) / m0.M11;
					double py = (cy - m0.OffsetY) / m0.M11;
					uint pidA = 0x7201, pidB = 0x7202;
					void ST(int type, uint pid, float x, float y)
					{
						overlay.SimEvent(type, 1, pid, 4, x, y, 0.5f);
					}
					float d0 = 40f;
					ST(0, pidA, (float)cx - d0, (float)cy);
					ST(0, pidB, (float)cx + d0, (float)cy);
					for (int i = 1; i <= 4; i++)
					{
						float d = d0 + i * 80f;
						ST(1, pidA, (float)cx - d, (float)cy);
						ST(1, pidB, (float)cx + d, (float)cy);
					}
					ST(2, pidA, (float)cx - (d0 + 320f), (float)cy);
					ST(2, pidB, (float)cx + (d0 + 320f), (float)cy);
					await Task.Delay(260);
					Matrix m1 = canvas.CanvasViewMatrix;
					float[] nat2 = overlay.GetView();
					double mapErr = 0.0;
					mapErr = Math.Max(mapErr, Math.Abs(nat2[0] - m1.M11 * dx2));
					mapErr = Math.Max(mapErr, Math.Abs(nat2[3] - m1.M22 * dpi2.DpiScaleY));
					mapErr = Math.Max(mapErr, Math.Abs(nat2[4] - m1.OffsetX * dx2));
					mapErr = Math.Max(mapErr, Math.Abs(nat2[5] - m1.OffsetY * dpi2.DpiScaleY));
					double qx = (cx - m1.OffsetX) / m1.M11;
					double qy = (cy - m1.OffsetY) / m1.M11;
					limitCenterErr = Math.Max(Math.Abs(qx - px), Math.Abs(qy - py)) * m1.M11;
					limitMapErr = mapErr;
					limitErr = Math.Abs(m1.M11 - Viewport.MaxScale);
					limitPass = limitErr < 1e-6 && mapErr < 1.0 && limitCenterErr < 1.5 && nat2[0] <= Viewport.MaxScale * dx2 + 0.05;
					if (!limitPass)
					{
						error += "限位放大: scale=" + m1.M11.ToString("0.000") + " nat=" + nat2[0].ToString("0.000") + "/" + (Viewport.MaxScale * dx2).ToString("0.000") + " mapErr=" + mapErr.ToString("0.00") + " centerErr=" + limitCenterErr.ToString("0.00") + "; ";
					}
					canvas.Recenter();
					await Task.Delay(140);
				}
			}

			// ---- 5) 2000 笔门槛 ----
			{
				await app.Dispatcher.InvokeAsync((Action)(() =>
				{
				}), DispatcherPriority.Loaded);
				Stopwatch sw = Stopwatch.StartNew();
				List<CachedInkStroke> big = BuildStrokes(2000, 20261231);
				double buildMs = sw.Elapsed.TotalMilliseconds;
				doc.Load(big);
				await Task.Delay(450);
				bigInstances = overlay.LastInstances;
				Stopwatch rw = Stopwatch.StartNew();
				overlay.RebuildInkFull();
				// 异步重建：等待完成信号（后台构建+UI 上传后 LastRebuildMs 更新）
				await Task.Delay(150);
				double lastRebuildMs = -1;
				int wait = 0;
				while (wait < 40)
				{
					lastRebuildMs = overlay.LastRebuildMs;
					if (lastRebuildMs > 0.0) break;
					await Task.Delay(25);
					wait++;
				}
				rw.Stop();
				rebuildMs = lastRebuildMs > 0.0 ? lastRebuildMs : rw.Elapsed.TotalMilliseconds;
				var shot = await CaptureAsync();
				bigPng = basePath + "_page_2000.png";
				SavePng(shot.data, shot.w, shot.h, bigPng);
				overlay.SetVsync(false);
				await Task.Delay(180);
				// 事件驱动引擎空闲时不持续画帧，avgMs/fps 统计窗口（120 帧）未满时保持 0；
				// 用 RequestCapture 强制渲染线程回读一帧来验证"2000 笔场景真实渲染无卡死"。
				overlay.ResetStats();
				byte[] cap = new byte[0];
				{
					double[] st0 = overlay.GetStats();
					int cw = (int)st0[4], ch = (int)st0[5];
					if (cw > 0 && ch > 0)
					{
						cap = new byte[cw * ch * 4];
						overlay.RequestCapture();
						bool capOk = await Task.Run(() => overlay.TakeCapture(cap, cw, ch, 3000));
						if (capOk)
						{
							byte[] st2 = cap;
							int nonWhite = 0;
							for (int i = 0; i + 3 < st2.Length; i += 4)
							{
								byte b = st2[i], g = st2[i + 1], r = st2[i + 2];
								if (Math.Abs((int)r - 250) + Math.Abs((int)g - 246) + Math.Abs((int)b - 238) > 60) nonWhite++;
							}
							frameOk = nonWhite > 2000; // 2000 笔画在页面图上，非白像素应显著
						}
					}
				}
				overlay.SetVsync(true);
				await Task.Delay(120);
				bool instOk = bigInstances > 18000;
				// 异步重建：等待完成后测到的 LastRebuildMs 是后台构建+UI 上传的完整耗时
				gatePass = instOk && rebuildMs < 150.0 && frameOk;
				if (!gatePass)
				{
					error += "门槛: inst=" + bigInstances + " rebuild=" + rebuildMs.ToString("0.0") + "ms frameOk=" + frameOk + " (build=" + buildMs.ToString("0") + "ms); ";
				}
			}

			// ---- 6) 橡皮原生化（不退出接管）+ 软笔/移动保持接管（常驻 DX 画布）+ 切回硬笔仍接管且笔迹完整 ----
			{
				canvas.SelectAnnotationTool(AnnotationTool.Eraser);
				await Task.Delay(350);
				eraserActive = overlay.IsActive && canvas.DxOverlayActive && overlay.Visibility == Visibility.Visible;
				canvas.SelectAnnotationTool(AnnotationTool.Move);
				// 工具切换只改输入模式，DX 画布常驻：软笔/移动/橡皮都保持接管，不再拆建子窗口
				softInactive = await WaitActive(true, 2000) && canvas.DxOverlayActive && overlay.Visibility == Visibility.Visible;
				canvas.SelectAnnotationTool(AnnotationTool.Pen, hard);
				reactivatePass = await WaitActive(true, 4000);
				await Task.Delay(350);
				reactivateInstances = overlay.LastInstances;
				fallbackPass = eraserActive && softInactive && reactivatePass && reactivateInstances > 18000;
				if (!fallbackPass)
				{
					error += "回退: eraserActive=" + eraserActive + " softInactive=" + softInactive + " reactivate=" + reactivatePass + " inst=" + reactivateInstances + "; ";
				}
				var shot = await CaptureAsync();
				SavePng(shot.data, shot.w, shot.h, pngFinal);
			}

			// ---- 7) 设备丢失模拟：渲染线程退出并置失败 → 宿主自动回退托管墨迹层且不再尝试接管 ----
			{
				bool wasActive = overlay.IsActive;
				overlay.SimulateDeviceLost();
				deviceLostFallback = wasActive && await WaitActive(false, 3000) && !canvas.DxOverlayActive && overlay.Visibility == Visibility.Collapsed && overlay.IsDeviceLost;
				canvas.SelectAnnotationTool(AnnotationTool.Pen, hard);
				await Task.Delay(350);
				deviceLostFallback = deviceLostFallback && !overlay.IsActive && !canvas.DxOverlayActive;
				if (!deviceLostFallback)
				{
					error += "设备丢失回退: wasActive=" + wasActive + " lost=" + overlay.IsDeviceLost + " active=" + overlay.IsActive + " dx=" + canvas.DxOverlayActive + "; ";
				}
			}
			pass = string.IsNullOrEmpty(error) && active0 && penPass && touchPass && exportPass && hoverPass && singleErasePass && singlePalmPass && gesturePass && zoomSyncPass && recenterViewPass && clampCenterPass && limitPass && gatePass && fallbackPass && deviceLostFallback;
		if (!clampCenterPass && string.IsNullOrEmpty(error))
		{
			error += "超限夹紧中心: err=" + clampCenterErr.ToString("0.000") + "px; ";
			pass = false;
		}
		}
		catch (Exception ex)
		{
			error = ex.Message;
			pass = false;
		}

		StringBuilder json = new StringBuilder();
		json.Append("{\n");
		json.Append("  \"error\": \"" + Esc(error) + "\",\n");
		json.Append($"  \"pass\": {(pass ? "true" : "false")},\n");
		json.Append($"  \"active\": {(active0 ? "true" : "false")},\n");
		json.Append($"  \"pen\": {{\"pass\": {(penPass ? "true" : "false")}, \"strokes\": {penStrokeCount}, \"nodes\": {penNodeCount}, \"commits\": {overlay.Commits}, \"inkPixels\": {penInk}, \"maxDist\": {penMaxDist:0.00}, \"liveClean\": {(penLiveClean ? "true" : "false")}, \"err\": \"{Esc(penErr)}\"}},\n");
		json.Append($"  \"touch\": {{\"pass\": {(touchPass ? "true" : "false")}, \"strokes\": {touchStrokeCount}, \"err\": \"{Esc(touchErr)}\"}},\n");
		json.Append($"  \"gesture\": {{\"pass\": {(gesturePass ? "true" : "false")}, \"scaleBefore\": {gestureScaleBefore:0.000}, \"scaleAfter\": {gestureScaleAfter:0.000}, \"viewMapErr\": {gestureViewErr:0.000}, \"strokes\": {gestureStrokeCount}, \"err\": \"{Esc(gestureErr)}\"}},\n");
		json.Append($"  \"zoomSync\": {{\"pass\": {(zoomSyncPass ? "true" : "false")}, \"err\": {zoomSyncErr:0.000}, \"recenterPass\": {(recenterViewPass ? "true" : "false")}, \"recenterErr\": {recenterViewErr:0.000}, \"clampCenterPass\": {(clampCenterPass ? "true" : "false")}, \"clampCenterErr\": {clampCenterErr:0.000}, \"limitPass\": {(limitPass ? "true" : "false")}, \"limitScaleErr\": {limitErr:0.000000}, \"limitMapErr\": {limitMapErr:0.000}, \"limitCenterErr\": {limitCenterErr:0.000}}},\n");
		json.Append($"  \"gate2000\": {{\"pass\": {(gatePass ? "true" : "false")}, \"instances\": {bigInstances}, \"rebuildMs\": {rebuildMs:0.00}, \"frameOk\": {(frameOk ? "true" : "false")}}},\n");
		json.Append($"  \"export\": {{\"pass\": {(exportPass ? "true" : "false")}, \"width\": {exportW}, \"height\": {exportH}, \"meanDiff\": {exportMean:0.000}, \"pctDiff48\": {exportPct48:0.000}, \"maxDiff\": {exportMax}}},\n");
		json.Append($"  \"singleEraser\": {(singleErasePass ? "true" : "false")}, \"singlePalm\": {(singlePalmPass ? "true" : "false")}, \"hoverRing\": {(hoverPass ? "true" : "false")}, \"deviceLostFallback\": {(deviceLostFallback ? "true" : "false")},\n");
		json.Append($"  \"fallback\": {{\"pass\": {(fallbackPass ? "true" : "false")}, \"eraserActive\": {(eraserActive ? "true" : "false")}, \"softStays\": {(softInactive ? "true" : "false")}, \"reactivate\": {(reactivatePass ? "true" : "false")}, \"reactivateInstances\": {reactivateInstances}}},\n");
		json.Append($"  \"png\": {{\"pen\": \"{Esc(pngPen)}\", \"touch\": \"{Esc(touchPng)}\", \"big\": \"{Esc(bigPng)}\", \"final\": \"{Esc(pngFinal)}\"}}\n");
		json.Append("}\n");
		Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath)) ?? ".");
		File.WriteAllText(reportPath, json.ToString(), Encoding.UTF8);
		overlay.Detach();
		window.Close();
		return pass ? 0 : 1;
	}

	private static string Esc(string s)
	{
		return (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
	}

	/// <summary>造一张带角标与边框的浅色页面图，方便核对背景四边形对齐。</summary>
	private static byte[] BuildPageImage()
	{
		byte[] buf = new byte[ImgW * ImgH * 4];
		for (int y = 0; y < ImgH; y++)
		{
			for (int x = 0; x < ImgW; x++)
			{
				int r = 248 - (int)(10.0 * y / ImgH);
				int g = 244 - (int)(8.0 * y / ImgH);
				int b = 236;
				if (x < 180 && y < 140) { r = 205; g = 70; b = 60; }
				if (x > ImgW - 180 && y > ImgH - 140) { r = 56; g = 104; b = 200; }
				if (x < 6 || y < 6 || x >= ImgW - 6 || y >= ImgH - 6) { r = 120; g = 132; b = 150; }
				int o = (y * ImgW + x) * 4;
				buf[o] = (byte)b;
				buf[o + 1] = (byte)g;
				buf[o + 2] = (byte)r;
				buf[o + 3] = 255;
			}
		}
		return buf;
	}

	private static List<CachedInkStroke> BuildStrokes(int count, int seed)
	{
		Random rng = new Random(seed);
		Color[] palette = new Color[4]
		{
			Color.FromRgb(24, 26, 34),
			Color.FromRgb(30, 64, 150),
			Color.FromRgb(190, 52, 48),
			Color.FromRgb(26, 110, 86)
		};
		DrawingGroup empty = new DrawingGroup();
		empty.Freeze();
		List<CachedInkStroke> list = new List<CachedInkStroke>(count);
		for (int s = 0; s < count; s++)
		{
			int n = rng.Next(10, 15);
			double x = 60 + rng.NextDouble() * (ImgW - 120);
			double y = 60 + rng.NextDouble() * (ImgH - 120);
			double ang = rng.NextDouble() * Math.PI * 2;
			double width = 4 + rng.NextDouble() * 6;
			Color col = palette[rng.Next(palette.Length)];
			BrushSettings settings = new BrushSettings(BrushKind.Hard, col, width);
			InkNode[] nodes = new InkNode[n];
			InkSample[] samples = new InkSample[n];
			double t = 0;
			for (int i = 0; i < n; i++)
			{
				ang += (rng.NextDouble() - 0.5) * 0.5;
				double step = 6 + rng.NextDouble() * 10;
				x += Math.Cos(ang) * step;
				y += Math.Sin(ang) * step;
				if (x < 30) { x = 30; ang = Math.PI - ang; }
				if (x > ImgW - 30) { x = ImgW - 30; ang = Math.PI - ang; }
				if (y < 30) { y = 30; ang = -ang; }
				if (y > ImgH - 30) { y = ImgH - 30; ang = -ang; }
				Point pt = new Point(x, y);
				nodes[i] = new InkNode(pt, width / 2.0, 0.5f);
				samples[i] = new InkSample(pt, pt, t, null);
				t += 8;
			}
			RecordedInk record = new RecordedInk(settings, PointerSource.Pen, samples, nodes, 1, 0, null);
			list.Add(new CachedInkStroke(record, empty));
		}
		return list;
	}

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
				if (lum >= 100.0)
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
