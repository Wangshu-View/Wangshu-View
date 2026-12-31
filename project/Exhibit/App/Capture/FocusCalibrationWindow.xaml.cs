using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Exhibit.App.Capture;

public partial class FocusCalibrationWindow : Window
{
    private readonly string _deviceId, _modeId;
    private readonly Func<Action<long>, CancellationToken, Task>? _refocus;
    private readonly Action<FocusCalibrationProfile> _saveProfile;
    private readonly List<FocusCalibrationSample> _samples = [];
    private readonly DispatcherTimer _clock;
    private readonly CancellationTokenSource _lifetime = new();
    private FocusCalibrationTrial? _trial;
    private bool _commandRunning, _closed, _manual, _unavailable;
    private CameraFocusStatus _state = new(false, false, null);
    private bool _fresh = true;
    private int _zoom = 1;
    private int _rotation;
    public bool Saved { get; private set; }

    public FocusCalibrationWindow(string deviceId, string modeId, string deviceLabel,
        Func<Action<long>, CancellationToken, Task>? refocus, Action<FocusCalibrationProfile>? saveProfile = null)
    {
        _deviceId = deviceId; _modeId = modeId; _refocus = refocus; _manual = refocus is null;
        _saveProfile = saveProfile ?? FocusCalibrationStore.Save;
        InitializeComponent(); DeviceLabel.Text = deviceLabel;
        MaxHeight = SystemParameters.WorkArea.Height; MaxWidth = SystemParameters.WorkArea.Width;
        if (_manual) ExplainManual();
        _clock = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
        _clock.Tick += Tick;
        Closing += (_, _) => { _closed = true; _lifetime.Cancel(); _clock.Stop(); PreviewImage.Source = null; };
        Closed += (_, _) => _lifetime.Dispose();
        KeyDown += (_, e) => { if(e.Key == System.Windows.Input.Key.Escape) { e.Handled = true; Close(); } };
    }

    public void UpdatePreview(BitmapSource? bitmap, int rotation)
    {
        if (_closed) return;
        if (!ReferenceEquals(PreviewImage.Source, bitmap)) PreviewImage.Source = bitmap;
        if (_rotation != rotation)
        {
            _rotation = rotation;
            if (rotation == 0) PreviewImage.LayoutTransform = Transform.Identity;
            else { var transform = new RotateTransform(rotation); transform.Freeze(); PreviewImage.LayoutTransform = transform; }
            ResizePreview(this, null!);
        }
    }

    public void UpdateFocus(CameraFocusStatus state)
    {
        if (_closed) return;
        _state = state; NativeStatus.Text = state.Label + (_fresh ? "" : " · 画面暂未更新");
        _trial?.Observe(state, Stopwatch.GetTimestamp());
    }

    public void UpdateFreshness(bool fresh)
    {
        _fresh = fresh;
        ConfirmButton.IsEnabled = fresh && _trial is not null && !_unavailable;
        NativeStatus.Text = _state.Label + (fresh ? "" : " · 画面暂未更新，请等待新画面");
    }

    public void InvalidateConnection()
    {
        if (_closed || _unavailable) return;
        _unavailable = true; _trial = null; _clock.Stop(); _lifetime.Cancel();
        BeginButton.IsEnabled = ConfirmButton.IsEnabled = false;
        RoundStatus.Text = "画面已暂停，请关闭后重新校准";
        Hint.Text = "断开、最小化或切换设备会取消本轮测量，原有校准记录保留。";
        CloseButton.Content = "关闭";
    }

    private void ExplainManual()
    {
        Instructions.Text = "设备未提供可控对焦。请轻移文字纸或使用展台自带对焦键触发对焦，看到开始变焦时点「开始计时」；小字清楚、停止来回变焦后点「已清晰」。每次都需重新触发，共三次。";
        BeginButton.Content = "开始计时";
        Hint.Text = "人工计时包含观察和点击的反应时间。固定焦距或无法触发对焦时可取消。";
    }

