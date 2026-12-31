using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using Exhibit.App.Capture;

namespace Exhibit.App;

public partial class MainWindow
{
    private FocusCalibrationWindow? _focusCalibrationWindow;
    private void InitializeFocusStatusUi()
    {
        _camera.FocusStatusChanged += state =>
        {
            if (_closingCamera || Dispatcher.HasShutdownStarted) return;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
            {
                if (_closingCamera) return;
                foreach (var panel in _cameraPanels) panel.SetFocusStatus(state);
                _focusCalibrationWindow?.UpdateFocus(state);
                LogCamera(new { Focus = state });
            });
        };
    }

    private void OpenFocusCalibration(CameraPanel panel)
    {
        if (_focusCalibrationWindow is not null) { _focusCalibrationWindow.Activate(); return; }
        if (_takingPhoto || _cameraBusy || !CaptureWanted || !_camera.HasFreshFrame || _connectedDevice is null || _camera.Mode is null)
        { panel.SetInfo("请先返回可见实况，连接设备并等待画面，再开始对焦校准。", _camera.FocusSupported); return; }
        CancelTimedShutter();
        var session = _camera.Session;
        var window = new FocusCalibrationWindow(_connectedDevice, _camera.Mode.Id,
            $"{panel.Device?.Name ?? "当前摄像头"} · {_camera.Mode.Label}",
            _camera.FocusSupported ? _camera.RefocusForCalibrationAsync : null)
            { Owner = Window.GetWindow(panel) ?? this };
        _focusCalibrationWindow = window;
        window.UpdateFocus(_camera.FocusStatus);
        if (_presenter?.Bitmap is { } bitmap) window.UpdatePreview(bitmap, PreviewRotation(bitmap.PixelWidth, bitmap.PixelHeight));
        var watch = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        watch.Tick += (_, _) =>
        {
            if (!CaptureWanted || _camera.Session != session || !_camera.FocusStatus.Connected || window.WindowState == WindowState.Minimized)
                window.InvalidateConnection();
            else window.UpdateFreshness(_camera.HasFreshFrame);
        };
        watch.Start();
        try { window.ShowDialog(); }
        finally
        {
            watch.Stop(); _focusCalibrationWindow = null;
            foreach (var p in _cameraPanels) p.SetCalibrationSummary(_connectedDevice, _camera.Mode?.Id);
            if (window.Saved) LogCamera(new { FocusCalibration = FocusCalibrationStore.Find(_connectedDevice!, _camera.Mode!.Id) });
        }
    }
}
