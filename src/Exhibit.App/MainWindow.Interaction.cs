using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Exhibit.App.Controls;
namespace Exhibit.App;
public partial class MainWindow
{
    private bool _layoutQueued;
    private void InitializePanelLayout()
    {
        foreach(var flyout in OverlayLayer.Children.OfType<DockFlyout>())
        {
            if(flyout==LivePanel)continue;
            flyout.Opened+=(_,_)=>
            {
                if(Flyouts.Contains(flyout))foreach(var other in Flyouts)if(!SameFlyoutBranch(other,flyout))other.IsOpen=false;
                RefreshPanelLayout();
            };
            flyout.Closed+=(_,_)=>
            {
                if(flyout==PhotoProcessPopup&&PresetPopup.PlacementTarget==PhotoProcessPopup)PresetPopup.IsOpen=false;
                if(flyout==DetailsPopup)CameraOptions.CloseDropDowns();
                if(flyout==LeftAlbumPanel||flyout==AlbumPanel)Album.EndMulti();
                RefreshPanelLayout();
            };
        }
        InitializeFlyoutInput();
        InterfaceLayer.SizeChanged+=(_,_)=>QueuePanelPosition();
        Loaded+=(_,_)=>QueuePanelPosition();
        RefreshPanelLayout();
    }
    private void QueuePanelPosition()
    {
        if(_layoutQueued)return;
        _layoutQueued=true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{_layoutQueued=false;RepositionFlyouts();}));
    }
    internal void RepositionFlyouts()
    {
        foreach(var flyout in OverlayLayer.Children.OfType<DockFlyout>())flyout.Reposition();
        // A nested preset follows the processing panel after its final position.
        if(PresetPopup.IsOpen)PresetPopup.Reposition();
    }
    private void RefreshPanelLayout()
    {
        if(CaptureCard is null)return;
        var showCapture=!_photoMode&&!LeftAlbumPanel.IsOpen;
        LivePanel.IsOpen=showCapture;
        if(!showCapture)
        {
            DetailsPopup.IsOpen=false;
            TimerPopup.IsOpen=false;
            if(PresetPopup.PlacementTarget==CaptureCard)PresetPopup.IsOpen=false;
        }
        PageNumberButton.IsActive=LeftAlbumPanel.IsOpen;
        RightPageNumberButton.IsActive=AlbumPanel.IsOpen;
        MenuButton.IsActive=AppMenu.IsOpen;
        if(DetailsPopup.IsOpen)CameraSettingsButton.SetResourceReference(Control.BackgroundProperty,"ActiveBackground");else CameraSettingsButton.ClearValue(Control.BackgroundProperty);
        PhotoProcessButton.IsActive=PhotoProcessPopup.IsOpen;PresetButton.IsActive=PhotoPresetButton.IsActive=PresetPopup.IsOpen;if(TimerPopup.IsOpen)TimerButton.SetResourceReference(Control.BackgroundProperty,"ActiveBackground");else TimerButton.ClearValue(Control.BackgroundProperty);
    }
    private bool _switchingVersion;
    private DockFlyout[] Flyouts => [AppMenu, DetailsPopup, PresetPopup, PhotoProcessPopup, TimerPopup, AnnotationPopup];
    private void CloseFlyouts() { foreach(var flyout in Flyouts)flyout.IsOpen=false; }
    private void CloseTopFlyout()
    { var top=Flyouts.Where(p=>p.IsOpen).MaxBy(Panel.GetZIndex);if(top is not null)top.IsOpen=false; }
    private void ToggleFlyout(DockFlyout flyout)
    {
        if(flyout==AppMenu||flyout==DetailsPopup||flyout==PhotoProcessPopup)CloseDockPanelsExcept(flyout);
        flyout.IsOpen=!flyout.IsOpen;
    }
    private void RefreshInteraction()
    {
        if(PhotoProcessButton is null)return;
        var available=!Album.IsMulti&&!Album.IsBusy;
        var index=_activePage is null?-1:Pages.IndexOf(_activePage);
        LeftNext.IsEnabled=RightNext.IsEnabled=available&&index>=0&&index<Pages.Count-1;
        LeftPrevious.IsEnabled=RightPrevious.IsEnabled=available&&index>0;
        LeftEnter.IsEnabled=RightEnter.IsEnabled=available&&_captureRound.Count>0;
        ImportButton.IsEnabled=MenuImportButton.IsEnabled=available;
        PhotoProcessButton.IsEnabled=available&&_activePage?.SourcePath is not null;
        if(!available)CancelTimedShutter();
        RefreshPhotoProcessingStatus();
        UpdateShutter();
        RefreshAnnotationButtons();
    }
}
