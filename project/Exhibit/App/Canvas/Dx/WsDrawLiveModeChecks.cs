using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Exhibit.App.Annotations;
using Exhibit.Core;

namespace Exhibit.App.Canvas.Dx;

/// <summary>
/// 实况模式 DX 回归自检：--wsdraw-livemode &lt;report.json&gt;。
/// 复现"实况画面 + 软笔批注 → 切橡皮触发 DX 接管"的场景，验证：
///  1) 接管时不覆盖画布视图（此前会拉取原生默认单位矩阵视图，导致实况画面跑出视口、整屏变深色）；
///  2) 实况画面按旋转（90°）正确显示在视口内；
///  3) 摄像头帧原地更新（同一 WriteableBitmap + UpdateLiveFrame）时画面随之刷新；
///  4) 切回软笔自动回退、再切橡皮重新接管仍保持视图与画面。
/// </summary>
internal static class WsDrawLiveModeChecks
{
	private static int CountNonBackdrop(byte[] bgra)
	{
		int n = 0;
		for (int i = 0; i + 3 < bgra.Length; i += 16)
		{
			int b = bgra[i], g = bgra[i + 1], r = bgra[i + 2];
			if (Math.Abs(r - 40) + Math.Abs(g - 51) + Math.Abs(b - 74) > 40)
			{
				n++;
			}
		}
		return n;
	}

	private static int CountLime(byte[] bgra)
	{
		int n = 0;
		for (int i = 0; i + 3 < bgra.Length; i += 4)
		{
			int b = bgra[i], g = bgra[i + 1], r = bgra[i + 2];
			if (g > 140 && g - r > 70 && g - b > 70)
			{
				n++;
			}
		}
		return n;
	}

