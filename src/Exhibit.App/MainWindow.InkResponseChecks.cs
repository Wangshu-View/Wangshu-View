using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Exhibit.App.Annotations;
using Exhibit.Core;

namespace Exhibit.App;

public partial class MainWindow
{
    private static async Task CheckInkResponseAsync(string root, Action<bool, string> check)
    {
        var widths = new List<object>();
        foreach (var zoom in new[] { .25, 1, 3.5 })
            foreach (var dpi in new[] { 1.0, 1.5, 2.0 })
            {
                var scale = zoom * dpi;
                var settings = new BrushSettings(BrushKind.Hard, Colors.Black, InkMetrics.CanvasWidth(8, zoom, dpi));
                var builder = new InkBuilder(settings, PointerSource.Mouse, 1 / zoom, dpi);
                builder.Append([new(new(20 / scale, 70.5 / scale), new(20 / dpi, 70.5 / dpi), 0, null), new(new(220 / scale, 70.5 / scale), new(220 / dpi, 70.5 / dpi), 100, null)]);
                var stroke = builder.Finish();
                var pixels = InkPixels(dc => { dc.PushTransform(new ScaleTransform(scale, scale)); stroke.Draw(dc); dc.Pop(); }, 96);
                var rows = Enumerable.Range(0, 180).Count(y => pixels[(y * 600 + 120) * 4 + 3] > 127);
                var coverage = Enumerable.Range(0, 180).Sum(y => pixels[(y * 600 + 120) * 4 + 3] / 255.0);
                check(Math.Abs(coverage - 8) < .12, $"8px 硬笔在画布 {zoom} 倍、DPI {dpi} 倍时覆盖8物理像素（含抗锯齿边缘）");
                widths.Add(new { Zoom = zoom, DpiScale = dpi, EquivalentCoveragePx = coverage, RasterRowsIncludingAntialiasing = rows });
            }

        var noisy = Enumerable.Range(0, 201).Select(i => new InkSample(new(30 + i * 2, 100 + (i % 2 == 0 ? 2 : -2)), new(30 + i * 2, 100 + (i % 2 == 0 ? 2 : -2)), i * 8, null)).ToArray();
        var smoothBuilder = new InkBuilder(new(BrushKind.Hard, Colors.RoyalBlue, 8), PointerSource.Touch);
        foreach (var point in noisy) smoothBuilder.Append([point]);
        var smooth = smoothBuilder.Finish();
        var rms = Math.Sqrt(smooth.Record.Nodes.Skip(20).Take(160).Average(n => Math.Pow(n.Position.Y - 100, 2)));
        check(rms < 1, "无压触摸的±2px模拟抖动被压到RMS 1px以内，且末端保持实际落点");
        check(smooth.Record.Nodes[^1].Position == noisy[^1].Position, "平滑没有移动最终落点或向轨迹外预测");

        var fast = Enumerable.Range(0, 201).Select(i => new InkSample(new(30 + i * 2, 90), new(30 + i * 2, 90), i * 2, null)).ToArray();
        var movingBuilder = new InkBuilder(new(BrushKind.Soft, Colors.RoyalBlue, 8), PointerSource.Touch);
        foreach (var point in fast) movingBuilder.Append([point]);
        check(movingBuilder.UsesGoogleModel, "软笔实际调用Google C++ Ink Stroke Modeler，没有降级到旧滤波器");
        movingBuilder.Complete(fast[^1].TimeMs);
        var liveBefore = InkPixels(dc => dc.DrawDrawing(movingBuilder.Drawing), 96);
        var moving = movingBuilder.Finish();
        var body = moving.Record.Nodes.Skip(40).Take(80).Average(n => n.Radius);
        check(body * 2 is > 6.3 and <= 8.01 && moving.Record.Nodes[^1].Radius < body * .5, "软笔主体保持接近所选粗细，快速收笔只在末尾形成笔锋");
        check(liveBefore.SequenceEqual(InkPixels(moving.Draw, 96)), "实际Up完成的实时尾部与提交后的墨迹逐像素一致");
        check(InkPixels(moving.Draw, 96).SequenceEqual(InkPixels(InkBuilder.Restore(moving.Record).Draw, 96)), "带笔锋的短尾缓存可以逐像素重建");
        var stoppedBuilder = new InkBuilder(new(BrushKind.Soft, Colors.RoyalBlue, 8), PointerSource.Touch);
        stoppedBuilder.Append(fast); stoppedBuilder.Advance(fast[^1].TimeMs + 250);
        var stopped = stoppedBuilder.Finish();
        check(stopped.Record.Nodes[^1].Radius > moving.Record.Nodes[^1].Radius * 2, "停笔后笔尖连续回到正常宽度，不把停顿误作尖锐甩笔");
        var sparseBuilder = new InkBuilder(new(BrushKind.Soft, Colors.Red, 8), PointerSource.Mouse);
        sparseBuilder.Append([new(new(20, 80), new(20, 80), 0, null), new(new(520, 80), new(520, 80), 250, null)]);
        var sparse = sparseBuilder.Finish();
        await File.WriteAllTextAsync(Path.Combine(root, "sparse-metrics.json"), JsonSerializer.Serialize(new { Nodes = sparse.Record.Nodes.Length, Raw = sparse.Record.RawSamples?.Length,
            EndError = (sparse.Record.Nodes[^1].Position - new Point(520, 80)).Length,
            MinBodyRadius = sparse.Record.Nodes.Where(n => n.Position.X is > 100 and < 350).Select(n => n.Radius).DefaultIfEmpty().Min() }));
        check(sparse.Record.Nodes.Length > 50 && sparse.Record.RawSamples is { Length: 2 } &&
            (sparse.Record.Nodes[^1].Position - new Point(520, 80)).Length < .1 &&
            sparse.Record.Nodes.Where(n => n.Position.X is > 100 and < 350).All(n => n.Radius > 3), "稀疏鼠标输入由真实模型重采样，收锋不把整条长线变成锥形");

        await CheckGoogleModelAsync(root, check);

        List<(double Time, double Diameter)> EraserTrace(int inputInterval, int frameInterval)
        {
            var dynamics = new SpeedEraserDynamics(); dynamics.Reset(new(), 0);
            var trace = new List<(double, double)>();
            for (var ms = 1; ms <= 2400; ms++)
            {
                if (ms <= 1200 && ms % inputInterval == 0) dynamics.Observe(new(ms * 2.2, 0), ms);
                if (ms % frameInterval == 0) trace.Add((ms, dynamics.Advance(ms) * 2));
            }
            return trace;
        }
        var trace = EraserTrace(8, 16); var other = EraserTrace(16, 8);
        var jitterEraser = new SpeedEraserDynamics(); jitterEraser.Reset(new(800,600), 0);
        var jitterMaximum = 0.0;
        for(var t=8;t<=1600;t+=8)
        { jitterEraser.Observe(new(800+2*Math.Sin(t),600+2*Math.Cos(t)),t); jitterMaximum=Math.Max(jitterMaximum,jitterEraser.Advance(t)*2); }
        check(jitterMaximum < 55, "原地±2DIP触点抖动不会让橡皮明显变大");
        jitterEraser.Reset(new(100,100),2000); jitterEraser.Observe(new(101,100),2008);
        check(jitterEraser.Advance(2016)*2 < 50, "橡皮跨位置重新落下会清空上一次速度和平滑状态");
        var large = trace.First(p => p.Time >= 1150).Diameter;
        var maxStep = trace.Zip(trace.Skip(1), (a, b) => Math.Abs(b.Diameter - a.Diameter)).Max();
        await File.WriteAllTextAsync(Path.Combine(root, "eraser-trace.json"), JsonSerializer.Serialize(new { LargeDiameter = large, MaxStep = maxStep,
            DiameterAt1240 = trace.First(p => p.Time >= 1240).Diameter, IdleDiameter = trace[^1].Diameter, Points = trace.Select(p => new { p.Time, p.Diameter }) }));
        check(large > 280 && SpeedEraserDynamics.MaximumDiameter >= 320, "笔速橡皮快擦可扩大到约320 DIP，明显超过旧版92 DIP上限");
        check(maxStep < 20 && trace.First(p => p.Time >= 1240).Diameter > large * .9, "橡皮直径按帧连续变化，短暂停顿不突然缩小");
        check(trace[^1].Diameter < 50, "没有新输入时橡皮仍会平滑缩回小尺寸");
        check(Math.Abs(large - other.First(p => p.Time >= 1150).Diameter) < 8, "不同输入/显示频率下橡皮稳态尺寸接近");
        var idleDynamics = new SpeedEraserDynamics(); idleDynamics.Reset(new(), 0);
        var idleClock = System.Diagnostics.Stopwatch.StartNew(); idleDynamics.Advance(3_600_000);
        check(idleClock.ElapsedMilliseconds < 100 && Math.Abs(idleDynamics.Radius - SpeedEraserDynamics.MinimumDiameter / 2) < 1e-9,
            "长时间停笔后不会在输入线程补算整段等待时间");

        var legacyRoot = Path.Combine(root, "legacy"); Directory.CreateDirectory(legacyRoot);
        var source = Path.Combine(legacyRoot, "fixture.bin"); await File.WriteAllBytesAsync(source, [1, 2, 3]);
        var info = new FileInfo(source); var page = new CanvasPage(1000, 1000);
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("FIXTURE.BIN")));
        var sidecar = Path.Combine(legacyRoot, ".annotations", key + ".json"); Directory.CreateDirectory(Path.GetDirectoryName(sidecar)!);
        var oldPoints = Enumerable.Range(0, 30).Select(i => new double[] { 30 + i * 3, 80, 30 + i * 3, 80, i * 8, -1, 4, .5 }).ToArray();
        await File.WriteAllTextAsync(sidecar, JsonSerializer.Serialize(new { Format = 1, Algorithm = 1, Stamp = info.Length + ":" + info.LastWriteTimeUtc.Ticks,
            Width = page.Width, Height = page.Height, PixelWidth = page.PixelWidth, PixelHeight = page.PixelHeight,
            Strokes = new[] { new { Kind = 2, Color = "#FF2D67D8", Width = 8, Source = 1, Points = oldPoints } } }));
        var beforeHash = SHA256.HashData(await File.ReadAllBytesAsync(sidecar));
        var store = new AnnotationStore(); var old = await store.OpenAsync(legacyRoot, source, page);
        check(old.Strokes.Count == 1 && ((CachedInkStroke)old.Strokes[0]).Record.Algorithm == 1, "旧版8列侧车按旧笔迹版本读取，不重新平滑或收锋");
        await store.FlushAsync();
        var afterHash = SHA256.HashData(await File.ReadAllBytesAsync(sidecar));
        check(beforeHash.SequenceEqual(afterHash), "仅打开旧批注不会改写旧侧车");

        RenderResponseComparison(Path.Combine(root, "ink-response-comparison.png"), noisy, smooth, moving, stopped, trace);
        await File.WriteAllTextAsync(Path.Combine(root, "response-metrics.json"), JsonSerializer.Serialize(new { Widths = widths, FilteredJitterRmsPx = rms,
            MovingTipRadius = moving.Record.Nodes[^1].Radius, BodyRadius = body, EraserMaxDiameterDip = large, EraserMaxStepDipAt16ms = maxStep,
            EraserIdleDiameterDip = trace[^1].Diameter }, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static void RenderResponseComparison(string path, InkSample[] raw, CachedInkStroke smooth, CachedInkStroke moving, CachedInkStroke stopped, List<(double Time, double Diameter)> trace)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 900, 650));
            void Text(string text, double x, double y, double size = 15) => dc.DrawText(new FormattedText(text, CultureInfo.GetCultureInfo("zh-CN"), FlowDirection.LeftToRight,
                new Typeface("Microsoft YaHei UI"), size, Brushes.DarkSlateGray, 1), new(x, y));
            Text("批注响应调整 · 合成轨迹对照", 28, 22, 22);
            Text("灰色：输入轨迹　蓝色：平滑后的硬笔", 28, 66);
            for (var i = 1; i < raw.Length; i++) dc.DrawLine(new Pen(Brushes.LightGray, 1), raw[i - 1].Position, raw[i].Position);
            dc.PushTransform(new TranslateTransform(0, 35)); smooth.Draw(dc); dc.Pop();
            Text("Google 模型软笔：快速抬笔（时间窗口笔锋）", 28, 182);
            dc.PushTransform(new TranslateTransform(0, 130)); moving.Draw(dc); dc.Pop();
            Text("软笔：停顿后抬笔（自然圆收）", 28, 260);
            dc.PushTransform(new TranslateTransform(0, 210)); stopped.Draw(dc); dc.Pop();
            Text("橡皮直径：快速扫擦 1.2 秒，再停住；灰线为旧版上限", 28, 352);
            dc.DrawLine(new Pen(Brushes.LightGray, 1), new(35, 590 - 92 * .5), new(850, 590 - 92 * .5));
            for (var i = 1; i < trace.Count; i++) dc.DrawLine(new Pen(Brushes.RoyalBlue, 2), new(35 + trace[i - 1].Time / 3, 590 - trace[i - 1].Diameter * .5), new(35 + trace[i].Time / 3, 590 - trace[i].Diameter * .5));
            Text("0 s", 30, 600, 12); Text("1.2 s 停止移动", 410, 600, 12); Text("2.4 s", 805, 600, 12);
        }
        var bitmap = new RenderTargetBitmap(900, 650, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var file = File.Create(path); encoder.Save(file);
    }
}
