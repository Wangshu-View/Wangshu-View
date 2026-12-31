using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;
using Exhibit.App.Imaging;
using Exhibit.App.Pages;
using Exhibit.Core;
using Exhibit.Scanning.Experimental;
namespace Exhibit.App;
public partial class MainWindow
{
    internal async Task ProbeScanningAsync(string input,string report)
    {
        var root=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(report))!,"scan-ui-"+Guid.NewGuid().ToString("N")[..6]);Directory.CreateDirectory(root);
        var source=Path.Combine(root,"原始样本"+Path.GetExtension(input));File.Copy(input,source);
        var image=await Task.Run(()=>ImageLoader.Load(source));
        var page=new PageDocument("扫描测试",source,new CanvasPage(image.PixelWidth,image.PixelHeight),ImageLoader.CreateThumbnail(image),root);Pages.Add(page);
        ReturnLive(this,new System.Windows.RoutedEventArgs());
        for(var n=0;n<50&&!_camera.HasFreshFrame;n++)await Task.Delay(100);
        var gaps=new List<double>();var last=Stopwatch.GetTimestamp();
        var timer=new DispatcherTimer(DispatcherPriority.Input){Interval=TimeSpan.FromMilliseconds(16)};
        timer.Tick+=(_,_)=>{var now=Stopwatch.GetTimestamp();gaps.Add((now-last)*1000.0/Stopwatch.Frequency);last=now;};timer.Start();
        var started=Stopwatch.StartNew();var frames=_camera.Received;
        SubmitScan(page,ScanOptions.For(ScanPreset.Comfortable));
        while(_scanJobs[page].State is "等待处理" or "处理中"){if(started.Elapsed.TotalSeconds>30)throw new TimeoutException("Pipeline did not finish");await Task.Delay(20);}
        await Task.Delay(100);
        var first=_scanJobs[page];
        await PreviewPageAsync(page);ToggleScanVersion(this,new System.Windows.RoutedEventArgs());await Task.Delay(250);
        var switched=page.ShowProcessed&&_activePage==page;
        ToggleScanVersion(this,new System.Windows.RoutedEventArgs());await Task.Delay(250);var original=!page.ShowProcessed;
        ReturnLive(this,new System.Windows.RoutedEventArgs());
        SubmitScan(page,ScanOptions.For(ScanPreset.Pencil));
        while(_scanJobs[page].State is "等待处理" or "处理中"){if(started.Elapsed.TotalSeconds>30)throw new TimeoutException();await Task.Delay(20);}
        await Task.Delay(100);timer.Stop();
        var burstPages=Pages.Count;var burstClock=Stopwatch.StartNew();
        CaptureModeSlider.Value=0;
        Scanning.ScanTuning.Save(new(ScanOptions.For(ScanPreset.Comfortable),true));RefreshPresetLabel();
        for(var n=0;n<100&&(_cameraBusy||!_camera.HasFreshFrame);n++)await Task.Delay(100);
        var scanShutter=ShutterButton.IsEnabled;
        if(_camera.HasFreshFrame){await TakePhotoAsync();await TakePhotoAsync();}
        var result=new{FirstState=first.State,SecondState=_scanJobs[page].State,OriginalSwitch=original,ProcessedSwitch=switched,Versions=Scanning.ScanQueue.Versions(root,source).Length,UiTicks=gaps.Count,UiGapMaxMs=gaps.DefaultIfEmpty().Max(),UiGapP95Ms=gaps.Order().ElementAtOrDefault((int)(gaps.Count*.95)),CaptureFramesDuring=_camera.Received-frames,TotalMs=started.Elapsed.TotalMilliseconds,FirstProcessingMs=first.ProcessingMs,FirstProcessPrivatePeakMiB=first.PeakProcessMiB,ScanShutterEnabled=scanShutter,ScanBurstAdded=Pages.Count-burstPages,BurstRemainsLive=!_photoMode,BurstCaptureMs=burstClock.Elapsed.TotalMilliseconds};
        File.WriteAllText(report,JsonSerializer.Serialize(result,new JsonSerializerOptions{WriteIndented=true}));
    }
}
