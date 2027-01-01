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
/// 边距笔画归属自检：--wsdraw-margin &lt;report.json&gt;。
/// 复现录屏问题：照片矩形之外（页面边距）落的笔画，是否和照片内笔画进同一份受管文档，
/// 能被清空 / 撤销 / 橡皮正常处理。输出每一步的 doc.Strokes 与原生 inkInstances 计数。
/// </summary>
internal static class WsDrawMarginChecks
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
			CanvasPage page = new CanvasPage(W, H);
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
			double[] st = host.GetStats();
			int cw = (int)st[4], ch = (int)st[5];
			log.Append($"client={cw}x{ch} page={page.Width}x{page.Height} imgBounds={page.ImageBounds} ");
			Flush();

			async Task InjectAsync(int x0, int y0, int x1, int y1, int steps)
			{
				IntPtr dev = WsDrawSyntheticInput.CreatePenDevice();
				if (dev == IntPtr.Zero) throw new InvalidOperationException("CreatePenDevice 失败");
				uint pid = 0x7A01;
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

			// 1) 照片内画一笔
			await InjectAsync(cw / 2 - 100, ch / 2, cw / 2 + 100, ch / 2, 8);
			await Task.Delay(400);
			log.Append($"| inside: doc={DocN()} ink={InkN()} ");
			Flush();
			// 2) 照片外上边距画一笔（y=4，照片上方）
			await InjectAsync(cw / 2 - 100, 4, cw / 2 + 100, 4, 8);
			await Task.Delay(400);
			log.Append($"| topMargin: doc={DocN()} ink={InkN()} ");
			Flush();
			// 3) 照片外左边距画一笔（x=4）
			await InjectAsync(4, ch / 2 - 80, 4, ch / 2 + 80, 8);
			await Task.Delay(400);
			log.Append($"| leftMargin: doc={DocN()} ink={InkN()} ");
			Flush();
			int docBeforeClear = DocN();
			// 4) 清空
			bool cleared = window.Surface.ClearAnnotationStrokes();
			await Task.Delay(450);
			log.Append($"| clear ok={cleared} doc={DocN()} ink={InkN()} (before={docBeforeClear}) ");
			Flush();
			// 5) 撤销应恢复全部（含边距）
			doc.Undo();
			await Task.Delay(400);
			log.Append($"| undo doc={DocN()} ink={InkN()} ");
			Flush();
			// 6) 橡皮擦边距
			window.Surface.SelectAnnotationTool(AnnotationTool.Eraser);
			await Task.Delay(500);
			await InjectAsync(4, ch / 2 - 90, 4, ch / 2 + 90, 10);
			await Task.Delay(450);
			log.Append($"| eraseLeftMargin doc={DocN()} ink={InkN()} ");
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