using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Exhibit.App.Annotations;

namespace Exhibit.App.Canvas.Dx;

/// <summary>WSDraw 阶段② 自检：--wsdraw-check &lt;report.json&gt;。融合度与性能门槛验证（D1-D3）。</summary>
internal static class WsDrawChecks
{
	private const int PageW = 1600;

	private const int PageH = 1000;

	private const double PassMean = 4.0;

	private const double PassPct48 = 2.5;

	public static async Task<int> RunAsync(string reportPath)
	{
		Application? app = Application.Current;
		Window window = new Window
		{
			Width = 1280,
			Height = 800,
			Title = "WSDraw 0.2.0-dev 引擎自检",
			Background = Brushes.WhiteSmoke,
			WindowStartupLocation = WindowStartupLocation.CenterScreen
		};
		DockPanel root = new DockPanel();
		Border top = new Border
		{
			Height = 56,
			Background = new SolidColorBrush(Color.FromRgb(244, 246, 250)),
			BorderBrush = new SolidColorBrush(Color.FromRgb(220, 226, 235)),
			BorderThickness = new Thickness(0, 0, 0, 1),
			Child = new TextBlock
			{
				Text = "WSDraw 0.2.0-dev 阶段②：独立 DX 画布 + 背景 / 视图 / 已提交墨迹（Hard·Soft·圆点 / 吞吐 / 增量追加）",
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

		uint[] pixels = BuildBackground();
		double dpiX = 1.0;
		double dpiY = 1.0;
		void FitView()
		{
			double w = host.ActualWidth * dpiX;
			double h = host.ActualHeight * dpiY;
			if (w <= 0 || h <= 0)
			{
				w = 1280;
				h = 700;
			}
			host.SetView(FitMatrixFor((int)Math.Round(w), (int)Math.Round(h)));
		}

		string error = "";
		double[] statsBase = new double[10];
		double[] statsInk = new double[10];
		double[] statsAppend = new double[10];
		double[] statsAfterBench = new double[10];
		double[] statsResized = new double[10];
		string inkPng = "";
		double sceneBuildMs = 0;
		double buildMs = 0;
		double setInkMs = 0;
		double appendBuildMs = 0;
		double appendMs = 0;
		double captureMs = 0;
		const int inkStrokes = 1000;
		const int appendStrokeCount = 200;
		int inkInstances = 0;
		int appendInstances = 0;
		CompareResult hard = new CompareResult();
		CompareResult soft = new CompareResult();
		CompareResult dots = new CompareResult();
		List<string> bench = new List<string>();
		string rebuild5000 = "null";
		string basePath = Path.ChangeExtension(Path.GetFullPath(reportPath), null);

		// 等待统计窗口：复位后攒满 120 帧再读
		async Task<double[]> MeasureAsync(int timeoutMs = 8000)
		{
			host.ResetStats();
			await Task.Delay(30);
			double f0 = host.GetStats()[3];
			Stopwatch w = Stopwatch.StartNew();
			while (w.ElapsedMilliseconds < timeoutMs)
			{
				double[] st = host.GetStats();
				if ((long)st[3] - (long)f0 >= 120)
				{
					return st;
				}
				await Task.Delay(15);
			}
			return host.GetStats();
		}

		// 捕获一帧并返回 BGRA（要求当前窗口尺寸稳定）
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

		async Task<CompareResult> CompareSceneAsync(List<CachedInkStroke> strokes, string tag)
		{
			CompareResult r = new CompareResult();
			try
			{
				List<float> floats = new List<float>(strokes.Count * 220);
				int inst = WsDrawInkBridge.BuildInstances(strokes, floats);
				host.SetInk(floats.ToArray(), floats.Count);
				await Task.Delay(420);
				Stopwatch sw = Stopwatch.StartNew();
				var shot = await CaptureAsync();
				byte[] dx = shot.data;
				int cw = shot.w;
				int ch = shot.h;
				r.width = cw;
				r.height = ch;
				r.strokes = strokes.Count;
				r.instances = inst;
				r.pngDx = basePath + "_" + tag + "_dx.png";
				r.pngRef = basePath + "_" + tag + "_ref.png";
				SavePng(dx, cw, ch, r.pngDx);
				sw.Restart();
				byte[] rf = RenderReference(pixels, strokes, FitMatrixFor(cw, ch), cw, ch);
				r.refMs = sw.Elapsed.TotalMilliseconds;
				SavePng(rf, cw, ch, r.pngRef);
				Compare(dx, rf, cw, ch, out double mean, out double p16, out double p48, out int maxD);
				r.mean = mean;
				r.pct16 = p16;
				r.pct48 = p48;
				r.maxDiff = maxD;
				r.pass = mean < PassMean && p48 < PassPct48;
			}
			catch (Exception ex)
			{
				r.error = ex.Message;
			}
			return r;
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
			await Task.Delay(150);
			(dpiX, dpiY) = GetDpi(host);
			FitView();
			host.SizeChanged += delegate
			{
				FitView();
			};
			await Task.Delay(1300);
			statsBase = host.GetStats();

			// ---- 1000 笔（垂直同步开）：稳态帧率 + 截帧 PNG ----
			Stopwatch sw = Stopwatch.StartNew();
			List<CachedInkStroke> scene = BuildScene(inkStrokes, 20261230, restoreDrawing: false, BrushKind.Hard);
			sceneBuildMs = sw.Elapsed.TotalMilliseconds;
			List<float> floats = new List<float>(inkStrokes * 220);
			sw.Restart();
			inkInstances = WsDrawInkBridge.BuildInstances(scene, floats);
			buildMs = sw.Elapsed.TotalMilliseconds;
			sw.Restart();
			host.SetInk(floats.ToArray(), floats.Count);
			setInkMs = sw.Elapsed.TotalMilliseconds;
			await Task.Delay(1500);
			statsInk = host.GetStats();
			sw.Restart();
			var capShot = await CaptureAsync();
			captureMs = sw.Elapsed.TotalMilliseconds;
			inkPng = basePath + "_ink.png";
			SavePng(capShot.data, capShot.w, capShot.h, inkPng);

			// ---- 追加 200 笔 ----
			List<CachedInkStroke> more = BuildScene(appendStrokeCount, 424242, restoreDrawing: false, BrushKind.Hard);
			List<float> moreFloats = new List<float>(appendStrokeCount * 220);
			sw.Restart();
			appendInstances = WsDrawInkBridge.BuildInstances(more, moreFloats);
			appendBuildMs = sw.Elapsed.TotalMilliseconds;
			sw.Restart();
			host.AppendInk(moreFloats.ToArray(), moreFloats.Count);
			appendMs = sw.Elapsed.TotalMilliseconds;
			await Task.Delay(900);
			statsAppend = host.GetStats();

			// ---- 逐像素比对：Hard / Soft / 圆点，对比 WPF 正式渲染管线 ----
			host.ClearInk();
			await Task.Delay(120);
			hard = await CompareSceneAsync(BuildScene(72, 777, restoreDrawing: true, BrushKind.Hard), "hard");
			soft = await CompareSceneAsync(BuildScene(72, 888, restoreDrawing: true, BrushKind.Soft), "soft");
			dots = await CompareSceneAsync(BuildDots(16, 999, BrushKind.Hard, restoreDrawing: true), "dots");

			// ---- 性能门槛（关闭垂直同步，测真实帧耗时） ----
			host.ClearInk();
			host.SetVsync(false);
			await Task.Delay(200);
			int[] sizes = { 1000, 2000, 5000 };
			List<CachedInkStroke> bigScene = null;
			List<float> bigFloats = null;
			int bigInst = 0;
			foreach (int n in sizes)
			{
				sw.Restart();
				List<CachedInkStroke> sc = BuildScene(n, 1000 + n, restoreDrawing: false, BrushKind.Hard);
				double sceneMs = sw.Elapsed.TotalMilliseconds;
				List<float> fl = new List<float>(n * 220);
				sw.Restart();
				int inst = WsDrawInkBridge.BuildInstances(sc, fl);
				double toInstMs = sw.Elapsed.TotalMilliseconds;
				float[] arr = fl.ToArray();
				sw.Restart();
				host.SetInk(arr, arr.Length);
				double callMs = sw.Elapsed.TotalMilliseconds;
				double[] st = await MeasureAsync();
				double uploadMs = st[9];
				// 追加 1 笔（模拟新落笔提交）：应只传尾部
				List<CachedInkStroke> one = BuildScene(1, 5555 + n, restoreDrawing: false, BrushKind.Hard);
				List<float> oneFl = new List<float>(256);
				sw.Restart();
				int oneInst = WsDrawInkBridge.BuildInstances(one, oneFl);
				double oneBuildMs = sw.Elapsed.TotalMilliseconds;
				sw.Restart();
				host.AppendInk(oneFl.ToArray(), oneFl.Count);
				double oneCallMs = sw.Elapsed.TotalMilliseconds;
				double[] st2 = await MeasureAsync();
				double oneUploadMs = st2[9];
				bench.Add(string.Format("{{\"strokes\": {0}, \"instances\": {1}, \"sceneMs\": {2:0.0}, \"toInstancesMs\": {3:0.00}, \"setInkMs\": {4:0.00}, \"uploadMs\": {5:0.00}, \"frameMs\": {6:0.00}, \"fps\": {7:0.0}, \"maxGapMs\": {8:0.0}, \"append1Instance\": {9}, \"append1BuildMs\": {10:0.000}, \"append1Ms\": {11:0.00}, \"append1UploadMs\": {12:0.00}, \"append1FrameMs\": {13:0.00}, \"append1Fps\": {14:0.0}}}",
					n, inst, sceneMs, toInstMs, callMs, uploadMs, st[1], st[0], st[2], oneInst, oneBuildMs, oneCallMs, oneUploadMs, st2[1], st2[0]));
				if (n == 5000)
				{
					bigScene = sc;
					bigFloats = fl;
					bigInst = inst;
				}
			}
			// 5000 笔时整层重建（模拟擦除/撤销后的兜底全量重传）
			if (bigScene != null)
			{
				bigScene.RemoveAt(bigScene.Count / 2);
				bigFloats.Clear();
				bigInst = WsDrawInkBridge.BuildInstances(bigScene, bigFloats);
				sw.Restart();
				host.SetInk(bigFloats.ToArray(), bigFloats.Count);
				double callMs = sw.Elapsed.TotalMilliseconds;
				double[] st = await MeasureAsync();
				rebuild5000 = string.Format("{{\"strokes\": {0}, \"instances\": {1}, \"setInkMs\": {2:0.00}, \"uploadMs\": {3:0.00}, \"frameMs\": {4:0.00}, \"fps\": {5:0.0}}}",
					bigScene.Count, bigInst, callMs, st[9], st[1], st[0]);
			}
			host.ClearInk();
			// 注：交换链带 ALLOW_TEARING 标记，关过垂直同步后切回 Present(1,0) 本机实测不再被节流（185fps），
			// 所以这里只记录“基准测试后恢复 1000 笔”的稳态，垂直同步下的帧率以 statsInk 为准（在关闭 vsync 之前测得）。
			host.SetVsync(true);
			await Task.Delay(200);
			host.SetInk(floats.ToArray(), floats.Count);
			await Task.Delay(1400);
			statsAfterBench = host.GetStats();

			// ---- 窗口缩放 ----
			host.ClearInk();
			window.Width = 1000;
			window.Height = 660;
			await Task.Delay(1400);
			statsResized = host.GetStats();
		}
		catch (Exception ex)
		{
			error = ex.Message;
		}

		StringBuilder json = new StringBuilder();
		json.Append("{\n");
		json.Append("  \"engine\": \"" + WsDrawCanvasHost.EngineName + "\",\n");
		json.Append("  \"engineVersion\": \"" + WsDrawCanvasHost.EngineVersion + "\",\n");
		json.Append("  \"hardwareAvailable\": " + (WsDrawCanvasHost.IsHardwareAvailable ? "true" : "false") + ",\n");
		json.Append("  \"status\": " + host.Status + ",\n");
		json.Append($"  \"error\": \"{Esc(error)}\",\n");
		json.Append("  \"statsBase\": " + StatsJson(statsBase) + ",\n");
		json.Append("  \"statsInk\": " + StatsJson(statsInk) + ",\n");
		json.Append("  \"statsAppend\": " + StatsJson(statsAppend) + ",\n");
		json.Append("  \"statsAfterBench\": " + StatsJson(statsAfterBench) + ",\n");
		json.Append("  \"statsResized\": " + StatsJson(statsResized) + ",\n");
		json.Append($"  \"ink\": {{\"strokes\": {inkStrokes}, \"instances\": {inkInstances}, \"sceneBuildMs\": {sceneBuildMs:0.0}, \"buildMs\": {buildMs:0.00}, \"setInkMs\": {setInkMs:0.00}, \"appendStrokes\": {appendStrokeCount}, \"appendInstances\": {appendInstances}, \"appendBuildMs\": {appendBuildMs:0.00}, \"appendMs\": {appendMs:0.00}, \"captureMs\": {captureMs:0.0}, \"png\": \"{Esc(inkPng)}\"}},\n");
		json.Append("  \"compareHard\": " + hard.ToJson() + ",\n");
		json.Append("  \"compareSoft\": " + soft.ToJson() + ",\n");
		json.Append("  \"compareDots\": " + dots.ToJson() + ",\n");
		json.Append("  \"bench\": [" + string.Join(", ", bench) + "],\n");
		json.Append("  \"rebuild5000\": " + rebuild5000 + "\n");
		json.Append("}\n");
		Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath)) ?? ".");
		File.WriteAllText(reportPath, json.ToString(), Encoding.UTF8);
		host.Stop();
		window.Close();
		bool okAll = string.IsNullOrEmpty(error) && hard.pass && soft.pass && dots.pass;
		return okAll ? 0 : 1;
	}

	private sealed class CompareResult
	{
		public bool pass;
		public int width;
		public int height;
		public int strokes;
		public int instances;
		public double mean;
		public double pct16;
		public double pct48;
		public int maxDiff;
		public double refMs;
		public string error = "";
		public string pngDx = "";
		public string pngRef = "";

		public string ToJson()
		{
			return string.Format("{{\"pass\": {0}, \"width\": {1}, \"height\": {2}, \"strokes\": {3}, \"instances\": {4}, \"meanMaxDiff\": {5:0.000}, \"pctDiff16\": {6:0.000}, \"pctDiff48\": {7:0.000}, \"maxDiff\": {8}, \"refMs\": {9:0.0}, \"error\": \"{10}\", \"pngDx\": \"{11}\", \"pngRef\": \"{12}\"}}",
				pass ? "true" : "false", width, height, strokes, instances, mean, pct16, pct48, maxDiff, refMs, Esc(error), Esc(pngDx), Esc(pngRef));
		}
	}

	private static string Esc(string s)
	{
		return (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");
	}

	private static string StatsJson(double[] s)
	{
		return string.Format("{{\"fps\": {0:0.0}, \"avgMs\": {1:0.00}, \"maxGapMs\": {2:0.0}, \"frames\": {3}, \"w\": {4}, \"h\": {5}, \"hardware\": {6}, \"inkInstances\": {7}, \"inkVersion\": {8}, \"inkUploadMs\": {9:0.00}}}", s[0], s[1], s[2], (long)s[3], (int)s[4], (int)s[5], (int)s[6], (long)s[7], (long)s[8], s[9]);
	}

	private static (double, double) GetDpi(Visual v)
	{
		try
		{
			DpiScale d = VisualTreeHelper.GetDpi(v);
			return (d.DpiScaleX, d.DpiScaleY);
		}
		catch (Exception)
		{
			return (1.0, 1.0);
		}
	}

	private static float[] FitMatrixFor(int w, int h)
	{
		double scale = Math.Min((double)w / PageW, (double)h / PageH) * 0.92;
		float tx = (float)((w - PageW * scale) / 2.0);
		float ty = (float)((h - PageH * scale) / 2.0);
		return new float[6] { (float)scale, 0f, 0f, (float)scale, tx, ty };
	}

	private static uint[] BuildBackground()
	{
		uint[] pixels = new uint[PageW * PageH];
		for (int y = 0; y < PageH; y++)
		{
			for (int x = 0; x < PageW; x++)
			{
				int r = 236 - (int)(40.0 * x / PageW);
				int g = 232 - (int)(24.0 * y / PageH);
				int b = 214 + (int)(30.0 * y / PageH);
				if (x < 220 && y < 160) { r = 214; g = 68; b = 62; }
				if (x > PageW - 260 && y > PageH - 200) { r = 58; g = 108; b = 204; }
				if (Math.Abs(x - PageW / 2) < 4 || Math.Abs(y - PageH / 2) < 4) { r = 70; g = 90; b = 130; }
				pixels[y * PageW + x] = ((uint)255 << 24) | ((uint)r << 16) | ((uint)g << 8) | (uint)b;
			}
		}
		return pixels;
	}

	private static readonly DrawingGroup EmptyDrawing = CreateEmptyDrawing();

	private static DrawingGroup CreateEmptyDrawing()
	{
		DrawingGroup g = new DrawingGroup();
		g.Freeze();
		return g;
	}

	private static List<CachedInkStroke> BuildScene(int strokeCount, int seed, bool restoreDrawing, BrushKind kind)
	{
		Random rng = new Random(seed);
		Color[] palette = new Color[5]
		{
			Color.FromRgb(24, 26, 34),
			Color.FromRgb(30, 64, 150),
			Color.FromRgb(190, 52, 48),
			Color.FromRgb(26, 110, 86),
			Color.FromRgb(92, 40, 120)
		};
		List<CachedInkStroke> list = new List<CachedInkStroke>(strokeCount);
		for (int s = 0; s < strokeCount; s++)
		{
			int n = rng.Next(10, 28);
			double x = 70 + rng.NextDouble() * (PageW - 140);
			double y = 70 + rng.NextDouble() * (PageH - 140);
			double ang = rng.NextDouble() * Math.PI * 2;
			double width = 4 + rng.NextDouble() * 10;
			Color col = palette[rng.Next(palette.Length)];
			BrushSettings settings = new BrushSettings(kind, col, width);
			InkNode[] nodes = new InkNode[n];
			InkSample[] samples = new InkSample[n];
			double t = 0;
			double phase = rng.NextDouble() * 6.283;
			for (int i = 0; i < n; i++)
			{
				ang += (rng.NextDouble() - 0.5) * 0.5;
				double step = 6 + rng.NextDouble() * 14;
				x += Math.Cos(ang) * step;
				y += Math.Sin(ang) * step;
				if (x < 40) { x = 40; ang = Math.PI - ang; }
				if (x > PageW - 40) { x = PageW - 40; ang = Math.PI - ang; }
				if (y < 40) { y = 40; ang = -ang; }
				if (y > PageH - 40) { y = PageH - 40; ang = -ang; }
				Point pt = new Point(x, y);
				double radius = width / 2.0;
				if (kind == BrushKind.Soft)
				{
					// 模拟压感/速度变宽：0.35..1.0 倍半宽沿笔画起伏
					radius = width / 2.0 * (0.35 + 0.65 * (0.5 + 0.5 * Math.Sin(phase + i * 0.45)));
				}
				nodes[i] = new InkNode(pt, radius, 0.5f);
				samples[i] = new InkSample(pt, pt, t, null);
				t += 8;
			}
			RecordedInk record = new RecordedInk(settings, PointerSource.Pen, samples, nodes, 1, 0, null);
			list.Add(restoreDrawing ? InkBuilder.Restore(record) : new CachedInkStroke(record, EmptyDrawing));
		}
		return list;
	}

	private static List<CachedInkStroke> BuildDots(int count, int seed, BrushKind kind, bool restoreDrawing)
	{
		Random rng = new Random(seed);
		Color[] palette = new Color[3]
		{
			Color.FromRgb(24, 26, 34),
			Color.FromRgb(30, 64, 150),
			Color.FromRgb(190, 52, 48)
		};
		List<CachedInkStroke> list = new List<CachedInkStroke>(count);
		for (int s = 0; s < count; s++)
		{
			double x = 120 + rng.NextDouble() * (PageW - 240);
			double y = 120 + rng.NextDouble() * (PageH - 240);
			double width = 6 + rng.NextDouble() * 12;
			BrushSettings settings = new BrushSettings(kind, palette[s % palette.Length], width);
			Point pt = new Point(x, y);
			InkNode[] nodes = new InkNode[] { new InkNode(pt, width / 2.0, 0.5f) };
			InkSample[] samples = new InkSample[] { new InkSample(pt, pt, 0, null) };
			RecordedInk record = new RecordedInk(settings, PointerSource.Pen, samples, nodes, 1, 0, null);
			list.Add(restoreDrawing ? InkBuilder.Restore(record) : new CachedInkStroke(record, EmptyDrawing));
		}
		return list;
	}

	/// <summary>用 WPF 正式渲染管线（背景位图 + CachedInkStroke 缓存绘制）渲染参考帧。</summary>
	private static byte[] RenderReference(uint[] pixels, List<CachedInkStroke> strokes, float[] m, int w, int h)
	{
		byte[] bgBytes = new byte[PageW * PageH * 4];
		Buffer.BlockCopy(pixels, 0, bgBytes, 0, bgBytes.Length);
		BitmapSource bg = BitmapSource.Create(PageW, PageH, 96, 96, PixelFormats.Bgra32, null, bgBytes, PageW * 4);
		RenderTargetBitmap rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
		DrawingVisual dv = new DrawingVisual();
		using (DrawingContext dc = dv.RenderOpen())
		{
			// 页外留白与引擎清屏色一致（0xFF1B2030），保证比对只反映页面内容
			dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x1B, 0x20, 0x30)), null, new Rect(0, 0, w, h));
			Matrix matrix = new Matrix(m[0], m[2], m[1], m[3], m[4], m[5]);
			dc.PushTransform(new MatrixTransform(matrix));
			dc.DrawImage(bg, new Rect(0, 0, PageW, PageH));
			for (int i = 0; i < strokes.Count; i++)
			{
				strokes[i].Draw(dc);
			}
			dc.Pop();
		}
		rtb.Render(dv);
		byte[] outBytes = new byte[w * h * 4];
		rtb.CopyPixels(outBytes, w * 4, 0);
		return outBytes;
	}

	private static void Compare(byte[] a, byte[] b, int w, int h, out double meanMax, out double pct16, out double pct48, out int maxDiff)
	{
		long sum = 0;
		long n16 = 0;
		long n48 = 0;
		int maxD = 0;
		int total = w * h;
		for (int i = 0; i < total; i++)
		{
			int o = i * 4;
			int db = Math.Abs(a[o] - b[o]);
			int dg = Math.Abs(a[o + 1] - b[o + 1]);
			int dr = Math.Abs(a[o + 2] - b[o + 2]);
			int d = Math.Max(db, Math.Max(dg, dr));
			sum += d;
			if (d > 16) n16++;
			if (d > 48) n48++;
			if (d > maxD) maxD = d;
		}
		meanMax = sum / (double)total;
		pct16 = n16 * 100.0 / total;
		pct48 = n48 * 100.0 / total;
		maxDiff = maxD;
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
