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
    internal async Task CheckScanIsolationUiAsync(string reportPath,string source)
    {
        var passed=new List<string>();var gaps=new List<double>();var last=Stopwatch.GetTimestamp();
        void Check(bool value,string name){if(!value)throw new InvalidOperationException(name);passed.Add(name);}
        var timer=new DispatcherTimer(DispatcherPriority.Input){Interval=TimeSpan.FromMilliseconds(16)};
        timer.Tick+=(_,_)=>{var now=Stopwatch.GetTimestamp();gaps.Add(Stopwatch.GetElapsedTime(last,now).TotalMilliseconds);last=now;};timer.Start();
        var root=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath))!,"fault-ui-pages");Directory.CreateDirectory(root);
        var path=Path.Combine(root,"paper.png");File.Copy(source,path,true);var hash=Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        var meta=await Task.Run(()=>ImageLoader.LoadThumbnail(path));
        PageDocument Add(string name)
        {
            var page=new PageDocument(name,path,new CanvasPage(meta.Width,meta.Height),meta.Thumbnail,root);
            AddCapturedPage(page,true,ScanOptions.For(ScanPreset.OriginalColor));return page;
        }
        var killed=false;
        _scans.ObserveWorkerStages(job=>
        {
            if(!killed&&job.LastStage=="detect-model-inference")
            {killed=true;using var process=Process.GetProcessById(job.WorkerProcessId!.Value);process.Kill(true);}
        });
        try
        {
            ReturnLive(this,new RoutedEventArgs());var first=Add("首张处理故障");var second=Add("故障后的下一张");
            var interactions=0;var watch=Stopwatch.StartNew();
            while(new[]{_scanJobs[first],_scanJobs[second]}.Any(j=>j.State is "等待处理" or "处理中"))
            {
                if(watch.Elapsed.TotalSeconds>30)throw new TimeoutException();
                ShowMenu(this,new RoutedEventArgs());CloseFlyouts();Surface.Zoom(1.001);interactions++;await Task.Delay(30);
            }
            await Task.Delay(50);
            Check(killed,"真实窗口中主动终止正在推理的算法进程");
            Check(IsVisible&&!_closingCamera&&interactions>2&&gaps.Count>2,"主窗口存活且菜单和画布持续响应");
            Check(!_photoMode&&Pages.Contains(first)&&Pages.Contains(second),"算法故障不切走实况或移除原图");
            Check(_scanJobs[first].Result?.Algorithm.Contains("worker-recovery")==true,"首张自动改用传统检测并完成");
            Check(_scanJobs[second].Result is not null,"下一张继续排队完成");
            Check(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))==hash,"原图哈希保持不变");
            await PreviewPageAsync(second);await SetScanVersionAsync(true);
            Check(second.ShowProcessed&&_activeBitmap is not null,"故障恢复后相册可查看完整处理版");
            await SetScanVersionAsync(false);Check(!second.ShowProcessed,"恢复后仍可返回原图");
        }
        finally{_scans.ObserveWorkerStages(null);timer.Stop();}
        gaps.Sort();File.WriteAllText(reportPath,JsonSerializer.Serialize(new{Passed=passed,UiTicks=gaps.Count,
            UiGapP95Ms=gaps.ElementAtOrDefault((int)(gaps.Count*.95)),UiGapMaxMs=gaps.DefaultIfEmpty().Max()},new JsonSerializerOptions{WriteIndented=true}));
    }
}
