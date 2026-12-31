using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Security.Authorization.AppCapabilityAccess;
using Exhibit.App.Capture;
using Exhibit.App.Pages;
using Exhibit.App.Imaging;
using Exhibit.Core;
using Exhibit.App.Audio;
using Exhibit.App.Diagnostics;
using CaptureMode = Exhibit.Core.CaptureMode;
namespace Exhibit.App;
public partial class MainWindow
{
    private readonly CameraService _camera = new();
    private CameraPresenter? _presenter;
    private readonly DispatcherTimer _cameraTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private bool _cameraBusy, _takingPhoto, _closingCamera, _cameraClosed;
    private string? _connectedDevice;
    private long _nextRetry;
    private string? _photoNotice;
    private long _photoNoticeUntil;
    private int _retryCount;
    private (string Message, bool Denied, bool NeedsConsent)? _connectionFailure;
    private bool _askingCameraPermission;
    private CameraPreference _cameraPreference = CameraPreferences.Load() ?? new("", null);
    private readonly List<CameraPanel> _cameraPanels = new();
    private IReadOnlyList<CameraDevice> _availableDevices = Array.Empty<CameraDevice>();
    private IReadOnlyList<CameraAdjustment> _adjustments = Array.Empty<CameraAdjustment>();
    private Task? _refreshDevicesTask;
    private readonly SemaphoreSlim _parameterGate = new(1, 1);
    private readonly CancellationTokenSource _cameraLifetime = new();
    private Diagnostics.PerformanceJournal? _performanceJournal;
    private bool _reconnectRequested;
    private CameraDevice? _requestedCamera;
    private CaptureMode? _requestedCameraMode;
    private long _startupConnectionStarted;
    private bool _startupPreviewRecorded;
    private int PreviewRotation(int width,int height) => CameraOrientation.Effective(_cameraPreference,width,height);
    private void InitializeCameraUi()
    {
        _presenter = new(_camera, Dispatcher);
        _presenter.Updated += (bitmap, changed) =>
        {
            _retryCount = 0;
            if (_photoMode) return;
            var rotation = PreviewRotation(bitmap.PixelWidth,bitmap.PixelHeight);
            _focusCalibrationWindow?.UpdatePreview(bitmap, rotation);
            var width = rotation is 90 or 270 ? bitmap.PixelHeight : bitmap.PixelWidth;
            var height = rotation is 90 or 270 ? bitmap.PixelWidth : bitmap.PixelHeight;
            if (changed || _livePage.PixelWidth != width || _livePage.PixelHeight != height)
            { _livePage = new CanvasPage(width,height); Surface.ShowPage(_livePage, bitmap); }
            Surface.SetImageRotation(rotation); Surface.UpdateLiveFrame(bitmap); UpdateShutter();
            if (StartupTimingJournal.Enabled && !_startupPreviewRecorded && _startupConnectionStarted != 0)
            {
                _startupPreviewRecorded = true;
                StartupTimingJournal.Record("摄像头首帧交付界面", _startupConnectionStarted, $"{bitmap.PixelWidth}×{bitmap.PixelHeight}");
            }
        };
        _camera.Failed += message => Dispatcher.BeginInvoke(() => { CancelTimedShutter();Status.Text = message; SetCameraInfo(message); ShutterButton.IsEnabled = false; LogCamera(new { Error = message }); });
        InitializeFocusStatusUi();
        AttachCameraPanel(CameraOptions);
        StateChanged+=(_,_)=>UpdateCaptureDemand();
        _cameraTimer.Tick += async (_, _) => await CameraTickAsync();
        Closing += async (_, e) =>
        {
            if (_cameraClosed) return;
            e.Cancel = true;
            if (_closingCamera) return;
            foreach(var panel in _cameraPanels)panel.FlushParameters();
            _closingCamera = true;_focusCalibrationWindow?.Close();CancelTimedShutter();RefreshShutterPresentation(); ++_loadVersion; _imageRequests.Cancel(); _cameraLifetime.Cancel(); _cameraTimer.Stop(); _performanceJournal?.Dispose(); _presenter.Dispose();
            RefreshAnnotationButtons();
            while (_takingPhoto) await Task.Delay(50);
            try
            {
                await _parameterGate.WaitAsync();_parameterGate.Release();
                await CameraPreferences.SaveAsync(_cameraPreference);
                Surface.CancelAnnotationInput(); await _annotationStore.FlushAsync();
                await _camera.DisposeAsync(); await _scans.DisposeAsync();
            }
            catch (Exception error) { LogCamera(new { Shutdown = error.Message }); }
            // Disposal can complete synchronously when no camera opened. Defer the
            // second Close until WPF has left the current Closing event.
            _cameraClosed = true; _ = Dispatcher.BeginInvoke(new Action(Close));
        };
    }
    internal async Task InitializeCameraAsync()
    {
        _performanceJournal=new(Dispatcher,()=>new { PhotoMode=_photoMode,Minimized=WindowState==WindowState.Minimized,CaptureWanted,
            _camera.Received,_camera.Acquired,_camera.BackpressureDropped,_camera.Dropped,_camera.CopyMilliseconds,Mode=_camera.Mode?.Label,Presented=_presenter?.Presented,
            BusySkipped=_presenter?.BusySkipped,UploadMs=_presenter?.UploadMilliseconds,Pages=Pages.Count,
            ImageDecodes=Imaging.ImageLoader.ActiveLoads,RenderTier=System.Windows.Media.RenderCapability.Tier>>16 });
        await RefreshCamerasAsync();
        _cameraInitialized=true;
        UpdateCaptureDemand();
        if (_closingCamera) return;
        _cameraTimer.Start();
        // Restore saved captures lazily at thumbnail resolution, not as full-size bitmaps.
        try
        {
            if (!Directory.Exists(CaptureStore.Folder)) return;
            var scope = AlbumStartupSettings.Load();
            var paths = await Task.Run(() => CaptureHistory.RecentPaths(CaptureStore.Folder, 200, scope));
            foreach (var path in paths)
            {
                var meta = await Task.Run(() => ImageLoader.LoadThumbnail(path));
                if (_closingCamera) return;
                Pages.Add(new PageDocument(Path.GetFileName(path), path, new CanvasPage(meta.Width, meta.Height), meta.Thumbnail));
            }
        }
        catch (Exception e) when (ImageError(e)) { Status.Text = "部分历史照片无法读取，可通过导入重新打开。"; LogCamera(new { Restore = e.Message }); }
    }
    internal void AttachCameraPanel(CameraPanel panel)
    {
        if(_cameraPanels.Contains(panel))return;
        _cameraPanels.Add(panel); panel.SetDevices(_availableDevices,CameraOptions.Device?.Id); panel.SetModes(_camera.Modes,_camera.Mode);panel.SetTransform(_cameraPreference);panel.SetAdjustments(_adjustments);
        if(_camera.HasFreshFrame)panel.SetInfo($"{_camera.Mode?.Label} · 已连接",_camera.FocusSupported);
        else if(_connectionFailure is { } failure)
        {
            panel.SetInfo(failure.Message);
            panel.ShowRecovery(failure.Denied, failure.NeedsConsent);
        }
        panel.RetryRequested += RetryCameraConnection;
        panel.SetFocusStatus(_camera.FocusStatus);
        panel.SetCalibrationSummary(_connectedDevice, _camera.Mode?.Id);
        panel.CalibrationRequested += () => OpenFocusCalibration(panel);
        panel.ConnectRequested+=async()=>
        {
            if(panel.Device is null)return;
            CancelTimedShutter();
            _requestedCamera=panel.Device;_requestedCameraMode=panel.Mode;
            if(!CaptureWanted)
            {
                CameraOptions.SelectDevice(panel.Device);CameraOptions.SelectMode(panel.Mode);
                _cameraPreference=_cameraPreference with {DeviceId=panel.Device.Id,ModeId=panel.Mode?.Id};
                await CameraPreferences.SaveAsync(_cameraPreference);return;
            }
            if(_cameraBusy){_reconnectRequested=true;return;}
            CameraOptions.SelectDevice(panel.Device); CameraOptions.SelectMode(panel.Mode);
            _retryCount=0; await ConnectCameraAsync();
        };
        panel.LockRequested+=async()=>await ChangeFocusAsync(true);panel.RefocusRequested+=async()=>await ChangeFocusAsync(false);
        panel.PresentationChanged+=async()=>
        {
            CancelTimedShutter();
            _cameraPreference=_cameraPreference with { Orientation=panel.Direction,Rotation=panel.Angle };
            foreach(var p in _cameraPanels)p.SetTransform(_cameraPreference);
            if(!_photoMode && _presenter?.Bitmap is {} bitmap)
            {
                var angle=PreviewRotation(bitmap.PixelWidth,bitmap.PixelHeight);
                _livePage=new CanvasPage(angle is 90 or 270?bitmap.PixelHeight:bitmap.PixelWidth,angle is 90 or 270?bitmap.PixelWidth:bitmap.PixelHeight);
                Surface.ShowPage(_livePage,bitmap);Surface.SetImageRotation(angle);
            }
            await CameraPreferences.SaveAsync(_cameraPreference);
        };
        panel.ParameterChanged+=async(key,value)=>
        {
            var device=_connectedDevice;await _parameterGate.WaitAsync();
            try
            {
                if(_cameraBusy || device!=_connectedDevice)return;
                await _camera.SetAdjustmentAsync(key,value);
                var parameters=new Dictionary<string,CameraParameter>(_cameraPreference.Parameters??new());parameters[key]=value;
                _cameraPreference=_cameraPreference with { Parameters=parameters };await CameraPreferences.SaveAsync(_cameraPreference);
                _adjustments=await _camera.GetAdjustmentsAsync();
                foreach(var other in _cameraPanels.Where(p=>p!=panel))other.SetAdjustments(_adjustments);
            }
            catch(Exception error){SetCameraInfo("参数未应用："+error.Message,_camera.FocusSupported);}
            finally{_parameterGate.Release();}
        };
    }
    private async void RetryCameraConnection()
    {
        if (_cameraBusy || _closingCamera || _takingPhoto || _askingCameraPermission) return;
        if (!CaptureWanted)
        {
            SetCameraInfo("请先返回实况，摄像头会自动重新连接。");
            return;
        }
        if (_connectionFailure is { NeedsConsent:true })
        {
            _askingCameraPermission=true;
            try
            {
                var capability=AppCapability.Create("webcam");
                var status=capability.CheckAccess();
                if(status==AppCapabilityAccessStatus.UserPromptRequired)
                    status=await capability.RequestAccessAsync();
                if(_closingCamera || !CaptureWanted)return;
                LogCamera(new{CameraPermission=status.ToString()});
                if(status!=AppCapabilityAccessStatus.Allowed)
                {
                    ShowCameraFailure("相机未获授权，请查看 Windows 相机权限。",true,
                        status==AppCapabilityAccessStatus.UserPromptRequired);
                    return;
                }
            }
            catch(Exception error)
            {
                LogCamera(new{CameraConsentError=CameraService.Describe(error)});
                ShowCameraFailure("无法请求权限，请在 Windows 相机权限中查看望舒。",true);
                return;
            }
            finally{_askingCameraPermission=false;}
        }
        _retryCount=0;
        await RefreshCamerasAsync();
        if (!_cameraBusy && CaptureWanted && !_camera.HasFreshFrame && CameraOptions.Device is not null)
            await ConnectCameraAsync();
    }
    private void ShowCameraFailure(string message, bool denied = false, bool needsConsent = false)
    {
        _connectionFailure=(message,denied,needsConsent);
        foreach(var panel in _cameraPanels)
        {
            panel.SetInfo(message);
            panel.ShowRecovery(denied,needsConsent);
        }
    }
    private void SetCameraInfo(string message,bool focus=false){foreach(var panel in _cameraPanels)panel.SetInfo(message,focus);}
    private Task RefreshCamerasAsync()
    { return _refreshDevicesTask is {IsCompleted:false} ? _refreshDevicesTask : _refreshDevicesTask=RefreshCamerasCoreAsync(); }
    private async Task RefreshCamerasCoreAsync()
    {
        var started = Stopwatch.GetTimestamp();
        var detail = "";
        var found = false;
        try
        {
            _availableDevices=await CameraService.EnumerateAsync();
            found = _availableDevices.Count != 0;
            detail = $"发现 {_availableDevices.Count} 台设备";
            foreach(var panel in _cameraPanels)panel.SetDevices(_availableDevices,CameraOptions.Device?.Id);
            if(_availableDevices.Count==0){ShowCameraFailure("未找到摄像头，接入 USB 后会自动重试。");if(!_photoMode)Status.Text="未找到摄像头 · 可导入图片讲解";}
        }
        catch(Exception error){detail="枚举失败："+CameraService.Describe(error);ShowCameraFailure("无法枚举设备："+CameraService.Describe(error));LogCamera(new{Enumerate=error.ToString()});}
        finally
        {
            if (StartupTimingJournal.RecordOnce("camera-enumeration", "摄像头枚举", started, detail) && !found)
            {
                StartupTimingJournal.RecordDuration("摄像头连接", null, Stopwatch.GetTimestamp(), "未发现可连接设备，本次跳过");
                StartupTimingJournal.CameraReady();
            }
        }
    }
    private async Task ConnectCameraAsync()
    {
        if(_askingCameraPermission)return;
        if(_cameraBusy){_reconnectRequested=true;return;}
        if(_takingPhoto || !CaptureWanted)return;
        var device=CameraOptions.Device;if(device is null){SetCameraInfo("等待摄像头接入。");return;}
        var saved=_cameraPreference;
        var mode=device.Id==_connectedDevice?CameraOptions.Mode?.Id:device.Matches(saved.DeviceId)?saved.ModeId:null;
        _connectionFailure=null;
        _cameraBusy=true;UpdateShutter();SetCameraInfo("正在连接并等待有效画面…");
        var start=Stopwatch.GetTimestamp();
        if (StartupTimingJournal.Enabled && !_startupPreviewRecorded) _startupConnectionStarted = start;
        var timingResult = "连接未完成";
        using var connectionCancellation=CancellationTokenSource.CreateLinkedTokenSource(_cameraLifetime.Token);
        _connectionCancellation=connectionCancellation;
        try
        {
            if (CameraService.WebcamPermission()==AppCapabilityAccessStatus.UserPromptRequired)
            {
                _connectedDevice=device.Id;
                _retryCount=3;
                _nextRetry=Stopwatch.GetTimestamp()+Stopwatch.Frequency*15;
                timingResult="等待用户确认相机访问";
                ShowCameraFailure("等待相机授权\n请点「请求权限」查看 Windows 提示。",true,true);
                Status.Text="请打开设备面板，点「请求权限」以连接摄像头。";
                LogCamera(new{WebcamPermission="UserPromptRequired",ConnectionDeferred=true});
                return;
            }
            await _camera.StartAsync(device.Id,mode,connectionCancellation.Token);
            StartupTimingJournal.RecordOnce("camera-valid-frame", "摄像头首帧可用", start, _camera.Mode?.Label);
            var parametersAt = Stopwatch.GetTimestamp();
            if(!CaptureWanted){await _camera.StopAsync();return;}
            _connectedDevice=device.Id;
            _cameraPreference=_cameraPreference with { DeviceId=device.Id,ModeId=_camera.Mode?.Id,Parameters=device.Matches(saved.DeviceId)?saved.Parameters:null };
            var rejected=new List<string>();
            foreach(var pair in _cameraPreference.Parameters??new())
                try{await _camera.SetAdjustmentAsync(pair.Key,pair.Value);}catch(Exception){rejected.Add(pair.Key);}
            _adjustments=await _camera.GetAdjustmentsAsync();
            foreach(var panel in _cameraPanels){panel.SetDevices(_availableDevices,device.Id);panel.SetModes(_camera.Modes,_camera.Mode);panel.SetAdjustments(_adjustments);}
            SetCameraInfo($"{device.Name}\n{_camera.Mode?.Label}"+(_camera.SharedReadOnly?" · 共享只读":"")+(rejected.Count>0?"\n部分默认参数不受此驱动支持。":""),_camera.FocusSupported);
            foreach(var panel in _cameraPanels)panel.SetCalibrationSummary(device.Id,_camera.Mode?.Id);
            if(!_photoMode)Status.Text=string.Empty;
            StartupTimingJournal.RecordOnce("camera-parameters", "摄像头参数同步", parametersAt);
            LogCamera(new{Connected=device.Name,Mode=_camera.Mode,_camera.ConnectionPath,Attempts=_camera.Attempts,ConnectMs=Stopwatch.GetElapsedTime(start).TotalMilliseconds});
            timingResult = "连接成功";
            await CameraPreferences.SaveAsync(_cameraPreference);
        }
        catch(OperationCanceledException) when(_closingCamera || connectionCancellation.IsCancellationRequested) { timingResult="连接已取消"; }
        catch(Exception error)
        {
            timingResult = "连接失败：" + CameraService.Describe(error);
            _connectedDevice=device.Id;
            foreach(var panel in _cameraPanels){panel.SetModes(_camera.Modes,_camera.Mode);panel.SetAdjustments(Array.Empty<CameraAdjustment>());}
            var denied=(uint)error.GetBaseException().HResult==0x80070005;
            var access=denied ? CameraService.AccessStatus(device.Id) : null;
            var appAccess=denied ? CameraService.WebcamPermission() : null;
            var needsConsent=appAccess==AppCapabilityAccessStatus.UserPromptRequired;
            var hint=needsConsent ? "请点「请求权限」，在 Windows 提示中选择。" : access switch
            {
                "DeniedByUser" => "请检查相机权限，允许桌面应用使用相机。",
                "DeniedBySystem" => "请在相机权限中检查望舒或未签名应用的访问状态。",
                "Allowed" => "请检查摄像头隐私键，关闭其他拍摄程序后重试。",
                _ => "请检查相机权限、隐私键和设备占用。"
            };
            // Leave device-change detection active, but do not repeat permission requests.
            if(denied) _retryCount=3;
            ShowCameraFailure(denied ? (needsConsent?"等待相机授权":"访问被拒绝 · 0x80070005")+"\n"+hint : "未收到画面："+error.Message,denied,needsConsent);
            Status.Text=denied?"已识别摄像头，但访问被拒绝 · "+hint:"摄像头没有有效画面 · 请在设备面板重新连接";
            _nextRetry=Stopwatch.GetTimestamp()+Stopwatch.Frequency*10;
            LogCamera(new{ConnectionError=error.ToString(),AccessStatus=access,WebcamPermission=appAccess?.ToString(),Attempts=_camera.Attempts,Devices=_availableDevices,Os=Environment.OSVersion.ToString()});
        }
        finally
        {
            StartupTimingJournal.RecordOnce("camera-connect", "摄像头连接", start, timingResult);
            StartupTimingJournal.CameraReady();
            if(ReferenceEquals(_connectionCancellation,connectionCancellation))_connectionCancellation=null;
            _cameraBusy=false;UpdateShutter();
            if(_reconnectRequested&&CaptureWanted)
            {
                _reconnectRequested=false;
                if(_requestedCamera is not null){CameraOptions.SelectDevice(_requestedCamera);CameraOptions.SelectMode(_requestedCameraMode);}
                await ConnectCameraAsync();
            }
        }
    }
    private async Task ChangeFocusAsync(bool locked)
    {
        try { await _camera.SetFocusAsync(locked, !locked); SetCameraInfo(locked ? "已锁定焦距；拍照不会主动重新对焦。" : "已触发设备重新对焦。", _camera.FocusSupported); }
        catch (Exception e) { SetCameraInfo(e.Message, _camera.FocusSupported); }
    }
    private void ShowCameraSettings(object sender, RoutedEventArgs e) => ShowSettings(sender, e);
    private void ModeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ShutterButton is null || ModeText is null) return;
        CancelTimedShutter();TimerPopup.IsOpen=false;
        RefreshShutterPresentation();
                UpdateShutter();
    }
    private void UpdateShutter()
    { if(ShutterButton is not null)ShutterButton.IsEnabled=_countdown is not null||(!_takingPhoto&&(!Album.IsMulti&&!Album.IsBusy&&!_photoMode&&!_cameraBusy&&!_closingCamera&&_camera.HasFreshFrame&&(int)Math.Round(CaptureModeSlider.Value) is 0 or 1)); }
    private async void TakePhoto(object sender, RoutedEventArgs e) => await ReleaseShutterAsync();
    private async Task<bool> TakePhotoAsync()
    {
        if (Album.IsMulti || Album.IsBusy || _closingCamera || _photoMode || _takingPhoto || _cameraBusy || !_camera.HasFrame || Math.Round(CaptureModeSlider.Value) is not (0 or 1)) return false;
        var tuning=Scanning.ScanTuning.Load();
        var captureRound=_captureRoundId;
        var enqueue=tuning.AutoQueue;
        _takingPhoto = true; UpdateShutter(); var start = Stopwatch.GetTimestamp();
        try
        {
            var orientation = _cameraPreference;
            var photo = await _camera.TakePhotoAsync();
            SoundFeedback.Play(SoundCue.Shutter);
            var angle = CameraOrientation.Effective(orientation, photo.Width, photo.Height);
            if(angle!=0)photo=await Task.Run(()=>CameraOrientation.Rotate(photo,angle));
            var path = await CaptureStore.SaveAsync(photo);
            var meta = await Task.Run(() => ImageLoader.LoadThumbnail(path));
            var page = new PageDocument(Path.GetFileName(path), path, new CanvasPage(meta.Width, meta.Height), meta.Thumbnail);
            AddCapturedPage(page,enqueue,tuning.Options,captureRound);
            // Keep the live page, zoom and pan unchanged for consecutive captures.
            Status.Text = _photoNotice = $"已保存 {photo.Width} × {photo.Height} · {photo.Method}";
            _photoNoticeUntil = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 4;
            LogCamera(new { Photo = Path.GetFileName(path), photo.Width, photo.Height, photo.Method, TotalMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds });
            return true;
        }
        catch (Exception error) {  Status.Text = "拍照未完成：" + error.Message; LogCamera(new { PhotoError = error.Message });return false; }
        finally { _takingPhoto = false; UpdateShutter(); }
    }
    private void AddCapturedPage(PageDocument page,bool enqueue,Exhibit.Scanning.Experimental.ScanOptions options,long? captureRound=null)
    {
        if(captureRound is null||captureRound==_captureRoundId)_captureRound.Add(page);
        Pages.Add(page);
        if(enqueue)SubmitScan(page,options,true);
    }
    private async Task CameraTickAsync()
    {
        if (!CaptureWanted || _cameraBusy || _takingPhoto || _reconcilingCapture) return;
        var now = Stopwatch.GetTimestamp();
        if (_photoNotice is not null && now >= _photoNoticeUntil)
        {
            if (Status.Text == _photoNotice) Status.Text = string.Empty;
            _photoNotice = null;
        }
        UpdateShutter();
        if (!_photoMode && !_camera.HasFreshFrame && now > _nextRetry && (_retryCount < 3 || _connectedDevice is null))
        {
            _retryCount++; _nextRetry = now + Stopwatch.Frequency * 15;
            Status.Text = "视频信号停滞，正在尝试重连…";
            await RefreshCamerasAsync(); await ConnectCameraAsync();
        }
        else if (!_photoMode && !_camera.HasFreshFrame && now>_nextRetry && _retryCount>=3)
        {
            _nextRetry=now+Stopwatch.Frequency*15;
            var oldIds=string.Join("|",_availableDevices.Select(d=>d.Id));await RefreshCamerasAsync();
            if(oldIds!=string.Join("|",_availableDevices.Select(d=>d.Id))){_retryCount=0;await ConnectCameraAsync();}
        }
    }
    private static void LogCamera(object data)
    {
        try { var folder = Path.Combine(AppContext.BaseDirectory, "data", "diagnostics"); Directory.CreateDirectory(folder); File.AppendAllText(Path.Combine(folder, "camera.jsonl"), JsonSerializer.Serialize(new { Utc = DateTimeOffset.UtcNow, Data = data }) + Environment.NewLine); }
        catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
