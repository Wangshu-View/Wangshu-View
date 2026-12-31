using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Exhibit.App.Preferences;
namespace Exhibit.App;
public partial class SettingsWindow
{
    internal async Task CheckSettingsAsync(string report)
    {
        await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var passed=new List<string>();
        void Check(bool condition,string name){if(!condition)throw new InvalidOperationException(name);passed.Add(name);}
        Check(Groups.Items.Count==7,"设置包含启动与硬件在内的七组");
        Check(AboutLogo.Source is System.Windows.Media.Imaging.BitmapSource logo && logo.PixelWidth==256,"关于页使用256像素原图而非放大ICO首帧");
        var albumProfile=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(report))!,"album-profile-"+Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(albumProfile);
        var profileFile=Path.Combine(albumProfile,"presentation.json");
        File.WriteAllText(profileFile,"{\"Theme\":\"sky\",\"SoundEnabled\":false,\"OutputDevice\":null,\"Volume\":0.42,\"CompactAlbum\":false}");
        PresentationSettings.UseTransientStore(albumProfile);Groups.SelectedIndex=1;UpdateLayout();
        Check(PresentationSettings.Current.MainInterfacePercent==110,"旧版未指定缩放的配置默认采用 110% 主界面缩放");
        Check(PresentationSettings.Current.Theme=="sky" && Math.Abs(PresentationSettings.Current.Volume-.42)<.001 && PresentationSettings.Current.IconStyle=="layered","兼容旧相册配置，未指定图标时默认使用叠层");
        Check(StartupScope.IsVisible && SharpAlbumToggle.IsVisible && FindName("CompactAlbumToggle") is null,"相册设置提供高清缩略图和启动恢复范围");
        SharpAlbumToggle.IsChecked=true;
        PresentationSettings.UseTransientStore(albumProfile);
        Check(PresentationSettings.Current.SharpAlbumThumbnails,"高清缩略图设置可保存与恢复");
        SharpAlbumToggle.IsChecked=false;
        var legacySound = new PresentationPreference(Volume:.4);
        Check(Math.Abs(legacySound.EffectiveShutterVolume-.28)<.001 && Math.Abs(legacySound.EffectivePageVolume-.22)<.001,"旧单音量配置迁移为温和的双音量");
        var independentSound = legacySound with { ShutterVolume=0, PageVolume=.8 };
        Check(independentSound.EffectiveShutterVolume==0 && independentSound.EffectivePageVolume==.8,"单独静音不影响另一个音效");
        Groups.SelectedIndex=2;UpdateLayout();ScanningSection.CheckPaperLightSettings(Check);
        Groups.SelectedIndex=3;UpdateLayout();
        var expander=Descendants<Expander>(CameraDefaults).First();expander.ApplyTemplate();
        var header=(System.Windows.Controls.Primitives.ToggleButton)expander.Template.FindName("HeaderToggle",expander);
        header.IsChecked=true;UpdateLayout();
        Check(expander.IsExpanded && ((FrameworkElement)CameraDefaults.FindName("Parameters")).IsVisible,"自定义设备参数折叠栏仍可正常展开");
        Groups.SelectedIndex=4;
        Check(AppearanceSection.Visibility==Visibility.Visible && StorageSection.Visibility==Visibility.Collapsed,"分组切换只显示当前设置页");
        var scale=AppearanceSection.MainInterfaceScale;
        UpdateLayout();
        var thumb=((Track)scale.Template.FindName("PART_Track",scale)).Thumb;
        Check(thumb.ActualHeight>=44&&thumb.ActualWidth>=44&&scale.IsMoveToPointEnabled,"缩放滑条的滑块适合触摸，并可轻点轨道调整");
        thumb.RaiseEvent(new DragStartedEventArgs(0,0) { RoutedEvent=Thumb.DragStartedEvent });
        scale.Value=130;
        scale.Value=135;
        await Task.Delay(350);
        Check(scale.Value==135&&PresentationSettings.Current.MainInterfacePercent==110,"拖动期间显示中间缩放值，尚未保存");
        thumb.RaiseEvent(new DragCompletedEventArgs(0,0,false) { RoutedEvent=Thumb.DragCompletedEvent });
        Check(PresentationSettings.Current.MainInterfacePercent==135,"松手后保存 135% 主界面缩放");
        PresentationSettings.UseTransientStore(albumProfile);
        Check(PresentationSettings.Current.MainInterfacePercent==135,"重新读取设置后保留滑条选定的缩放");
        await CheckSliderTouchAsync(Check);
        await AppearanceSection.CheckAsync(Check);
        PresentationSettings.Save(PresentationSettings.Current with { IconStyle="layered" });
        PresentationSettings.UseTransientStore(albumProfile);
        Check(PresentationSettings.Current.IconStyle=="layered"&&PresentationSettings.Current.SelectionBackground&&PresentationSettings.Current.SelectionIconEffect=="layered","重新读取设置保留图标与底栏选中效果");
        PresentationSettings.Save(PresentationSettings.Current with { IconStyle="solid" });
        using var updatedProfile=JsonDocument.Parse(File.ReadAllText(profileFile));
        Check(!updatedProfile.RootElement.TryGetProperty("CompactAlbum",out _),"保存设置时不再写入废弃的相册比例字段");
        Check(((ListBoxItem)Groups.Items[4]).Foreground is SolidColorBrush brush && brush.Color==((SolidColorBrush)FindResource("AccentVioletText")).Color,"主题即时更新已存在控件的动态资源");
        Groups.SelectedIndex=5;UpdateLayout();
        Check(HelperSection.Content is Assistant.AssistantSettingsView && HelperSection.IsVisible && !AboutSection.IsVisible,"启动与硬件独立分组");
        var helper=(Assistant.AssistantSettingsView)HelperSection.Content;
        Check(helper.Command.Text.EndsWith(" --assistant") && helper.Keys.Children.Count==5,"外部启动命令与五个实体键映射");
        Check(new Assistant.AssistantOptions().RegisterAtLogin && !new Assistant.AssistantOptions(Frozen:true).RegisterAtLogin,"普通电脑默认预读，还原模式免登记");
        Check(!new Assistant.AssistantOptions(Preload:false,Listen:false).NeedsHelper && new Assistant.AssistantOptions(Preload:false,Listen:true).NeedsHelper,"硬件监听可独立于预读运行");
        Check(Assistant.DeckProtocol.Decode([0xAA,0xBB,0xCC,1,3,0,0,0])=="Key3" && Assistant.DeckProtocol.Decode([0,0xBB,0xCC,1,5])=="Key5","HID报告编号和按键位置");
        Check(Assistant.DeckProtocol.Decode([0,0xBB,0xCC,12,0,0,0,1,0,0])=="开盖" && Assistant.DeckProtocol.Decode([0,0xBB,0xCC,12,0,0,0,0,0,0])=="合盖","开合报告");
        Check(Assistant.DeckProtocol.Decode([0,0xBB,0xCC,2,1,2,0,1,50,0])=="补光灯开" && Assistant.DeckProtocol.Decode([0,0xBB,0xCC,3,1,0,0,2])=="触摸灯闪烁","两类灯光状态分离");
        Check(Assistant.DeckProtocol.Decode([0,0xBB,0xCC,1])=="" && Assistant.DeckProtocol.Decode([0,0,0,1,3])=="" && Assistant.DeckProtocol.Decode([0,0xBB,0xCC,1,7])=="","无效报文不触发动作");
        Check(Assistant.DeckProtocol.Matches(@"\?\hid#VID_1FF7&PID_0F16&mi_00") && !Assistant.DeckProtocol.Matches("vid_046d&pid_0f16"),"仅识别指定厂商和机型");
        var defaults=new Assistant.AssistantOptions();
        Check(defaults.Listen && defaults.AutoLight && !defaults.Suppress,"默认监听、自动开补光灯，冲突处理需手动开启");
        var buttons=new Assistant.DeckButtons();
        string? Press(int id,long time) => buttons.Resolve(defaults,
            Assistant.DeckProtocol.Decode([0xAA,0xBB,0xCC,1,(byte)id,0,0,0]),time);
        Check(Press(3,0)=="打开望舒" && Press(1,100)=="快门","实体键启动与快门连续操作互不吞键");
        Check(Press(1,200)==null && Press(1,250)==null && Press(1,600)=="快门","连续重复上报只拍一次，松开后可再次拍摄");
        Check(Press(4,610)=="上一页" && Press(5,620)=="下一页" && Press(2,650)==null,"翻页与仅显示按键映射");
        Check(buttons.Resolve(defaults with {Listen=false},"Key3",900)==null &&
            buttons.Resolve(defaults with {OpenOnCover=true},"开盖",900)=="打开望舒" &&
            buttons.Resolve(defaults,"开盖",950)==null,"关闭监听与开盖唤起互不干扰");
        Check(buttons.Resolve(defaults with {Keys=["下一页","仅显示","打开望舒","上一页","快门"]},"Key1",1100)=="下一页","五键按机型重映射");
        var lampOn=Assistant.DeckProtocol.Output(64,true);
        Check(lampOn.Length==64 && lampOn.AsSpan(0,9).SequenceEqual(new byte[]{0xAA,0xBB,0xCC,2,2,2,0,1,50})
            && lampOn.Skip(9).All(v=>v==0),"补光灯默认开灯帧、亮度与接口补齐");
        Check(Assistant.DeckProtocol.Output(9,false).SequenceEqual(new byte[]{0xAA,0xBB,0xCC,2,2,2,0,0,0})
            && Assistant.DeckProtocol.Output(8,true).Length==0 && Assistant.DeckProtocol.Output(4097,false).Length==0,"手动关灯指令与输出长度保护");
        Check(Assistant.DeckProtocol.Decode([0xAA,0xBB,0xCC,4,1])=="心跳"
            && Assistant.DeckProtocol.Output(5,null).SequenceEqual(new byte[]{0xAA,0xBB,0xCC,4,0}),"设备心跳应答");
        Check(Assistant.DeckProtocol.Decode([0x66,0xBB,0xCC,1,1])=="" && Press(6,1200)==null,"非展台报告编号和越界键均忽略");
        var instant=DateTime.Now;
        Check(Assistant.ClassroomAssistant.InWindow(instant.AddSeconds(5),instant) && !Assistant.ClassroomAssistant.InWindow(instant.AddSeconds(7),instant) && !Assistant.ClassroomAssistant.ValidTarget(Environment.ProcessPath),"冲突处理限定时间与应用");
        Groups.SelectedIndex=6;UpdateLayout();
        Check(AboutSection.IsVisible && !HelperSection.IsVisible,"关于页与设备页独立");
        scale.Value=140;
        Close();
        Check(PresentationSettings.Current.MainInterfacePercent==140,"关闭设置时保存尚未提交的滑条值");
        Check(Math.Abs(PresentationSettings.Current.Volume-.61)<.001,"关闭设置刷出待保存的音量修改");
        var directory=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(report))!,"settings-profile-"+Guid.NewGuid().ToString("N")[..6]);
        // The test caller already directed all preference writes to a private fixture directory.
        var expected=PresentationSettings.Current;
        PresentationSettings.UseTransientStore(directory);
        Check(PresentationSettings.Current.Theme=="qinghui"&&PresentationSettings.Current.MainInterfacePercent==110,"没有配置的新环境使用默认主题及 110% 缩放");
        File.WriteAllText(report,JsonSerializer.Serialize(new{Passed=passed,VerifiedState=expected},new JsonSerializerOptions{WriteIndented=true}));
    }
    private async Task CheckSliderTouchAsync(Action<bool,string> check)
    {
        var scroll = Descendants<ScrollViewer>(AppearanceSection).First();
        var source = PresentationSource.FromVisual(this)!;
        var id = 910;
        foreach (var slider in new[] { AppearanceSection.MainInterfaceScale, AppearanceSection.Volume, AppearanceSection.PageVolume })
        {
            slider.BringIntoView();
            UpdateLayout();
            var offset = scroll.VerticalOffset;
            var track = (Track)slider.Template.FindName("PART_Track", slider);
            var name = System.Windows.Automation.AutomationProperties.GetName(slider);
            var finger = new MainWindow.DiagnosticTouch(id++, track, source);
            var half = track.Thumb.ActualWidth / 2;
            var y = track.ActualHeight / 2;
            var range = track.ActualWidth - 2 * half;
            var center = track.Thumb.TranslatePoint(new Point(half, y), track);
            finger.Down(center);
            try
            {
                check(finger.Captured == slider, name + "按下滑块后取得触摸控制权");
                finger.Move(new Point(half + range * .39, y + 16));
                UpdateLayout();
                var expected = slider.Minimum + (slider.Maximum - slider.Minimum) * .4;
                check(Math.Abs((slider.Value - expected) / (slider.Maximum - slider.Minimum)) < .02 &&
                      scroll.VerticalOffset == offset, name + "斜向拖动时数值跟手，页面保持原位");
                if (slider == AppearanceSection.MainInterfaceScale)
                {
                    await Task.Delay(320);
                    check(PresentationSettings.Current.MainInterfacePercent == 135, "手指停留期间仅预览缩放");
                }
                finger.Move(new Point(track.ActualWidth + 12, y));
                check(slider.Value == slider.Maximum, name + "滑出右边界时可达最大值");
            }
            finally { finger.Up(); }
            check(finger.Captured is null, name + "松手释放触摸");
            if (slider == AppearanceSection.MainInterfaceScale)
                check(PresentationSettings.Current.MainInterfacePercent == 150, "拖动松手后立即保存缩放");
            var tap = new MainWindow.DiagnosticTouch(id++, track, source);
            tap.Down(new Point(half + range * .7, y));
            tap.Up();
            check(Math.Abs(slider.Value - (slider.Minimum + .7 * (slider.Maximum - slider.Minimum))) < .01,
                name + "轻触轨道可定位");
        }
        check(PresentationSettings.Current.MainInterfacePercent == 135, "轻触轨道后保存新的缩放值");
        await Task.Delay(350);
        check(Math.Abs(PresentationSettings.Current.EffectiveShutterVolume - .7) < .01 &&
              Math.Abs(PresentationSettings.Current.EffectivePageVolume - .7) < .01, "触摸调整的两路音量均可保存");
        scroll.ScrollToTop();
        UpdateLayout();
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root)where T:DependencyObject
    {
        for(var i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
        {
            var child=VisualTreeHelper.GetChild(root,i);if(child is T match)yield return match;
            foreach(var descendant in Descendants<T>(child))yield return descendant;
        }
    }
}
