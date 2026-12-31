using Windows.Media.Devices;
namespace Exhibit.App.Capture;

public sealed record CameraAdjustment(string Key, string Name, double Minimum, double Maximum, double Step, double Default, double Value, bool AutoSupported, bool Automatic);
public sealed partial class CameraService
{
    private MediaDeviceControl? Control(string key) => key switch {
        "brightness" => _capture?.VideoDeviceController.Brightness,
        "contrast" => _capture?.VideoDeviceController.Contrast,
        "exposure" => _capture?.VideoDeviceController.Exposure,
        "whiteBalance" => _capture?.VideoDeviceController.WhiteBalance,
        "focus" => _capture?.VideoDeviceController.Focus,
        _ => null
    };
    public Task<IReadOnlyList<CameraAdjustment>> GetAdjustmentsAsync()=>_worker.RunAsync(GetAdjustmentsCoreAsync);
    private async Task<IReadOnlyList<CameraAdjustment>> GetAdjustmentsCoreAsync()
    {
        await _gate.WaitAsync();
        try
        {
            var result = new List<CameraAdjustment>(); if (SharedReadOnly) return result;
            foreach (var (key, name) in new[] { ("brightness", "亮度"), ("contrast", "对比度"), ("exposure", "曝光"), ("whiteBalance", "白平衡"), ("focus", "焦距") })
            {
                try
                {
                    var control = Control(key); var c = control?.Capabilities;
                    if (c?.Supported != true || !control!.TryGetValue(out var value)) continue;
                    var automatic = control.TryGetAuto(out var auto) && auto;
                    result.Add(new(key, name, c.Min, c.Max, c.Step, c.Default, value, c.AutoModeSupported, automatic));
                }
                catch (Exception e) when (Recoverable(e)) { /* Unsupported vendor property must not break the settings panel. */ }
            }
            return result;
        }
        finally { _gate.Release(); }
    }
    public Task SetAdjustmentAsync(string key, CameraParameter value)=>_worker.RunAsync(()=>SetAdjustmentCoreAsync(key,value));
    private async Task SetAdjustmentCoreAsync(string key, CameraParameter value)
    {
        await _gate.WaitAsync();
        try
        {
            var control = Control(key);
            if (SharedReadOnly || control?.Capabilities.Supported != true) throw new NotSupportedException("当前设备未提供此参数的控制权。");
            if (control.Capabilities.AutoModeSupported && !control.TrySetAuto(value.Automatic)) throw new InvalidOperationException("设备没有接受自动参数设置。");
            if (!value.Automatic)
            {
                var c = control.Capabilities;
                var bounded = Math.Clamp(value.Value, c.Min, c.Max);
                if (c.Step > 0) bounded = Math.Clamp(c.Min + Math.Round((bounded - c.Min) / c.Step) * c.Step, c.Min, c.Max);
                if (!control.TrySetValue(bounded)) throw new InvalidOperationException("设备没有接受此参数值。");
            }
            if (key == "focus") { ReadBasicFocusCapabilities(); ReadFocusStatus(); }
        }
        finally { _gate.Release(); }
    }
}
