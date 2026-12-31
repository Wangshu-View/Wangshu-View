using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
namespace Exhibit.App;
public partial class MainWindow
{
    internal async Task RunCameraUiProbeAsync(string reportPath,bool verifyPhoto=true)
    {
        var report = new Dictionary<string, object?>();
        var started = Stopwatch.StartNew();
        var process = Process.GetCurrentProcess();
        while (!_camera.HasFreshFrame && started.Elapsed.TotalSeconds < 20) await Task.Delay(200);
        report["Utc"] = DateTimeOffset.UtcNow;
        report["FirstFrameSecondsIncludingWindowLoad"] = started.Elapsed.TotalSeconds;
        report["Mode"] = _camera.Mode; report["ReaderOutput"] = _camera.ReaderOutput;
        report["NativeBitmapFormat"] = _camera.LastPixelFormat;
        var memory = new List<double>(); var cpuStart = process.TotalProcessorTime; var captureStart = _camera.Received;var acquiredStart=_camera.Acquired; var presentStart = _presenter?.Presented ?? 0;
        var imageBefore = SampleCanvas();
        var renderStart = Surface.RenderPasses;
        var timer = Stopwatch.StartNew();
        if (_camera.HasFreshFrame)
        {
            for (var n = 0; n < 20; n++) { await Task.Delay(1000); process.Refresh(); memory.Add(process.PrivateMemorySize64 / 1048576.0); }
            report["SteadySeconds"] = timer.Elapsed.TotalSeconds;
            report["CanvasRenderPasses"] = Surface.RenderPasses - renderStart;
            report["CaptureFps"] = (_camera.Received - captureStart) / timer.Elapsed.TotalSeconds;
            report["NativeAcquiredFps"]=(_camera.Acquired-acquiredStart)/timer.Elapsed.TotalSeconds;
            report["BackpressureDropped"]=_camera.BackpressureDropped;
            report["DisplayFps"] = ((_presenter?.Presented ?? 0) - presentStart) / timer.Elapsed.TotalSeconds;
            report["CpuPercentAllCores"] = (process.TotalProcessorTime - cpuStart).TotalSeconds / timer.Elapsed.TotalSeconds / Environment.ProcessorCount * 100;
            report["PrivateMiB"] = memory;
            report["ManagedHeapMiB"] = GC.GetGCMemoryInfo().HeapSizeBytes / 1048576.0;
            report["ManagedCommittedMiB"] = GC.GetGCMemoryInfo().TotalCommittedBytes / 1048576.0;
            report["WorkingSetMiB"] = process.WorkingSet64 / 1048576.0;
            report["RetainedCanvasPixelsChanged"] = imageBefore != SampleCanvas();
            CaptureModeSlider.Value = 2;
            report["UnavailableModeDisablesShutter"] = !ShutterButton.IsEnabled;
            CaptureModeSlider.Value = 0;
            report["NormalModeEnablesShutter"] = ShutterButton.IsEnabled;
            if(verifyPhoto)
            {
            var pages = Pages.Count; var shutter = Stopwatch.StartNew(); await TakePhotoAsync();
            report["PhotoWorkflowMs"] = shutter.Elapsed.TotalMilliseconds;
            report["PhotoAddedToAlbum"] = Pages.Count == pages + 1;
            report["RemainsLiveAfterCapture"] = !_photoMode;
            ReturnLive(this, new RoutedEventArgs()); await Task.Delay(1200);
            report["ReturnedToLive"] = !_photoMode && _camera.HasFreshFrame;
            }
        }
        else report["CameraUnavailable"] = true;
        await File.WriteAllTextAsync(reportPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }
    private string SampleCanvas()
    {
        var visual = new System.Windows.Media.DrawingVisual();
        using (var drawing = visual.RenderOpen()) drawing.DrawRectangle(new System.Windows.Media.VisualBrush(Surface), null, new Rect(0, 0, 64, 64));
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(64, 64, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var bytes = new byte[64 * 64 * 4]; bitmap.CopyPixels(bytes, 64 * 4, 0);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
    }
}
