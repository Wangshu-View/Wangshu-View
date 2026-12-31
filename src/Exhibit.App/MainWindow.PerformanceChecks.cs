using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Exhibit.App.Pages;
using Exhibit.Core;

namespace Exhibit.App;
public partial class MainWindow
{
    internal async Task RunSoakProbeAsync(string path)
    {
        var start=Stopwatch.StartNew();
        while(!_camera.HasFreshFrame&&start.Elapsed.TotalSeconds<20)await Task.Delay(100);
        if(!_camera.HasFreshFrame)throw new InvalidOperationException("No physical camera for soak check");
        var points=new List<object>();var gaps=new List<double>();var last=Stopwatch.GetTimestamp();
        using var process=Process.GetCurrentProcess();var cpu=process.TotalProcessorTime;start.Restart();
        var heartbeat=new DispatcherTimer(DispatcherPriority.Input){Interval=TimeSpan.FromMilliseconds(16)};
        heartbeat.Tick+=(_,_)=>{var now=Stopwatch.GetTimestamp();gaps.Add(Stopwatch.GetElapsedTime(last,now).TotalMilliseconds);last=now;};heartbeat.Start();
        var a=new DiagnosticTouch(801,Surface,PresentationSource.FromVisual(Surface)!);
        var b=new DiagnosticTouch(802,Surface,PresentationSource.FromVisual(Surface)!);
        var moves=0;
        for(var round=0;round<180;round++)
        {
            a.Down(new(300,300));b.Down(new(500,400));
            for(var n=0;n<40;n++){a.Move(new(300+n,300+n*.2));b.Move(new(500+n*.6,400-n*.1));moves+=2;}
            b.Up();a.Up();
            ShowMenu(this,new RoutedEventArgs());CloseFlyouts();ToggleLeftAlbum(this,new RoutedEventArgs());ToggleLeftAlbum(this,new RoutedEventArgs());
            await Task.Delay(1000);
            if(round%10==0){process.Refresh();points.Add(new{Second=start.Elapsed.TotalSeconds,PrivateMiB=process.PrivateMemorySize64/1048576.0,ManagedMiB=GC.GetTotalMemory(false)/1048576.0,Received=_camera.Received,Presented=_presenter?.Presented});}
        }
        heartbeat.Stop();gaps.Sort();
        await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{Seconds=start.Elapsed.TotalSeconds,TouchMoveEvents=moves,MenuAndAlbumCycles=180,
            CpuPercentAllCores=(process.TotalProcessorTime-cpu).TotalSeconds/start.Elapsed.TotalSeconds/Environment.ProcessorCount*100,
            UiGapP95Ms=gaps[(int)((gaps.Count-1)*.95)],UiGapMaxMs=gaps[^1],FreshFrameAtEnd=_camera.HasFreshFrame,
            NoCapturedTouches=!Surface.TouchesCaptured.Any(),Samples=points},new JsonSerializerOptions{WriteIndented=true}));
    }
    internal async Task CheckCaptureLifecycleAsync(string path)
    {
        var passed=new List<string>();
        void Check(bool value,string name){if(!value)throw new InvalidOperationException(name);passed.Add(name);}
        async Task Wait(Func<bool> done,int seconds=15)
        { var clock=Stopwatch.StartNew();while(!done()){if(clock.Elapsed.TotalSeconds>seconds)throw new TimeoutException("Capture transition timed out");await Task.Delay(50);} }
        await Wait(()=>_camera.HasFreshFrame);
        var native=_camera.Mode;Check(native is not null,"真实相机开始采集");
        await Task.Delay(600);var first=_camera.Received;await Task.Delay(600);Check(_camera.Received>first,"实况帧持续到达");
        ActivatePage(_demoPage,null);await Wait(()=>!_reconcilingCapture&&!_cameraBusy);
        Check(!_camera.HasFrame&&_presenter?.Bitmap is null,"照片模式停止采集并清空视频缓冲");
        first=_camera.Received;await Task.Delay(1200);Check(_camera.Received==first,"照片模式不再采集新帧");
        ReturnLive(this,new RoutedEventArgs());await Wait(()=>_camera.HasFreshFrame);
        Check(_camera.Mode?.Width==native!.Width&&_camera.Mode?.Height==native.Height,"返回实况恢复原生分辨率");
        WindowState=WindowState.Minimized;await Wait(()=>!_reconcilingCapture&&!_cameraBusy);
        Check(!_camera.HasFrame&&_presenter?.Bitmap is null,"最小化停止采集并清空视频缓冲");
        first=_camera.Received;await Task.Delay(1200);Check(_camera.Received==first,"最小化不再采集新帧");
        WindowState=WindowState.Maximized;await Wait(()=>_camera.HasFreshFrame);
        Check(!_photoMode&&_presenter?.Enabled==true,"恢复窗口重新开始实况");
        for(var i=0;i<8;i++)
        { ActivatePage(_demoPage,null);ReturnLive(this,new RoutedEventArgs());WindowState=WindowState.Minimized;WindowState=WindowState.Maximized; }
        await Wait(()=>!_reconcilingCapture&&!_cameraBusy&&_camera.HasFreshFrame,25);
        Check(CaptureWanted&&_presenter?.Enabled==true,"快速切换模式和最小化后最终采集状态正确");
        await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{Passed=passed,Mode=_camera.Mode},new JsonSerializerOptions{WriteIndented=true}));
    }

    internal async Task RunInteractionStressAsync(string path)
    {
        var passed=new List<string>();
        void Check(bool value,string name){if(!value)throw new InvalidOperationException(name);passed.Add(name);}
        await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        var page=new CanvasPage(3840,2160);Surface.ShowPage(page,null);
        var source=PresentationSource.FromVisual(Surface)!;
        var a=new DiagnosticTouch(701,Surface,source);var b=new DiagnosticTouch(702,Surface,source);
        var elapsed=Stopwatch.StartNew();using var process=Process.GetCurrentProcess();
        var cpu=process.TotalProcessorTime;var allocation=GC.GetTotalAllocatedBytes();
        var gaps=new List<double>();var last=Stopwatch.GetTimestamp();
        var heartbeat=new DispatcherTimer(DispatcherPriority.Input){Interval=TimeSpan.FromMilliseconds(16)};
        heartbeat.Tick+=(_,_)=>{var now=Stopwatch.GetTimestamp();gaps.Add(Stopwatch.GetElapsedTime(last,now).TotalMilliseconds);last=now;};heartbeat.Start();
        var sceneStart=Surface.RenderPasses;
        for(var round=0;round<100;round++)
        {
            a.Down(new(300,300));b.Down(new(500,400));
            for(var n=0;n<50;n++){a.Move(new(300+n,300+n*.2));b.Move(new(500+n*.6,400-n*.1));}
            b.Up();a.Up();
            ShowMenu(this,new RoutedEventArgs());CloseFlyouts();
            ToggleLeftAlbum(this,new RoutedEventArgs());ToggleLeftAlbum(this,new RoutedEventArgs());
            await Dispatcher.Yield(DispatcherPriority.Background);
        }
        heartbeat.Stop();
        Check(!TouchesCaptured.Any()&&!Surface.TouchesCaptured.Any(),"一万次触摸移动后无残留捕获");
        Check(Surface.RenderPasses-sceneStart<10,"缩放平移仅更新变换，不重建照片绘制内容");
        Check(double.IsFinite(page.View.Scale)&&page.View.Offset.X<=0&&page.View.Offset.Y<=0,"密集双指操作后画布坐标与边界有效");
        Surface.Fit();
        var startOffset = page.View.Offset;
        var startScale = page.View.Scale;
        a.Down(new(300,300)); b.Down(new(500,300));
        for (var i=1; i<=40; i++)
        {
            a.Move(new(300+i*.5,300));
            b.Move(new(500+i*.5,300));
            if (i%10 == 0) await Task.Delay(20);
        }
        b.Up(); a.Up();
        Check(Math.Abs(page.View.Scale-startScale)<1e-8 && Math.Abs(page.View.Offset.X-startOffset.X-20)<.05,
            $"双指半像素慢拖累计位移准确，交错上报不改变倍率 (dx={page.View.Offset.X-startOffset.X:F3}, scale={page.View.Scale/startScale:F5})");
        a.Down(new(300,300)); b.Down(new(500,300));
        for (var i=1; i<=16; i++)
        {
            a.Move(new(300-i*.5,300)); b.Move(new(500+i*.5,300));
            if (i%4 == 0) await Task.Delay(20);
        }
        b.Up(); a.Up();
        Check(Math.Abs(page.View.Scale/startScale-1.07)<.001, "双指慢速捏合可累积小位移，缩放不丢步");
        var c = new DiagnosticTouch(703,Surface,source);
        var prior = page.View.Offset;
        var scale = page.View.Scale;
        a.Down(new(300,300)); b.Down(new(500,300)); c.Down(new(600,450));
        c.Move(new(630,462));
        c.Up(); b.Up(); a.Up();
        Check(Math.Abs(page.View.Offset.X-prior.X-10)<.01 && Math.Abs(page.View.Offset.Y-prior.Y-4)<.01 &&
              page.View.Scale==scale, "三指按所有触点中心平移，增减手指不跳变");
        var velocity = new Canvas.ZoomCanvas.PanSpeed();
        velocity.Reset(new(0,0),0);
        velocity.Sample(new(2,0),40);
        Check(velocity.Release(45).Length==0, "慢速定位松手即停");
        velocity.Sample(new(24,0),60);
        var medium = velocity.Release(60);
        velocity.Sample(new(68,0),80);
        var fast = velocity.Release(80);
        Check(fast.X>medium.X && medium.X>0 && velocity.Release(180).Length==0,"加速拖动带来更快滑行，停稳后松手不滑");
        var slowFrames=fast;
        double Travel(ref Vector speed,double interval)
        {
            var distance=0d;
            for(var i=0;i<100 && speed.Length>0;i++) distance+=Canvas.ZoomCanvas.PanSpeed.Advance(ref speed,interval).X;
            return distance;
        }
        var travel=Travel(ref fast,1d/60);
        Check(travel>0 && Math.Abs(travel-Travel(ref slowFrames,1d/30))<.1 && fast.Length==0 && slowFrames.Length==0,
            "30帧与60帧惯性滑行距离一致且自然停止");
        Surface.Fit();
        a.Down(new(300,300)); b.Down(new(500,300));
        for (var i=0; i<8; i++)
        {
            var jitter = i%2 == 0 ? .8 : -.8;
            a.Move(new(300+jitter,300)); b.Move(new(500-jitter,300));
            await Task.Delay(18);
        }
        a.Up(); b.Up();
        Check(page.View.Scale==startScale && !Surface.IsCoasting, "双指静止时的小幅反复抖动不会缩放或触发滑行");
        a.Down(new(260,300)); b.Down(new(460,300));
        for (var i=1; i<=5; i++)
        {
            await Task.Delay(16);
            a.Move(new(260+20*i,300)); b.Move(new(460+20*i,300));
        }
        b.Up(); a.Up();
        var released = page.View.Offset.X;
        await Task.Delay(70);
        Check(page.View.Offset.X > released+1 && Surface.IsCoasting, "双指快速平移后先后抬手，画面沿拖动方向继续滑动");
        c.Down(new(400,300));
        var stopped = page.View.Offset;
        await Task.Delay(60);
        c.Up();
        Check(page.View.Offset==stopped && !Surface.IsCoasting, "再次按下立即截停，抬手不会恢复旧惯性");
        a.Down(new(300,300));
        await Task.Delay(20);
        a.Move(new(350,300));
        await Task.Delay(130);
        a.Up();
        Check(!Surface.IsCoasting && !Surface.TouchesCaptured.Any(), "快速拖动后停住再松手，画面保持定位");
        // Actual WPF synthetic TouchDevice events above exercise routing/capture,
        // but do not emulate the school's physical IR driver or USB input stack.
        await File.WriteAllTextAsync(path,JsonSerializer.Serialize(new{Passed=passed,TouchMoveEvents=10000,MenuAndAlbumCycles=100,
            Seconds=elapsed.Elapsed.TotalSeconds,CpuPercentAllCores=(process.TotalProcessorTime-cpu).TotalSeconds/elapsed.Elapsed.TotalSeconds/Environment.ProcessorCount*100,
            AllocatedMiB=(GC.GetTotalAllocatedBytes()-allocation)/1048576.0,UiGapMaxMs=gaps.DefaultIfEmpty().Max(),
            CanvasRenderPasses=Surface.RenderPasses-sceneStart},new JsonSerializerOptions{WriteIndented=true}));
    }

    internal sealed class DiagnosticTouch(int id,UIElement surface,PresentationSource source) : TouchDevice(id)
    {
        private Point _point;
        private TouchAction _action;
        public void Down(Point point){_point=point;_action=TouchAction.Down;SetActiveSource(source);Activate();ReportDown();}
        public void Move(Point point){_point=point;_action=TouchAction.Move;ReportMove();}
        public void Up(){_action=TouchAction.Up;ReportUp();Deactivate();}
        public override TouchPoint GetTouchPoint(IInputElement? relativeTo)
        {
            var target=relativeTo as UIElement??ActiveSource?.RootVisual as UIElement;
            var point=target is not null?surface.TranslatePoint(_point,target):_point;
            return new TouchPoint(this,point,new Rect(point,new Size(1,1)),_action);
        }
        public override TouchPointCollection GetIntermediateTouchPoints(IInputElement? relativeTo)=>new(){GetTouchPoint(relativeTo)};
    }
}
