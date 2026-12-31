using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Exhibit.App.Audio;
namespace Exhibit.App.Preferences;
public partial class AppearanceSettingsView : UserControl
{
    internal void PrepareThemeReview(string id) => Theme.SelectedItem=ThemeManager.Choices.First(t=>t.Id==id);
    private bool _loading;
    private readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer _scaleSave = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private int? _pendingScalePercent;
    private bool _draggingScale;
    private MainWindow? PreviewOwner => Window.GetWindow(this)?.Owner as MainWindow;

    public AppearanceSettingsView()
    {
        InitializeComponent(); _loading = true;
        var settings = PresentationSettings.Current;
        InterfaceMotion.IsChecked = settings.InterfaceTransitions;
        MainInterfaceScale.Minimum = PresentationSettings.MinimumMainInterfacePercent;
        MainInterfaceScale.Maximum = PresentationSettings.MaximumMainInterfacePercent;
        MainInterfaceScale.TickFrequency = MainInterfaceScale.SmallChange = PresentationSettings.MainInterfacePercentStep;
        MainInterfaceScale.LargeChange = 2 * PresentationSettings.MainInterfacePercentStep;
        MainInterfaceScale.Value = settings.MainInterfacePercent;
        Theme.ItemsSource = ThemeManager.Choices; Theme.SelectedItem = ThemeManager.Choices.FirstOrDefault(t => t.Id == settings.Theme) ?? ThemeManager.Choices[0];
        SolidIcons.IsChecked=settings.IconStyle!="layered";LayeredIcons.IsChecked=settings.IconStyle=="layered";
        SelectionFill.IsChecked=settings.SelectionBackground;SelectionEffect.SelectedIndex=settings.SelectionIconEffect switch {"none"=>0,"theme"=>2,_=>1};
        Sounds.IsChecked = settings.SoundEnabled; Volume.Value = settings.EffectiveShutterVolume; PageVolume.Value = settings.EffectivePageVolume;
        ReloadOutputs(); Cue.ItemsSource = new[] { "低沉快门", "轻柔翻页" }; Cue.SelectedIndex = 0;
        _loading = false;
        _save.Tick += (_, _) => Store();
        _scaleSave.Tick += (_, _) => SaveMainInterfaceScale();
        Unloaded += (_, _) => FlushPending();
    }
    private void ReloadOutputs()
    {
        var selected = (Outputs.SelectedItem as SoundDevice)?.Id ?? PresentationSettings.Current.OutputDevice ?? "none";
        var items = new List<SoundDevice> { new("none", "不播放 · 请选择设备", 0) }; items.AddRange(SoundFeedback.Devices());
        if (!items.Any(d=>d.Id==selected)) items.Add(new(selected,"已选择的设备未连接",0));
        var old = _loading; _loading = true; try { Outputs.ItemsSource=items;Outputs.SelectedItem=items.First(d=>d.Id==selected); } finally { _loading=old; }
    }
    private void OutputOpened(object? sender, EventArgs e)=>ReloadOutputs();
    private void ThemeChanged(object sender, SelectionChangedEventArgs e) { if(!_loading && IsLoaded)Store(); }
    private void IconStyleChanged(object sender,RoutedEventArgs e) { if(!_loading && IsLoaded && sender is RadioButton {IsChecked:true})Store(); }
    private void SoundChanged(object sender, RoutedEventArgs e) { if(!_loading && IsLoaded)Store(); }
    private void OutputChanged(object sender, SelectionChangedEventArgs e) { if(!_loading && IsLoaded)Store(); }
    private void SelectionChanged(object sender,RoutedEventArgs e) { if(!_loading && IsLoaded)Store(); }
    private void SelectionEffectChanged(object sender,SelectionChangedEventArgs e) { if(!_loading && IsLoaded)Store(); }
    private void MainInterfaceScaleChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || !IsLoaded) return;
        var percent = (int)e.NewValue;
        _pendingScalePercent = percent;
        PreviewOwner?.PreviewInterfaceScale(percent);
        _scaleSave.Stop();
        if (!_draggingScale) _scaleSave.Start();
    }

    private void MainInterfaceScaleDragStarted(object sender, DragStartedEventArgs e)
    {
        _draggingScale = true;
        _scaleSave.Stop();
    }

    private void MainInterfaceScaleDragCompleted(object sender, DragCompletedEventArgs e)
    {
        _draggingScale = false;
        SaveMainInterfaceScale();
    }

    private void SaveMainInterfaceScale()
    {
        _scaleSave.Stop();
        if (_pendingScalePercent is not int percent) return;
        _pendingScalePercent = null;
        try
        {
            var current = PresentationSettings.Current;
            if (current.MainInterfacePercent != percent)
                PresentationSettings.Save(current with { MainInterfacePercent = percent });
        }
        catch (Exception error)
        {
            _loading = true;
            try { MainInterfaceScale.Value = PresentationSettings.Current.MainInterfacePercent; }
            finally { _loading = false; }
            MessageBox.Show(Window.GetWindow(this), "主界面缩放未保存：" + error.Message, "望舒展台");
        }
        finally { PreviewOwner?.PreviewInterfaceScale(null); }
    }
    private void VolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    { if(VolumeValue is not null)VolumeValue.Text=$"{e.NewValue:P0}";if(_loading||!IsLoaded)return;_save.Stop();_save.Start(); }
    private void PageVolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    { if(PageVolumeValue is not null)PageVolumeValue.Text=$"{e.NewValue:P0}";if(_loading||!IsLoaded)return;_save.Stop();_save.Start(); }
    private void Store()
    {
        _save.Stop();
        try
        {
            var output=(Outputs.SelectedItem as SoundDevice)?.Id;
            PresentationSettings.Save(PresentationSettings.Current with
            {
                Theme = (Theme.SelectedItem as ThemeChoice)?.Id ?? "qinghui",
                SoundEnabled = Sounds.IsChecked == true,
                OutputDevice = output == "none" ? null : output,
                Volume = Volume.Value,
                ShutterVolume = Volume.Value,
                PageVolume = PageVolume.Value,
                IconStyle = LayeredIcons.IsChecked == true ? "layered" : "solid",
                SelectionBackground = SelectionFill.IsChecked == true,
                SelectionIconEffect = (SelectionEffect.SelectedItem as ComboBoxItem)?.Tag as string ?? "layered",
                InterfaceTransitions = InterfaceMotion.IsChecked == true
            });
            SoundStatus.Text=Sounds.IsChecked==true && output=="none" ? "请选择音效输出设备。" : "设置已保存";
        }
        catch(Exception error){SoundStatus.Text="设置未保存："+error.Message;}
    }
    internal void FlushPending()
    {
        if (_save.IsEnabled) Store();
        SaveMainInterfaceScale();
    }
    internal async Task CheckAsync(Action<bool,string> check)
    {
        check(InterfaceMotion.IsChecked == true && PresentationSettings.Current.InterfaceTransitions, "旧配置默认启用操作过渡动画");
        InterfaceMotion.IsChecked = false;
        check(!PresentationSettings.Current.InterfaceTransitions, "可以关闭面板和按钮过渡动画");
        InterfaceMotion.IsChecked = true;
        check(LayeredIcons.IsChecked==true && PresentationSettings.Current.IconStyle=="layered","未指定图标时默认使用 B 叠层图标");
        SelectionFill.IsChecked=false;check(!PresentationSettings.Current.SelectionBackground&&Controls.DockAppearance.Instance.BackgroundVisibility==Visibility.Collapsed,"可关闭底栏选中底色");
        SelectionEffect.SelectedIndex=2;check(PresentationSettings.Current.SelectionIconEffect=="theme","主题色填充即时保存");
        SelectionEffect.SelectedIndex=0;check(PresentationSettings.Current.SelectionIconEffect=="none","可关闭图标选中效果");
        SelectionFill.IsChecked=true;SelectionEffect.SelectedIndex=1;check(PresentationSettings.Current.SelectionBackground&&PresentationSettings.Current.SelectionIconEffect=="layered","可恢复小叠层与浅色底板");
        SolidIcons.IsChecked=true;
        check(PresentationSettings.Current.IconStyle=="solid","选择实心图标立即保存");
        LayeredIcons.IsChecked=true;
        check(PresentationSettings.Current.IconStyle=="layered","选择 B 层叠图标立即保存");
        Theme.IsDropDownOpen=true;Theme.SelectedItem=ThemeManager.Choices[2];Theme.IsDropDownOpen=false;
        check(PresentationSettings.Current.Theme=="sage" && PresentationSettings.Current.IconStyle=="layered","切换主题即时保存并保留 B 图标风格");
        Volume.Value=.52;await WaitSavedAsync(()=>Math.Abs(PresentationSettings.Current.Volume-.52)<.001);
        check(Math.Abs(PresentationSettings.Current.Volume-.52)<.001,"音量滑杆延迟保存");
        Sounds.IsChecked=true;
        check(PresentationSettings.Current.SoundEnabled&&PresentationSettings.Current.OutputDevice is null,"启用音效仍须明确选择输出设备");
        var device=SoundFeedback.Devices().FirstOrDefault(d=>d.Id!="default");
        if(device is not null)
        {
            Outputs.SelectedItem=Outputs.Items.Cast<SoundDevice>().First(d=>d.Id==device.Id);ReloadOutputs();
            check(PresentationSettings.Current.OutputDevice==device.Id && (Outputs.SelectedItem as SoundDevice)?.Id==device.Id,"音频设备记忆稳定标识且刷新后保持选择");
        }
        check(string.IsNullOrEmpty(SoundFeedback.LastError),"设置音效不会触发试听或播放");
        SolidIcons.IsChecked=true;check(PresentationSettings.Current.IconStyle=="solid","可切回 A 实心图标");
        PageVolume.Value=.18;await WaitSavedAsync(()=>Math.Abs(PresentationSettings.Current.EffectivePageVolume-.18)<.001);
        check(Math.Abs(PresentationSettings.Current.EffectivePageVolume-.18)<.001 && Math.Abs(PresentationSettings.Current.EffectiveShutterVolume-.52)<.001,"两种音效分别保存音量互不影响");
        check(Cue.Items.Count==2,"试听列表仅保留快门与翻页");
        Volume.Value=.61; // Window closing must flush this before the debounce interval elapses.
    }
    private static async Task WaitSavedAsync(Func<bool> saved)
    {
        var elapsed=System.Diagnostics.Stopwatch.StartNew();
        while(!saved()) { if(elapsed.Elapsed.TotalSeconds>3)throw new TimeoutException("音量设置未及时保存");await Task.Delay(30); }
    }
    private async void Audition(object sender,RoutedEventArgs e)
    {
        Store(); var output=PresentationSettings.Current.OutputDevice;
        SoundStatus.Text=await SoundFeedback.PlayAsync((SoundCue)Math.Max(0,Cue.SelectedIndex),output,Cue.SelectedIndex == 0 ? Volume.Value : PageVolume.Value)??"试听完成";
    }
}
