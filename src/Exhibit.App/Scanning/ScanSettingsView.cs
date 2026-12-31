using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Exhibit.Scanning.Experimental;
namespace Exhibit.App.Scanning;
public sealed class ScanSettingsView : UserControl
{
    private bool _loading, _dirty;
    private ScanPreset _activePreset = ScanPreset.Comfortable;
    private static readonly ScanPreset[] VisiblePresets = [ScanPreset.Comfortable,ScanPreset.Clean];
    private readonly ComboBox _preset = new() { ItemsSource = new[] { "自然作业", "纯净作业" } };
    private readonly CheckBox _automatic = new() { Content = "拍照后自动处理（取消即“不处理”）", Margin = new Thickness(0,12,0,0) };
    private readonly CheckBox _paperLight = new() {Content="纸面光照增强（试用）",Margin=new Thickness(0,12,0,0)};
    private readonly TextBlock _paperLightHint = new() {Text="先校正纸面光照，再按下方参数增强。后台处理时间会增加。",TextWrapping=TextWrapping.Wrap,FontSize=11,Margin=new Thickness(25,6,0,0)};
    private readonly Slider[] _sliders = new Slider[4];
    private readonly TextBlock[] _values = new TextBlock[4];
    private readonly TextBlock _custom = new() { Margin = new Thickness(0,6,0,14) };
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    public ScanSettingsView()
    {
        var secondary=(Brush)FindResource("TextSecondary");
        _preset.Style=(Style)FindResource("Field");_custom.Foreground=secondary;
        var panel=new StackPanel();
        panel.Children.Add(new TextBlock { Text="扫描处理", FontSize=21, FontWeight=FontWeights.SemiBold });panel.Children.Add(_custom);
        var presetCard=new StackPanel();presetCard.Children.Add(new TextBlock { Text="处理预设", FontWeight=FontWeights.SemiBold, Margin=new Thickness(0,0,0,10) });presetCard.Children.Add(_preset);presetCard.Children.Add(_automatic);panel.Children.Add(Card(presetCard));
        _paperLightHint.Foreground=secondary;presetCard.Children.Add(_paperLight);presetCard.Children.Add(_paperLightHint);
        var tuning=new StackPanel();var names=new[]{"纸面明亮度","微暖纸色","字迹增强","背景净化"};var min=new[]{220d,0,0,0};var max=new[]{248d,1,.4,1};
        for(var i=0;i<4;i++)
        {
            var row=new DockPanel { Margin=new Thickness(0,i==0?0:10,0,4) };
            _values[i]=new TextBlock { Foreground=secondary, HorizontalAlignment=HorizontalAlignment.Right };DockPanel.SetDock(_values[i],Dock.Right);row.Children.Add(_values[i]);row.Children.Add(new TextBlock{Text=names[i]});tuning.Children.Add(row);
            var slider=new Slider { Minimum=min[i], Maximum=max[i], SmallChange=(max[i]-min[i])/100, LargeChange=(max[i]-min[i])/10, Style=(Style)FindResource("SettingsSlider") };
            _sliders[i]=slider;tuning.Children.Add(slider);slider.ValueChanged+=(_,_)=>ScheduleSave();
        }
        panel.Children.Add(Card(tuning));
        var reset=new Button { Content="恢复当前预设默认值", HorizontalAlignment=HorizontalAlignment.Left, Style=(Style)FindResource("SmallButton") };
        reset.Click+=(_,_)=>Store(new(ScanOptions.For(_activePreset),_automatic.IsChecked==true));panel.Children.Add(reset);
        panel.Children.Add(new TextBlock { Text="每个预设分别自动保存，只影响后续任务。自然作业保留浅字和彩色；纯净作业强化纸底与字迹，浅铅笔建议使用自然作业。", TextWrapping=TextWrapping.Wrap, Foreground=secondary, Margin=new Thickness(0,12,0,12), FontSize=12 });
        Controls.ButtonGlyph.SetIcon(reset,"Undo");
        foreach(var text in DescendantText(panel))if(text.Foreground==secondary)text.SetResourceReference(TextBlock.ForegroundProperty,"TextSecondary");
        Content=new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,PanningMode=PanningMode.VerticalOnly};
        _preset.SelectionChanged+=(_,_)=>{if(!_loading&&IsLoaded&&_preset.SelectedIndex>=0){var choice=VisiblePresets[_preset.SelectedIndex];Flush();var state=ScanTuning.Load();Store(new(ScanTuning.ForPreset(state,choice),_automatic.IsChecked==true));}};
        _automatic.Checked+=(_,_)=>ScheduleSave();_automatic.Unchecked+=(_,_)=>ScheduleSave();
        _paperLight.Checked+=(_,_)=>{ScheduleSave();Flush();};_paperLight.Unchecked+=(_,_)=>{ScheduleSave();Flush();};
        _saveTimer.Tick+=(_,_)=>Flush();Unloaded+=(_,_)=>Flush();Loaded+=(_,_)=>Display(ScanTuning.Load());Display(ScanTuning.Load());
    }
    private static IEnumerable<TextBlock> DescendantText(DependencyObject parent)
    { for(var i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++){var child=VisualTreeHelper.GetChild(parent,i);if(child is TextBlock text)yield return text;foreach(var descendant in DescendantText(child))yield return descendant;} }
    private Border Card(UIElement content)=>new(){Child=content,Style=(Style)FindResource("SettingsCard")};
    private ScanTuningState Read()=>new(new(_activePreset,_sliders[0].Value,_sliders[1].Value,_sliders[2].Value,_sliders[3].Value,_activePreset==ScanPreset.Clean&&_paperLight.IsChecked==true),_automatic.IsChecked==true);
    private void UpdateValues()
    {
        for(var i=0;i<4;i++)_values[i].Text=i==0?$"{_sliders[i].Value:0}":$"{_sliders[i].Value*100:0}%";
        foreach(var slider in _sliders)slider.IsEnabled=true;
        _paperLight.Visibility=_paperLightHint.Visibility=_activePreset==ScanPreset.Clean?Visibility.Visible:Visibility.Collapsed;
        _custom.Text=Read().Options==ScanOptions.For(_activePreset)?"默认参数 · 自动保存":"自定义参数 · 自动保存";
    }
    private void Display(ScanTuningState state)
    {
        _loading=true;try{_activePreset=state.Options.Preset;_preset.SelectedIndex=Array.IndexOf(VisiblePresets,_activePreset);_automatic.IsChecked=state.AutoQueue;_paperLight.IsChecked=state.Options.DocResPaperLight;var values=new[]{state.Options.PaperBrightness,state.Options.Warmth,state.Options.InkStrength,state.Options.BackgroundStrength};for(var i=0;i<4;i++)_sliders[i].Value=values[i];UpdateValues();}finally{_loading=false;}
    }
    private void Store(ScanTuningState state)
    {
        _saveTimer.Stop();_dirty=false;
        try{ScanTuning.Save(state);Capture.ScanPreferences.Save((Capture.ScanPresetChoice)(int)state.Options.Preset);Display(state);}
        catch(Exception e){MessageBox.Show("设置未保存："+e.Message);Display(ScanTuning.Load());}
    }
    private void ScheduleSave(){if(_loading||!IsLoaded||_preset.SelectedIndex<0)return;UpdateValues();_dirty=true;_saveTimer.Stop();_saveTimer.Start();}
    private void Flush(){_saveTimer.Stop();if(_dirty)Store(Read());}
    internal void FlushPending() => Flush();
    internal void PreparePaperLightReview()=>Display(new(ScanOptions.For(ScanPreset.Clean),true));
    internal void CheckPaperLightSettings(Action<bool,string> check)
    {
        var previous=ScanTuning.Load();
        try
        {
            _preset.SelectedIndex=Array.IndexOf(VisiblePresets,ScanPreset.Clean);
            check(_paperLight.Visibility==Visibility.Visible&&_paperLight.IsChecked!=true,"纯净作业可见额外光照开关且默认关闭");
            _paperLight.IsChecked=true;FlushPending();
            check(ScanTuning.Load().Options.DocResPaperLight&&_sliders[0].IsEnabled,"光照开关持久保存且常规调节仍可用");
            _sliders[1].Value=0.17; // Switch before the debounce timer fires.
            _preset.SelectedIndex=Array.IndexOf(VisiblePresets,ScanPreset.Comfortable);
            check(_paperLight.Visibility==Visibility.Collapsed&&!ScanTuning.Load().Options.DocResPaperLight,"其他预设不启用额外光照模型");
            _preset.SelectedIndex=Array.IndexOf(VisiblePresets,ScanPreset.Clean);
            check(_paperLight.IsChecked==true&&_sliders[0].IsEnabled,"重新选择预设恢复光照开关与独立参数");
            check(Math.Abs(_sliders[1].Value-0.17)<0.001,"快速切换预设前保存尚未到时的滑块值");
            var reopened=new ScanSettingsView();
            check(reopened._paperLight.IsChecked==true&&Math.Abs(reopened._sliders[1].Value-0.17)<0.001,"重新创建设置页恢复光照开关与参数");
        }
        finally{Store(previous);}
    }
}
