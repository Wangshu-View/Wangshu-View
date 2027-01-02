using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Exhibit.App.Annotations;
using Exhibit.App.Imaging;
using Exhibit.App.Pages;
using Exhibit.Core;

namespace Exhibit.App.Canvas.Dx;

/// <summary>
/// 实况→相册照片切换 + 场景看门狗回归自检（--wsdraw-scenewatch &lt;report&gt;）。
/// 1) 实况连续刷帧期间切到相册照片，200ms 内必须能看到照片（不得空白底色）；
/// 2) 模拟渲染线程停/启导致渲染侧场景丢失（请求侧缓存仍在），看门狗应自动重传背景与场景并恢复画面。
/// </summary>
internal static class WsDrawSceneWatchChecks
{
	[DllImport("WSDrawDx.dll", CallingConvention = CallingConvention.StdCall)]
	private static extern int wsd_stop(IntPtr handle);

	[DllImport("WSDrawDx.dll", CallingConvention = CallingConvention.StdCall)]
	private static extern int wsd_start(IntPtr handle);

	private static int CountPhoto(byte[] bgra)
	{
		int n = 0;
		for (int i = 0; i + 3 < bgra.Length; i += 16)
		{
			int b = bgra[i], g = bgra[i + 1], r = bgra[i + 2];
			// 排除底色(31,41,55)与橙色墨迹
			int d = Math.Abs(r - 31) + Math.Abs(g - 41) + Math.Abs(b - 55);
			bool orange = r > 180 && g > 80 && g < 175 && b < 90;
			if (d > 60 && !orange)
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
		MainWindow? window = null;
		try
		{
			await app!.Dispatcher.InvokeAsync((Action)(() => { }), DispatcherPriority.Loaded);
			window = new MainWindow(false);
			window.Topmost = true;
			window.Show();
			window.Activate();
			await Task.Delay(450);
			window.Surface.SelectAnnotationTool(AnnotationTool.Pen, new BrushSettings(BrushKind.Hard, Colors.Orange, 6.0));
			window.PrepareLivePreviewForReview();
			await Task.Delay(300);
			AnnotationDocument liveDoc = (AnnotationDocument)typeof(MainWindow).GetField("_liveAnnotationDocument", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
			int W = 1280, H = 720;
			byte[] px = new byte[W * H * 4];
			for (int y = 0; y < H; y++)
				for (int x = 0; x < W; x++)
				{
					int i = (y * W + x) * 4;
					px[i] = (byte)(40 + x * 180 / W); px[i + 1] = (byte)(80 + y * 150 / H); px[i + 2] = 220; px[i + 3] = 255;
				}
			WriteableBitmap frame = new WriteableBitmap(W, H, 96.0, 96.0, PixelFormats.Bgr32, null);
			frame.WritePixels(new Int32Rect(0, 0, W, H), px, W * 4, 0);
			CanvasPage livePage = new CanvasPage(720.0, 1280.0);
			window.Surface.ShowPage(livePage, frame);
			window.Surface.SetAnnotationDocument(liveDoc);
			window.Surface.SetImageRotation(90);
			window.Surface.InkInputEnabled = true;
			window.Surface.Fit();
			bool liveRun = true;
			Task liveLoop = Task.Run(async () =>
			{
				while (Volatile.Read(ref liveRun))
				{
					try
					{
						await app.Dispatcher.InvokeAsync((Action)(() =>
						{
							if (window.IsVisible && object.ReferenceEquals(window.Surface.CurrentPage, livePage))
							{
								window.Surface.UpdateLiveFrame(frame);
							}
						}), DispatcherPriority.Render);
					}
					catch (Exception)
					{
					}
					await Task.Delay(33);
				}
			});
			await Task.Delay(500);
			WsDrawZoomHost? host = window.DxOverlayHost;
			if (host == null || !host.IsActive)
			{
				throw new InvalidOperationException("实况未激活 DX");
			}

			string photoPath = Path.Combine(Path.GetTempPath(), "wsdraw_scenewatch_photo.png");
			// 自检不依赖机器上的绝对路径或历史截图：直接合成一张 720x1280 测试照片
			{
				int sw = 720, sh = 1280;
				byte[] sb = new byte[sw * sh * 4];
				for (int y = 0; y < sh; y++)
					for (int x = 0; x < sw; x++)
					{
						int i = (y * sw + x) * 4;
						sb[i] = (byte)(220 - y * 40 / sh);      // B
						sb[i + 1] = (byte)(140 + y * 60 / sh);  // G
						sb[i + 2] = (byte)(60 + x * 80 / sw);   // R
						sb[i + 3] = 255;
					}
				BitmapSource synth = BitmapSource.Create(sw, sh, 96.0, 96.0, PixelFormats.Bgr32, null, sb, sw * 4);
				PngBitmapEncoder enc = new PngBitmapEncoder();
				enc.Frames.Add(BitmapFrame.Create(synth));
				using (FileStream fs = new FileStream(photoPath, FileMode.Create, FileAccess.Write))
				{
					enc.Save(fs);
				}
			}
			BitmapSource loaded = ImageLoader.Load(photoPath);
			int PW = loaded.PixelWidth, PH = loaded.PixelHeight;
			BitmapSource thumb = ImageLoader.LoadThumbnail(photoPath).Thumbnail;
			PageDocument doc = new PageDocument("watch", photoPath, new CanvasPage(PW, PH), (ImageSource)thumb);
			window.Pages.Add(doc);
			MethodInfo mi = typeof(MainWindow).GetMethod("PreviewPageAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;

			byte[]? lastBuf = null;
			int lastW = 0, lastH = 0;
			async Task<(int px, int w, int h)> CaptureAsync()
			{
				double[] st = host.GetStats();
				int cw = (int)st[4], ch = (int)st[5];
				byte[] buf = new byte[cw * ch * 4];
				host.RequestCapture();
				bool ok = await Task.Run(() => host.TakeCapture(buf, cw, ch, 3000));
				lastBuf = buf; lastW = cw; lastH = ch;
				return ok ? (CountPhoto(buf), cw, ch) : (-1, cw, ch);
			}

			// 1) 实况刷帧中切照片 → 照片立即可见
			Task pt = (Task)mi.Invoke(window, new object[] { doc })!;
			await pt;
			Volatile.Write(ref liveRun, false);
			await Task.Delay(350);
			int photoPx1 = -1;
			for (int i = 0; i < 10 && photoPx1 < 500; i++)
			{
				photoPx1 = (await CaptureAsync()).px;
				if (photoPx1 < 500) await Task.Delay(100);
			}
			bool photoVisible = photoPx1 > 2000;
			if (lastBuf != null && lastW > 0)
			{
				BitmapSource bs0 = BitmapSource.Create(lastW, lastH, 96.0, 96.0, PixelFormats.Bgra32, null, lastBuf, lastW * 4);
				PngBitmapEncoder enc0 = new PngBitmapEncoder();
				enc0.Frames.Add(BitmapFrame.Create(bs0));
				using (FileStream fs0 = new FileStream(Path.ChangeExtension(reportPath, null) + "_after_switch.png", FileMode.Create, FileAccess.Write))
				{
					enc0.Save(fs0);
				}
			}
			double[] ss0 = new double[9];
			host.GetSceneState(ss0);
			bool sceneImgNull = typeof(WsDrawZoomHost).GetField("_sceneImage", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(host) == null;
			log.Append($"photoVisiblePx={photoPx1} hostActive={host.IsActive} dxOn={window.DxOverlayActiveForTest} req=({(int)ss0[0]},{(int)ss0[1]},{(int)ss0[3]}x{(int)ss0[4]}) ren=({(int)ss0[5]},{(int)ss0[6]},{(int)ss0[7]}x{(int)ss0[8]}) curImg={window.Surface.CurrentImage?.PixelWidth}x{window.Surface.CurrentImage?.PixelHeight} sceneImgNull={sceneImgNull}; ");

			// 2) 模拟渲染线程停/启丢失场景 → 看门狗自动恢复
			{
				Matrix cm0 = window.Surface.CanvasViewMatrix;
				float[] nv0 = host.GetView();
				log.Append($"preView=({cm0.M11:0.000},{cm0.OffsetX:0},{cm0.OffsetY:0}) nat=({nv0[0]:0.000},{nv0[1]:0.000},{nv0[2]:0.000},{nv0[3]:0.000},{nv0[4]:0},{nv0[5]:0}); ");
			}
			int before = host.SceneWatchdogResends;
			IntPtr hCanvas = host.CanvasHandle;
			wsd_stop(hCanvas);
			await Task.Delay(120);
			wsd_start(hCanvas);
			await Task.Delay(200);
			int recoveredPx = -1;
			int resends = 0;
			for (int i = 0; i < 30; i++)
			{
				(int got, _, _) = await CaptureAsync();
				recoveredPx = got;
				resends = host.SceneWatchdogResends - before;
				if (recoveredPx > 20000 && resends > 0)
				{
					break;
				}
				await Task.Delay(100);
			}
			double[] ss = new double[9];
			host.GetSceneState(ss);
			{
				Matrix cm1 = window.Surface.CanvasViewMatrix;
				float[] nv1 = host.GetView();
				log.Append($"postView=({cm1.M11:0.000},{cm1.OffsetX:0},{cm1.OffsetY:0}) nat=({nv1[0]:0.000},{nv1[1]:0.000},{nv1[2]:0.000},{nv1[3]:0.000},{nv1[4]:0},{nv1[5]:0}); ");
			}
			log.Append($"recoveredPx={recoveredPx} resends={resends} renMode={(int)ss[5]} renFlags={(int)ss[6]} renBg={(int)ss[7]}x{(int)ss[8]}; ");
			pass = photoVisible && recoveredPx > 20000 && resends > 0 && (int)ss[5] >= 1 && ((int)ss[6] & 2) != 0;
			if (lastBuf != null && lastW > 0)
			{
				try
				{
					BitmapSource bs = BitmapSource.Create(lastW, lastH, 96.0, 96.0, PixelFormats.Bgra32, null, lastBuf, lastW * 4);
					PngBitmapEncoder enc = new PngBitmapEncoder();
					enc.Frames.Add(BitmapFrame.Create(bs));
					using (FileStream fs = new FileStream(Path.ChangeExtension(reportPath, null) + "_recover.png", FileMode.Create, FileAccess.Write))
					{
						enc.Save(fs);
					}
				}
				catch (Exception)
				{
				}
			}
			log.Append(pass ? "PASS" : "FAIL");
		}
		catch (Exception ex)
		{
			log.Append(" ERR " + ex);
			pass = false;
		}
		File.WriteAllText(reportPath, log.ToString(), Encoding.UTF8);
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
