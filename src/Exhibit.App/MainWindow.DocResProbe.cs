using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Exhibit.App.Imaging;
using Exhibit.App.Pages;
using Exhibit.App.Scanning;
using Exhibit.Core;
using Exhibit.Scanning.Experimental;
namespace Exhibit.App;
public partial class MainWindow
{
    private static async Task WaitDocResAsync(Func<bool> done)
    {var watch=Stopwatch.StartNew();while(!done()){if(watch.Elapsed.TotalSeconds>60)throw new TimeoutException("DocRes integration check timed out");await Task.Delay(25);}}
    internal async Task CheckDocResUiAsync(string reportPath,string english,string math)
    {
        await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
        var root=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath))!,"ui-paper-light");Directory.CreateDirectory(root);
        var passed=new List<string>();var measurements=new List<object>();var gaps=new List<double>();var last=Stopwatch.GetTimestamp();
        void Check(bool condition,string name){if(!condition)throw new InvalidOperationException(name);passed.Add(name);}
        var heartbeat=new DispatcherTimer(DispatcherPriority.Input){Interval=TimeSpan.FromMilliseconds(16)};
        heartbeat.Tick+=(_,_)=>{var now=Stopwatch.GetTimestamp();gaps.Add(Stopwatch.GetElapsedTime(last,now).TotalMilliseconds);last=now;};heartbeat.Start();
        var previous=ScanTuning.Load();PageDocument? first=null;
        try
        {
            var index=0;
            foreach(var source in new[]{english,math})
            {
                ReturnLive(this,new RoutedEventArgs());var copied=Path.Combine(root,$"sample-{++index}.jpg");File.Copy(source,copied,true);
                var hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(copied)));var meta=await Task.Run(()=>ImageLoader.LoadThumbnail(copied));
                var page=new PageDocument("光照增强检查"+index,copied,new CanvasPage(meta.Width,meta.Height),meta.Thumbnail,root);first??=page;
                var options=ScanOptions.For(ScanPreset.Clean) with {DocResPaperLight=true};ScanTuning.Save(new(options,true));RefreshPresetLabel();
                AddCapturedPage(page,true,options);var job=_scanJobs[page];
                ScanTuning.Save(new(options with {DocResPaperLight=false},true));RefreshPresetLabel();
                var watch=Stopwatch.StartNew();var interactions=0;
                while(job.State is "等待处理" or "处理中")
                {
                    if(watch.Elapsed.TotalSeconds>60)throw new TimeoutException();
                    ShowMenu(this,new RoutedEventArgs());CloseFlyouts();Surface.Zoom(1.001);interactions++;await Task.Delay(100);
                }
                await Task.Delay(30);
                Check(job.State=="处理完成"&&job.Result?.PaperLight?.Applied==true,"样本"+index+"：应用后台队列实际完成DocRes光照增强");
                Check(!_photoMode&&_activePage is null&&interactions>1,"样本"+index+"：处理期间界面可交互且保持实况");
                Check(job.Options.DocResPaperLight&&!ScanTuning.Load().Options.DocResPaperLight,"样本"+index+"：提交后关闭开关不改变已有任务");
                await PreviewPageAsync(page);PhotoProcessPopup.IsOpen=true;await SetScanVersionAsync(true);
                Check(page.ShowProcessed&&_activeBitmap?.PixelWidth==job.Result!.OutputWidth&&_activeBitmap.PixelHeight==job.Result.OutputHeight,"样本"+index+"：相册可切换到完整尺寸处理图");
                Check(PhotoProcessStatus.Text.Contains("光照"),"样本"+index+"：处理菜单说明已应用光照增强");
                await SetScanVersionAsync(false);
                Check(!page.ShowProcessed&&Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(copied)))==hash,"样本"+index+"：可返回原图且源文件未变");
                measurements.Add(new{Sample=index,job.ProcessingMs,job.PeakProcessMiB,job.PaperLight,SourceHash=hash,OutputWidth=job.Result!.OutputWidth,OutputHeight=job.Result.OutputHeight});
            }
            await PreviewPageAsync(first!);var oldOutput=first!.ProcessedPath;var count=ScanQueue.Versions(root,first.SourcePath!).Length;
            SubmitScan(first,ScanOptions.For(ScanPreset.Clean) with {DocResPaperLight=true});CancelScan(this,new RoutedEventArgs());
            var cancelled=_scanJobs[first];await WaitDocResAsync(()=>cancelled.State is not ("等待处理" or "处理中"));
            Check(cancelled.State.StartsWith("已取消")&&first.ProcessedPath==oldOutput&&ScanQueue.Versions(root,first.SourcePath!).Length==count,"取消新任务保留此前处理版，不发布半成品");
            using var missing=new DocResPaperLight(Path.Combine(root,"absent-model.onnx"));await using var fallbackQueue=new ScanQueue(missing);
            var fallback=new ScanJob(first.SourcePath!,root,ScanOptions.For(ScanPreset.Clean) with {DocResPaperLight=true});fallbackQueue.TrySubmit(fallback);
            await WaitDocResAsync(()=>fallback.State is not ("等待处理" or "处理中"));
            Check(fallback.State=="处理完成"&&fallback.PaperLight is {Applied:false},"模型缺失时应用队列仍发布常规纯净处理图");
            _scanJobs[first]=fallback;first.ProcessedPath=fallback.Result!.Output;RefreshPhotoProcessingStatus();
            Check(PhotoProcessStatus.Text.Contains("常规纯净"),"菜单如实标明光照回退");
        }
        finally{heartbeat.Stop();ScanTuning.Save(previous);RefreshPresetLabel();}
        gaps.Sort();File.WriteAllText(reportPath,JsonSerializer.Serialize(new{Passed=passed,Samples=measurements,UiTicks=gaps.Count,UiGapP95Ms=gaps.ElementAtOrDefault((int)(gaps.Count*.95)),UiGapMaxMs=gaps.DefaultIfEmpty().Max()},new JsonSerializerOptions{WriteIndented=true}));
    }
    internal async Task CheckDocResLiveAsync(string reportPath,string english)
    {
        await WaitDocResAsync(()=>_camera.HasFreshFrame&&!_cameraBusy&&!_reconcilingCapture);
        var previous=ScanTuning.Load();var delay=_delaySeconds;var passed=new List<string>();
        void Check(bool condition,string name){if(!condition)throw new InvalidOperationException(name);passed.Add(name);}
        var root=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath))!,"live-paper-light");Directory.CreateDirectory(root);
        var source=Path.Combine(root,"english.jpg");File.Copy(english,source,true);var meta=await Task.Run(()=>ImageLoader.LoadThumbnail(source));
        var known=new List<PageDocument>();var start=Stopwatch.StartNew();var frames=_camera.Received;
        try
        {
            var options=ScanOptions.For(ScanPreset.Clean) with {DocResPaperLight=true};ScanTuning.Save(new(options,true));RefreshPresetLabel();
            for(var i=0;i<3;i++){var page=new PageDocument("后台增强样本"+i,source,new CanvasPage(meta.Width,meta.Height),meta.Thumbnail,root);known.Add(page);AddCapturedPage(page,true,options);}
            CaptureModeSlider.Value=1;_delaySeconds=3;RefreshShutterPresentation();var before=Pages.Count;
            var cycling=ReleaseShutterAsync();await WaitDocResAsync(()=>Pages.Count>=before+2||_countdown is null);
            await ReleaseShutterAsync();await cycling;
            Check(Pages.Count==before+2&&!_photoMode,"DocRes任务并行时真实相机仍可持续间隔拍两张");
            Check(_camera.HasFreshFrame&&_camera.Received>frames+10,"后台增强期间真实采集帧持续到达");
            await WaitDocResAsync(()=>known.All(p=>_scanJobs[p].State is not ("等待处理" or "处理中")));
            Check(known.All(p=>_scanJobs[p].Result?.PaperLight?.Applied==true),"同时排队的三个DocRes样本均完成");
        }
        finally{CancelTimedShutter();foreach(var job in _scanJobs.Values.Where(j=>j.State is "等待处理" or "处理中"))job.Cancellation.Cancel();_delaySeconds=delay;CaptureModeSlider.Value=0;ScanTuning.Save(previous);RefreshPresetLabel();RefreshShutterPresentation();}
        File.WriteAllText(reportPath,JsonSerializer.Serialize(new{Passed=passed,Seconds=start.Elapsed.TotalSeconds,CaptureFrames=_camera.Received-frames,Mode=_camera.Mode?.Label,Jobs=known.Select(p=>new{_scanJobs[p].State,_scanJobs[p].ProcessingMs,_scanJobs[p].PeakProcessMiB,_scanJobs[p].PaperLight})},new JsonSerializerOptions{WriteIndented=true}));
    }
}
