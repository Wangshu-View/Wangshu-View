using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Exhibit.App.Annotations;
using Exhibit.Core;

namespace Exhibit.App;

public partial class MainWindow
{
    private static async Task CheckGoogleModelAsync(string root, Action<bool, string> check)
    {
        var metrics = new List<object>();
        var pictures = new List<(string Label, InkSample[] Raw, CachedInkStroke Stroke)>();
        foreach (var hz in new[] { 60, 120, 240 })
        {
            var raw = Enumerable.Range(0, hz * 2 + 1).Select(i => new InkSample(new(35 + 400.0 * i / (hz * 2), 80 + 1.5 * Math.Sin(i * 2.3)),
                new(35 + 400.0 * i / (hz * 2), 80 + 1.5 * Math.Sin(i * 2.3)), i * 1000.0 / hz, null)).ToArray();
            using var builder = new InkBuilder(new(BrushKind.Soft, Colors.RoyalBlue, 5), PointerSource.Touch);
            var elapsed = Stopwatch.StartNew();
            foreach (var input in raw) builder.Append([input]);
            builder.Complete(raw[^1].TimeMs);
            var stroke = builder.Finish();
            var rms = Math.Sqrt(stroke.Record.Nodes.Where(n => n.Position.X is > 80 and < 380).Average(n => Math.Pow(n.Position.Y - 80, 2)));
            var endError = (stroke.Record.Nodes[^1].Position - raw[^1].Position).Length;
            metrics.Add(new { InputHz = hz, Inputs = raw.Length, Nodes = stroke.Record.Nodes.Length, JitterRmsPx = rms, EndErrorPx = endError, ProcessingMs = elapsed.Elapsed.TotalMilliseconds, builder.GeometryPointVisits });
            await File.WriteAllTextAsync(Path.Combine(root, "google-model-progress.json"), JsonSerializer.Serialize(metrics));
            check(rms < .65, $"Google软笔在{hz}Hz合成触摸下将±1.5px抖动降到RMS .65px以内");
            check(stroke.Record.RawSamples!.SequenceEqual(raw) && stroke.Record.Samples.All(p => p.DevicePressure is null), $"{hz}Hz原始输入完整保留，没有把模拟粗细写成真实压力");
            check(endError < .5, $"{hz}Hz实际Up经模型平顺追赶到落点附近（误差小于0.5px）");
            pictures.Add(($"{hz}Hz 模拟手抖：灰色输入 / 蓝色 Google 软笔", raw, stroke));
        }
        var curve = Enumerable.Range(0, 241).Select(i => new InkSample(new(35 + i * 1.6, 75 + 28 * Math.Sin(i * .045)), new(35 + i * 1.6, 75 + 28 * Math.Sin(i * .045)), i * 6, null)).ToArray();
        CachedInkStroke Replay(bool preview)
        {
            using var builder = new InkBuilder(new(BrushKind.Soft, Colors.MediumPurple, 8), PointerSource.Mouse);
            foreach (var p in curve) builder.Append([p]);
            var accepted = builder.ModeledOutputCount;
            if (preview)
            {
                builder.Advance(curve[^1].TimeMs + 12);
                builder.Advance(curve[^1].TimeMs + 40);
                builder.Advance(curve[^1].TimeMs + 90);
                check(builder.ModeledOutputCount == accepted, "静止追赶和预测只更新显示，没有增加正式模型输出");
            }
            builder.Complete(curve[^1].TimeMs + 100);
            return builder.Finish();
        }
        var withPreview = Replay(true); var withoutPreview = Replay(false);
        check(withPreview.Record.Nodes.SequenceEqual(withoutPreview.Record.Nodes), "显示帧数和预测刷新不改变实际完成的笔迹");
        check(InkPixels(withPreview.Draw, 96).SequenceEqual(InkPixels(InkBuilder.Restore(withPreview.Record).Draw, 96)), "Google曲线的缓存恢复逐像素一致，不重新运行模型");
        pictures.Add(("弧线、停笔：预测不会进入最终保存的笔迹", curve, withPreview));

        var flick = Enumerable.Range(0, 121).Select(i => new InkSample(new(25 + i * 3, 90), new(25 + i * 3, 90), i * 3, null)).ToArray();
        using (var idle = new InkBuilder(new(BrushKind.Soft, Colors.Blue, 8), PointerSource.Touch))
        {
            idle.Append(flick);
            var radii = new List<double> { idle.LiveTipRadius };
            foreach (var age in new[] { 8, 16, 24, 32, 40, 48, 56, 72, 100, 160 })
            { idle.Advance(flick[^1].TimeMs + age); radii.Add(idle.LiveTipRadius); }
            await File.WriteAllTextAsync(Path.Combine(root, "idle-nib-radii.json"), JsonSerializer.Serialize(radii));
            check(radii[^1] > radii[0] * 2 && radii.Zip(radii.Skip(1), (a, b) => Math.Abs(b - a)).Max() < 1.1,
                "停笔笔锋按真实运动年龄平滑回圆，合成预测时间不会让笔尖一直保持尖锐");
        }
        double? referenceBody = null;
        var physicalWidths = new List<object>();
        foreach (var zoom in new[] { .25, 1, 3.5 })
            foreach (var dpi in new[] { 1.0, 1.5, 2.0 })
            {
                var scale = zoom * dpi;
                var settings = new BrushSettings(BrushKind.Soft, Colors.Blue, InkMetrics.CanvasWidth(5, zoom, dpi));
                using var builder = new InkBuilder(settings, PointerSource.Touch, 1 / zoom, dpi);
                var transformed = flick.Select(p => new InkSample(new(300 + p.Position.X / scale, 500 + p.Position.Y / scale), new(p.ScreenPosition.X / dpi, p.ScreenPosition.Y / dpi), p.TimeMs, null)).ToArray();
                builder.Append(transformed); var result = builder.Finish();
                var body = result.Record.Nodes.Where(n => n.Position.X > 300 + 100 / scale && n.Position.X < 300 + 200 / scale).Average(n => n.Radius) * 2 * scale;
                var error = (result.Record.Nodes[^1].Position - transformed[^1].Position).Length * scale;
                referenceBody ??= body;
                physicalWidths.Add(new { Zoom = zoom, Dpi = dpi, PhysicalBodyWidthPx = body, EndErrorPx = error });
                await File.WriteAllTextAsync(Path.Combine(root, "google-physical-widths.json"), JsonSerializer.Serialize(physicalWidths));
                check(body is > 3.99 and < 4.4 && Math.Abs(body - referenceBody.Value) < .03 && error < .5,
                    $"Google软笔在画布{zoom}倍/DPI{dpi}倍保持所选物理像素基准和页面坐标");
            }

        using (var corners = new InkBuilder(new(BrushKind.Soft, Colors.Blue, 5), PointerSource.Touch))
        {
            var path = Enumerable.Range(0, 61).Select(i => new Point(40 + i * 2, 60))
                .Concat(Enumerable.Range(1, 61).Select(i => new Point(160, 60 + i * 2))).ToArray();
            corners.Append(path.Select((p, i) => new InkSample(p, p, i * 8, null)).ToArray()); var result = corners.Finish();
            check(result.Record.Nodes.Min(n => (n.Position - new Point(160, 60)).Length) < 6 && result.Record.Nodes.All(n => n.Position.X is >= 39 and <= 163),
                "直角书写只做有限圆顺，保持转折位置且不出现明显回勾过冲");
        }

        for (var i = 0; i < 100; i++)
        {
            using var cancelled = new InkBuilder(new(BrushKind.Soft, Colors.Blue, 8), PointerSource.Touch);
            cancelled.Append(curve.AsSpan(0, 8));
        }
        check(GoogleInkModel.LiveModels() == 0, "连续取消100次、完成和恢复笔迹后，原生模型句柄全部释放");
        using (var suspended = new InkBuilder(new(BrushKind.Soft, Colors.Blue, 8), PointerSource.Mouse))
        {
            suspended.Append(curve.AsSpan(0, 20));
            var clock = Stopwatch.StartNew(); suspended.Complete(3_600_000); var result = suspended.Finish();
            check(clock.ElapsedMilliseconds < 150 && result.Record.Nodes.Length < 300, "一小时暂停后抬笔的补算有界，不阻塞输入线程");
        }
        var softDocument = new AnnotationDocument(); softDocument.Add(withoutPreview);
        softDocument.BeginErase(); softDocument.Erase(new(240, 0), new(240, 180), 10); softDocument.EndErase(true);
        check(softDocument.Strokes.Count == 2 && softDocument.Strokes.Cast<CachedInkStroke>().All(s => s.Record.Algorithm == 3), "重采样后的软笔仍按显示轮廓局部擦除，片段保留算法版本");
        softDocument.Undo(); check(ReferenceEquals(softDocument.Strokes[0], withoutPreview), "Google软笔擦除一次撤销恢复原笔");
        var persistenceRoot = Path.Combine(root, "google-sidecar"); Directory.CreateDirectory(persistenceRoot);
        var photo = Path.Combine(persistenceRoot, "fixture.bin"); await File.WriteAllBytesAsync(photo, [1, 2, 3]);
        var store = new AnnotationStore(); var page = new CanvasPage(1000, 1000);
        var document = await store.OpenAsync(persistenceRoot, photo, page); document.Add(withoutPreview); await store.FlushAsync();
        var reader = new AnnotationStore(); var restored = await reader.OpenAsync(persistenceRoot, photo, page);
        check(restored.Strokes.Count == 1 && ((CachedInkStroke)restored.Strokes[0]).Record.RawSamples!.SequenceEqual(curve) &&
            InkPixels(restored.Strokes[0].Draw, 96).SequenceEqual(InkPixels(withoutPreview.Draw, 96)), "格式3侧车重开后原始输入和最终软笔形状均保留");
        await reader.FlushAsync();
        await File.WriteAllTextAsync(Path.Combine(root, "google-model-metrics.json"), JsonSerializer.Serialize(new { Metrics = metrics, LiveNativeModels = GoogleInkModel.LiveModels(),
            ModelRevision = "2cd45e8683025c28fa2efcf672ad46607e8af869", Scope = "开发机合成轨迹；不代表学校实体触屏验证" }, new JsonSerializerOptions { WriteIndented = true }));
        RenderGoogleInkReview(Path.Combine(root, "google-ink-review.png"), pictures);
    }

    private static void RenderGoogleInkReview(string path, List<(string Label, InkSample[] Raw, CachedInkStroke Stroke)> rows)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 900, 760));
            void Text(string s, double x, double y, double size) => dc.DrawText(new FormattedText(s, CultureInfo.GetCultureInfo("zh-CN"), FlowDirection.LeftToRight,
                new Typeface("Microsoft YaHei UI"), size, Brushes.DarkSlateGray, 1), new(x, y));
            Text("望舒展台 · Google 墨迹模型合成对照", 28, 20, 22);
            for (var row = 0; row < rows.Count; row++)
            {
                var item = rows[row]; var y = 65 + row * 165;
                Text(item.Label, 28, y, 15);
                dc.PushTransform(new TranslateTransform(0, y - 10));
                for (var i = 1; i < item.Raw.Length; i++) dc.DrawLine(new Pen(Brushes.LightGray, 1), item.Raw[i - 1].Position, item.Raw[i].Position);
                dc.PushTransform(new TranslateTransform(0, 35)); item.Stroke.Draw(dc); dc.Pop(); dc.Pop();
            }
        }
        var bitmap = new RenderTargetBitmap(900, 760, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using var file = File.Create(path); encoder.Save(file);
    }
}
