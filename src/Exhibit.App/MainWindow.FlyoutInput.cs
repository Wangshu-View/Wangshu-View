using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Exhibit.App.Controls;

namespace Exhibit.App;

public partial class MainWindow
{
    private void InitializeFlyoutInput()
    {
        // Observe the original input without capturing it or handling it: the same
        // press must still reach the canvas, slider or button under the pointer.
        AddHandler(Mouse.PreviewMouseDownEvent,new MouseButtonEventHandler((_,e)=>
        {
            if(IsPromotedAlbumSwipe(e)){e.Handled=true;return;}
            DismissOutsideFlyouts(e.OriginalSource as DependencyObject,e.GetPosition(HostLayout));
        }),true);
        AddHandler(Mouse.PreviewMouseUpEvent,new MouseButtonEventHandler((_,e)=>
        {
            if(IsPromotedAlbumSwipe(e))e.Handled=true;
        }),true);
        AddHandler(UIElement.PreviewTouchDownEvent,new EventHandler<TouchEventArgs>((_,e)=>
        {
            LeftAlbumView.StartTouchContact();
            RightAlbumView.StartTouchContact();
            DismissOutsideFlyouts(e.OriginalSource as DependencyObject,e.GetTouchPoint(HostLayout).Position);
        }),true);
        AddHandler(Stylus.PreviewStylusDownEvent,new StylusDownEventHandler((_,e)=>DismissOutsideFlyouts(e.OriginalSource as DependencyObject,e.GetPosition(HostLayout))),true);
        AddHandler(ButtonBase.ClickEvent,new RoutedEventHandler(OnDockButtonClick),true);
        Deactivated+=(_,_)=>CloseFlyouts();
    }
    private bool IsPromotedAlbumSwipe(MouseEventArgs e)
        => e.StylusDevice?.TabletDevice.Type==TabletDeviceType.Touch &&
           (LeftAlbumView.SuppressesPromotedMouse||RightAlbumView.SuppressesPromotedMouse);
    private DockFlyout? TriggerFlyout(DependencyObject? source)
    {
        if(UiTree.Contains(MenuButton,source))return AppMenu;
        if(UiTree.Contains(CameraSettingsButton,source))return DetailsPopup;
        if(UiTree.Contains(PhotoProcessButton,source))return PhotoProcessPopup;
        if(UiTree.Contains(PresetButton,source)||UiTree.Contains(PhotoPresetButton,source))return PresetPopup;
        if(UiTree.Contains(TimerButton,source))return TimerPopup;
        if(UiTree.Contains(PenButton,source))return AnnotationPopup;
        if(UiTree.Contains(PageNumberButton,source))return LeftAlbumPanel;
        if(UiTree.Contains(RightPageNumberButton,source))return AlbumPanel;
        return null;
    }
    private bool SameFlyoutBranch(DockFlyout candidate,DockFlyout? leaf)
        =>candidate==leaf||leaf==PresetPopup&&PresetPopup.PlacementTarget==PhotoProcessPopup&&candidate==PhotoProcessPopup;
    private void DismissOutsideFlyouts(DependencyObject? originalSource,Point point)
    {
        // ComboBox popup content has a separate HWND and is not in HostLayout's hit tree.
        if(DetailsPopup.IsOpen&&CameraOptions.OwnsDropDownInput(originalSource))return;
        var source=HostLayout.InputHitTest(point) as DependencyObject??originalSource;
        if(LeftAlbumPanel.IsOpen&&!UiTree.Contains(LeftAlbumView,source))
        {
            LeftAlbumView.DismissPhotoActions();
            LeftAlbumView.ResetBatchConfirmation();
        }
        if(AlbumPanel.IsOpen&&!UiTree.Contains(RightAlbumView,source))
        {
            RightAlbumView.DismissPhotoActions();
            RightAlbumView.ResetBatchConfirmation();
        }
        var trigger=TriggerFlyout(source);
        var inside=Flyouts.FirstOrDefault(p=>p.IsOpen&&UiTree.Contains(p,source));
        foreach(var popup in Flyouts)
            if(popup.IsOpen&&!SameFlyoutBranch(popup,inside)&&!SameFlyoutBranch(popup,trigger))popup.IsOpen=false;
    }
    private void OnDockButtonClick(object sender,RoutedEventArgs e)
    {
        var source=e.OriginalSource as DependencyObject;
        if(!UiTree.Contains(LeftToolbar,source)&&!UiTree.Contains(RightToolbar,source)&&!UiTree.Contains(CenterToolbar,source))return;
        // Click also covers keyboard activation. The target has already toggled in
        // its handler, so keep its current state instead of reopening it here.
        CloseDockPanelsExcept(TriggerFlyout(source));
    }
    private void CloseDockPanelsExcept(DockFlyout? keep)
    {
        foreach(var popup in Flyouts)if(!SameFlyoutBranch(popup,keep))popup.IsOpen=false;
        if(keep!=LeftAlbumPanel)LeftAlbumPanel.IsOpen=false;
        if(keep!=AlbumPanel)AlbumPanel.IsOpen=false;
    }
}
