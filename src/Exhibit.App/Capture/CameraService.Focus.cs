using System.Diagnostics;
using System.Windows.Threading;
using Windows.Media.Devices;

namespace Exhibit.App.Capture;

public sealed record CameraFocusStatus(bool Connected, bool ControlSupported, MediaCaptureFocusState? State,
    bool ChangesSupported = false, bool WaitSupported = false, string? Error = null)
{
    public bool ManualControlSupported { get; init; }
    public bool AutoControlSupported { get; init; }
    public bool? Automatic { get; init; }
    public bool IsFocused => Connected && Error is null && State == MediaCaptureFocusState.Focused;
    public string Label => !Connected ? "对焦状态 · 未连接" : Error is not null ? "对焦状态 · 读取不可用" : State switch
    {
        MediaCaptureFocusState.Searching => "对焦状态 · 正在搜索",
        MediaCaptureFocusState.Focused => "对焦状态 · 设备报告已合焦",
        MediaCaptureFocusState.Lost => "对焦状态 · 已失焦",
        MediaCaptureFocusState.Failed => "对焦状态 · 本次对焦失败",
        _ => ManualControlSupported ? "对焦状态 · 可调焦距，未报告合焦状态" : "对焦状态 · 设备未报告有效状态"
    };
}

public sealed partial class CameraService
{
    private DispatcherTimer? _focusTimer;
    private CameraFocusStatus _focusStatus = new(false, false, null);
    private bool _manualFocusSupported, _autoFocusSupported;
    private bool? _focusAutomatic;
    public CameraFocusStatus FocusStatus => Volatile.Read(ref _focusStatus);
    public event Action<CameraFocusStatus>? FocusStatusChanged;

    private void StartFocusObservation()
    {
        StopFocusObservation();
        ReadBasicFocusCapabilities();
        ReadFocusStatus();
        if (!_accept || FocusStatus.State is null || FocusStatus.Error is not null) return;
        // Read on the camera owner, never in the preview/input path. Some UVC
        // drivers omit FocusChanged events even when FocusState is readable.
        _focusTimer = new DispatcherTimer(DispatcherPriority.Background)
            { Interval = TimeSpan.FromMilliseconds(250) };
        _focusTimer.Tick += FocusTick;
        _focusTimer.Start();
    }

    private void FocusTick(object? sender, EventArgs e)
    {
        if (!_accept) { StopFocusObservation(); return; }
        ReadFocusStatus();
        if (FocusStatus.Error is not null) { _focusTimer?.Stop(); }
    }

    private void ReadFocusStatus()
    {
        try
        {
            var control = _capture?.VideoDeviceController.FocusControl;
            PublishFocusStatus(WithBasicFocus(control?.Supported == true
                ? new(_accept, _focusSupported, control.FocusState, control.FocusChangedSupported, control.WaitForFocusSupported)
                : new(_accept, false, null)));
        }
        catch (Exception error) when (Recoverable(error))
        { PublishFocusStatus(WithBasicFocus(new(_accept, _focusSupported, null, Error: Describe(error)))); }
    }

    private CameraFocusStatus WithBasicFocus(CameraFocusStatus status) => status with
    { ManualControlSupported = _manualFocusSupported, AutoControlSupported = _autoFocusSupported, Automatic = _focusAutomatic };

    private void ReadBasicFocusCapabilities()
    {
        _manualFocusSupported = _autoFocusSupported = false; _focusAutomatic = null;
        try
        {
            // Basic UVC focus sliders and advanced AF completion reporting are
            // independent capabilities. Lack of FocusControl is not fixed-focus proof.
            var control = _capture?.VideoDeviceController.Focus;
            if (control?.Capabilities.Supported != true) return;
            _manualFocusSupported = !SharedReadOnly;
            _autoFocusSupported = !SharedReadOnly && control.Capabilities.AutoModeSupported;
            if (control.TryGetAuto(out var automatic)) _focusAutomatic = automatic;
        }
        catch(Exception error) when(Recoverable(error)) { }
    }

    private void PublishFocusStatus(CameraFocusStatus status)
    {
        if (status == FocusStatus) return;
        Volatile.Write(ref _focusStatus, status);
        FocusStatusChanged?.Invoke(status);
    }

    private void StopFocusObservation()
    {
        if (_focusTimer is { } timer) { timer.Stop(); timer.Tick -= FocusTick; _focusTimer = null; }
        _manualFocusSupported = _autoFocusSupported = false; _focusAutomatic = null;
        PublishFocusStatus(new(false, false, null));
    }

    // The timestamp is taken when the command is actually issued, not when the
    // UI queues it or when FocusAsync eventually completes on a slow camera.
    public Task RefocusForCalibrationAsync(Action<long> started, CancellationToken ct)
        => _worker.RunAsync(async () =>
        {
            await _gate.WaitAsync(ct);
            try
            {
                var control = _capture?.VideoDeviceController.FocusControl;
                if (!_accept || !_focusSupported || control?.Supported != true)
                    throw new NotSupportedException("设备未提供可控对焦，可改用人工计时。");
                await control.UnlockAsync().AsTask(ct);
                ct.ThrowIfCancellationRequested();
                started(Stopwatch.GetTimestamp());
                await control.FocusAsync().AsTask(ct);
                ReadFocusStatus();
            }
            finally { _gate.Release(); }
        });
}