    private async void BeginTrial(object sender, RoutedEventArgs e)
    {
        if (_closed || _unavailable || _trial is not null || _commandRunning) return;
        if (_samples.Count == 3)
        {
            _samples.Clear(); ResultSummary.Text = ""; CloseButton.Content = "取消";
            BeginButton.Content = _manual ? "开始计时" : "开始测量";
        }
        BeginButton.IsEnabled = false;
        if (_manual) { StartClock(Stopwatch.GetTimestamp(), false); return; }
        _commandRunning = true; RoundStatus.Text = "正在向设备发送对焦请求…";
        try
        {
            await _refocus!(stamp => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_closed && !_unavailable && !_lifetime.IsCancellationRequested) StartClock(stamp, true);
            })), _lifetime.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (_closed || _unavailable) return;
            _trial = null; _clock.Stop(); ConfirmButton.IsEnabled = false; _manual = true; ExplainManual();
            RoundStatus.Text = "设备未完成对焦请求，可改用人工计时"; Hint.ToolTip = error.Message;
        }
        finally
        {
            _commandRunning = false;
            if (!_closed && !_unavailable) BeginButton.IsEnabled = _trial is null;
        }
    }

    private void StartClock(long stamp, bool commandTriggered)
    {
        _trial = new(stamp, commandTriggered); ConfirmButton.IsEnabled = _fresh;
        Hint.Text = "等小字边缘清楚、停止来回变焦后点「已清晰」。设备状态仅供参考，请以看到的文字为准。";
        _clock.Start(); Tick(null, EventArgs.Empty);
    }

    private void Tick(object? sender, EventArgs e)
    {
        if (_trial is null) return;
        var elapsed = _trial.Elapsed(Stopwatch.GetTimestamp());
        RoundStatus.Text = $"第 {_samples.Count + 1} / 3 次 · {elapsed:0.0} 秒";
        if (elapsed <= 60) return;
        _trial = null; _clock.Stop(); ConfirmButton.IsEnabled = false;
        BeginButton.IsEnabled = !_commandRunning;
        Hint.Text = "本次已超过 60 秒，不计入结果。可重新测量或取消；不会自动记为已清晰。";
    }

    private void ConfirmTrial(object sender, RoutedEventArgs e)
    {
        if (_trial is null || _closed || _unavailable || !_fresh) return;
        try { _samples.Add(_trial.Confirm(Stopwatch.GetTimestamp())); }
        catch (InvalidOperationException error) { Hint.Text = error.Message; return; }
        _trial = null; _clock.Stop(); ConfirmButton.IsEnabled = false;
        ResultSummary.Text = string.Join("　", _samples.Select((s, i) => $"第 {i + 1} 次 {s.ObservedSeconds:0.0}s"));
        if (_samples.Count < 3)
        {
            RoundStatus.Text = $"准备第 {_samples.Count + 1} / 3 次";
            BeginButton.Content = _manual ? "开始计时" : "再测一次";
            BeginButton.IsEnabled = !_commandRunning;
            Hint.Text = _commandRunning ? "已记录，请等待设备结束本次对焦命令。" : "保持光线与高度一致，重新触发对焦后测下一次。";
            return;
        }
        var profile = Profile();
        RoundStatus.Text = $"参考 {profile.TypicalSeconds:0.0} 秒 · 波动 {profile.MinSeconds:0.0}–{profile.MaxSeconds:0.0} 秒";
        Hint.Text = "包含观察与点击反应时间，不能保证每张到点即清楚。仅保存到当前设备及采集档位。";
        BeginButton.Content = "重新测量"; BeginButton.IsEnabled = !_commandRunning; CloseButton.Content = "保存结果";
    }

    private FocusCalibrationProfile Profile() => new(_deviceId, _modeId, _samples.ToArray(), DateTimeOffset.UtcNow);
    private void Finish(object sender, RoutedEventArgs e)
    {
        if (_samples.Count == 3 && !_unavailable)
        {
            try { _saveProfile(Profile()); Saved = true; }
            catch (Exception error) { Hint.Text = "结果未保存：" + error.Message; return; }
        }
        Close();
    }
    private void ToggleZoom(object sender, RoutedEventArgs e)
    { _zoom = _zoom == 1 ? 2 : 1; ZoomButton.Content = _zoom == 1 ? "放大文字" : "适合窗口"; ResizePreview(sender, null!); }
    private void ResizePreview(object sender, SizeChangedEventArgs e)
    {
        if (PreviewHost is null) return;
        var width = Math.Max(1, PreviewHost.ActualWidth - 20) * _zoom;
        var height = Math.Max(1, PreviewHost.ActualHeight - 20) * _zoom;
        PreviewImage.Width = _rotation is 90 or 270 ? height : width;
        PreviewImage.Height = _rotation is 90 or 270 ? width : height;
    }
}
