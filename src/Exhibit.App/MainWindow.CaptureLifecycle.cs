using System.Windows;
namespace Exhibit.App;
public partial class MainWindow
{
    private bool _cameraInitialized, _reconcilingCapture, _captureDemandDirty;
    private CancellationTokenSource? _connectionCancellation;
    private bool CaptureWanted => !_photoMode && WindowState!=WindowState.Minimized && !_closingCamera;
    private void UpdateCaptureDemand()
    {
        if(!CaptureWanted)CancelTimedShutter();
        RefreshShutterPresentation();
        if(_presenter is not null)_presenter.Enabled=CaptureWanted;
        if(!CaptureWanted)_connectionCancellation?.Cancel();
        if(!_cameraInitialized||_closingCamera)return;
        _captureDemandDirty=true;
        if(!_reconcilingCapture)_=ReconcileCaptureAsync();
    }
    private async Task ReconcileCaptureAsync()
    {
        _reconcilingCapture=true;
        try
        {
            while(_captureDemandDirty&&!_closingCamera)
            {
                _captureDemandDirty=false;
                if(!CaptureWanted)
                {
                    await _camera.StopAsync();
                    _presenter?.Clear();
                    SetCameraInfo("已暂停采集 · 返回可见实况后恢复。");
                    if(!_photoMode)Surface.ShowLivePreview(_livePage);
                }
                else
                {
                    // A driver connection cancelled by a quick minimize/restore must
                    // unwind before reopening. Do not accumulate reconnect commands.
                    while(_cameraBusy&&!_closingCamera)await Task.Delay(25);
                    if(_closingCamera)return;
                    if(!CaptureWanted){_captureDemandDirty=true;continue;}
                    if(_presenter is not null)_presenter.Enabled=true;
                    if(!_camera.HasFreshFrame){_retryCount=0;await ConnectCameraAsync();}
                }
                if(CaptureWanted && _presenter?.Enabled==false)_captureDemandDirty=true;
            }
        }
        catch(OperationCanceledException)when(_closingCamera) { }
        catch(Exception error){LogCamera(new{CaptureLifecycleError=error.Message});}
        finally{_reconcilingCapture=false;}
    }
}
