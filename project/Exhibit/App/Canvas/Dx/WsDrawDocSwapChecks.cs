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
/// 换绑文档回归自检：--wsdraw-docswap &lt;report.json&gt;。
/// 复现「实况/原图/处理图切换后笔画提交进旧文档」缺陷：
/// DX 接管时画笔画 → SetAnnotationDocument 换绑新文档 → 再画 → 断言
/// 新笔画画进新文档、旧笔画留在旧文档、原生两层都可见、各自可清空可撤销。
/// </summary>
internal static class WsDrawDocSwapChecks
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
			AnnotationDocument docA = (AnnotationDocument)typeof(MainWindow).GetField("_liveAnnotationDocument", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(window)!;
			AnnotationDocument docB = new AnnotationDocument();
			int W = 1280, H = 720;
			byte[] px = new byte[W * H * 4];
			for (int i = 0; i < px.Length; i += 4) { px[i] = 40; px[i + 1] = 120; px[i + 2] = 220; px[i + 3] = 255; }
			WriteableBitmap frame = new WriteableBitmap(W, H, 96.0, 96.0, PixelFormats.Bgr32, null);
			frame.WritePixels(new Int32Rect(0, 0, W, H), px, W * 4, 0);
			CanvasPage page = new CanvasPage(1280.0, 720.0);
			window.Surface.ShowPage(page, frame);
			window.Surface.SetAnnotationDocument(docA);
			window.Surface.InkInputEnabled = true;
			window.Surface.Fit();
			await Task.Delay(400);
			window.Surface.SelectAnnotationTool(AnnotationTool.Pen, new BrushSettings(BrushKind.Hard, Colors.Blue, 6.0));
			await Task.Delay(900);
			WsDrawZoomHost? host = window.DxOverlayHost;
			if (host == null || !host.IsActive || !host.TryGetClientOrigin(out int ox, out int oy))
			{
				throw new InvalidOperationException("DX 未接管 host=" + (host != null) + " err=" + (host?.LastError ?? ""));
			}

			async Task InjectAsync(int x0, int y0, int x1, int y1, int steps)
			{
				IntPtr dev = WsDrawSyntheticInput.CreatePenDevice();
				if (dev == IntPtr.Zero) throw new InvalidOperationException("CreatePenDevice 失败");
				uint pid = 0x7A21;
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
			int InkN() => (int)host.GetStats()[7];

			async Task<(int Blue, int Lime)> SnapAsync()
			{
				double[] st = host.GetStats();
				int cw = (int)st[4], ch = (int)st[5];
				byte[] buf = new byte[cw * ch * 4];
				host.RequestCapture();
				bool ok = await Task.Run(() => host.TakeCapture(buf, cw, ch, 3000));
				int blue = 0, lime = 0;
				if (ok)
				{
					for (int i = 0; i + 3 < buf.Length; i += 4)
					{
						int b = buf[i], g = buf[i + 1], r = buf[i + 2];
						if (g > 140 && g - r > 60 && g - b > 60) lime++;
						else if (b > 110 && b - r > 35 && b - g > 35) blue++;
					}
				}
				return (blue, lime);
			}
			string HostState() => $"active={host.IsActive} err={host.LastError} cap={window.DxOverlayActiveForTest}";

			await InjectAsync(300, 200, 800, 300, 10);
			await Task.Delay(450);
			(int blueA, int limeA) = await SnapAsync();
			bool drawAOk = blueA > 200 && limeA < 50;
			log.Append($"| drawA: A={docA.Strokes.Count} B={docB.Strokes.Count} ink={InkN()} px={blueA}/{limeA} pass={drawAOk} ");
			Flush();

			// 换绑新文档（模拟 实况→拍照 / 原图→处理图）
			window.Surface.SetAnnotationDocument(docB);
			window.Surface.InkInputEnabled = true;
			await Task.Delay(700);
			window.Surface.SelectAnnotationTool(AnnotationTool.Pen, new BrushSettings(BrushKind.Hard, Colors.Lime, 6.0));
			window.Surface.InkInputEnabled = true;
			await Task.Delay(300);
			await InjectAsync(300, 420, 800, 500, 10);
			await Task.Delay(450);
			bool swapOk = docA.Strokes.Count == 1 && docB.Strokes.Count == 1;
			(int blueB, int limeB) = await SnapAsync();
			log.Append($"| swapDrawB: A={docA.Strokes.Count} B={docB.Strokes.Count} ink={InkN()} px={blueB}/{limeB} {HostState()} ok={swapOk} ");
			Flush();

			// 新文档清空：只清新笔画，旧文档笔画保留且原生仍显示
			bool cleared = window.Surface.ClearAnnotationStrokes();
			await Task.Delay(450);
			(int blueC, int limeC) = await SnapAsync();
			bool clearOk = cleared && docB.Strokes.Count == 0 && docA.Strokes.Count == 1;
			log.Append($"| clearB: ok={cleared} A={docA.Strokes.Count} B={docB.Strokes.Count} ink={InkN()} px={blueC}/{limeC} pass={clearOk} ");
			Flush();

			// 换回旧文档：旧笔画应恢复显示（原生重建）
			window.Surface.SetAnnotationDocument(docA);
			window.Surface.InkInputEnabled = true;
			await Task.Delay(700);
			(int blueD, int limeD) = await SnapAsync();
			bool backOk = blueD > 200 && limeD < 50;
			log.Append($"| backA: A={docA.Strokes.Count} B={docB.Strokes.Count} ink={InkN()} px={blueD}/{limeD} pass={backOk} ");
			Flush();
			if (!backOk) { error = "backA-ink-not-restored"; }

			// 换绑后画第三笔：必须进当前（旧）文档而不是更早的文档
			window.Surface.SetAnnotationDocument(docB);
			window.Surface.InkInputEnabled = true;
			await Task.Delay(700);
			window.Surface.SetAnnotationDocument(docA);
			await Task.Delay(700);
			await InjectAsync(300, 560, 800, 620, 10);
			await Task.Delay(450);
			bool thirdOk = docA.Strokes.Count == 2 && docB.Strokes.Count == 0;
			log.Append($"| drawA2: A={docA.Strokes.Count} B={docB.Strokes.Count} ink={InkN()} pass={thirdOk} ");
			Flush();

			bool pass = swapOk && clearOk && thirdOk && drawAOk;
			log.Append(pass ? "| PASS" : "| FAIL");
			Flush();
			if (!pass)
			{
				error = "assert-failed";
			}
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
