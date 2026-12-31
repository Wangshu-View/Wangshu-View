using System.Windows;
using Exhibit.App.Pages;
using Exhibit.App.Scanning;
using Exhibit.App.Capture;
namespace Exhibit.App;
public partial class MainWindow
{
    private readonly ScanQueue _scans=new();
    private readonly Dictionary<PageDocument,ScanJob> _scanJobs=new();
    private void ShowPhotoProcessing(object sender,RoutedEventArgs e)
    {
        RefreshPhotoProcessingStatus();
        RefreshInteraction();
        ToggleFlyout(PhotoProcessPopup);
    }
    private void RefreshPhotoProcessingStatus()
    {
        if(PhotoProcessStatus is null)return;
        var page=_activePage;var available=!Album.IsMulti&&!Album.IsBusy;
        ScanJob? job=null;if(page is not null)_scanJobs.TryGetValue(page,out job);
        var pending=job?.State is "等待处理" or "处理中";
        var canProcess=_processingEnabled;
        var ready=page?.ProcessedPath is not null;
        OriginalVersionAction.IsActive=page is not null&&!page.ShowProcessed;
        VersionAction.IsActive=page?.ShowProcessed==true;
        OriginalVersionAction.IsEnabled=available&&!_switchingVersion&&page?.SourcePath is not null;
        VersionAction.IsEnabled=available&&!_switchingVersion&&ready;
        ReprocessAction.Visibility=pending?Visibility.Collapsed:Visibility.Visible;
        ReprocessAction.IsEnabled=available&&canProcess&&page?.SourcePath is not null;
        ReprocessAction.Content=job?.State.StartsWith("处理失败")==true||job?.State.StartsWith("已取消")==true?"重试处理":ready?"重新处理":"开始处理";
        ReprocessAction.ToolTip=canProcess?"使用上方预设处理这张照片":"先选择一个处理预设";
        CancelProcessAction.Visibility=pending?Visibility.Visible:Visibility.Collapsed;
        CancelProcessAction.IsEnabled=available&&pending&&job?.Cancellation.IsCancellationRequested!=true;
        CancelProcessAction.Content=job?.Cancellation.IsCancellationRequested==true?"正在取消…":"取消处理";
        PhotoPresetButton.IsEnabled=available;
        PhotoProcessButton.Content=pending?"处理中":"处理";PhotoProcessButton.Icon=pending?"Timer":"Adjust";
        PhotoStateIcon.Kind=pending?"Timer":ready?"Check":"Image";
        var extra=job?.Result?.PaperLight;
        var completed=extra?.Applied==true?"光照已增强":extra is not null?"已使用常规纯净":"处理完成";
        completed+=job?.Result?.Algorithm.Contains("uncropped")==true?" · 保留整幅":" · 原图保留";
        PhotoProcessStatus.Text=page is null?"请选择照片":pending?job!.State:job?.State.StartsWith("处理失败")==true?"处理失败 · 可重试":job?.State.StartsWith("已取消")==true?"已取消 · 原图保留":ready?completed:"原图 · 尚未处理";
        PhotoProcessStatus.ToolTip=(job?.State??PhotoProcessStatus.Text)+(job?.RecoveryNote is { } recovery?"\n"+recovery:"")+(extra is {Applied:false}?"\n额外光照增强暂不可用，本张已采用常规纯净效果。":"");
        var waiting=_scanJobs.Values.Count(j=>j.State=="等待处理");var running=_scanJobs.Values.Count(j=>j.State=="处理中");
        PhotoQueueStatus.Text=$"队列 · {waiting} 等待 / {running} 处理中";
        PhotoQueueStatus.Visibility=waiting+running>0?Visibility.Visible:Visibility.Collapsed;
    }

