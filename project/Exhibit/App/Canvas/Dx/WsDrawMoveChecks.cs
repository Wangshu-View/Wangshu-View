using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Exhibit.App.Annotations;
using Exhibit.Core;

namespace Exhibit.App.Canvas.Dx;

/// <summary>
/// 工具切换墨迹连续性自检：--wsdraw-movecheck &lt;report.json&gt;。
/// 复现录屏 10-21-35 现象：DX 接管时画的笔画，切到「移动」后是否还看得见、文档是否还在、
/// 切回「批注」后是否恢复。每一步同时记录 文档笔画数 / 原生实例数 / 托管层渲染像素数。
/// </summary>
internal static class WsDrawMoveChecks
{
	public static async Task<int> RunAsync(string reportPath)
	{
		Environment.SetEnvironmentVariable("WS_INK_DX", "1");
		Application? app = Application.Current;
		StringBuilder log = new StringBuilder();
		MainWindow? window = null;
		string error = "";
		void Flush()
		{
			try { File.WriteAllText(reportPath, log.ToString() + (error.Length > 0 ? " ERR " + error : ""), Encoding.UTF8); } catch { }
		}
		Flush();
		try
		{
			await app!.Dispatcher.InvokeAsync((Action)(() => { }), DispatcherPriority.Loaded);
			window = new MainWindow(false);
			window.Topmost = true;
			window.Show();
			window.Activate();
			await Task.Delay(450);
			window.Surface.SelectAnnotationTool(AnnotationTool.Pen, new BrushSettings(BrushKind.Hard, Colors.Blue, 6.0));
			window.PrepareLivePreviewForReview();
			await Task.Delay(300);
			AnnotationDocument doc = (AnnotationDocument)typeof(MainWindow).GetField("_liveAnnotationDocument", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(window)!;
			int W = 1280, H = 720;
			byte[] px = new byte[W * H * 4];
			for (int i = 0; i < px.Length; i += 4) { px[i] = 40; px[i + 1] = 120; px[i + 2] = 220; px[i + 3] = 255; }
			WriteableBitmap frame = new WriteableBitmap(W, H, 96.0, 96.0, PixelFormats.Bgr32, null);
			frame.WritePixels(new Int32Rect(0, 0, W, H), px, W * 4, 0);
			CanvasPage page = new CanvasPage(1280.0, 720.0);
			window.Surface.ShowPage(page, frame);
			window.Surface.SetAnnotationDocument(doc);
			window.Surface.InkInputEnabled = true;
			window.Surface.Fit();
			await Task.Delay(500);
			window.Surface.SelectAnnotationTool(AnnotationTool.Pen, new BrushSettings(BrushKind.Hard, Colors.Blue, 6.0));
			await Task.Delay(900);
			WsDrawZoomHost? host = window.DxOverlayHost;
			if (host == null || !host.IsActive || !host.TryGetClientOrigin(out int ox, out int oy))
			{
				throw new InvalidOperationException("DX 未接管 host=" + (host != null) + " err=" + (host?.LastError ?? ""));
			}
			log.Append("dxActive=1 ");
			Flush();

			async Task InjectAsync(int x0, int y0, int x1, int y1, int steps)
			{
				IntPtr dev = WsDrawSyntheticInput.CreatePenDevice();
				if (dev == IntPtr.Zero) throw new InvalidOperationException("CreatePenDevice 失败");
				uint pid = 0x7A11;
				bool ok = WsDrawSyntheticInput.InjectPen(dev, pid, WsDrawSyntheticInput.DownFlags, ox + x0, oy + y0, 512);
				for (int i = 1; ok && i <= steps; i++)
				{
					await Task.Delay(18);
					int x = x0 + (x1 - x0) * i / steps;
					int y = y0 + (y1 - y0) * i / steps;
					uint fl = i == steps ? WsDrawSyntheticInput.UpFlags : WsDrawSyntheticInput.MoveFlags;
					ok = WsDrawSyntheticInput.InjectPen(dev, pid, fl, ox + x, oy + y, 512);
				}
				WsDrawSyntheticInput.Destroy(dev);
				if (!ok) throw new InvalidOperationException("注入失败");
			}
			int DocN() => doc.Strokes.Count;
			int InkN() => (int)host.GetStats()[7];

			// 托管层渲染像素：把 ZoomCanvas 渲到 RTB 数蓝像素（DX 接管期间原生子窗口不计入，仅对回退阶段有意义）
			async Task<long> ManagedBlueAsync()
			{
				long n = 0;
				await window!.Dispatcher.InvokeAsync((Action)(() =>
				{
					try
					{
						int w = (int)window.Surface.ActualWidth, h = (int)window.Surface.ActualHeight;
						if (w <= 0 || h <= 0) return;
						RenderTargetBitmap rtb = new RenderTargetBitmap(w, h, 96.0, 96.0, PixelFormats.Pbgra32);
						rtb.Render(window.Surface);
						byte[] buf = new byte[w * h * 4];
						rtb.CopyPixels(buf, w * 4, 0);
						for (int i = 0; i + 3 < buf.Length; i += 4)
						{
							int b = buf[i], g = buf[i + 1], r = buf[i + 2], a = buf[i + 3];
							if (a > 60 && b > 120 && b - r > 40 && b - g > 40) n++;
						}
					}
					catch (Exception ex) { error = error + " rtb:" + ex.Message; }
				}), DispatcherPriority.Loaded);
				return n;
			}

			await InjectAsync(300, 200, 800, 380, 10);
			await Task.Delay(450);
			log.Append($"| draw: doc={DocN()} ink={InkN()} ");
			Flush();

			// 切「移动」：墨迹应继续可见（托管回退渲染），文档不变
			window.Surface.SelectAnnotationTool(AnnotationTool.Move);
			await Task.Delay(700);
			long blueMove = await ManagedBlueAsync();
			log.Append($"| move: doc={DocN()} dxActive={(host.IsActive ? 1 : 0)} managedBlue={blueMove} ");
			Flush();

			// 切回「批注」：DX 重新接管，全量重建后原生应恢复笔画
			window.Surface.SelectAnnotationTool(AnnotationTool.Pen, new BrushSettings(BrushKind.Hard, Colors.Blue, 6.0));
			await Task.Delay(900);
			log.Append($"| back: doc={DocN()} ink={InkN()} ");
			Flush();

			// 再切一次橡皮→笔（另一条切换路径），确认稳定
			window.Surface.SelectAnnotationTool(AnnotationTool.Eraser);
			await Task.Delay(500);
			window.Surface.SelectAnnotationTool(AnnotationTool.Pen, new BrushSettings(BrushKind.Hard, Colors.Blue, 6.0));
			await Task.Delay(700);
			log.Append($"| eraserRound: doc={DocN()} ink={InkN()} ");
			Flush();

			// 撤销/重做完整性
			doc.Undo();
			await Task.Delay(350);
			log.Append($"| undo: doc={DocN()} ink={InkN()} ");
			doc.Redo();
			await Task.Delay(350);
			log.Append($"| redo: doc={DocN()} ink={InkN()} ");
			Flush();
		}
		catch (Exception ex)
		{
			error = ex.ToString();
			Flush();
		}
		Flush();
		try { window?.Close(); } catch { }
		return error.Length > 0 ? 1 : 0;
	}
}
