using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Media.Devices;

namespace Exhibit.App.Capture;

internal static class FocusCalibrationChecks
{
    internal static async Task RunAsync(string directory)
    {
        Directory.CreateDirectory(directory);
        var passed = new List<string>();
        void Check(bool condition, string name) { if (!condition) throw new InvalidOperationException(name); passed.Add(name); }
        CameraFocusStatus State(MediaCaptureFocusState? state) => new(true, true, state);
        Check(!State(null).IsFocused && !State(MediaCaptureFocusState.Uninitialized).IsFocused, "未知状态不等于已合焦");
        var basicOnly = new CameraFocusStatus(true, false, null) { ManualControlSupported = true, AutoControlSupported = true, Automatic = true };
        Check(!basicOnly.IsFocused && basicOnly.ManualControlSupported && basicOnly.Label.Contains("可调焦距"), "基础焦距滑杆能力与高级合焦状态独立，不能误认定焦或已合焦");
        Check(!State(MediaCaptureFocusState.Searching).IsFocused && !State(MediaCaptureFocusState.Lost).IsFocused && !State(MediaCaptureFocusState.Failed).IsFocused, "搜索失焦失败均不算合焦");
        Check(State(MediaCaptureFocusState.Focused).IsFocused && !(State(MediaCaptureFocusState.Focused) with { Connected = false }).IsFocused && !(State(MediaCaptureFocusState.Focused) with { Error = "fixture" }).IsFocused, "合焦状态需连接且读取成功");
        var start = Stopwatch.GetTimestamp();
        long At(double seconds) => start + (long)(seconds * Stopwatch.Frequency);
        var trial = new FocusCalibrationTrial(start, true);
        trial.Observe(State(MediaCaptureFocusState.Focused), At(.1));
        Check(trial.Confirm(At(10)).HardwareSeconds is null, "旧合焦状态不能冒充本次搜索完成；慢设备可测十秒");
        trial.Observe(State(MediaCaptureFocusState.Searching), At(.2));
        trial.Observe(State(MediaCaptureFocusState.Focused), At(4));
        var sample = trial.Confirm(At(5));
        Check(sample.HardwareSeconds == 4 && sample.ObservedSeconds == 5 && sample.CommandTriggered, "人工完成时间与设备搜索完成时间分开记录");
        var path = Path.Combine(directory, "profiles.json");
        FocusCalibrationProfile Profile(string device, string mode, params double[] seconds) => new(device, mode,
            seconds.Select(s => new FocusCalibrationSample(s, null, true)).ToArray(), DateTimeOffset.UtcNow);
        var profile = Profile("device-a", "native-a", 2, 7, 4);
        Check(profile.Valid && profile.TypicalSeconds == 4 && profile.MinSeconds == 2 && profile.MaxSeconds == 7, "三次测量使用中位数并保留波动范围");
        FocusCalibrationStore.Save(profile, path);
        FocusCalibrationStore.Save(Profile("device-b", "native-a", 1, 2, 3), path);
        FocusCalibrationStore.Save(Profile("device-a", "native-b", 3, 4, 5), path);
        Check(FocusCalibrationStore.Read(path).Length == 3, "不同设备或原生档位分别记忆");
        FocusCalibrationStore.Save(Profile("device-a", "native-a", 5, 6, 7), path);
        Check(FocusCalibrationStore.Read(path).Length == 3 && FocusCalibrationStore.Read(path).Single(p => p.DeviceId == "device-a" && p.ModeId == "native-a").TypicalSeconds == 6, "重新校准只替换对应记录");
        var original = File.ReadAllText(path); var rejected = 0;
        foreach (var bad in new[] { Profile("device-a", "native-a", 1, 2), Profile("device-a", "native-a", double.NaN, 1, 2), Profile("device-a", "native-a", 0, 1, 2), Profile("device-a", "native-a", 61, 1, 2) })
            try { FocusCalibrationStore.Save(bad, path); } catch (ArgumentException) { rejected++; }
        Check(rejected == 4 && File.ReadAllText(path) == original, "不完整及无效计时不覆盖旧记录");
        var malformed = Path.Combine(directory, "malformed.json"); File.WriteAllText(malformed, "[{\"DeviceId\":\"a\",\"ModeId\":\"b\",\"Samples\":null}]");
        Check(FocusCalibrationStore.Read(malformed).Length == 0, "损坏或空样本配置安全回退");
        var wait = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var calls = 0;
        Task Request(Action<long> started, CancellationToken ct)
        {
            calls++; started(Stopwatch.GetTimestamp() - Stopwatch.Frequency * (calls == 1 ? 6 : 3));
            return calls == 1 ? wait.Task.WaitAsync(ct) : Task.CompletedTask;
        }
        FocusCalibrationProfile? result = null;
        var window = new FocusCalibrationWindow("device-ui", "native-ui", "合成实时画面 · 1920×1080", Request, p => { result = p; FocusCalibrationStore.Save(p, path); });
        try
        {
            window.Show(); await Idle();
            var demo = new DrawingVisual(); using(var dc = demo.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 1280, 720));
                var text = new FormattedText("对焦校准样张\n请观察这行小字：课堂练习 1234567890\n文字边缘清楚，画面停止来回变焦后点击「已清晰」", System.Globalization.CultureInfo.GetCultureInfo("zh-CN"), FlowDirection.LeftToRight, new Typeface("Microsoft YaHei UI"), 28, Brushes.Black, 1);
                dc.DrawText(text, new Point(70, 100));
            }
            var bitmap = new RenderTargetBitmap(1280, 720, 96, 96, PixelFormats.Pbgra32); bitmap.Render(demo); bitmap.Freeze();
            window.UpdatePreview(bitmap, 0); window.UpdateFocus(State(MediaCaptureFocusState.Searching));
            Click(window.BeginButton); await Idle();
            Check(window.ConfirmButton.IsEnabled, "发送请求开始计时，慢对焦命令未完成时仍可人工确认");
            var before = GC.GetAllocatedBytesForCurrentThread(); for(var i = 0; i < 1000; i++)window.UpdatePreview(bitmap, 0);
            Check(GC.GetAllocatedBytesForCurrentThread() - before < 100_000, "校准画面复用位图，千次刷新不复制完整图像");
            window.UpdatePreview(bitmap, 90); before = GC.GetAllocatedBytesForCurrentThread();
            for(var i = 0; i < 1000; i++)window.UpdatePreview(bitmap, 90);
            Check(GC.GetAllocatedBytesForCurrentThread() - before < 100_000, "竖屏预览复用旋转变换，避免每帧新建对象");
            window.UpdatePreview(bitmap, 0);
            window.UpdateFreshness(false); Click(window.ConfirmButton);
            Check(!window.ConfirmButton.IsEnabled && !window.Saved, "旧画面无法确认本次清晰");
            window.UpdateFreshness(true); Click(window.ConfirmButton); Click(window.BeginButton);
            Check(calls == 1 && !window.BeginButton.IsEnabled, "反复点按不会堆积硬件对焦命令");
            wait.SetResult(); await Idle();
            Check(window.BeginButton.IsEnabled, "设备命令结束后可继续下一轮");
            for(var i = 0; i < 2; i++) { Click(window.BeginButton); await Idle(); Click(window.ConfirmButton); }
            Check(window.CloseButton.Content.Equals("保存结果") && !window.Saved, "完成三次后明确保存，未确认前不写入");
            window.UpdateLayout(); SavePreview(window, Path.Combine(directory, "calibration.png"));
            Click(window.CloseButton);
            Check(window.Saved && result is { Valid: true } && result.Samples.Length == 3 && result.MaxSeconds >= 6, "慢设备完整三次人工确认与保存成功");
        }
        finally { window.Close(); wait.TrySetResult(); }
        var cancelWindow = new FocusCalibrationWindow("cancel", "native", "取消样本", (started, ct) => { started(Stopwatch.GetTimestamp()); return Task.Delay(Timeout.Infinite, ct); }, _ => throw new Exception("不应保存"));
        try
        {
            cancelWindow.Show(); Click(cancelWindow.BeginButton); await Idle();
            cancelWindow.InvalidateConnection(); Click(cancelWindow.ConfirmButton); Click(cancelWindow.CloseButton); await Idle();
            Check(!cancelWindow.Saved && !FocusCalibrationStore.Read(path).Any(p => p.DeviceId == "cancel"), "断开或切换会取消测量并保留已有结果");
        }
        finally { cancelWindow.Close(); }
        FocusCalibrationProfile? manual = null;
        var manualWindow = new FocusCalibrationWindow("manual", "native", "人工计时样本", null, p => manual = p);
        try
        {
            manualWindow.Show();
            for(var i = 0; i < 3; i++) { Click(manualWindow.BeginButton); await Task.Delay(180); Click(manualWindow.ConfirmButton); }
            Click(manualWindow.CloseButton);
            Check(manual is { Valid: true } && manual.Samples.All(s => !s.CommandTriggered && s.HardwareSeconds is null), "不提供对焦控制的设备可完成人工三次计时，明确区分数据来源");
        }
        finally { manualWindow.Close(); }
        File.WriteAllText(Path.Combine(directory, "checks.json"), JsonSerializer.Serialize(new { Passed = passed, Scope = "合成状态与WPF流程；未验证学校展台驱动的对焦状态可靠性" }, new JsonSerializerOptions { WriteIndented = true }));
    }
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static async Task Idle() { await Task.Delay(20); await Application.Current.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle); }
    private static void SavePreview(Window window, string path)
    {
        var content = (FrameworkElement)window.Content; content.UpdateLayout();
        var width = (int)Math.Ceiling(content.ActualWidth + content.Margin.Left + content.Margin.Right);
        var height = (int)Math.Ceiling(content.ActualHeight + content.Margin.Top + content.Margin.Bottom);
        var bmp = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        var background = new DrawingVisual(); using(var dc = background.RenderOpen())dc.DrawRectangle(window.Background, null, new Rect(0,0,width,height));
        bmp.Render(background); bmp.Render(content);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bmp)); using var file = File.Create(path); png.Save(file);
    }
}