    private void InitializeScanning()
    {
        Pages.CollectionChanged+=(_,e)=>
        {
            var removed=e.Action==System.Collections.Specialized.NotifyCollectionChangedAction.Reset
                ?_scanJobs.Keys.ToArray():e.OldItems?.Cast<PageDocument>().ToArray()??[];
            foreach(var page in removed)if(_scanJobs.Remove(page,out var job))
            { if(job.State is "等待处理" or "处理中")job.Cancellation.Cancel(); }
        };
        _scans.Changed+=job=>{if(_closingCamera||Dispatcher.HasShutdownStarted)return;Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,async ()=>{if(_closingCamera)return;var page=_scanJobs.FirstOrDefault(pair=>pair.Value==job).Key;if(page is null)return;
            var completed=job.State=="处理完成" && job.Result is not null && page.ProcessedPath!=job.Result.Output;
            page.ScanState=job.State;if(completed){page.ProcessedPath=job.Result!.Output;page.ProcessedPage=null;
                if(_activePage!=page)page.ShowProcessed=true;
            }ScanStatus.Text=$"{_scanJobs.Values.Count(j=>j.State=="等待处理")} 等待 · {_scanJobs.Values.Count(j=>j.State=="处理中")} 处理中";ScanQueueSummary.Visibility=_scanJobs.Values.Any(j=>j.State is "等待处理" or "处理中")||job.State.StartsWith("处理失败")?Visibility.Visible:Visibility.Collapsed;ScanStatus.ToolTip=$"处理期间进程私有内存采样峰值 {job.PeakProcessMiB:0.0}MiB（非算法独占）";RefreshPhotoProcessingStatus();RefreshInteraction();
            if(completed && _photoMode && _activePage==page && _requestedPage is null)
                await SetScanVersionAsync(true);
        });};
    }
    private void SubmitScan(PageDocument page, Exhibit.Scanning.Experimental.ScanOptions options,bool captured=false)
    {
        if(!captured&&(Album.IsMulti||Album.IsBusy))return;
        if(page.SourcePath is null){Status.Text="示例页不能扫描，请拍照或导入图片";return;}
        if(_scanJobs.TryGetValue(page,out var old)&&old.State is "等待处理" or "处理中"){Status.Text="这张照片已在队列中";return;}
        var job=new ScanJob(page.SourcePath,page.ScanRoot,options);_scanJobs[page]=job;
        if(!_scans.TrySubmit(job)){_scanJobs.Remove(page);page.ScanState="队列已满，原图保留，可稍后重试";Status.Text=page.ScanState;}else page.ScanState="等待处理";
        RefreshInteraction();
    }
    private void Reprocess(object sender,RoutedEventArgs e)
    {
        var tuning=ScanTuning.Load();
        if(!tuning.AutoQueue){Status.Text="先选择一个处理预设";return;}
        if(_activePage is not null)SubmitScan(_activePage,tuning.Options);else Status.Text="先打开要处理的照片";
    }
    private async void ShowOriginalVersion(object sender,RoutedEventArgs e)
    { if(_activePage?.ShowProcessed==true)await SetScanVersionAsync(false); }
    private async void ShowProcessedVersion(object sender,RoutedEventArgs e)
    { if(_activePage is {ShowProcessed:false,ProcessedPath:not null})await SetScanVersionAsync(true); }
    private async void ToggleScanVersion(object sender,RoutedEventArgs e) => await SetScanVersionAsync(_activePage?.ShowProcessed!=true);
    private async Task SetScanVersionAsync(bool showProcessed)
    {
        var page=_activePage;
        if(page?.SourcePath is null || Album.IsMulti || Album.IsBusy || _switchingVersion)return;
        var request=++_loadVersion;
        _switchingVersion=true;RefreshInteraction();
        try
        {
            _requestedPage=null;
            var loaded=await _imageRequests.RunAsync(ct=>
            {
                var latest=ScanQueue.Versions(page.ScanRoot,page.SourcePath).LastOrDefault();
                if(showProcessed && latest is null)throw new InvalidOperationException("尚无处理版，请先扫描");
                if(showProcessed)
                {
                    using var source=System.IO.File.OpenRead(page.SourcePath);
                    if(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(source))!=latest!.SourceHash)
                        throw new InvalidOperationException("原图已改变，请重新处理");
                }
                ct.ThrowIfCancellationRequested();
                var path=showProcessed?latest!.Output:page.SourcePath;
                return (Bitmap:Imaging.ImageLoader.Load(path),Path:latest?.Output);
            });
            if(request!=_loadVersion || _activePage!=page || Album.IsMulti || !Pages.Contains(page))return;
            page.ProcessedPath=loaded.Path; page.ShowProcessed=showProcessed;
            ActivatePage(page,loaded.Bitmap,playFeedback:false); RefreshPhotoProcessingStatus();
        }
        catch(OperationCanceledException) { }
        catch(Exception error)when(ImageError(error)){if(request==_loadVersion)Status.Text="切换未完成，已保留当前画面："+error.Message;}
        finally{_switchingVersion=false;RefreshInteraction();}
    }
    private void CancelScan(object sender,RoutedEventArgs e){if(_activePage is not null && _scanJobs.TryGetValue(_activePage,out var job)){job.Cancellation.Cancel();_activePage.ScanState="正在取消…";RefreshPhotoProcessingStatus();RefreshInteraction();}}
}
