using System;
using System.IO;
using System.Reflection;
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
/// 实况 + DX 橡皮回归自检：--wsdraw-erasechecks &lt;report.json&gt;。
/// 复现录像中的两个问题：
///  1) 橡皮工具下拖动（擦除手势）不应在画面上画出"墨迹"（原生实时层必须随工具停用）；
///  2) 清空/擦除已提交墨迹后，DX 已提交层必须立即刷新（不得残留旧笔迹直到切工具才消失）。
/// </summary>
internal static class WsDrawEraseChecks
{
	private static int CountGreen(byte[] bgra)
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
		bool pass = false;
		string error = "";
		int greenDraw = -1, greenBase = -1, greenGhost = -1, greenClear = -1;
		int strokesBeforeClear = -1;
		bool clearOk = false;
		int greenFinalClear = -1;
		int strokesBeforeFinalClear = -1, strokesAfterFinalClear = -1;
		bool clearFinalOk = false;
		int liveEraseBefore = -1, liveEraseMid = -1;
		double fastRadius = -1;
		bool liveEraseMidOk = false;
		bool speedEraserOk = false;
		bool activeBefore = false, activeAfterEraser = false;
		MainWindow? window = null;
		try
		{
			await app!.Dispatcher.InvokeAsync((Action)(() => { }), DispatcherPriority.Loaded);
			window = new MainWindow(false);
			window.Topmost = true;
			window.Show();
			window.Activate();
			await Task.Delay(450);
			window.Surface.SelectAnnotationTool(AnnotationTool.Pen, new BrushSettings(BrushKind.Soft, Colors.Lime, 4.0));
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
			// 硬笔 → DX 接管
			window.Surface.SelectAnnotationTool(AnnotationTool.Pen, new BrushSettings(BrushKind.Hard, Colors.Lime, 6.0));
			await Task.Delay(900);
			WsDrawZoomHost? host = window.DxOverlayHost;
			if (host == null || !host.IsActive || !host.TryGetClientOrigin(out int ox, out int oy))
			{
				throw new InvalidOperationException("DX 未接管 host=" + (host != null) + " err=" + (host?.LastError ?? ""));
			}
			activeBefore = true;
			async Task<(byte[] data, int w, int h)> CaptureAsync()
			{
				double[] st = host.GetStats();
				int cw = (int)st[4], ch = (int)st[5];
				byte[] buf = new byte[cw * ch * 4];
				host.RequestCapture();
				bool ok = await Task.Run(() => host.TakeCapture(buf, cw, ch, 3000));
				if (!ok)
				{
					throw new InvalidOperationException("TakeCapture 失败");
				}
				return (buf, cw, ch);
			}
			async Task InjectStrokeAsync(int x0, int y0, int x1, int y1, int steps)
			{
				IntPtr dev = WsDrawSyntheticInput.CreatePenDevice();
				if (dev == IntPtr.Zero)
				{
					throw new InvalidOperationException("CreatePenDevice 失败 errno=" + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
				}
				uint pid = 0x7901;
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
				if (!ok)
				{
					throw new InvalidOperationException("注入失败 errno=" + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
				}
			}

			// 1) 硬笔写两笔 → 应有绿色墨迹
			await InjectStrokeAsync(260, 140, 560, 300, 8);
			await Task.Delay(260);
			await InjectStrokeAsync(300, 330, 520, 180, 8);
			await Task.Delay(420);
			// 切到橡皮前，先记录有墨的基准
			{
				var shot = await CaptureAsync();
				greenDraw = CountGreen(shot.data);
			}
			int strokesAfterDraw = liveDoc.Strokes.Count;

			// 2) 切橡皮（仍由 DX 接管）
			window.Surface.SelectAnnotationTool(AnnotationTool.Eraser);
			await Task.Delay(600);
			activeAfterEraser = host.IsActive && window.Surface.DxOverlayActive;
			{
				var shot = await CaptureAsync();
				greenBase = CountGreen(shot.data);
			}

			// 3) 橡皮在空白处拖动（不碰到已有笔迹）→ 不得画出任何墨迹
			await InjectStrokeAsync(300, 400, 620, 460, 10);
			await Task.Delay(450);
			{
				var shot = await CaptureAsync();
				greenGhost = CountGreen(shot.data);
				SavePng(shot.data, shot.w, shot.h, Path.ChangeExtension(reportPath, null) + "_after_eraser_drag.png");
			}
			// 4) 清空已提交笔迹 → 必须立即刷新为 0 墨迹
			strokesBeforeClear = liveDoc.Strokes.Count;
			clearOk = window.Surface.ClearAnnotationStrokes();
			await Task.Delay(450);
			{
				var shot = await CaptureAsync();
				greenClear = CountGreen(shot.data);
				SavePng(shot.data, shot.w, shot.h, Path.ChangeExtension(reportPath, null) + "_after_clear.png");
			}
			int strokesAfterClear = liveDoc.Strokes.Count;

			// 5) 擦除过程即时可见 + 速度橡皮：再画两笔，快速拖动橡皮，不抬手就截帧应看到墨迹已减少，且半径随速度变大
			window.Surface.SelectAnnotationTool(AnnotationTool.Pen, new BrushSettings(BrushKind.Hard, Colors.Lime, 6.0));
			await Task.Delay(600);
			await InjectStrokeAsync(260, 140, 560, 300, 8);
			await Task.Delay(200);
			await InjectStrokeAsync(300, 330, 520, 180, 8);
			await Task.Delay(400);
			window.Surface.SelectAnnotationTool(AnnotationTool.Eraser);
			await Task.Delay(600);
			{
				var shot = await CaptureAsync();
				liveEraseBefore = CountGreen(shot.data);
			}
			{
				IntPtr dev = WsDrawSyntheticInput.CreatePenDevice();
				if (dev == IntPtr.Zero)
				{
					throw new InvalidOperationException("CreatePenDevice 失败 errno=" + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
				}
				uint pid = 0x7902;
				// 在笔迹上方快速划动（每帧一小步 + 短间隔，速度窗口内速度高 → 速度橡皮应放大半径）
				int x0 = 300, y0 = 230, x1 = 560, y1 = 230;
				bool ok = WsDrawSyntheticInput.InjectPen(dev, pid, WsDrawSyntheticInput.DownFlags, ox + x0, oy + y0, 512);
				for (int i = 1; ok && i <= 8; i++)
				{
					await Task.Delay(16);
					int x = x0 + (x1 - x0) * i / 8;
					ok = WsDrawSyntheticInput.InjectPen(dev, pid, WsDrawSyntheticInput.MoveFlags, ox + x, oy + y0, 512);
				}
				await Task.Delay(50);
				if (ok)
				{
					// 尚未抬笔：实时截帧必须已经看到墨迹被擦掉一部分
					var mid = await CaptureAsync();
					liveEraseMid = CountGreen(mid.data);
					FieldInfo? rf = typeof(WsDrawZoomHost).GetField("_eraseRadiusDip", BindingFlags.NonPublic | BindingFlags.Instance);
					fastRadius = rf != null ? (double)rf.GetValue(host)! : -1;
					bool okUp = WsDrawSyntheticInput.InjectPen(dev, pid, WsDrawSyntheticInput.UpFlags, ox + x1, oy + y1, 512);
					if (!okUp)
					{
						throw new InvalidOperationException("注入抬笔失败");
					}
				}
				WsDrawSyntheticInput.Destroy(dev);
				if (!ok)
				{
					throw new InvalidOperationException("注入失败 errno=" + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
				}
			}
			await Task.Delay(300);
			liveEraseMidOk = liveEraseBefore > 200 && liveEraseMid >= 0 && liveEraseMid < liveEraseBefore - Math.Max(30, liveEraseBefore / 20);
			speedEraserOk = fastRadius > 27.0;

			// 6) 擦除事务结束之后再清空 → 必须仍然立刻清干净。
			//    擦除事务期间 OnStrokesChanged 只置 _erasePending、不更新按笔索引；
			//    若整层重建后不同步索引，这里的增量删除会按陈旧索引落到错误笔/越界空操作，
			//    表现为 toast 说“已清空当前页笔迹”但画面上的笔迹纹丝不动。
			strokesBeforeFinalClear = liveDoc.Strokes.Count;
			clearFinalOk = window.Surface.ClearAnnotationStrokes();
			await Task.Delay(450);
			{
				var shot = await CaptureAsync();
				greenFinalClear = CountGreen(shot.data);
				SavePng(shot.data, shot.w, shot.h, Path.ChangeExtension(reportPath, null) + "_after_final_clear.png");
			}
			strokesAfterFinalClear = liveDoc.Strokes.Count;
			bool finalClearOk = strokesBeforeFinalClear == 0
				? greenFinalClear < 30
				: (clearFinalOk && strokesAfterFinalClear == 0 && greenFinalClear < 30);

			pass = activeBefore && activeAfterEraser && strokesAfterDraw == 2 && greenDraw > 200
				&& Math.Abs(greenGhost - greenBase) <= Math.Max(30, greenBase / 50)
				&& clearOk && strokesBeforeClear == 2 && strokesAfterClear == 0 && greenClear < 30
				&& liveEraseMidOk && speedEraserOk
				&& finalClearOk;
			log.Append($"strokesAfterDraw={strokesAfterDraw} greenDraw={greenDraw} greenBase={greenBase} greenGhost={greenGhost} clearOk={clearOk} strokesBeforeClear={strokesBeforeClear} strokesAfterClear={strokesAfterClear} greenClear={greenClear} liveEraseBefore={liveEraseBefore} liveEraseMid={liveEraseMid} liveEraseMidOk={liveEraseMidOk} fastRadius={fastRadius:0.0} speedEraserOk={speedEraserOk} strokesBeforeFinalClear={strokesBeforeFinalClear} clearFinalOk={clearFinalOk} strokesAfterFinalClear={strokesAfterFinalClear} greenFinalClear={greenFinalClear} finalClearOk={finalClearOk}");
		}
		catch (Exception ex)
		{
			error = ex.ToString();
			pass = false;
		}
		string text = (pass ? "PASS " : "FAIL ") + log + (error.Length > 0 ? " ERR " + error : "");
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

	private static void SavePng(byte[] bgra, int w, int h, string path)
	{
		BitmapSource src = BitmapSource.Create(w, h, 96.0, 96.0, PixelFormats.Bgra32, null, bgra, w * 4);
		PngBitmapEncoder enc = new PngBitmapEncoder();
		enc.Frames.Add(BitmapFrame.Create(src));
		using FileStream fs = new FileStream(path, FileMode.Create, FileAccess.Write);
		enc.Save(fs);
	}
}
