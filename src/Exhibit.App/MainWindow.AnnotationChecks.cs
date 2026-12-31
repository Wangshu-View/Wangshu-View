using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Exhibit.App.Annotations;
using Exhibit.App.Canvas;
using Exhibit.App.Pages;
using Exhibit.Core;

namespace Exhibit.App;

public partial class MainWindow
{
    internal async Task PrepareAnnotationReviewAsync()
    {
        await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        ShowDemo(this, new RoutedEventArgs());
        await WaitForInkAsync();
        CloseFlyouts(); LeftAlbumPanel.IsOpen = AlbumPanel.IsOpen = false;
        Surface.SelectAnnotationTool(AnnotationTool.Pen);
        AnnotationPopup.IsOpen = true;
        Status.Text = "照片批注 · 鼠标可写，触屏单指写字、双指移动缩放";
    }

    private async Task WaitForInkAsync()
    {
        var clock = Stopwatch.StartNew();
        while (Surface.AnnotationDocument is null)
        { if (clock.Elapsed.TotalSeconds > 15) throw new TimeoutException("批注载入超时：" + Status.Text); await Task.Delay(20); }
    }

    internal async Task CheckAnnotationsAsync(string root)
    {
        await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        root = Path.GetFullPath(root); Directory.CreateDirectory(root);
        var passed = new List<string>();
        void Check(bool condition, string description) { if (!condition) throw new InvalidOperationException(description); passed.Add(description); }
        await CheckInkResponseAsync(root, Check);
        var samples = Enumerable.Range(0, 241).Select(i => new InkSample(new(30 + i * 2, 80 + Math.Sin(i * .075) * 28), new(30 + i * 2, 80 + Math.Sin(i * .075) * 28), i * (i < 120 ? 12 : 2), null)).ToArray();
        // Use monotonic timestamps with a genuine speed change halfway through.
        for (var i = 0; i < samples.Length; i++) samples[i] = samples[i] with { TimeMs = i <= 120 ? i * 12 : 1440 + (i - 120) * 2 };
        foreach (var kind in new[] { BrushKind.Hard, BrushKind.NativePressure, BrushKind.Soft })
        {
            var settings = new BrushSettings(kind, Color.FromRgb(45, 103, 216), 12);
            var builder = new InkBuilder(settings, PointerSource.Mouse);
            foreach (var sample in samples) builder.Append([sample]);
            builder.Complete(samples[^1].TimeMs);
            var livePixels = new[] { 96, 144 }.ToDictionary(dpi => dpi, dpi => InkPixels(dc => dc.DrawDrawing(builder.Drawing), dpi));
            var stroke = builder.Finish();
            foreach (var dpi in new[] { 96, 144 })
            {
                var dynamicPixels = livePixels[dpi];
                var staticPixels = InkPixels(stroke.Draw, dpi);
                Check(staticPixels.Any(b => b != 0), $"{kind} 在 {dpi} DPI 对照图包含可见墨迹");
                Check(dynamicPixels.SequenceEqual(staticPixels), $"{kind} 在 {dpi} DPI 动态/完成笔迹逐像素一致");
            }
            Check(builder.GeometryPointVisits <= (samples.Length + builder.ModeledOutputCount) * 100L, $"{kind} 每次只重建有限尾段");
            Check(stroke.Record.Samples.All(s => s.DevicePressure is null), $"{kind} 无压输入未伪造设备压力");
            if (kind == BrushKind.Soft)
                Check(stroke.Record.Nodes.Skip(50).Take(50).Average(n => n.Radius) > stroke.Record.Nodes.Skip(180).Average(n => n.Radius), "软笔慢写较宽、快写较细");
        }
        var pressureBuilder = new InkBuilder(new(BrushKind.Soft, Colors.Red, 12), PointerSource.Pen);
        pressureBuilder.Append(samples.Select((s, i) => s with { DevicePressure = i / 240f }).ToArray());
        var pressureStroke = pressureBuilder.Finish();
        Check(pressureStroke.Record.RawSamples![0].DevicePressure == 0 && pressureStroke.Record.RawSamples[^1].DevicePressure == 1 &&
            pressureStroke.Record.Nodes[^30].Radius > pressureStroke.Record.Nodes[40].Radius, "原始零压力保留，软笔使用模型插值后的设备压力（合成数据）");

        var settingsHard = new BrushSettings(BrushKind.Hard, Colors.Black, 8);
        CachedInkStroke Line(double y)
        {
            var builder = new InkBuilder(settingsHard, PointerSource.Mouse);
            builder.Append([new(new(20, y), new(20, y), 0, null), new(new(520, y), new(520, y), 100, null)]);
            return builder.Finish();
        }
        var erasing = new AnnotationDocument(); var original = Line(100); erasing.Add(original);
        erasing.BeginErase(); erasing.Erase(new(240, 0), new(240, 200), 10); erasing.Erase(new(360, 0), new(360, 200), 10); erasing.EndErase(true);
        Check(erasing.Strokes.Count == 3, "快速扫过两个采样点之间的长线也能局部擦除");
        erasing.Undo(); Check(erasing.Strokes.Count == 1 && ReferenceEquals(erasing.Strokes[0], original), "一次连续擦除只需一次撤销，原笔完整恢复");
        erasing.Redo(); Check(erasing.Strokes.Count == 3, "重做恢复所有擦除片段");
        erasing.BeginErase(); erasing.Erase(new(20, 0), new(520, 200), 1000); erasing.EndErase(false);
        Check(erasing.Strokes.Count == 3, "取消擦除事务恢复擦除前的笔迹");
        var history = new AnnotationDocument(); for (var i = 0; i < 160; i++) history.Add(Line(i));
        var undid = 0; while (history.CanUndo) { history.Undo(); undid++; }
        Check(undid == 128 && history.HistoryBytes <= 16 * 1024 * 1024, "撤销历史受次数和内存预算限制");

        var fixture = Path.Combine(root, "synthetic-original.png");
        await File.WriteAllBytesAsync(fixture, RenderOriginalDemo(_demoPage));
        var originalHash = SHA256.HashData(await File.ReadAllBytesAsync(fixture));
        var document = new PageDocument("批注测试讲义", fixture, new CanvasPage(1240, 1754), _demoPage.Thumbnail, root);
        Pages.Add(document); ActivatePage(document, Imaging.ImageLoader.Load(fixture)); await WaitForInkAsync();
        CloseFlyouts(); LeftAlbumPanel.IsOpen = AlbumPanel.IsOpen = false;
        var ink = Surface.AnnotationDocument!;
        Surface.SelectAnnotationTool(AnnotationTool.Pen, new(BrushKind.Soft, Color.FromRgb(45, 103, 216), 8));
        var presentation = PresentationSource.FromVisual(Surface)!;
        var a = new DiagnosticTouch(9101, Surface, presentation); var b = new DiagnosticTouch(9102, Surface, presentation);
        var c = new DiagnosticTouch(9103, Surface, presentation);
        var before = ink.Strokes.Count;
        a.Down(new(430, 290)); for(var i=1;i<=30;i++)a.Move(new(430+i*3,290+Math.Sin(i*.2)*20)); a.Up();
        Check(ink.Strokes.Count == before + 1 && !Surface.TouchesCaptured.Any(), "合成 Touch 单指写入一笔并释放捕获");
        var transformBefore = document.Page.View.Scale;
        a.Down(new(420, 320)); a.Move(new(430, 325)); b.Down(new(600, 350));
        for (var i=0;i<30;i++) { a.Move(new(430-i,325)); b.Move(new(600+i,350)); }
        c.Down(new(700,400));c.Move(new(710,420));c.Up();
        b.Up(); a.Move(new(470, 380)); a.Up();
        Check(ink.Strokes.Count == before + 1 && document.Page.View.Scale != transformBefore, "双指快速起手缩放清除短笔迹；余下一指不补写");
        Check(!Surface.TouchesCaptured.Any(), "三指加入/离开后没有残留捕获");
        a.Down(new(440,300));a.Move(new(460,320));a.Capture(null);a.Up();
        Check(ink.Strokes.Count == before + 1, "失去触摸捕获取消未完成笔迹");
        a.Down(new(440,300));a.Move(new(460,320));Surface.SelectAnnotationTool(AnnotationTool.Eraser);a.Up();
        Check(ink.Strokes.Count == before + 1 && !Surface.TouchesCaptured.Any(), "切换工具取消当前笔并释放捕获");
        Surface.SelectAnnotationTool(AnnotationTool.Pen);
        a.Down(new(440,300));a.Move(new(460,320));Surface.ShowPage(new CanvasPage(1240,1754),null);a.Up();
        Check(ink.Strokes.Count == before + 1 && !Surface.TouchesCaptured.Any(), "切页不会把未完成笔画带到另一页");
        ActivatePage(document,Imaging.ImageLoader.Load(fixture));await WaitForInkAsync();
        Check(ReferenceEquals(Surface.AnnotationDocument,ink)&&ink.Strokes.Count==before+1,"返回同一照片恢复同一墨迹文档");
        var processed = Path.Combine(root,"synthetic-processed.png");File.Copy(fixture,processed,true);
        document.ProcessedPath=processed;document.ShowProcessed=true;ActivatePage(document,Imaging.ImageLoader.Load(processed));await WaitForInkAsync();
        Check(Surface.AnnotationDocument!.Strokes.Count==0&&!ReferenceEquals(Surface.AnnotationDocument,ink),"处理版和原图的批注层独立");
        document.ShowProcessed=false;ActivatePage(document,Imaging.ImageLoader.Load(fixture));await WaitForInkAsync();
        Check(ReferenceEquals(Surface.AnnotationDocument,ink),"切回原图恢复原图批注");
        var renderBefore=Surface.RenderPasses;
        for(var i=0;i<100;i++){Surface.Zoom(1.001);document.Page.View.Pan(new(.1,-.1));}
        await Dispatcher.Yield(DispatcherPriority.Background);
        Check(Surface.RenderPasses-renderBefore<4,"带批注缩放仍只改变共享矩阵，不重建照片场景");
        Surface.Fit();
        AnnotationPopup.IsOpen=true;RepositionFlyouts();UpdateLayout();
        var capture=new RenderTargetBitmap((int)HostLayout.ActualWidth,(int)HostLayout.ActualHeight,96,96,PixelFormats.Pbgra32);capture.Render(HostLayout);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(capture));using(var f=File.Create(Path.Combine(root,"integrated-ui.png")))png.Save(f);
        Check(PenButton.IsEnabled&&EraserButton.IsEnabled&&CenterToolbar.Visibility==Visibility.Visible,"照片模式启用批注工具并保留图标小字");
        var export=Surface.CreateAnnotationExport();
        await Task.Run(()=>
        {
            var visual=new DrawingVisual();using(var dc=visual.RenderOpen())dc.DrawDrawing(export.Drawing);
            var bitmap=new RenderTargetBitmap((int)export.Size.Width,(int)export.Size.Height,96,96,PixelFormats.Pbgra32);bitmap.Render(visual);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var file=File.Create(Path.Combine(root,"annotated-export.png"));encoder.Save(file);
        });
        Check(SHA256.HashData(await File.ReadAllBytesAsync(fixture)).SequenceEqual(originalHash),"另存批注图及编辑均未改写原照片");
        await _annotationStore.FlushAsync();
        var reader=new AnnotationStore();var restored=await reader.OpenAsync(root,fixture,document.Page);
        Check(restored.Strokes.Count==ink.Strokes.Count,"新建存储实例能从独立侧车恢复批注");
        byte[] VisibleStroke(System.Windows.Ink.Stroke stroke) => InkPixels(dc =>
        { var bounds=((CachedInkStroke)stroke).InkBounds;dc.PushTransform(new TranslateTransform(20-bounds.Left,20-bounds.Top));stroke.Draw(dc);dc.Pop(); },96);
        var visibleBefore=VisibleStroke(ink.Strokes[0]);
        Check(visibleBefore.Any(b=>b!=0)&&visibleBefore.SequenceEqual(VisibleStroke(restored.Strokes[0])),"保存并重载后的软笔逐像素一致，且对照图包含可见墨迹");
        await reader.FlushAsync();
        ink.Add(Line(900));await _annotationStore.FlushAsync();
        var sidecar=Directory.GetFiles(Path.Combine(root,".annotations"),"*.json").Single();
        await File.WriteAllTextAsync(sidecar,"{broken");
        var fallbackStore=new AnnotationStore();var fallback=await fallbackStore.OpenAsync(root,fixture,document.Page);
        Check(fallback.Strokes.Count==ink.Strokes.Count-1,"损坏侧车可以回退到上一份原子备份");await fallbackStore.FlushAsync();

