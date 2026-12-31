using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Exhibit.App.Album;
using Exhibit.App.Pages;
using Exhibit.Core;
namespace Exhibit.App;
public partial class MainWindow
{
    internal void PrepareDemoForReview() => ShowDemo(this, new RoutedEventArgs());
    internal void PrepareShutterForReview()
    { ReturnLive(this,new RoutedEventArgs());ShutterButton.IsEnabled=true; }
    internal void PreparePresetLayoutForReview(int width,int height)
    {
        PrepareShutterForReview();
        var root=(FrameworkElement)Content;root.Measure(new Size(width,height));root.Arrange(new Rect(0,0,width,height));root.UpdateLayout();
        var top=CaptureCard.TranslatePoint(new Point(),InterfaceLayer).Y;
        PresetChoicesScroll.MaxHeight=Math.Clamp(top-66,48,208);
        PresetPopup.IsOpen=true;
        RepositionFlyouts();
    }
    internal void PrepareMixedAlbumForReview()
    {
        ReturnLive(this,new RoutedEventArgs());Pages.Clear();ChangeAlbumSide(1);
        for(var i=0;i<14;i++)
        {
            var portrait=i%4==0;var width=portrait?240:320;var height=portrait?320:180;
            var drawing=new System.Windows.Media.DrawingGroup();
            using(var dc=drawing.Open())
            {
                dc.DrawRectangle(System.Windows.Media.Brushes.White,null,new Rect(0,0,width,height));
                var pen=new System.Windows.Media.Pen(System.Windows.Media.Brushes.SlateGray,2);
                for(var row=0;row<5;row++)dc.DrawLine(pen,new(24,32+row*22),new(width-24,32+row*22));
            }
            drawing.Freeze();var image=new System.Windows.Media.DrawingImage(drawing);image.Freeze();
            Pages.Add(new PageDocument($"{i+1:00} · {(portrait?"竖版讲义":"横版题目")}",null,new CanvasPage(width,height),image));
        }
    }
    internal void PrepareDockedToolForReview(bool camera)
    {
        ReturnLive(this,new RoutedEventArgs());ChangeAlbumSide(0);
        if(camera)
        {
            var device=new Capture.CameraDevice("review-device","USB2.0 高清展台摄像头");
            CameraOptions.SetDevices(new[]{device},device.Id);
            CameraOptions.SetInfo(device.Name+"\n1280 × 720 · 30 fps",true);
            CameraOptions.SetAdjustments(new[]{new Capture.CameraAdjustment("exposure","曝光",-10,0,1,-5,-5,true,false)});
        }
        (camera?DetailsPopup:AppMenu).IsOpen=true;
    }
    internal void PrepareCurrentAlbumForReview()
    {
        PrepareMixedAlbumForReview();Pages.Insert(0,_demoPage);ActivatePage(_demoPage,null);ChangeAlbumSide(1);
    }
    internal void FitCurrentAlbumForReview()=>Surface.Fit();
    internal void PrepareBalancedDockForReview(bool multi)
    {
        PrepareMixedAlbumForReview();ChangeAlbumSide(2);_captureRound.Add(Pages[0]);RefreshInteraction();
        Surface.ShowPage(_demoPage.Page,null);ShutterButton.IsEnabled=true;
        if(multi){Album.ToggleMulti();Album.ToggleMark(Pages[1]);Album.ToggleMark(Pages[2]);}
    }
    internal async Task CheckInteractionAsync(string reportPath)
    {
        await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        var passed=new List<string>();
        void Check(bool condition,string name){if(!condition)throw new InvalidOperationException(name);passed.Add(name);}
        Check(Pages.Count==0 && _activePage is null && _reviewDemo is null && !_photoMode,"正常启动不创建示例讲义、不占相册页码，直接进入实况");
        Check(Equals(PageNumberButton.Content,"0/0") && !LeftEnter.IsEnabled && !RightEnter.IsEnabled,"空相册启动页码为0/0且讲解入口禁用");
        // The rest of this suite deliberately installs its own synthetic fixture.
        PrepareDemoForReview();
        ReturnLive(this,new RoutedEventArgs());
        UpdateLayout();RepositionFlyouts();UpdateLayout();
        Check(PageNumberButton.Visibility==Visibility.Visible && CameraSettingsButton.IsVisible &&
              Controls.UiTree.Contains(CaptureCard,CameraSettingsButton) && LeftEnter.Visibility==Visibility.Visible &&
              LeftEnter.Width==2*MenuButton.Width && LeftNext.Visibility==Visibility.Collapsed,
              "实况左底栏为菜单、页码、双位讲解，设备移至拍摄区");
        Check(RightEnter.Visibility==Visibility.Visible && RightEnter.Width==2*MenuButton.Width && RightPageNumberButton.Visibility==Visibility.Visible && ImportButton.Visibility==Visibility.Visible,"实况右底栏为双位讲解、页码、导入");
        Check(CenterToolbar.Visibility==Visibility.Collapsed,"实况隐藏中栏");
        Check(Math.Abs(Surface.ActualWidth-HostLayout.ActualWidth)<1 && Surface.TranslatePoint(new Point(),HostLayout).X==0,"画布铺满窗口，右相册不占用或截断画面");
        await CheckInterfaceScaleAsync(Check);
        Check(Math.Abs(LeftToolbar.ActualWidth-206)<1 && RightToolbar.ActualWidth==LeftToolbar.ActualWidth,"两侧底栏均为四按钮宽度");
        Check(!LeftEnter.IsEnabled&&!RightEnter.IsEnabled,"本轮尚未拍摄时禁用讲解入口");
        ChangeAlbumSide(0);ToggleAlbum(this,new RoutedEventArgs());ToggleLeftAlbum(this,new RoutedEventArgs());
        Check(LeftAlbumPanel.IsOpen&&!AlbumPanel.IsOpen&&!LivePanel.IsOpen,"切换左相册同时收起右相册和拍摄区");
        ShowMenu(this,new RoutedEventArgs());
        Check(!LeftAlbumPanel.IsOpen&&!AlbumPanel.IsOpen&&LivePanel.IsOpen&&AppMenu.IsOpen,"菜单收起相册但保留拍摄区");
        CloseTopFlyout();Check(!AppMenu.IsOpen&&LivePanel.IsOpen,"关闭菜单保留拍摄区");
        ToggleLeftAlbum(this,new RoutedEventArgs());Check(LeftAlbumPanel.IsOpen&&!AlbumPanel.IsOpen&&!LivePanel.IsOpen,"底栏重新打开左相册时收起拍摄区");
        ToggleLeftAlbum(this,new RoutedEventArgs());Check(!LeftAlbumPanel.IsOpen&&LivePanel.IsOpen,"收起左相册后原位恢复拍摄区");
        ShowMenu(this,new RoutedEventArgs());ShowPresets(this,new RoutedEventArgs());
        Check(PresetPopup.IsOpen&&!AppMenu.IsOpen,"预设打开时收起旧菜单");
        await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        RepositionFlyouts();UpdateLayout();
        Check(Math.Abs(((FrameworkElement)PresetPopup.Child).ActualWidth-CaptureCard.ActualWidth)<1,"预设与拍摄区等宽");
        var popupOrigin=PresetPopup.PointToScreen(new Point());var cardOrigin=CaptureCard.PointToScreen(new Point());
        Check(Math.Abs(popupOrigin.X-cardOrigin.X)<2 && popupOrigin.Y<cardOrigin.Y,"预设向上弹出并左对齐");
        Check(ScanQueueSummary.Visibility==Visibility.Collapsed,"空闲队列不占位");
        DetailsPopup.IsOpen=true;UpdateLayout();RepositionFlyouts();UpdateLayout();
        Check(!AppMenu.IsOpen&&!PresetPopup.IsOpen&&DetailsPopup.IsOpen,"设备面板打开时收起菜单和预设");
        Check(new[]{LivePanel,LeftAlbumPanel,AlbumPanel,AppMenu,DetailsPopup,PresetPopup,PhotoProcessPopup}.All(p=>p.Width==LeftToolbar.Width),"所有侧栏、拍摄区和浮层使用共同宽度");
        Check(System.Windows.Controls.Panel.GetZIndex(DetailsPopup)>System.Windows.Controls.Panel.GetZIndex(AppMenu),"后打开的面板在最上层");
        var hit=HostLayout.InputHitTest(DetailsPopup.TranslatePoint(new Point(24,24),HostLayout)) as DependencyObject;
        while(hit is not null&&hit!=DetailsPopup)hit=System.Windows.Media.VisualTreeHelper.GetParent(hit);
        Check(hit==DetailsPopup,"覆盖区域的输入命中最上层设备面板");
        AlbumPanel.IsOpen=true; // Layout fixture: measure both side anchors during resize.
        SetFullScreen(false);Width=1040;Height=620;
        await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        RepositionFlyouts();UpdateLayout();
        Check(OverlayLayer.Children.OfType<Controls.DockFlyout>().Where(p=>p.IsOpen).All(p=>
        {
            var position=p.TranslatePoint(new Point(),InterfaceLayer);
            return position.X>=7.5&&position.Y>=7.5&&position.X+p.ActualWidth<=InterfaceLayer.ActualWidth-7.5&&position.Y+p.ActualHeight<=InterfaceLayer.ActualHeight-7.5;
        }),"最小窗口中所有已打开面板均保持在屏幕内");
        Check(DetailsPopup.TranslatePoint(new Point(0,DetailsPopup.ActualHeight),InterfaceLayer).Y <=
              LeftToolbar.TranslatePoint(new Point(),InterfaceLayer).Y-4,"小窗口中设备弹层与主栏保持间距");
        Check(Math.Abs(LeftToolbar.TranslatePoint(new Point(),HostLayout).X-AppMenu.TranslatePoint(new Point(),HostLayout).X)<1&&
              Math.Abs(RightToolbar.TranslatePoint(new Point(),HostLayout).X-AlbumPanel.TranslatePoint(new Point(),HostLayout).X)<1,"窗口尺寸变化后左右面板仍对齐各自底栏");
        SetFullScreen(true);
        CloseTopFlyout();Check(!DetailsPopup.IsOpen&&!PresetPopup.IsOpen&&!AppMenu.IsOpen,"Escape关闭当前设备面板");
        await CheckFlyoutInputAsync(passed);
        foreach(var side in new[]{1,2})
        {
            ChangeAlbumSide(side);
            var view=side==1?LeftAlbumView:RightAlbumView;
            await Dispatcher.InvokeAsync(UpdateLayout,System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            var card=FindVisuals<Button>(view).First(button=>button.Content is AlbumTileLayout && button.ActualWidth>0);
            var photo=FindVisuals<Grid>(card).First(grid=>grid.Name=="ThumbnailViewport");
            Check(Math.Abs(photo.ActualWidth/photo.ActualHeight-4d/3)<.03,"相册直接显示 4:3 横版图片："+side);
            Check(photo.Background is System.Windows.Media.ImageBrush { Stretch:System.Windows.Media.Stretch.UniformToFill,AlignmentX:System.Windows.Media.AlignmentX.Center,AlignmentY:System.Windows.Media.AlignmentY.Top },"相册裁剪缩略图时优先保留画面上方："+side);
            var item=(PageDocument)card.DataContext;
            var previousState=item.ScanState;
            var cardHeight=card.ActualHeight;
            try
            {
                item.ScanState="等待处理";
                UpdateLayout();
                var caption=FindVisuals<Border>(card).First(border=>border.Name=="PhotoCaption");
                var state=FindVisuals<TextBlock>(caption).First(text=>text.Name=="CaptionScanState");
                Check(caption.ActualHeight<=26 && state.IsVisible && Grid.GetRow(state)==0 && Grid.GetColumn(state)==1 &&
                      Math.Abs(card.ActualHeight-cardHeight)<1 && FindVisuals<ProgressBar>(card).Any(bar=>bar.Height==3 && bar.IsVisible),
                    "处理状态与照片名称同排，细名称条和卡片高度保持稳定："+side);
            }
            finally{item.ScanState=previousState;}
        }
        await CheckAlbumStabilityAsync(Check);
        ChangeAlbumSide(0);
        await CheckAlbumActionsAsync(reportPath,Check);
        foreach(var side in new[]{1,2})
        {
            ActivatePage(_demoPage,null);ChangeAlbumSide(side);var view=side==1?LeftAlbumView:RightAlbumView;
            view.ScrollTo(_demoPage);await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);UpdateLayout();
            var card=FindVisuals<Button>(view).First(button=>button.Content is AlbumTileLayout && ReferenceEquals(button.DataContext,_demoPage));
            var overlay=FindVisuals<System.Windows.Controls.Border>(card).First(border=>border.Name=="CurrentPhotoOverlay");
            Check(overlay.IsVisible,"当前照片显示再次点击回到实况提示："+side);
            card.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent,card));UpdateLayout();
            Check(!_photoMode&&_activePage is null&&!_demoPage.IsCurrent&&(side==1?LeftAlbumPanel.IsOpen:AlbumPanel.IsOpen),"点击当前照片回到实况并保留相册："+side);
            ActivatePage(_demoPage,null);Album.ToggleMulti();UpdateLayout();
            Check(!overlay.IsVisible,"多选时隐藏返回实况提示："+side);
            card.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent,card));
            Check(_photoMode&&_activePage==_demoPage&&_demoPage.IsMarked,"多选点击当前照片只切换勾选："+side);
            Album.EndMulti();ReturnLive(this,new RoutedEventArgs());
        }
        foreach(var side in new[]{1,2})
        {
            ChangeAlbumSide(side);var view=side==1?LeftAlbumView:RightAlbumView;
            await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);UpdateLayout();
            var before=view.SelectionModeButton.TranslatePoint(new Point(),view).Y;
            Check(view.ActualHeight-before-view.SelectionModeButton.ActualHeight<12&&view.SelectionModeButton.ActualHeight>=44,"相册多选入口位于底部可触及区域："+side);
            Album.ToggleMulti();await Dispatcher.InvokeAsync(()=>{},System.Windows.Threading.DispatcherPriority.ApplicationIdle);UpdateLayout();
            var after=view.SelectionModeButton.TranslatePoint(new Point(),view).Y;
            Check(Math.Abs(before-after)<1&&Equals(view.SelectionModeButton.Content,"完成"),"进入多选后完成按钮仍在同一低位："+side);
            Check(new[]{view.SelectAllButton,view.ExportSelectionButton,view.RemoveSelectionButton,view.DeleteSelectionButton}.All(button=>
                button.TranslatePoint(new Point(),view).Y>=view.ActualHeight-120&&button.ActualHeight>=44&&button.ActualWidth>=44),"全部批量操作保持在相册底部："+side);
            Album.EndMulti();
        }
        ChangeAlbumSide(0);
        CloseFlyouts();ActivatePage(_demoPage,null);RefreshInteraction();
        Check(!PhotoProcessButton.IsEnabled,"示例页不提供无效处理操作");
        Check(LeftPrevious.Visibility==Visibility.Visible&&LeftNext.Visibility==Visibility.Visible&&CameraSettingsButton.Visibility==Visibility.Collapsed&&CenterToolbar.Visibility==Visibility.Visible,"看图左底栏为菜单、页码、上一页、下一页，并显示中栏");
        Check(RightPrevious.Visibility==Visibility.Visible&&RightNext.Visibility==Visibility.Visible&&RightEnter.Visibility==Visibility.Collapsed&&RightPageNumberButton.Visibility==Visibility.Visible&&ImportButton.Visibility==Visibility.Visible,"看图右底栏为上一页、下一页、页码、导入");
        Check(!LivePanel.IsOpen&&!PresetPopup.IsOpen,"看图状态隐藏拍摄区和预设");
        ChangeAlbumSide(1);Album.ToggleMulti();
        Check(!LeftNext.IsEnabled&&!LeftPrevious.IsEnabled&&!PhotoProcessButton.IsEnabled&&!ShutterButton.IsEnabled&&!ImportButton.IsEnabled,"多选隔离导航处理拍照和导入");
        ToggleAlbum(this,new RoutedEventArgs());Check(!Album.IsMulti&&!LeftAlbumPanel.IsOpen&&AlbumPanel.IsOpen,"操作另一侧相册收起原相册并退出多选");
        Check((string)FullScreenButton.Content=="窗口化" && ((System.Windows.Media.SolidColorBrush)ExitAction.Foreground).Color.R>150,"窗口化命名与退出警示色");
        var root=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath))!,"ui-flow-"+Guid.NewGuid().ToString("N")[..6]);Directory.CreateDirectory(root);
        var source=Path.Combine(root,"original.png");var output=Path.Combine(root,"processed.png");
        var bitmap=BitmapSource.Create(2,2,96,96,System.Windows.Media.PixelFormats.Bgr32,null,new byte[16],8);bitmap.Freeze();
        foreach(var path in new[]{source,output}){var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));using var file=File.Create(path);png.Save(file);}
        var page=new PageDocument("流程检查",source,new CanvasPage(2,2),bitmap,root);Pages.Add(page);ActivatePage(page,bitmap);
        Check(!LeftNext.IsEnabled&&!RightNext.IsEnabled,"最后一页禁用下一页");
        ReturnLive(this,new RoutedEventArgs());Surface.Zoom(1.2);var zoomBefore=Surface.PhysicalZoom;var countBefore=Pages.Count;
        var firstCapture=new PageDocument("本轮第一张",source,new CanvasPage(2,2),bitmap,root);
        var scanOptions=Exhibit.Scanning.Experimental.ScanOptions.For(Exhibit.Scanning.Experimental.ScanPreset.Comfortable);
        AddCapturedPage(firstCapture,false,scanOptions);
        AddCapturedPage(new PageDocument("本轮第二张",source,new CanvasPage(2,2),bitmap,root),false,scanOptions);
        Check(Pages.Count==countBefore+2 && !_photoMode && _activePage is null && Surface.PhysicalZoom==zoomBefore,"拍照加入相册但保持实况与缩放");
        Check(LeftEnter.IsEnabled&&RightEnter.IsEnabled,"拍摄后两侧讲解入口同时启用");
        var savedState=WindowState;WindowState=WindowState.Minimized;WindowState=savedState;
        Check(_captureRound.Count==2,"最小化恢复保留本轮拍摄记录");
        await EnterCaptureRoundAsync();
        Check(_activePage==firstCapture&&_photoMode,"讲解从本次进入拍摄状态的第一张照片开始");
        ReturnLive(this,new RoutedEventArgs());
        Check(_captureRound.Count==0&&!LeftEnter.IsEnabled&&!RightEnter.IsEnabled,"再次进入拍摄状态开始新一轮，不沿用本次启动时的旧照片");
        AddCapturedPage(new PageDocument("上一轮延迟保存",source,new CanvasPage(2,2),bitmap,root),false,scanOptions,_captureRoundId-1);
        Check(_captureRound.Count==0&&!LeftEnter.IsEnabled,"上一轮异步保存晚完成时不会污染新一轮入口");
        Pages.Add(new PageDocument("导入照片",source,new CanvasPage(2,2),bitmap,root));
        await EnterCaptureRoundAsync();
        Check(!_photoMode&&_captureRound.Count==0&&!LeftEnter.IsEnabled,"历史与导入照片不计入本轮拍摄");
        var removedCapture=new PageDocument("第二轮被移除的第一张",source,new CanvasPage(2,2),bitmap,root);
        var secondRound=new PageDocument("第二轮保留的第一张",source,new CanvasPage(2,2),bitmap,root);
        AddCapturedPage(removedCapture,false,scanOptions);AddCapturedPage(secondRound,false,scanOptions);
        Pages.Remove(removedCapture);await EnterCaptureRoundAsync();
        Check(_activePage==secondRound,"移除本轮第一张后从本轮仍保留的第一张开始");
        Check(Equals(PageNumberButton.Content,RightPageNumberButton.Content),"左右页码保持同步");
        ReturnLive(this,new RoutedEventArgs());ActivatePage(page,bitmap);
        var manifest=Scanning.ScanQueue.Manifest(root,source);Directory.CreateDirectory(Path.GetDirectoryName(manifest)!);
        var hash=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(source)));
        var variant=new Scanning.ScanVersion(output,hash,Exhibit.Scanning.Experimental.ScanOptions.For(Exhibit.Scanning.Experimental.ScanPreset.Comfortable),1,[],DateTimeOffset.UtcNow);
        File.WriteAllText(manifest,JsonSerializer.Serialize(new[]{variant}));page.ProcessedPath=output;
        ToggleScanVersion(this,new RoutedEventArgs());ReturnLive(this,new RoutedEventArgs());
        while(_switchingVersion)await Task.Delay(10);
        Check(!_photoMode&&_activePage is null,"异步版本加载不能抢回已返回的实况");
        await PreviewPageAsync(page);ToggleScanVersion(this,new RoutedEventArgs());while(_switchingVersion)await Task.Delay(10);
        Check(page.ShowProcessed&&_activePage==page,"处理版切换成功");
        ToggleScanVersion(this,new RoutedEventArgs());while(_switchingVersion)await Task.Delay(10);
        Check(!page.ShowProcessed&&_activePage==page,"原图切换成功");
        var previous=_activeBitmap;File.Delete(output);ToggleScanVersion(this,new RoutedEventArgs());while(_switchingVersion)await Task.Delay(10);
        Check(!page.ShowProcessed&&ReferenceEquals(previous,_activeBitmap),"处理版缺失时保留原图与状态");
        ActivatePage(_demoPage,null);RefreshInteraction();Check(!LeftPrevious.IsEnabled&&!RightPrevious.IsEnabled,"第一页两侧均禁用上一页");
        Check(PageNumberButton.Visibility==Visibility.Visible && CameraSettingsButton.Visibility==Visibility.Collapsed && LeftNext.Visibility==Visibility.Visible,"看图保留页码及翻页按钮，隐藏设备按钮");
        var originalTheme=Preferences.PresentationSettings.Current.Theme;
        try
        {
            foreach(var theme in Preferences.ThemeManager.Choices)
            {
                Preferences.ThemeManager.Apply(theme.Id);
                Check(((System.Windows.Media.SolidColorBrush)FindResource("Accent")).Color==(System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(theme.Accent),"主题实时切换："+theme.Name);
                Check(FindResource("ActiveBackground") is System.Windows.Media.SolidColorBrush && FindResource("AccentLine") is System.Windows.Media.SolidColorBrush,"独立纯色与浅色底："+theme.Id);
                System.Windows.Media.Color ColorOf(string key)=>((System.Windows.Media.SolidColorBrush)FindResource(key)).Color;
                Check(FindResource("PanelBackground") is System.Windows.Media.LinearGradientBrush paper &&
                      paper.GradientStops.All(stop => stop.Color.A >= 248 && stop.Color.A < 255),
                    "纸感浮层限制底图透出："+theme.Id);
                Check(LeftToolbar.Background is System.Windows.Media.LinearGradientBrush dock &&
                      dock.GradientStops.All(stop => stop.Color.A is >= 225 and <= 242) &&
                      RightToolbar.Background == dock && LeftToolbar.Opacity == 1 && RightToolbar.Opacity == 1,
                    "左右主栏仅底板半透明，内容保持实色："+theme.Id);
                Check(Contrast(ColorOf("ToolbarInk"),ColorOf("SelectionBackground"))>=7 &&
                      new[]{"IconBlueSelectedEdge","IconVioletSelectedEdge","IconPinkSelectedEdge"}.All(key=>
                          Contrast(ColorOf(key),ColorOf("SelectionBackground"))>=4.5),
                    "底栏文字与三种图标轮廓在选中背景上清晰可辨："+theme.Id);
                if(theme.Id=="sky")Check(new[]{"IconBlueBase","IconVioletBase","IconPinkBase"}.Select(ColorOf).All(color=>color.B>=color.R&&color.B>=color.G),"天空蓝主题的 B 图标全部使用蓝色系");
                if(theme.Id=="qinghui")Check(ColorOf("IconBlueBase")!=ColorOf("IconVioletBase")&&ColorOf("IconVioletBase")!=ColorOf("IconPinkBase"),"默认主题的 B 图标分别使用蓝紫粉");
                Check(Contrast(ColorOf("ActiveForeground"),ColorOf("ActiveBackground"))>=4.5 && Contrast(ColorOf("AccentVioletText"),ColorOf("SelectionBackground"))>=4.5,"浅色底上的小字对比度："+theme.Id);
                var gradient=(System.Windows.Media.LinearGradientBrush)FindResource("ShutterBackground");
                Check(gradient.GradientStops.Count==3 && gradient.GradientStops[0].Color==System.Windows.Media.Colors.White,"快门只用白色到浅主色渐变："+theme.Id);
                var ring=new Controls.GradientRing { First=(System.Windows.Media.Color)FindResource("ShutterRingFirst"),Second=(System.Windows.Media.Color)FindResource("ShutterRingSecond"),Third=(System.Windows.Media.Color)FindResource("ShutterRingThird") };
                Check(ring.ColorAt(0)==ring.First && ring.ColorAt(1.0/3)==ring.Second && ring.ColorAt(2.0/3)==ring.Third && ring.ColorAt(1)==ring.First,"快门环沿圆周经过三种主题色并闭合："+theme.Id);
            }
        }
        finally{Preferences.ThemeManager.Apply(originalTheme);}
        Check(Album.Items.Count>0 && Album.Summary.Contains("张照片"),"相册普通状态显示照片计数");
        PrepareMixedAlbumForReview();UpdateLayout();
        var bar=FindVisuals<System.Windows.Controls.Primitives.ScrollBar>(LeftAlbumView).First(b=>b.Orientation==System.Windows.Controls.Orientation.Vertical);
        Check(bar.ActualWidth<=9 && !System.Windows.Controls.ContextMenuService.GetIsEnabled(bar),"相册使用紧凑滚动条并关闭系统滚动菜单");
        var scroller=FindVisuals<System.Windows.Controls.ScrollViewer>(LeftAlbumView).First();
        scroller.ScrollToBottom();UpdateLayout();
        Check(scroller.VerticalOffset>0,"更换滚动条后相册仍可滚动至末尾");
        File.WriteAllText(reportPath,JsonSerializer.Serialize(new{Passed=passed},new JsonSerializerOptions{WriteIndented=true}));
    }
    private static double Contrast(System.Windows.Media.Color a,System.Windows.Media.Color b)
    {
        static double L(System.Windows.Media.Color c)
        {
            static double Channel(byte v){var x=v/255d;return x<=.04045?x/12.92:Math.Pow((x+.055)/1.055,2.4);}
            return .2126*Channel(c.R)+.7152*Channel(c.G)+.0722*Channel(c.B);
        }
        var x=L(a);var y=L(b);return (Math.Max(x,y)+.05)/(Math.Min(x,y)+.05);
    }
    private static IEnumerable<T> FindVisuals<T>(DependencyObject root)where T:DependencyObject
    {
        for(var i=0;i<System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);i++)
        {
            var child=System.Windows.Media.VisualTreeHelper.GetChild(root,i);if(child is T match)yield return match;
            foreach(var descendant in FindVisuals<T>(child))yield return descendant;
        }
    }
}
