using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Exhibit.App.Capture;
using Exhibit.App.Pages;
using Exhibit.App.Scanning;
using Exhibit.Core;
using Exhibit.Scanning.Experimental;
namespace Exhibit.App;
public partial class MainWindow
{
    internal void PrepareTimerForReview(bool choices,bool countdown)
    {
        PrepareShutterForReview();CaptureModeSlider.Value=1;ShutterButton.IsEnabled=true;
        if(choices)TimerPopup.IsOpen=true;
        if(countdown){SetCountdownNumber(3);ShutterButton.IsRunning=true;ModeText.Text="拍摄中 · 点按停止";}
    }
    internal void PrepareProcessingForReview()
    {
        var page=new PageDocument("照片处理界面","processing-review.png",new CanvasPage(1240,1754),_demoPage.Thumbnail);
        Pages.Add(page);
        ActivatePage(page,null);
        ShowPhotoProcessing(this,new RoutedEventArgs());
    }
    internal async Task CheckCaptureWorkflowAsync(string reportPath,string samplePath)
    {
        await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var passed=new List<string>();
        void Check(bool condition,string name){if(!condition)throw new InvalidOperationException(name);passed.Add(name);}
        async Task Wait(Func<bool> done)
        {var watch=Stopwatch.StartNew();while(!done()){if(watch.Elapsed.TotalSeconds>40)throw new TimeoutException("Capture workflow check timed out");await Task.Delay(20);}}
        ReturnLive(this,new RoutedEventArgs());ChangeAlbumSide(0);UpdateLayout();RepositionFlyouts();UpdateLayout();
        var center=LivePanel.TranslatePoint(new Point(0,LivePanel.ActualHeight/2),HostLayout).Y;
        Check(Math.Abs(center-HostLayout.ActualHeight/2)<1,"拍摄区位于窗口竖直中部");
        Check(FindVisuals<ContentPresenter>(MenuButton).Any(p=>Equals(p.Content,"菜单")&&p.ActualHeight>0),"底栏保留可见的小字说明");
        Check(CaptureModeSlider.Maximum==2,"拍摄方式只有普通、延时、自动，没有扫描档位");
        var width=CaptureModeSlider.ActualWidth;
        var pointer=new DiagnosticTouch(941,CaptureModeSlider,System.Windows.PresentationSource.FromVisual(CaptureModeSlider)!);
        var marker=(FrameworkElement)CaptureModeSlider.Template.FindName("PART_Marker",CaptureModeSlider);
        var start=width/6;var travel=width/3*.18;
        pointer.Down(new(start+8,12));
        var grabbed=marker.TranslatePoint(new Point(marker.ActualWidth/2,0),CaptureModeSlider).X;
        Check(Math.Abs(grabbed-start)<.5,"手指偏心按住滑块时不会跳到接触点");
        pointer.Move(new(start+8+travel,12));
        var resisted=marker.TranslatePoint(new Point(marker.ActualWidth/2,0),CaptureModeSlider).X;
        var lag=travel-(resisted-start);
        Check(resisted>start && lag>=3 && lag<=7,"档位附近有适中的视觉阻力且滑块持续跟手");
        var previousCenter=resisted;var follows=true;
        for(var step=19;step<=40;step++)
        {
            pointer.Move(new(start+8+width/3*step/100,12));
            var nextCenter=marker.TranslatePoint(new Point(marker.ActualWidth/2,0),CaptureModeSlider).X;
            follows&=nextCenter>previousCenter;previousCenter=nextCenter;
        }
        pointer.Move(new(start+8+travel,12));
        var returned=marker.TranslatePoint(new Point(marker.ActualWidth/2,0),CaptureModeSlider).X;
        Check(follows && Math.Abs(returned-resisted)<.1,"缓慢来回拖动连续跟手，不锁住也不倒跳");
        pointer.Up();Check(CaptureModeSlider.Value==0,"小幅拖动松手仍回到原档位");
        pointer.Down(new(width/6,12));pointer.Move(new(width*.53,12));
        Check(CaptureModeSlider.Value==0&&CaptureModeSlider.TouchesCaptured.Any(),"拖动过程中持续跟手，不逐档切换释放方式");
        var markerCenter=marker.TranslatePoint(new Point(marker.ActualWidth/2,0),CaptureModeSlider).X;
        Check(Math.Abs(markerCenter-width/2)>0&&Math.Abs(markerCenter-width/2)<width*.03,"拖到下一档附近时滑块平滑接近档位");
        pointer.Up();Check(CaptureModeSlider.Value==1&&!CaptureModeSlider.TouchesCaptured.Any(),"手指松开后选择延时并释放触摸捕获");
        pointer.Down(new(width/2,12));pointer.Move(new(width,12));pointer.Up();
        Check(CaptureModeSlider.Value==2&&!ShutterButton.IsEnabled,"可拖至自动档，未开放功能不会误拍照");
        pointer.Down(new(width/6,12));pointer.Up();Check(CaptureModeSlider.Value==0,"轻触其他档位仍可直接选择");
        CaptureModeSlider.Value=0;pointer.Down(new(width/6,12));ActivatePage(_demoPage,null);
        Check(!CaptureModeSlider.TouchesCaptured.Any(),"切换看图时清理选择器的触摸捕获");
        pointer.Up();ReturnLive(this,new RoutedEventArgs());CaptureModeSlider.Value=1;UpdateLayout();
        Check(_delaySeconds==5&&ShutterPreferences.Delays.SequenceEqual(new[]{3,5,7,10}),"延时默认5秒，提供3/5/7/10秒");
        ChooseDelay(TimerChoices.Children.OfType<Controls.ToolButton>().First(p=>(string)p.Tag=="7"),new RoutedEventArgs());
        Check(_delaySeconds==7&&ShutterPreferences.LoadDelay()==7&&ModeText.Text.Contains('7'),"时长选择立即生效并可持久保存");
        ChooseDelay(TimerChoices.Children.OfType<Controls.ToolButton>().First(p=>(string)p.Tag=="5"),new RoutedEventArgs());
        Check(TimerButton.IsVisible&&Equals(ShutterButton.Tag,SystemParameters.ClientAreaAnimation?"Timed":null),"延时档显示秒表按钮并按系统动画开关启用光效");
        if(SystemParameters.ClientAreaAnimation)
        {
            var flow=(FrameworkElement)ShutterButton.Template.FindName("InnerFlow",ShutterButton);
            var angle=((RotateTransform)flow.RenderTransform).Angle;await Task.Delay(140);
            Check(flow.Opacity>.1&&Math.Abs(((RotateTransform)flow.RenderTransform).Angle-angle)>1,"内圈光带实际持续流动，不只是静态高光");
        }
        WindowState=WindowState.Minimized;Check(ShutterButton.Tag is null,"最小化时停止快门循环动效");WindowState=WindowState.Maximized;
        ShowDelayChoices(this,new RoutedEventArgs());UpdateLayout();RepositionFlyouts();UpdateLayout();
        var cardBottom=CaptureCard.TranslatePoint(new Point(0,CaptureCard.ActualHeight),InterfaceLayer).Y;
        var popupTop=TimerPopup.TranslatePoint(new Point(),InterfaceLayer).Y;
        Check(TimerPopup.Placement==System.Windows.Controls.Primitives.PlacementMode.Bottom&&popupTop>=cardBottom+5,"拍摄间隔菜单位于卡片下方向下展开");TimerPopup.IsOpen=false;
        var ticks=new List<int>();var shots=0;var clock=Stopwatch.StartNew();
        await ShutterCountdown.RunAsync(TimeSpan.FromSeconds(3),ticks.Add,()=>true,()=>{shots++;return Task.CompletedTask;},CancellationToken.None);
        Check(shots==1&&clock.Elapsed.TotalSeconds>=2.95&&ticks.SequenceEqual(new[]{3,2,1}),"真实三秒倒计时只释放一次快门且数字顺序正确");
        async Task CheckCancellation(Action cancel,string name)
        {
            using var cancellation=new CancellationTokenSource();_countdown=cancellation;
            var count=0;var pending=ShutterCountdown.RunAsync(TimeSpan.FromMilliseconds(150),SetCountdownNumber,()=>true,()=>{count++;return Task.CompletedTask;},cancellation.Token);
            cancel();try{await pending;}catch(OperationCanceledException)when(cancellation.IsCancellationRequested){}
            Check(cancellation.IsCancellationRequested&&count==0,name);
            _countdown=null;ShutterButton.Content=null;ReturnLive(this,new RoutedEventArgs());CaptureModeSlider.Value=1;RefreshShutterPresentation();
        }
        await CheckCancellation(()=>CancelTimedShutter(),"主动取消不会留下延迟快门");
        await CheckCancellation(()=>CaptureModeSlider.Value=0,"切换释放方式取消倒计时");
        await CheckCancellation(()=>ActivatePage(_demoPage,null),"进入看图取消倒计时");
        await CheckCancellation(()=>{WindowState=WindowState.Minimized;WindowState=WindowState.Maximized;},"最小化恢复不会补拍过期倒计时");
        await CheckCancellation(()=>{Album.ToggleMulti();Album.EndMulti();},"进入多选取消倒计时");
        await CheckCancellation(()=>{_ =ReleaseShutterAsync();},"倒计时中再次点快门可以取消");
        var blocked=await ShutterCountdown.RunAsync(TimeSpan.Zero,_=>{},()=>false,()=>{shots++;return Task.CompletedTask;},CancellationToken.None);
        Check(!blocked&&shots==1,"相机或模式条件失效时禁止到期拍摄");
        using(var cycling=new CancellationTokenSource())
        {
            var starts=new List<double>();var ends=new List<double>();var elapsed=Stopwatch.StartNew();var active=0;var peak=0;
            try{await ShutterCountdown.RepeatAsync(TimeSpan.FromMilliseconds(90),_=>{},()=>true,async()=>
            {
                active++;peak=Math.Max(peak,active);starts.Add(elapsed.Elapsed.TotalMilliseconds);
                await Task.Delay(30);ends.Add(elapsed.Elapsed.TotalMilliseconds);active--;
                if(starts.Count==3)cycling.Cancel();return true;
            },cycling.Token);}catch(OperationCanceledException)when(cycling.IsCancellationRequested){}
            Check(starts.Count==3&&peak==1&&starts[1]-ends[0]>=80&&starts[2]-ends[1]>=80,"循环持续拍摄，每张保存完再等待间隔，捕获不重叠");
            await Task.Delay(120);Check(starts.Count==3,"停止后没有遗留的循环拍摄");
        }
        var failures=0;await ShutterCountdown.RepeatAsync(TimeSpan.FromMilliseconds(30),_=>{},()=>true,()=>{failures++;return Task.FromResult(false);},CancellationToken.None);
        Check(failures==1,"拍照失败时停止循环，避免反复失败与提示音堆积");
        using(var stopping=new CancellationTokenSource())
        {
            _countdown=stopping;_takingPhoto=true;UpdateShutter();
            try{Check(ShutterButton.IsEnabled,"保存过程中停止按钮仍可响应");}finally{_takingPhoto=false;_countdown=null;RefreshShutterPresentation();UpdateShutter();}
        }
        CaptureModeSlider.Value=0;CloseFlyouts();
        var root=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath))!,"capture-flow");Directory.CreateDirectory(root);
        var source=Path.Combine(root,"document"+Path.GetExtension(samplePath));File.Copy(samplePath,source,true);
        var sourceHash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(source)));
        var meta=await Task.Run(()=>Imaging.ImageLoader.LoadThumbnail(source));
        var page=new PageDocument("自动入队样本",source,new CanvasPage(meta.Width,meta.Height),meta.Thumbnail,root);
        Controls.ToolButton Preset(int index)=>PresetChoices.Children.OfType<Controls.ToolButton>().First(p=>int.Parse((string)p.Tag)==index);
        var previous=ScanTuning.Load();
        ScanJob? job=null;
        try
        {
            var config=Path.Combine(AppContext.BaseDirectory,"data","scan-tuning.json");
            Directory.CreateDirectory(Path.GetDirectoryName(config)!);
            File.WriteAllText(config,JsonSerializer.Serialize(new{previous.Options,AutoQueue=false}));
            Check(ScanTuning.Load().AutoQueue&&ScanTuning.Load().Options==previous.Options,"旧版关闭入队的配置迁移为所选预设自动处理，并保留原有参数");
            ChooseScanPreset(Preset(2),new RoutedEventArgs());
            Check(ScanTuning.Load().AutoQueue&&Equals(PresetButton.Content,"纯净作业"),"选择纯净作业同时打开拍后处理");
            Album.ToggleMulti();var tuning=ScanTuning.Load();AddCapturedPage(page,tuning.AutoQueue,tuning.Options);Album.EndMulti();
            Check(_scanJobs.TryGetValue(page,out job),"即使保存完成时处于多选，拍后仍会自动提交队列");
            ChooseScanPreset(Preset(-1),new RoutedEventArgs());
            Check(!ScanTuning.Load().AutoQueue&&Equals(PresetButton.Content,"不处理")&&job!.Options.Preset==ScanPreset.Clean,"不处理只影响后续拍照，不改变已有任务参数");
            await Wait(()=>job!.State is not ("等待处理" or "处理中"));
            Check(job!.State=="处理完成"&&job.Result?.Algorithm.StartsWith("docaligner-")==true,"队列实际调用新版DocAligner后端并发布处理图");
            Check(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(source)))==sourceHash,"处理后原图哈希保持不变");
            var raw=new PageDocument("不处理样本",source,new CanvasPage(meta.Width,meta.Height),meta.Thumbnail,root);tuning=ScanTuning.Load();AddCapturedPage(raw,tuning.AutoQueue,tuning.Options);
            Check(!_scanJobs.ContainsKey(raw),"不处理预设只保留原图，不进入后台队列");
            ActivatePage(raw,await Task.Run(()=>Imaging.ImageLoader.Load(source)));PhotoProcessPopup.IsOpen=true;RefreshInteraction();
            Check(!VersionAction.IsEnabled&&!ReprocessAction.IsEnabled&&CancelProcessAction.Visibility==Visibility.Collapsed,"未处理照片不会显示无效版本或取消操作");
            ChooseScanPreset(Preset(1),new RoutedEventArgs());
            await PreviewPageAsync(page);RefreshInteraction();
            Check(VersionAction.IsEnabled&&Equals(VersionAction.Content,"处理图")&&VersionAction.IsActive,"处理完成后默认打开处理图，原图入口仍可用");
            PhotoProcessPopup.IsOpen=true;await SetScanVersionAsync(true);
            Check(page.ShowProcessed&&VersionAction.IsActive&&PhotoProcessPopup.IsOpen,"查看处理图保留菜单并更新选中态");
            await SetScanVersionAsync(false);Check(!page.ShowProcessed&&OriginalVersionAction.IsActive,"原图入口明确返回原图");
            await PreviewPageAsync(raw);await SetScanVersionAsync(false);Reprocess(this,new RoutedEventArgs());RefreshInteraction();
            Check(CancelProcessAction.Visibility==Visibility.Visible&&ReprocessAction.Visibility==Visibility.Collapsed,"处理中只显示取消操作，避免重复提交");
            Check(raw.IsScanPending,"处理中相册显示贴边进度条");
            await Wait(()=>raw.ShowProcessed && !_switchingVersion);
            Check(VersionAction.IsActive && !raw.IsScanPending && !raw.IsScanProcessing,"当前页处理完成自动切到处理图并隐藏进度条");
            await SetScanVersionAsync(false);
            Check(OriginalVersionAction.IsActive,"自动切换后仍可手动返回原图");
            Reprocess(this,new RoutedEventArgs());
            CancelScan(this,new RoutedEventArgs());await Wait(()=>_scanJobs[raw].State is not ("等待处理" or "处理中"));
            Check(_scanJobs[raw].State.StartsWith("已取消"),"取消后台任务不会发布半成品");
        }
        finally{ScanTuning.Save(previous);RefreshPresetLabel();}
        File.WriteAllText(reportPath,JsonSerializer.Serialize(new{Passed=passed,Algorithm=job?.Result?.Algorithm,DetectionNote=job?.Result?.DetectionNote,ProcessingMs=job?.ProcessingMs,PeakProcessMiB=job?.PeakProcessMiB,SourceHash=sourceHash},new JsonSerializerOptions{WriteIndented=true}));
    }
    internal async Task CheckTimedCameraAsync(string reportPath)
    {
        var passed=new List<string>();
        void Check(bool condition,string name){if(!condition)throw new InvalidOperationException(name+": "+Status.Text);passed.Add(name);}
        async Task Ready()
        {var clock=Stopwatch.StartNew();while(!_camera.HasFreshFrame||_cameraBusy||_reconcilingCapture){if(clock.Elapsed.TotalSeconds>25)throw new TimeoutException("Waiting for physical camera");await Task.Delay(50);}}
        await Ready();var previous=ScanTuning.Load();var previousDelay=_delaySeconds;
        double timedSeconds=0,animationCpu=0;long animationMemory=0;
        try
        {
            ScanTuning.Save(new(ScanOptions.For(ScanPreset.Comfortable),true));RefreshPresetLabel();CaptureModeSlider.Value=0;
            var before=Pages.Count;await ReleaseShutterAsync();
            Check(Pages.Count==before+1&&_scanJobs.ContainsKey(Pages[^1])&&!_photoMode,"真实相机普通拍摄自动入队并保持实况");
            CaptureModeSlider.Value=1;_delaySeconds=3;RefreshShutterPresentation();before=Pages.Count;
            var clock=Stopwatch.StartNew();var pendingCycle=ReleaseShutterAsync();
            while(Pages.Count<before+2){if(clock.Elapsed.TotalSeconds>20)throw new TimeoutException("Interval capture did not continue");await Task.Delay(25);}
            Check(_countdown is not null&&ShutterButton.IsRunning,"实机连续拍两张后仍在运行，等待主动停止");
            await ReleaseShutterAsync();await pendingCycle;timedSeconds=clock.Elapsed.TotalSeconds;
            Check(timedSeconds>=6&&Pages.Count==before+2&&Pages.Skip(before).All(_scanJobs.ContainsKey)&&!_photoMode,"实机每3秒间隔持续拍摄并自动入队，停止后留在实况");
            await Task.Delay(300);Check(Pages.Count==before+2&&!ShutterButton.IsRunning,"实机停止后不再额外拍摄，停止状态及时清除");
            before=Pages.Count;var pending=ReleaseShutterAsync();await Task.Delay(160);await ReleaseShutterAsync();await pending;
            Check(Pages.Count==before&&_countdown is null,"真实倒计时中再次按快门取消，无新增照片");
            pending=ReleaseShutterAsync();await Task.Delay(160);WindowState=WindowState.Minimized;await pending;WindowState=WindowState.Maximized;await Ready();
            Check(Pages.Count==before&&_countdown is null,"真实倒计时最小化后取消，恢复采集不补拍");
            ScanTuning.Save(previous with {AutoQueue=false});RefreshPresetLabel();CaptureModeSlider.Value=0;before=Pages.Count;await ReleaseShutterAsync();
            Check(Pages.Count==before+1&&!_scanJobs.ContainsKey(Pages[^1]),"真实相机不处理只存原图，不入队");
            var settle=Stopwatch.StartNew();while(_scanJobs.Values.Any(j=>j.State is "等待处理" or "处理中")&&settle.Elapsed.TotalSeconds<25)await Task.Delay(50);
            CaptureModeSlider.Value=1;
            using var process=Process.GetCurrentProcess();var cpu=process.TotalProcessorTime;clock.Restart();await Task.Delay(4000);process.Refresh();
            animationCpu=(process.TotalProcessorTime-cpu).TotalSeconds/clock.Elapsed.TotalSeconds/Environment.ProcessorCount*100;
            animationMemory=process.PrivateMemorySize64;
            Check(_camera.HasFreshFrame&&_presenter?.Enabled==true,"延时光效开启时相机仍连续采集");
        }
        finally{CancelTimedShutter();_delaySeconds=previousDelay;CaptureModeSlider.Value=0;ScanTuning.Save(previous);RefreshPresetLabel();RefreshShutterPresentation();}
        File.WriteAllText(reportPath,JsonSerializer.Serialize(new{Passed=passed,Mode=_camera.Mode?.Label,TimedSeconds=timedSeconds,TimedAnimationAndLiveCpuPercentAllCores=animationCpu,SamplePrivateMiB=animationMemory/1048576d},new JsonSerializerOptions{WriteIndented=true}));
    }
}