        Surface.ShowPage(new CanvasPage(1240,1754),null);var routedInk=new AnnotationDocument();Surface.SetAnnotationDocument(routedInk);
        Surface.SelectAnnotationTool(AnnotationTool.Pen,new(BrushKind.Soft,Colors.RoyalBlue,8));
        var routedClock=Stopwatch.StartNew();var routedAllocation=GC.GetTotalAllocatedBytes();var routedRender=Surface.RenderPasses;
        for(var round=0;round<200;round++)
        {
            a.Down(new(600,300+round%20*8));
            for(var n=1;n<=50;n++)
            {
                if(round%10==0&&n==12)b.Down(new(850,450));
                a.Move(new(600+n*4,300+round%20*8+Math.Sin(n*.2)*15));
                if(round%10==0&&n>12&&n<40)b.Move(new(850+n,450));
                if(round%10==0&&n==40)b.Up();
            }
            a.Up();await Dispatcher.Yield(DispatcherPriority.Background);
        }
        Check(routedInk.Strokes.Count==200&&!Surface.TouchesCaptured.Any(),"一万次批注Touch移动、20次写字转双指后，笔数准确且无残留捕获");
        Check(Surface.RenderPasses-routedRender<4,"密集批注输入没有逐点重画照片场景");
        var accidentalBefore = routedInk.Strokes.Count;
        a.Down(new(610,310)); a.Move(new(650,315)); b.Down(new(850,450)); b.Move(new(852,451)); b.Up();
        a.Move(new(680,330)); a.Up();
        Check(routedInk.Strokes.Count == accidentalBefore + 1 && !Surface.TouchesCaptured.Any(), "第二触点短暂蹭屏并抬起后主触点继续完成同一笔");
        Surface.SelectAnnotationTool(AnnotationTool.Eraser);
        a.Down(new(620,310)); a.Move(new(640,315)); b.Down(new(850,450)); b.Up();
        Check(routedInk.IsErasing, "误触抬起不会取消主触点的擦除事务");
        a.Move(new(680,330)); a.Up();
        Check(!routedInk.IsErasing && !Surface.TouchesCaptured.Any(), "误触后擦除可继续并正常提交，无捕获残留");
        routedInk.Undo();
        Check(routedInk.Strokes.Count == accidentalBefore + 1, "误触后的连续擦除仍只需一次撤销");
        var routedResult=new{Moves=10000,PinchTransitions=20,CommittedStrokes=routedInk.Strokes.Count,Seconds=routedClock.Elapsed.TotalSeconds,
            AllocatedMiB=(GC.GetTotalAllocatedBytes()-routedAllocation)/1048576.0,PhotoRenderPasses=Surface.RenderPasses-routedRender};
        ReturnLive(this,new RoutedEventArgs());
        Check(CenterToolbar.Visibility==Visibility.Collapsed&&Surface.AnnotationDocument is null,"返回实况隐藏批注并分离照片墨迹");

