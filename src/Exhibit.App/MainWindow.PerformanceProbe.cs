using System.Buffers;
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Exhibit.App.Capture;
using Exhibit.App.Imaging;
using Exhibit.App.Pages;
using Exhibit.Core;

namespace Exhibit.App;
public partial class MainWindow
{
    // Deterministic, synthetic load. No camera, microphone or user photographs.
    internal async Task RunPerformanceProbeAsync(string reportPath)
    {
        var root=Path.GetDirectoryName(Path.GetFullPath(reportPath))!;Directory.CreateDirectory(root);
        var input=Path.Combine(root,"synthetic-4k.png");
        if(!File.Exists(input))await Task.Run(()=>
        {
            const int w=3840,h=2160;var pixels=new byte[w*h*4];
            for(var y=0;y<h;y++)for(var x=0;x<w;x++){var i=(y*w+x)*4;pixels[i]=(byte)(x%251);pixels[i+1]=(byte)(y%251);pixels[i+2]=(byte)((x+y)%251);pixels[i+3]=255;}
            var bitmap=BitmapSource.Create(w,h,96,96,PixelFormats.Bgra32,null,pixels,w*4);bitmap.Freeze();
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using var file=File.Create(input);encoder.Save(file);
        });
        using var process=Process.GetCurrentProcess();
        var report=new Dictionary<string,object?>{["RenderTier"]=RenderCapability.Tier>>16,["LogicalProcessors"]=Environment.ProcessorCount};
        async Task<object> Measure(Func<Task> action)
        {
            process.Refresh();var startPrivate=process.PrivateMemorySize64;long peak=startPrivate;
            var cpu=process.TotalProcessorTime;var allocation=GC.GetTotalAllocatedBytes();var elapsed=Stopwatch.StartNew();
            var gaps=new List<double>();var last=Stopwatch.GetTimestamp();
            var heartbeat=new DispatcherTimer(DispatcherPriority.Input){Interval=TimeSpan.FromMilliseconds(16)};
            heartbeat.Tick+=(_,_)=>{var now=Stopwatch.GetTimestamp();gaps.Add(Stopwatch.GetElapsedTime(last,now).TotalMilliseconds);last=now;};heartbeat.Start();
            using var stop=new CancellationTokenSource();
            var sample=Task.Run(async()=>{try{while(true){process.Refresh();peak=Math.Max(peak,process.PrivateMemorySize64);await Task.Delay(20,stop.Token);}}catch(OperationCanceledException){}});
            try{await action();await Task.Delay(200);}finally{heartbeat.Stop();stop.Cancel();await sample;}
            elapsed.Stop();process.Refresh();gaps.Sort();
            return new {Seconds=elapsed.Elapsed.TotalSeconds,CpuPercent=(process.TotalProcessorTime-cpu).TotalSeconds/elapsed.Elapsed.TotalSeconds/Environment.ProcessorCount*100,
                StartPrivateMiB=startPrivate/1048576.0,PeakPrivateMiB=peak/1048576.0,EndPrivateMiB=process.PrivateMemorySize64/1048576.0,
                AllocatedMiB=(GC.GetTotalAllocatedBytes()-allocation)/1048576.0,InputHeartbeatP95Ms=gaps.Count==0?0:gaps[(int)((gaps.Count-1)*.95)],InputHeartbeatMaxMs=gaps.Count==0?0:gaps[^1]};
        }
        var thumbnail=await Task.Run(()=>ImageLoader.LoadThumbnail(input));
        var pages=Enumerable.Range(0,24).Select(n=>new PageDocument("压力图"+n,input,new CanvasPage(3840,2160),thumbnail.Thumbnail,root)).ToArray();
        foreach(var page in pages)Pages.Add(page);
        ImageLoader.PeakLoads=ImageLoader.CompletedLoads=0;
        report["RapidPhotoSelection"]=await Measure(async()=>{await Task.WhenAll(pages.Select(PreviewPageAsync));});
        report["PeakConcurrentDecodes"]=ImageLoader.PeakLoads;report["CompletedDecodes"]=ImageLoader.CompletedLoads;
        report["LastSelectedPageWon"]=_activePage==pages[^1];
        ReturnLive(this,new RoutedEventArgs());
        await Task.Delay(300);
        report["Video4k30Synthetic"]=await Measure(async()=>
        {
            await Task.Run(async()=>{for(var n=0;n<180;n++){var bytes=ArrayPool<byte>.Shared.Rent(3840*2160*4);bytes[0]=(byte)n;using var frame=new CameraFrame(bytes,3840,2160,_camera.Session);_camera.PublishDiagnosticFrame(frame);await Task.Delay(33);}});
        });
        report["Presented"]=_presenter?.Presented;
        ActivatePage(_demoPage,null);Pages.Clear();
        for(var n=0;n<1000;n++)Pages.Add(new PageDocument(n.ToString(),null,new CanvasPage(2,2),thumbnail.Thumbnail));
        var notifications=0;System.ComponentModel.PropertyChangedEventHandler handler=(_,_)=>notifications++;
        Album.PropertyChanged+=handler;Album.ToggleMulti();
        report["AlbumSelectAll1000"]=await Measure(()=>{Album.ToggleAll();return Task.CompletedTask;});
        Album.PropertyChanged-=handler;report["AlbumNotifications"]=notifications;
        Album.EndMulti();
        await File.WriteAllTextAsync(reportPath,JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
    }
}
