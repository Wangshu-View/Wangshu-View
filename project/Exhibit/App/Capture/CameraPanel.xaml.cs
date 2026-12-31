using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Exhibit.Core;
namespace Exhibit.App.Capture;
public partial class CameraPanel : UserControl
{
    public static readonly DependencyProperty IsQuickPanelProperty=DependencyProperty.Register(nameof(IsQuickPanel),typeof(bool),typeof(CameraPanel),new PropertyMetadata(false));
    public bool IsQuickPanel { get=>(bool)GetValue(IsQuickPanelProperty);set=>SetValue(IsQuickPanelProperty,value); }
    private bool _loading;
    private readonly List<DispatcherTimer> _timers = new();
    private readonly Dictionary<string, CameraParameter> _pending = new();
    public CameraPanel()
    {
        InitializeComponent(); SetTransform(CameraPreferences.Load());
        Unloaded += (_,_) => FlushParameters();
    }
    public CameraDevice? Device => Devices.SelectedItem as CameraDevice;
    public CaptureMode? Mode => Formats.SelectedItem as CaptureMode;
    public bool HasOpenDropDown => Devices.IsDropDownOpen || Formats.IsDropDownOpen || Orientation.IsDropDownOpen || Rotation.IsDropDownOpen;
    internal bool OwnsDropDownInput(DependencyObject? source)
    {
        if(source is null||!HasOpenDropDown)return false;
        foreach(var combo in new[]{Devices,Formats,Orientation,Rotation})
            if(combo.IsDropDownOpen&&combo.Template.FindName("PART_Popup",combo) is System.Windows.Controls.Primitives.Popup {Child:{ } child}&&Controls.UiTree.Contains(child,source))return true;
        return false;
    }
    internal void CloseDropDowns()
    { Devices.IsDropDownOpen=Formats.IsDropDownOpen=Orientation.IsDropDownOpen=Rotation.IsDropDownOpen=false; }
    public string Direction => new[]{"Portrait","Landscape","Native"}[Math.Clamp(Orientation.SelectedIndex,0,2)];
    public int Angle => Math.Max(0, Rotation.SelectedIndex) * 90;
    public event Action? ConnectRequested;
    internal event Action? RetryRequested;
    private void RetryCamera(object sender, RoutedEventArgs e) => RetryRequested?.Invoke();
    private void OpenPrivacy(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:privacy-webcam")
                { UseShellExecute = true })?.Dispose();
        }
        catch (Exception error)
        {
            Info.Text = "请在 Windows 设置中搜索“相机隐私设置”。";
            Info.ToolTip = error.Message;
        }
    }
    internal void ShowRecovery(bool denied, bool needsConsent = false)
    {
        RetryButton.Content = needsConsent ? "请求权限" : "重新连接";
        Recovery.Columns = denied ? 2 : 1;
        Privacy.Visibility = denied ? Visibility.Visible : Visibility.Collapsed;
        Recovery.Visibility = Visibility.Visible;
    }
    public event Action? LockRequested;
    public event Action? RefocusRequested;
    public event Action? CalibrationRequested;
    private void CalibrateFocus(object sender, RoutedEventArgs e) => CalibrationRequested?.Invoke();
    public void SetFocusStatus(CameraFocusStatus status)
    { FocusStatusLabel.Text = status.Label; FocusStatusLabel.ToolTip = status.Error ?? "此处为设备报告的对焦状态，不等同于图像清晰度检测。"; }
    public void SetCalibrationSummary(string? device, string? mode)
    {
        var profile = device is null || mode is null ? null : FocusCalibrationStore.Find(device, mode);
        CalibrationSummary.Text = profile is null ? "用文字纸测量三次，记录这台设备的对焦参考时长。请在可见实况下开始。"
            : $"人工参考 {profile.TypicalSeconds:0.0} 秒（{profile.MinSeconds:0.0}–{profile.MaxSeconds:0.0} 秒）。当前设备与档位已记忆，可重新测量。";
    }
    public event Action? PresentationChanged;
    public event Action<string, CameraParameter>? ParameterChanged;
    public void SetDevices(IReadOnlyList<CameraDevice> devices, string? selectedId = null)
    {
        _loading = true;
        try { var id = selectedId ?? Device?.Id ?? CameraPreferences.Load()?.DeviceId; Devices.ItemsSource = devices; Devices.SelectedItem = devices.FirstOrDefault(d => d.Matches(id)) ?? devices.FirstOrDefault(); }
        finally { _loading = false; }
    }
    public void SetModes(IReadOnlyList<CaptureMode> modes, CaptureMode? selected)
    { _loading = true; try { Formats.ItemsSource = modes; Formats.SelectedItem = selected; } finally { _loading = false; } }
    public void SelectDevice(CameraDevice device) { _loading = true; try { Devices.SelectedItem = Devices.Items.Cast<CameraDevice>().FirstOrDefault(d=>d.Id==device.Id); } finally { _loading = false; } }
    public void SelectMode(CaptureMode? mode) { _loading = true; try { Formats.SelectedItem = mode; } finally { _loading = false; } }
    public void SetTransform(CameraPreference? preference)
    { _loading = true; try { Orientation.SelectedIndex = preference?.Orientation switch { "Landscape"=>1,"Native"=>2,_=>0 }; Rotation.SelectedIndex = Math.Clamp((preference?.Rotation??0)/90,0,3); } finally { _loading = false; } }
    public void SetInfo(string message, bool focusSupported = false)
    {
        Recovery.Visibility = Visibility.Collapsed;
        var connected=Device is { } device && message.StartsWith(device.Name+"\n",StringComparison.Ordinal);
        Info.Text=IsQuickPanel?(connected?"设备已连接":message.Split('\n')[0]):message;
        Info.ToolTip=message;LockButton.IsEnabled=FocusButton.IsEnabled=focusSupported;
    }
    public void SetAdjustments(IReadOnlyList<CameraAdjustment> adjustments)
    {
        foreach(var timer in _timers) timer.Stop(); _timers.Clear(); _pending.Clear(); Parameters.Children.Clear();
        if(IsQuickPanel)return;
        if(adjustments.Count==0)
        {
            var hint=new TextBlock { Text="当前设备没有可调整的系统参数。", TextWrapping=TextWrapping.Wrap, FontSize=11 };
            hint.SetResourceReference(TextBlock.ForegroundProperty,"TextSecondary");Parameters.Children.Add(hint);
        }
        foreach(var a in adjustments)
        {
            var header = new DockPanel { Margin=new Thickness(0,6,0,2) };
            var number = new TextBlock { Text=$"{a.Value:0.##}", FontSize=11, VerticalAlignment=VerticalAlignment.Center }; DockPanel.SetDock(number,Dock.Right); header.Children.Add(number);
            var auto = new CheckBox { Content="自动", IsChecked=a.Automatic, Visibility=a.AutoSupported?Visibility.Visible:Visibility.Collapsed, FontSize=11, Margin=new Thickness(8,0,12,0), VerticalContentAlignment=VerticalAlignment.Center }; DockPanel.SetDock(auto,Dock.Right); header.Children.Add(auto); header.Children.Add(new TextBlock { Text=a.Name, FontSize=12, VerticalAlignment=VerticalAlignment.Center });
            var slider = new Slider { Minimum=a.Minimum, Maximum=a.Maximum, Value=a.Value, TickFrequency=Math.Max(a.Step,.001), IsSnapToTickEnabled=a.Step>0, IsEnabled=!a.Automatic, Style=(Style)FindResource("SettingsSlider") };
            var timer = new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(280) }; _timers.Add(timer);
            void Submit() { timer.Stop(); if(_pending.Remove(a.Key,out var value)) ParameterChanged?.Invoke(a.Key,value); }
            void Schedule() { number.Text=$"{slider.Value:0.##}"; slider.IsEnabled=auto.IsChecked!=true; _pending[a.Key]=new(slider.Value,auto.IsChecked==true); timer.Stop(); timer.Start(); }
            timer.Tick+=(_,_)=>Submit(); slider.ValueChanged+=(_,_)=>Schedule();auto.Checked+=(_,_)=>Schedule();auto.Unchecked+=(_,_)=>Schedule();
            System.Windows.Automation.AutomationProperties.SetName(slider,a.Name);
            Parameters.Children.Add(header);Parameters.Children.Add(slider);
        }
    }
    public void FlushParameters()
    { foreach(var timer in _timers)timer.Stop();var pending=_pending.ToArray();_pending.Clear();foreach(var pair in pending)ParameterChanged?.Invoke(pair.Key,pair.Value); }
    private void DeviceChanged(object sender, SelectionChangedEventArgs e)
    { if(!_loading && IsLoaded && Device is not null) { SetModes(Array.Empty<CaptureMode>(),null); ConnectRequested?.Invoke(); } }
    private void FormatChanged(object sender, SelectionChangedEventArgs e) { if(!_loading && IsLoaded && Mode is not null)ConnectRequested?.Invoke(); }
    private void TransformChanged(object sender, SelectionChangedEventArgs e) { if(!_loading && IsLoaded)PresentationChanged?.Invoke(); }
    private void LockFocus(object sender, RoutedEventArgs e) => LockRequested?.Invoke();
    private void Refocus(object sender, RoutedEventArgs e) => RefocusRequested?.Invoke();
    private void RotateLeft(object sender,RoutedEventArgs e)=>Rotation.SelectedIndex=(Math.Max(0,Rotation.SelectedIndex)+3)%4;
    private void RotateRight(object sender,RoutedEventArgs e)=>Rotation.SelectedIndex=(Math.Max(0,Rotation.SelectedIndex)+1)%4;
}
