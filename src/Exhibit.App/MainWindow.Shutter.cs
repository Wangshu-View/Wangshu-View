using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Exhibit.App.Audio;
using Exhibit.App.Capture;
namespace Exhibit.App;
public partial class MainWindow
{
    private int _delaySeconds=ShutterPreferences.LoadDelay();
    private CancellationTokenSource? _countdown;
    private void RefreshShutterPresentation()
    {
        if(ShutterButton is null||TimerButton is null)return;
        var timed=(int)CaptureModeSlider.Value==1;
        TimerButton.Visibility=timed?Visibility.Visible:Visibility.Collapsed;
        TimerButton.IsEnabled=_countdown is null&&!_takingPhoto;
        TimerButton.ToolTip=$"拍摄间隔 {_delaySeconds} 秒 · 设置间隔";
        ModeText.Text=_countdown is not null?(_countdown.IsCancellationRequested?"正在停止…":"拍摄中 · 点按停止"):timed?$"{_delaySeconds} 秒 · 轻触开始":CaptureModeSlider.Value==2?"自动 · 待开放":"轻触拍照";
        ShutterButton.ToolTip=_countdown is not null?"停止间隔拍摄 · 空格":timed?$"每 {_delaySeconds} 秒拍摄 · 空格开始":"拍照 · 空格";
        ShutterButton.IsRunning=_countdown is not null;
        System.Windows.Automation.AutomationProperties.SetName(ShutterButton,_countdown is not null?"停止间隔拍摄":timed?"开始间隔拍摄":"拍照");
        var animate=timed&&!_photoMode&&WindowState!=WindowState.Minimized&&!_closingCamera&&SystemParameters.ClientAreaAnimation;
        var tag=animate?"Timed":null;
        if(!Equals(ShutterButton.Tag,tag))ShutterButton.Tag=tag;
        foreach(var option in TimerChoices.Children.OfType<Controls.ToolButton>())option.IsActive=int.Parse((string)option.Tag)==_delaySeconds;
    }
    private void ShowDelayChoices(object sender,RoutedEventArgs e)
    { RefreshShutterPresentation();ToggleFlyout(TimerPopup); }
    private void ChooseDelay(object sender,RoutedEventArgs e)
    {
        var seconds=int.Parse((string)((Button)sender).Tag);
        try{ShutterPreferences.SaveDelay(seconds);_delaySeconds=seconds;TimerPopup.IsOpen=false;RefreshShutterPresentation();}
        catch(Exception error){Status.Text="延时时长未保存："+error.Message;}
    }
    private void CancelTimedShutter(bool feedback=false)
    {
        if(_countdown is not {IsCancellationRequested:false} countdown)return;
        countdown.Cancel();RefreshShutterPresentation();    }
    private void SetCountdownNumber(int seconds)
    {
        ShutterButton.Content=seconds.ToString();
        if(ShutterButton.Template.FindName("Counter",ShutterButton) is not FrameworkElement counter||!SystemParameters.ClientAreaAnimation)return;
        counter.BeginAnimation(OpacityProperty,new DoubleAnimation(.45,1,TimeSpan.FromMilliseconds(180)){FillBehavior=FillBehavior.Stop});
        if(counter.RenderTransform is ScaleTransform scale)
        {
            if(scale.IsFrozen){scale=scale.Clone();counter.RenderTransform=scale;}
            var animation=new DoubleAnimation(1.14,1,TimeSpan.FromMilliseconds(220)){EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop};
            scale.BeginAnimation(ScaleTransform.ScaleXProperty,animation);scale.BeginAnimation(ScaleTransform.ScaleYProperty,animation);
        }
    }
    private async Task ReleaseShutterAsync()
    {
        if(_countdown is not null){CancelTimedShutter(true);return;}
        if(!ShutterButton.IsEnabled||!CaptureWanted||_takingPhoto)return;
        TimerPopup.IsOpen=false;PresetPopup.IsOpen=false;
        if((int)CaptureModeSlider.Value!=1){await TakePhotoAsync();return;}
        var round=_captureRoundId;var countdown=new CancellationTokenSource();_countdown=countdown;
        RefreshShutterPresentation();
        try
        {
            var captureFailed=false;
            await ShutterCountdown.RepeatAsync(TimeSpan.FromSeconds(_delaySeconds),SetCountdownNumber,
                ()=>round==_captureRoundId&&CaptureWanted&&!Album.IsMulti&&!Album.IsBusy&&!_cameraBusy&&!_takingPhoto&&_camera.HasFreshFrame&&(int)CaptureModeSlider.Value==1,
                async()=>{ShutterButton.Content="…";var saved=await TakePhotoAsync();captureFailed=!saved;return saved;},countdown.Token);
            if(!captureFailed&&!_closingCamera)Status.Text="间隔拍摄已停止，请确认相机画面后再开始";
        }
        catch(OperationCanceledException)when(countdown.IsCancellationRequested) {if(CaptureWanted)Status.Text="已停止间隔拍摄";}
        catch(Exception error){Status.Text="间隔拍摄未完成："+error.Message;}
        finally
        {
            if(ReferenceEquals(_countdown,countdown)){_countdown=null;ShutterButton.Content=null;RefreshShutterPresentation();UpdateShutter();}
            countdown.Dispose();
        }
    }
}
