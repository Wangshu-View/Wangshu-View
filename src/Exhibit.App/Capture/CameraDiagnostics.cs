using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
namespace Exhibit.App.Capture;
public static class CameraDiagnostics
{
    public static async Task CheckCompatibilityAsync(string path,bool checkPhoto=false)
    {
        var report=new Dictionary<string,object?> { ["Utc"]=DateTimeOffset.UtcNow,["Os"]=Environment.OSVersion.ToString() };
        await using var camera=new CameraService();
        try
        {
            var devices=await CameraService.EnumerateAsync();report["Devices"]=devices;
            var preference=CameraPreferences.Load();var device=devices.FirstOrDefault(d=>d.Matches(preference?.DeviceId))??devices.FirstOrDefault();
            if(device is null){report["Result"]="No camera connected";}
            else
            {
                var timer=Stopwatch.StartNew();await camera.StartAsync(device.Id,preference?.ModeId);
                report["FirstFrameMs"]=timer.Elapsed.TotalMilliseconds;
                report["Mode"]=camera.Mode;report["Path"]=camera.ConnectionPath;report["Output"]=camera.ReaderOutput;
                report["Adjustments"]=await camera.GetAdjustmentsAsync();
                var begin=camera.Received;await Task.Delay(3000);
                report["FramesIn3Seconds"]=camera.Received-begin;report["FreshFrame"]=camera.HasFreshFrame;report["CopyMs"]=camera.CopyMilliseconds;
                report["PreviewRotation"]=CameraOrientation.Effective(preference,camera.Mode!.Width,camera.Mode.Height);
                report["FocusStatus"]=camera.FocusStatus;
                if(checkPhoto)
                {
                    var watch=Stopwatch.StartNew();var photo=await camera.TakePhotoAsync();
                    var rotated=CameraOrientation.Rotate(photo,CameraOrientation.Effective(preference,photo.Width,photo.Height));
                    report["Photo"]=new{photo.Width,photo.Height,photo.Method,OrientedWidth=rotated.Width,OrientedHeight=rotated.Height,NoPixelsDiscarded=(long)photo.Width*photo.Height==(long)rotated.Width*rotated.Height,Milliseconds=watch.Elapsed.TotalMilliseconds};
                    await Task.Delay(1000);report["FreshFrameAfterPhoto"]=camera.HasFreshFrame;
                    // Test capture remains in memory; no classroom/room image is written to disk.
                }
            }
        }
        catch(Exception error){report["Error"]=error.ToString();}
        report["Attempts"]=camera.Attempts;
        await File.WriteAllTextAsync(path,JsonSerializer.Serialize(report,new JsonSerializerOptions { WriteIndented=true }));
    }
    public static async Task RunAsync(string path)
    {
        var report = new Dictionary<string, object?>();
        var started = Stopwatch.StartNew();
        report["Utc"] = DateTimeOffset.UtcNow;
        report["Os"] = Environment.OSVersion.ToString();
        report["CpuCount"] = Environment.ProcessorCount;
        var synthetic = new List<object>();
        foreach (var size in new[] { (1920, 1080), (3840, 2160) })
        {
            var bitmap = new WriteableBitmap(size.Item1, size.Item2, 96, 96, PixelFormats.Bgra32, null);
            var bytes = new byte[size.Item1 * size.Item2 * 4];
            Array.Fill(bytes, (byte)180);
            var samples = new List<double>();
            for (var n = 0; n < 5; n++) bitmap.WritePixels(new Int32Rect(0, 0, size.Item1, size.Item2), bytes, size.Item1 * 4, 0);
            var allocations = GC.GetAllocatedBytesForCurrentThread();
            for (var n = 0; n < 120; n++)
            {
                var sw = Stopwatch.StartNew();
                bitmap.WritePixels(new Int32Rect(0, 0, size.Item1, size.Item2), bytes, size.Item1 * 4, 0);
                samples.Add(sw.Elapsed.TotalMilliseconds);
            }
            var allocated = GC.GetAllocatedBytesForCurrentThread() - allocations;
            samples.Sort(); synthetic.Add(new { Width = size.Item1, Height = size.Item2, WritePixelsMeanMs = samples.Average(), P95Ms = samples[(int)(samples.Count * .95)], ManagedBytesPerUpdate = allocated / 120.0, Note = "Synthetic bitmap upload only, not camera latency or screen FPS" });
        }
        report["Synthetic"] = synthetic;
        try
        {
            var devices = await CameraService.EnumerateAsync(); report["Devices"] = devices;
            if (devices.Count > 0)
            {
                await using var camera = new CameraService();
                var first = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var frameTimes = new List<double>(); var sampleLock = new object(); long previous = 0;
                camera.FrameReady += frame => { first.TrySetResult(true); var now = frame.Timestamp; lock (sampleLock) { if (previous != 0) frameTimes.Add((now - previous) * 1000.0 / Stopwatch.Frequency); previous = now; } };
                camera.Failed += error => report["DeviceFailure"] = error;
                var open = Stopwatch.StartNew(); await camera.StartAsync(devices[0].Id);
                await first.Task.WaitAsync(TimeSpan.FromSeconds(15)); report["FirstFrameMs"] = open.Elapsed.TotalMilliseconds; report["Mode"] = camera.Mode; report["Modes"] = camera.Modes; report["ReaderOutput"] = camera.ReaderOutput;
                using var process = Process.GetCurrentProcess();
                var cpu = process.TotalProcessorTime; var sampleStart = Stopwatch.StartNew();
                var memory = new List<long>();
                for (var n = 0; n < 15; n++) { await Task.Delay(1000); process.Refresh(); memory.Add(process.PrivateMemorySize64); }
                report["Capture"] = new { camera.Received, camera.Dropped, camera.CopyMilliseconds, CpuPercentAllCores = (process.TotalProcessorTime - cpu).TotalSeconds / sampleStart.Elapsed.TotalSeconds / Environment.ProcessorCount * 100, PrivateMiB = memory.Select(m => m / 1048576.0).ToArray(), ReaderFps = camera.Received / (open.Elapsed.TotalSeconds) };
                lock (sampleLock) { frameTimes.Sort(); report["FrameIntervalP95Ms"] = frameTimes.Count == 0 ? 0 : frameTimes[(int)(frameTimes.Count * .95)]; }
                var shutter = Stopwatch.StartNew(); var photo = await camera.TakePhotoAsync();
                var photoPath = await CaptureStore.SaveAsync(photo); var verified = Imaging.ImageLoader.LoadThumbnail(photoPath);
                report["Photo"] = new { photo.Width, photo.Height, photo.Method, VerifiedWidth = verified.Width, VerifiedHeight = verified.Height, TotalMs = shutter.Elapsed.TotalMilliseconds, File = photoPath };
            }
            else report["CameraTest"] = "No color camera available; actual capture and photo performance unverified";
        }
        catch (Exception error) { report["CameraTestError"] = error.ToString(); }
        report["ElapsedSeconds"] = started.Elapsed.TotalSeconds;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
    }
}
