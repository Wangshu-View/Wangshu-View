using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Exhibit.App.Assistant;
public partial class AssistantSettingsView : UserControl
{
    private readonly DispatcherTimer _refresh=new(DispatcherPriority.Background){Interval=TimeSpan.FromSeconds(1)};
    private readonly List<ComboBox> _keys=[];
    private string _path="";
    private bool _loading=true, _checking, _starting;
    public AssistantSettingsView()
    {
        InitializeComponent();
        Command.Text=AssistantConfig.Command;
        for(int n=1;n<=5;n++)
        {
            var row=new DockPanel{Margin=new Thickness(0,3,0,3)};
            row.Children.Add(new TextBlock{Text=$"按键 {n}",Width=84,VerticalAlignment=VerticalAlignment.Center});
            var combo=new ComboBox{ItemsSource=DeckButtons.Choices,Style=(Style)FindResource("Field"),MinHeight=42};
            combo.SelectionChanged+=Change;
            row.Children.Add(combo);Keys.Children.Add(row);_keys.Add(combo);
        }
        var o=AssistantConfig.Load();
        Frozen.IsChecked=o.Frozen;Preload.IsChecked=o.Preload;Listen.IsChecked=o.Listen;AutoLight.IsChecked=o.AutoLight;
        OpenOnCover.IsChecked=o.OpenOnCover;Suppress.IsChecked=o.Suppress;_path=o.CameraPath??"";
        for(var i=0;i<5;i++){_keys[i].SelectedItem=o.Bindings[i];if(_keys[i].SelectedIndex<0)_keys[i].SelectedIndex=0;}
        UpdateMode();_loading=false;
        _refresh.Tick+=async (_,_)=>await RefreshAsync();
        IsVisibleChanged+=async (_,_)=>{if(IsVisible){_refresh.Start();await RefreshAsync();}else _refresh.Stop();};
        Unloaded+=(_,_)=>_refresh.Stop();
    }
    private void UpdateMode()
    {
        var frozen=Frozen.IsChecked==true;
        NormalGroup.Visibility=frozen?Visibility.Collapsed:Visibility.Visible;
        FrozenGroup.Visibility=frozen?Visibility.Visible:Visibility.Collapsed;
        Hardware.Visibility=Listen.IsChecked==true?Visibility.Visible:Visibility.Collapsed;
        PathLabel.Text=_path.Length==0?"尚未选择程序":_path;
        Suppress.IsEnabled=Listen.IsChecked==true && ClassroomAssistant.ValidTarget(_path);
        if(!Suppress.IsEnabled)Suppress.IsChecked=false;
        try { Registration.Text=AssistantConfig.Registered()?"已登记当前用户的启动项":Preload.IsChecked==true?"等待应用启动设置":"登录启动已关闭"; }
        catch(Exception e){Registration.Text=e.Message;}
    }
    private async void Change(object sender,RoutedEventArgs e)
    {
        if(_loading || !IsLoaded)return;
        UpdateMode();
        var frozen=Frozen.IsChecked==true;
        var options=new AssistantOptions(frozen,frozen || Preload.IsChecked==true,Listen.IsChecked==true,
            OpenOnCover.IsChecked==true,Suppress.IsChecked==true,_path,_keys.Select(k=>(string?)k.SelectedItem??"仅显示").ToArray(),AutoLight.IsChecked==true);
        try
        {
            AssistantConfig.Save(options);
            if (frozen || sender == ApplyLogin || sender == Preload && Preload.IsChecked==false)
                AssistantConfig.Register(options);
            UpdateMode();
            var reply=await AssistantConfig.Request(".control",options.NeedsHelper?"reload":"stop",350);
            Feedback.Text="已保存";
            if (reply is null && options.NeedsHelper && !frozen && sender == ApplyLogin)
                StartHelper(sender,e);
            else if (reply is null && options.NeedsHelper)
                Feedback.Text="已保存，点击「启动助手」后生效。";
        }
        catch(Exception error){ Feedback.Text="应用设置失败："+error.Message; }
    }
    private async Task RefreshAsync()
    {
        if(_checking)return;
        _checking=true;
        try
        {
            var reply=await AssistantConfig.Request(".control","status",600);
            var status=reply is null?null:JsonSerializer.Deserialize<AssistantStatus>(reply);
            Running.Text=status is null?"助手未运行":"后台助手已运行";
            Cache.Text=status?.Cache??"可点击下方按钮手动启动。";
            Device.Text=status?.Device??"等待助手连接";
            LampControls.IsEnabled=status?.Connected==true;
            if (!LampControls.IsEnabled) LampResult.Text="";
            Signals.Text=status is null?"":$"{status.Lights} · {status.Cover}\n{status.Button} · 已收到 {status.Reports} 条事件";
            Conflict.Text=status?.Conflict??"";
        }
        catch(Exception error){Running.Text="状态读取失败："+error.Message;}
        finally{_checking=false;}
    }
    private async void SetLamp(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string command }) return;
        LampResult.Text = await AssistantConfig.Request(".control",command) == "queued"
            ? "已提交，请以上方设备回报为准。" : "未能发送，请检查助手和展台连接。";
    }
    private async void StartHelper(object sender,RoutedEventArgs e)
    {
        if (_starting) return;
        if (Listen.IsChecked!=true && Preload.IsChecked!=true && Frozen.IsChecked!=true)
        {
            Feedback.Text="请先开启预加载或硬件监听。";
            return;
        }
        _starting=true;
        try
        {
            if (await AssistantConfig.Request(".control","status",400) is not null)
            {
                Feedback.Text="助手已运行";
                return;
            }
            AssistantConfig.Start();
            Feedback.Text="已请求启动，请查看上方状态。";
        }
        catch(Exception error){Feedback.Text=error.Message;}
        finally{_starting=false;}
    }
    private async void StopHelper(object sender,RoutedEventArgs e)
    {
        try { Feedback.Text=await AssistantConfig.Request(".control","stop")=="ok"?"本次助手已停止":"助手未响应或已退出"; }
        catch(Exception error){Feedback.Text=error.Message;}
    }
    private void ChooseCamera(object sender,RoutedEventArgs e)
    {
        var picker=new Microsoft.Win32.OpenFileDialog{Filter="希沃视频展台|EasiCamera.exe",Title="选择希沃视频展台的主程序"};
        if(picker.ShowDialog(Window.GetWindow(this))!=true)return;
        if(!ClassroomAssistant.ValidTarget(picker.FileName)){Feedback.Text="请选择 EasiCamera.exe";return;}
        _path=picker.FileName;Change(sender,e);
    }
    private void CopyCommand(object sender,RoutedEventArgs e)
    { try{Clipboard.SetText(Command.Text);Feedback.Text="已复制启动命令";}catch(Exception error){Feedback.Text=error.Message;} }
}
