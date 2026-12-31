using System.Windows;
using System.Windows.Controls;
using Exhibit.App.Capture;
using Exhibit.App.Scanning;
using Exhibit.Scanning.Experimental;
namespace Exhibit.App;
public partial class MainWindow
{
    private bool _processingEnabled;
    private void RefreshPresetLabel()
    {
        var tuning=ScanTuning.Load();
        _processingEnabled=tuning.AutoQueue;
        var selected=tuning.AutoQueue?(int)tuning.Options.Preset:-1;
        var names=new[]{"自然作业","自然作业","纯净作业","自然作业"};
        var name=selected<0?"不处理":names[selected];
        PresetButton.Content=PhotoPresetButton.Content=name;
        PresetButton.ToolTip=PhotoPresetButton.ToolTip=name+" · 选择处理预设";
        foreach(var item in PresetChoices.Children.OfType<Controls.ToolButton>())item.IsActive=int.Parse((string)item.Tag)==selected;
    }
    private void ShowPresets(object sender,RoutedEventArgs e)
    {
        RefreshPresetLabel();
        PresetPopup.PlacementTarget=_photoMode?PhotoProcessPopup:CaptureCard;
        UpdateLayout();RepositionFlyouts();UpdateLayout();
        var top=PresetPopup.PlacementTarget.TranslatePoint(new Point(),InterfaceLayer).Y;
        PresetChoicesScroll.MaxHeight=Math.Clamp(top-60,48,208);
        ToggleFlyout(PresetPopup);
    }
    private void ChooseScanPreset(object sender,RoutedEventArgs e)
    {
        var selected=int.Parse((string)((Button)sender).Tag);
        try
        {
            var current=ScanTuning.Load();
            if(selected<0)ScanTuning.Save(current with {AutoQueue=false});
            else
            {
                var choice=(ScanPreset)selected;
                ScanTuning.Save(new(ScanTuning.ForPreset(current,choice),true));
                ScanPreferences.Save((ScanPresetChoice)selected);
            }
            RefreshPresetLabel();RefreshInteraction();PresetPopup.IsOpen=false;
        }
        catch(Exception error){Status.Text="预设未保存："+error.Message;}
    }
}
