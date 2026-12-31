using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Exhibit.App.Pages;
using Exhibit.Core;

namespace Exhibit.App;

public partial class MainWindow
{
    private async Task CheckFlyoutInputAsync(List<string> passed)
    {
        void Check(bool value,string name){if(!value)throw new InvalidOperationException(name);passed.Add(name);}
        void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,button));
        void Layout(){UpdateLayout();RepositionFlyouts();UpdateLayout();}
        void Touch(FrameworkElement element,Point? local=null)
        {
            Layout();var device=new DiagnosticTouch(910,element,PresentationSource.FromVisual(element)!);
            device.Down(local??new Point(Math.Max(2,element.ActualWidth/2),Math.Max(2,element.ActualHeight/2)));device.Up();
        }
        Point Outside()=>new(HostLayout.ActualWidth*.6,HostLayout.ActualHeight*.3);
        void CanvasTouch()=>Touch(Surface,HostLayout.TranslatePoint(Outside(),Surface));
        ReturnLive(this,new RoutedEventArgs());ChangeAlbumSide(0);CloseFlyouts();
        var mode=CaptureModeSlider.Value;
        try
        {
            Click(MenuButton);Check(AppMenu.IsOpen&&MenuButton.IsActive,"底栏点击打开菜单并高亮");
            Layout();
            Check(AppMenu.Child.Opacity==1 && !AppMenu.Child.HasAnimatedProperties,
                "菜单从首帧起保持纸面不透明度，过渡仅移动位置");
            var frameTimes = new List<TimeSpan>();
            void Sample(object? sender,EventArgs args)
            {
                var time = ((RenderingEventArgs)args).RenderingTime;
                if (frameTimes.Count == 0 || frameTimes[^1] != time) frameTimes.Add(time);
            }
            CompositionTarget.Rendering += Sample;
            try { await Task.Delay(165); }
            finally { CompositionTarget.Rendering -= Sample; }
            if (frameTimes.Count > 1)
            {
                var intervals = frameTimes.Zip(frameTimes.Skip(1), (a, b) => (b - a).TotalMilliseconds).Order().ToArray();
                passed.Add($"菜单展开期间 WPF 渲染回调样本 {frameTimes.Count} 帧，中位间隔 {intervals[intervals.Length / 2]:F1} ms");
            }
            // Same trigger is protected during pointer-down; click then toggles it once.
            Layout();DismissOutsideFlyouts(MenuButton,MenuButton.TranslatePoint(new Point(12,12),HostLayout));
            Check(AppMenu.IsOpen,"按下当前菜单按钮不会提前关闭导致再次打开");
            Click(MenuButton);Check(!AppMenu.IsOpen&&!MenuButton.IsActive,"同一底栏按钮再次点击只收起一次");
            Click(PageNumberButton);Album.ToggleMulti();Click(MenuButton);
            Check(AppMenu.IsOpen&&!LeftAlbumPanel.IsOpen&&!Album.IsMulti,"菜单按钮收起相册并退出多选");
            Click(RightPageNumberButton);
            Check(!AppMenu.IsOpen&&AlbumPanel.IsOpen&&RightPageNumberButton.IsActive,"页码按钮收起菜单并打开对应相册");
            CanvasTouch();Check(AlbumPanel.IsOpen,"触摸画布保持相册打开");
            Click(PageNumberButton);Check(LeftAlbumPanel.IsOpen&&!AlbumPanel.IsOpen,"切换相册底栏按钮收起原相册");
            Click(MenuButton);var reached=false;
            EventHandler<TouchEventArgs> observe=(_,_)=>reached=true;Surface.PreviewTouchDown+=observe;
            try{CanvasTouch();}finally{Surface.PreviewTouchDown-=observe;}
            Check(!AppMenu.IsOpen&&reached&&!Surface.TouchesCaptured.Any(),"触摸画布收起菜单且原次触摸仍传给画布");
            Click(MenuButton);Layout();Touch((FrameworkElement)AppMenu.Child,new Point(3,3));
            Check(AppMenu.IsOpen,"菜单内部触摸不误收起");
            Check(MenuImportButton.IsVisible&&MenuImportButton.IsEnabled&&Equals(MenuImportButton.Content,"导入"),"左侧菜单提供可用的导入入口");
            CaptureModeSlider.Value=1;Click(TimerButton);Check(TimerPopup.IsOpen&&!AppMenu.IsOpen,"间隔菜单自动收起旧菜单");
            Layout();
            var deviceOrigin=CameraSettingsButton.TranslatePoint(new Point(),CaptureCard);
            var timerOrigin=TimerButton.TranslatePoint(new Point(),CaptureCard);
            Check(Math.Abs(deviceOrigin.Y-timerOrigin.Y)<1&&CameraSettingsButton.ActualWidth==TimerButton.ActualWidth&&
                  Math.Abs(deviceOrigin.X+timerOrigin.X+TimerButton.ActualWidth-CaptureCard.ActualWidth)<2,"设备与延时按钮位于拍摄卡底部且左右对称");
            Click(PresetButton);Check(PresetPopup.IsOpen&&!TimerPopup.IsOpen,"预设菜单收起间隔菜单");
            Layout();Touch((FrameworkElement)PresetPopup.Child,new Point(3,3));Check(PresetPopup.IsOpen,"预设内部触摸保留菜单");
            CanvasTouch();Check(!PresetPopup.IsOpen&&LivePanel.IsOpen,"点击外部收起预设但保留拍摄操作区");
            Click(TimerButton);CanvasTouch();Check(!TimerPopup.IsOpen,"点击外部收起间隔菜单");
            DetailsPopup.IsOpen=true;Layout();Touch((FrameworkElement)DetailsPopup.Child,new Point(3,3));
            Check(DetailsPopup.IsOpen,"设备面板内部触摸不误收起");
            var devicePoint=DetailsPopup.TranslatePoint(new Point(),InterfaceLayer);
            var cardEnd=CaptureCard.TranslatePoint(new Point(CaptureCard.ActualWidth,CaptureCard.ActualHeight),InterfaceLayer);
            var roomBelow=cardEnd.Y+6+DetailsPopup.ActualHeight<=InterfaceLayer.ActualHeight-70;
            Check((roomBelow?devicePoint.Y>=cardEnd.Y+5:devicePoint.X>=cardEnd.X+6) &&
                  DetailsPopup.TranslatePoint(new Point(0,DetailsPopup.ActualHeight),InterfaceLayer).Y <
                  LeftToolbar.TranslatePoint(new Point(),InterfaceLayer).Y,"设备面板优先向下展开，空间不足时从侧面展开，避开主栏");
            Check(CameraOptions.IsQuickPanel&&CameraOptions.Devices.IsVisible&&!CameraOptions.Formats.IsVisible&&!CameraOptions.Orientation.IsVisible&&!CameraOptions.Rotation.IsVisible,"快捷设备卡只保留必要的设备选择");
            Check(new[]{CameraOptions.LockButton,CameraOptions.FocusButton,CameraOptions.RotateLeftButton,CameraOptions.RotateRightButton}.All(button=>button.IsVisible&&button.ActualHeight>=44),"锁焦、对焦与左右旋转有足够触摸区域");
            CameraOptions.SetAdjustments(new[]{new Capture.CameraAdjustment("exposure","曝光",-10,0,1,-5,-5,true,false),new Capture.CameraAdjustment("brightness","亮度",0,100,1,50,50,false,false)});
            Layout();
            Check(CameraOptions.Parameters.Children.Count==0,"快捷设备卡不展示曝光及其他参数");
            CameraOptions.SetAdjustments(_adjustments);
            var exposurePanel=new Capture.CameraPanel();
            exposurePanel.SetAdjustments(new[]{new Capture.CameraAdjustment("exposure","曝光",-10,0,1,-5,-5,true,false)});
            Capture.CameraParameter? submitted=null;string? submittedKey=null;
            exposurePanel.ParameterChanged+=(key,value)=>{submittedKey=key;submitted=value;};
            var exposureSlider=exposurePanel.Parameters.Children.OfType<Slider>().First();
            exposureSlider.Value=-6;exposurePanel.FlushParameters();
            Check(submittedKey=="exposure"&&submitted is { Value:-6,Automatic:false },"曝光滑杆通过原有设备参数事件提交数值");
            var automatic=exposurePanel.Parameters.Children.OfType<DockPanel>().First().Children.OfType<CheckBox>().First();
            automatic.IsChecked=true;exposurePanel.FlushParameters();
            Check(submitted is {Automatic:true}&&!exposureSlider.IsEnabled,"曝光自动模式通过原有设备参数事件提交");
            var cameraBefore=_cameraPreference;
            var defaultsPanel=new Capture.CameraPanel();AttachCameraPanel(defaultsPanel);
            try
            {
                CameraOptions.SetTransform(cameraBefore with {Rotation=0});
                Click(CameraOptions.RotateLeftButton);Check(CameraOptions.Angle==270&&_cameraPreference.Rotation==270&&defaultsPanel.Angle==270,"向左旋转同步相机默认设置");
                Click(CameraOptions.RotateRightButton);Check(CameraOptions.Angle==0&&_cameraPreference.Rotation==0&&defaultsPanel.Angle==0,"向右旋转可回到原方向并同步设置");
            }
            finally
            {
                _cameraPanels.Remove(defaultsPanel);
                _cameraPreference=cameraBefore;
                foreach(var panel in _cameraPanels)panel.SetTransform(cameraBefore);
                await Capture.CameraPreferences.SaveAsync(cameraBefore);
            }
            var combo=CameraOptions.Devices;combo.ApplyTemplate();combo.IsDropDownOpen=true;
            await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.Loaded);
            var child=((Popup)combo.Template.FindName("PART_Popup",combo)).Child!;
            Check(CameraOptions.OwnsDropDownInput(child),"识别独立窗口中的设备下拉框内容");
            DismissOutsideFlyouts(child,Outside());Check(DetailsPopup.IsOpen&&combo.IsDropDownOpen,"下拉列表输入不收起设备面板");
            DismissOutsideFlyouts(Surface,Outside());Check(!DetailsPopup.IsOpen&&!combo.IsDropDownOpen,"点击设备外部同时关闭下拉框和面板");
            var page=new PageDocument("弹窗检查","flyout-probe.png",new CanvasPage(1240,1754),_demoPage.Thumbnail);Pages.Add(page);ActivatePage(page,null);
            Click(PhotoProcessButton);Layout();
            var popupX=PhotoProcessPopup.TranslatePoint(new Point(),InterfaceLayer).X;
            var buttonX=PhotoProcessButton.TranslatePoint(new Point(),InterfaceLayer).X;
            var maxX=InterfaceLayer.ActualWidth-PhotoProcessPopup.ActualWidth-8;
            Check(Math.Abs(popupX-Math.Clamp(buttonX,8,maxX))<1,"画面调节固定在按钮上方并限制在窗口内");
            Surface.Zoom(4);Layout();
            Check(Math.Abs(PhotoProcessPopup.TranslatePoint(new Point(),InterfaceLayer).X-popupX)<1,"放大照片时画面调节不会横向跳动");
            page.Page.View.Pan(new(-400,0));
            Click(PhotoProcessButton);Click(PhotoProcessButton);Layout();
            Check(PhotoProcessPopup.IsOpen&&Math.Abs(PhotoProcessPopup.TranslatePoint(new Point(),InterfaceLayer).X-popupX)<1,"平移照片后再次打开画面调节仍在原位");
            Surface.Fit();Layout();Click(PhotoPresetButton);Layout();
            Check(PhotoProcessPopup.IsOpen&&PresetPopup.IsOpen,"照片处理中的预设保留父面板");
            Check(Math.Abs(PresetPopup.TranslatePoint(new Point(),InterfaceLayer).X-PhotoProcessPopup.TranslatePoint(new Point(),InterfaceLayer).X)<2,"预设菜单和画面调节面板保持对齐");
            Touch((FrameworkElement)PresetPopup.Child,new Point(3,3));Check(PhotoProcessPopup.IsOpen&&PresetPopup.IsOpen,"子菜单内部触摸保留父子面板");
            Touch(PhotoProcessStatus);Check(PhotoProcessPopup.IsOpen&&!PresetPopup.IsOpen,"回到照片处理面板时收起子预设");
            Click(PhotoPresetButton);CanvasTouch();Check(!PhotoProcessPopup.IsOpen&&!PresetPopup.IsOpen,"点击画布同时收起父子弹窗");
            Click(PhotoProcessButton);Click(MenuButton);Check(AppMenu.IsOpen&&!PhotoProcessPopup.IsOpen,"切换底栏按钮替换照片处理窗口");
            Click(LeftPrevious);Check(!AppMenu.IsOpen&&!LeftAlbumPanel.IsOpen&&!AlbumPanel.IsOpen,"导航底栏按钮也收起已打开窗口");
            Click(MenuButton);OnDeactivated(EventArgs.Empty);Check(!AppMenu.IsOpen,"切换到其他应用时收起临时窗口");
            Pages.Remove(page);
        }
        finally{CloseFlyouts();ChangeAlbumSide(0);CaptureModeSlider.Value=mode;ReturnLive(this,new RoutedEventArgs());}
    }
}