        var performance=new List<object>();
        foreach(var kind in new[]{BrushKind.Hard,BrushKind.Soft})
        {
            Surface.ShowPage(new CanvasPage(1240,1754),null);var load=new AnnotationDocument();Surface.SetAnnotationDocument(load);
            var clock=Stopwatch.StartNew();using var process=Process.GetCurrentProcess();var cpu=process.TotalProcessorTime;var alloc=GC.GetTotalAllocatedBytes();
            var gaps=new List<double>();var last=Stopwatch.GetTimestamp();
            var heartbeat=new DispatcherTimer(DispatcherPriority.Input){Interval=TimeSpan.FromMilliseconds(16)};
            heartbeat.Tick+=(_,_)=>{var now=Stopwatch.GetTimestamp();gaps.Add(Stopwatch.GetElapsedTime(last,now).TotalMilliseconds);last=now;};heartbeat.Start();
            for(var n=1;n<=5000;n++)
            {
                var builder=new InkBuilder(new(kind,Colors.DodgerBlue,8),PointerSource.Touch);
                var points=Enumerable.Range(0,10).Select(i=>new InkSample(new(3150+(n%40)*18+i*2,4200+(n%50)*16+Math.Sin(i*.3)*8),new(i*2,Math.Sin(i*.3)*8),i*8,null)).ToArray();
                builder.Append(points);load.Add(builder.Finish());
                if(n%25==0)await Dispatcher.Yield(DispatcherPriority.Background);
                if(n is 100 or 1000 or 5000)
                {
                    process.Refresh();var sorted=gaps.Order().ToArray();
                    performance.Add(new{Brush=kind.ToString(),Strokes=n,InputPoints=n*10,ModeledPoints=load.PointCount,Seconds=clock.Elapsed.TotalSeconds,
                        CpuPercentAllCores=(process.TotalProcessorTime-cpu).TotalSeconds/clock.Elapsed.TotalSeconds/Environment.ProcessorCount*100,
                        PrivateMiB=process.PrivateMemorySize64/1048576.0,AllocatedMiB=(GC.GetTotalAllocatedBytes()-alloc)/1048576.0,
                        UiHeartbeatP95Ms=sorted.Length>0?sorted[(int)((sorted.Length-1)*.95)]:0,UiHeartbeatMaxMs=sorted.DefaultIfEmpty().Max(),HistoryMiB=load.HistoryBytes/1048576.0});
                }
            }
            heartbeat.Stop();
            Check(load.Strokes.Count==5000&&load.HistoryBytes<=16*1024*1024,$"{kind} 5000笔仍保留完整墨迹并限制历史");
        }
        var longBuilder=new InkBuilder(new(BrushKind.Soft,Colors.Blue,8),PointerSource.Touch);
        var longTime=Stopwatch.StartNew();
        for(var n=0;n<20000;n++)longBuilder.Append([new(new(3000+n*.01,4000+Math.Sin(n*.01)*100),new(n*.01,Math.Sin(n*.01)*100),n*4,null)]);
        var longStroke=longBuilder.Finish();
        Check(longStroke.Record.RawSamples is { Length: 20000 }&&longBuilder.GeometryPointVisits<(20000+longBuilder.ModeledOutputCount)*100L,"两万输入点长笔画只调整有界尾部，不逐点复制整笔或重算整笔");
        await File.WriteAllTextAsync(Path.Combine(root,"checks.json"),JsonSerializer.Serialize(new{Passed=passed,Performance=performance,RoutedInk=routedResult,
            LongStroke=new{Points=20000,Seconds=longTime.Elapsed.TotalSeconds,longBuilder.GeometryPointVisits},
            Scope="开发机WPF合成Touch路由及渲染检查；不是学校实体触屏、真实压力或输入到光子的延迟测试"},new JsonSerializerOptions{WriteIndented=true}));
        Surface.SetAnnotationDocument(null);
    }

    private static byte[] InkPixels(Action<DrawingContext> draw,int dpi)
    {
        var visual=new DrawingVisual();using(var dc=visual.RenderOpen())draw(dc);
        var bitmap=new RenderTargetBitmap(600*dpi/96,180*dpi/96,dpi,dpi,PixelFormats.Pbgra32);bitmap.Render(visual);
        var pixels=new byte[bitmap.PixelWidth*bitmap.PixelHeight*4];bitmap.CopyPixels(pixels,bitmap.PixelWidth*4,0);return pixels;
    }
}