	public static async Task<int> RunAsync(string reportPath)
	{
		Environment.SetEnvironmentVariable("WS_INK_DX", "1");
		Application? app = Application.Current;
		StringBuilder log = new StringBuilder();
		bool softActive = false;
		bool eraserActive = false;
		bool popupOk = false;
		bool viewKept = false;
		bool imageShown = false;
		bool frameUpdated = false;
		bool softStays = false;
		bool softLiveOk = false;
		bool softCommitOk = false;
		bool softCleanOk = false;
		bool reactivated = false;
		bool pass = false;
		MainWindow? window = null;
		try
		{
			await app!.Dispatcher.InvokeAsync((Action)(() => { }), DispatcherPriority.Loaded);
			window = new MainWindow(false);
			window.Topmost = true;
			window.Show();
			window.Activate();
			await Task.Delay(450);
			window.Surface.SelectAnnotationTool(AnnotationTool.Pen, new BrushSettings(BrushKind.Soft, Colors.RoyalBlue, 4.0));
			window.PrepareLivePreviewForReview();
			await Task.Delay(300);
			AnnotationDocument liveDoc = (AnnotationDocument)typeof(MainWindow).GetField("_liveAnnotationDocument", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
			int W = 720, H = 1280;
			byte[] px = new byte[W * H * 4];
			for (int y = 0; y < H; y++)
			{
				for (int x = 0; x < W; x++)
				{
					int i = (y * W + x) * 4;
					px[i] = (byte)(40 + (x * 180 / W));
					px[i + 1] = (byte)(80 + (y * 150 / H));
					px[i + 2] = 220;
					px[i + 3] = 255;
				}
			}
			WriteableBitmap frame = new WriteableBitmap(W, H, 96.0, 96.0, PixelFormats.Bgr32, null);
			frame.WritePixels(new Int32Rect(0, 0, W, H), px, W * 4, 0);
			CanvasPage page = new CanvasPage(1280.0, 720.0);
			window.Surface.ShowPage(page, frame);
			window.Surface.SetAnnotationDocument(liveDoc);
			window.Surface.SetImageRotation(90);
			window.Surface.InkInputEnabled = true;
			window.Surface.Fit();
			await Task.Delay(400);
			Matrix v0 = window.Surface.CanvasViewMatrix;
			softActive = window.DxOverlayActiveForTest && window.DxPopupActiveForTest;
			{
				// 软笔 DX 原生：托管驱动变半径实时层，收笔提交后实时层清空
				WsDrawZoomHost? h0 = window.DxOverlayHost;
				if (h0 != null && h0.IsActive && h0.TryGetClientOrigin(out int ox0, out int oy0))
				{
					window.Surface.SelectAnnotationTool(AnnotationTool.Pen, new BrushSettings(BrushKind.Soft, Colors.Lime, 5.0));
					await Task.Delay(250);
					double[] st0 = h0.GetStats();
					int cw0 = (int)st0[4], ch0 = (int)st0[5];
					byte[] before = new byte[cw0 * ch0 * 4];
					h0.RequestCapture();
					await Task.Run(() => h0.TakeCapture(before, cw0, ch0, 3000));
					int limeBefore = CountLime(before);
					IntPtr dev = WsDrawSyntheticInput.CreatePenDevice();
					uint pid = 0x7A05;
					int x0 = ox0 + (int)(cw0 * 0.30), y0 = oy0 + (int)(ch0 * 0.28);
					int x1 = ox0 + (int)(cw0 * 0.58), y1 = oy0 + (int)(ch0 * 0.55);
					bool iok = dev != IntPtr.Zero && WsDrawSyntheticInput.InjectPen(dev, pid, WsDrawSyntheticInput.DownFlags, x0, y0, 512);
					for (int i = 1; iok && i <= 5; i++)
					{
						await Task.Delay(18);
						int x = x0 + (x1 - x0) * i / 5;
						int y = y0 + (y1 - y0) * i / 5;
						iok = WsDrawSyntheticInput.InjectPen(dev, pid, WsDrawSyntheticInput.MoveFlags, x, y, 512);
					}
					await Task.Delay(70);
					int liveInst = h0.GetLiveStats().Instances;
					byte[] mid = new byte[cw0 * ch0 * 4];
					h0.RequestCapture();
					await Task.Run(() => h0.TakeCapture(mid, cw0, ch0, 3000));
					int limeMid = CountLime(mid);
					softLiveOk = iok && liveInst > 0 && limeMid > limeBefore + 100;
					if (iok)
					{
						iok = WsDrawSyntheticInput.InjectPen(dev, pid, WsDrawSyntheticInput.UpFlags, x1, y1, 512);
					}
					if (dev != IntPtr.Zero)
					{
						WsDrawSyntheticInput.Destroy(dev);
					}
					await Task.Delay(420);
					byte[] after = new byte[cw0 * ch0 * 4];
					h0.RequestCapture();
					await Task.Run(() => h0.TakeCapture(after, cw0, ch0, 3000));
					int limeAfter = CountLime(after);
					softCleanOk = h0.GetLiveStats().Instances == 0 && !h0.GetLiveStats().Finished;
					softCommitOk = iok && liveDoc.Strokes.Count == 1 && limeAfter > limeBefore + 100;
					log.Append("softLive inst=" + liveInst + " mid=" + limeMid + " after=" + limeAfter + " strokes=" + liveDoc.Strokes.Count + " clean=" + softCleanOk + "; ");
				}
			}
			window.Surface.SelectAnnotationTool(AnnotationTool.Eraser);
			await Task.Delay(900);
			WsDrawZoomHost? host = window.DxOverlayHost;
			if (host != null)
			{
				eraserActive = host.IsActive && window.Surface.DxOverlayActive;
				popupOk = window.DxPopupActiveForTest && window.InterfaceLayer.Parent is Grid && window.InterfaceLayer.Parent != window.HostLayout;
				Matrix v1 = window.Surface.CanvasViewMatrix;
				viewKept = Math.Abs(v1.M11 - v0.M11) < 0.02 && Math.Abs(v1.OffsetX - v0.OffsetX) < 3.0 && Math.Abs(v1.OffsetY - v0.OffsetY) < 3.0 && v1.M11 > 1.05;
				double[] st = host.GetStats();
				int cw = (int)st[4], ch = (int)st[5];
				byte[] buf = new byte[cw * ch * 4];
				host.RequestCapture();
				bool capOk = await Task.Run(() => host.TakeCapture(buf, cw, ch, 3000));
				int colorful1 = capOk ? CountNonBackdrop(buf) : -1;
				imageShown = capOk && colorful1 > 20000;
				// 原地更新同一 WriteableBitmap，再调用 UpdateLiveFrame：画面应刷新为纯青色
				for (int y = 0; y < H; y++)
				{
					for (int x = 0; x < W; x++)
					{
						int i = (y * W + x) * 4;
						px[i] = 200;
						px[i + 1] = 180;
						px[i + 2] = 30;
						px[i + 3] = 255;
					}
				}
				frame.WritePixels(new Int32Rect(0, 0, W, H), px, W * 4, 0);
				window.Surface.UpdateLiveFrame(frame);
				await Task.Delay(350);
				byte[] buf2 = new byte[cw * ch * 4];
				host.RequestCapture();
				bool capOk2 = await Task.Run(() => host.TakeCapture(buf2, cw, ch, 3000));
				if (capOk2)
				{
					int ci = ((ch / 2) * cw + cw / 2) * 4;
					int cb = buf2[ci], cg = buf2[ci + 1], cr = buf2[ci + 2];
					frameUpdated = Math.Abs(cr - 30) <= 12 && Math.Abs(cg - 180) <= 12 && Math.Abs(cb - 200) <= 12;
					log.Append("center2=" + cr + "," + cg + "," + cb + " colorful1=" + colorful1 + "; ");
				}
				// 切回软笔：现已由 DX 原生接管（软笔变半径实时层由托管驱动）
				window.Surface.SelectAnnotationTool(AnnotationTool.Pen, new BrushSettings(BrushKind.Soft, Colors.RoyalBlue, 4.0));
				await Task.Delay(500);
				softStays = host.IsActive && window.Surface.DxOverlayActive && window.DxPopupActiveForTest;
				// 再切回橡皮：重新接管且视图与画面仍正常
				window.Surface.SelectAnnotationTool(AnnotationTool.Eraser);
				await Task.Delay(700);
				Matrix v2 = window.Surface.CanvasViewMatrix;
				byte[] buf3 = new byte[cw * ch * 4];
				host.RequestCapture();
				bool capOk3 = await Task.Run(() => host.TakeCapture(buf3, cw, ch, 3000));
				int colorful3 = capOk3 ? CountNonBackdrop(buf3) : -1;
				reactivated = host.IsActive && window.DxPopupActiveForTest && capOk3 && colorful3 > 20000
					&& Math.Abs(v2.M11 - v0.M11) < 0.02 && Math.Abs(v2.OffsetX - v0.OffsetX) < 3.0 && Math.Abs(v2.OffsetY - v0.OffsetY) < 3.0;
				log.Append("v0=" + v0.M11.ToString("0.000") + "," + v0.OffsetX.ToString("0") + "," + v0.OffsetY.ToString("0")
					+ " v1=" + v1.M11.ToString("0.000") + "," + v1.OffsetX.ToString("0") + "," + v1.OffsetY.ToString("0")
					+ " v2=" + v2.M11.ToString("0.000") + "," + v2.OffsetX.ToString("0") + "," + v2.OffsetY.ToString("0")
					+ " colorful3=" + colorful3 + "; ");
				if (capOk)
				{
					BitmapSource src = BitmapSource.Create(cw, ch, 96, 96, PixelFormats.Bgra32, null, buf, cw * 4);
					PngBitmapEncoder enc = new PngBitmapEncoder();
					enc.Frames.Add(BitmapFrame.Create(src));
					using FileStream fs = new FileStream(Path.ChangeExtension(reportPath, null) + "_dx.png", FileMode.Create, FileAccess.Write);
					enc.Save(fs);
				}
			}
			pass = softActive && softLiveOk && softCommitOk && softCleanOk && eraserActive && popupOk && viewKept && imageShown && frameUpdated && softStays && reactivated;
			if (!pass)
			{
				log.Append($"softActive={softActive} softLive={softLiveOk} softCommit={softCommitOk} softClean={softCleanOk} eraserActive={eraserActive} popupOk={popupOk} viewKept={viewKept} imageShown={imageShown} frameUpdated={frameUpdated} softStays={softStays} reactivated={reactivated} err={host?.LastError}");
			}
		}
		catch (Exception ex)
		{
			log.Append("EX " + ex);
			pass = false;
		}
		string text = (pass ? "PASS " : "FAIL ") + log.ToString();
		File.WriteAllText(reportPath, text, Encoding.UTF8);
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
