using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Exhibit.App.Album;
using Exhibit.App.Pages;
using Exhibit.App.Preferences;
using Exhibit.Core;

namespace Exhibit.App;

public partial class MainWindow
{
    private async Task CheckAlbumActionsAsync(string reportPath, Action<bool,string> check)
    {
        var root = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath))!, "album-actions-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        var source = Path.Combine(root, "source.png");
        var processed = Path.Combine(root, "processed.png");
        var trash = Path.Combine(root, "delete-fixture.png");
        var bitmap = BitmapSource.Create(640, 320, 96, 96, PixelFormats.Gray8, null, new byte[640*320], 640);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var output = File.Create(source)) encoder.Save(output);
        File.Copy(source, processed);
        File.Copy(source, trash);
        var page = new PageDocument("相册操作测试照片", source, new CanvasPage(640,320), Imaging.ImageLoader.LoadThumbnail(source).Thumbnail, root);
        var portraitBitmap = BitmapSource.Create(120, 360, 96, 96, PixelFormats.Gray8, null, new byte[120*360], 120);
        var portrait = new PageDocument("竖图预览测试", null, new CanvasPage(120,360), portraitBitmap, root);
        var preferences = PresentationSettings.Current;

        async Task Settle() => await Dispatcher.InvokeAsync(UpdateLayout,DispatcherPriority.ApplicationIdle);
        bool CaptureIsHiddenAndAlbumGetsInput()
        {
            var point = LeftAlbumView.TranslatePoint(new Point(40,80),InterfaceLayer);
            var hit = InterfaceLayer.InputHitTest(point) as DependencyObject;
            return !LivePanel.IsOpen && !CaptureCard.IsVisible && !TimerPopup.IsOpen &&
                Controls.UiTree.Contains(LeftAlbumView,hit);
        }
        async Task WaitForThumbnail(AlbumThumbnail thumbnail, int width, ImageSource? previous=null)
        {
            for (var attempt=0; attempt<100; attempt++)
            {
                if (thumbnail.Background is ImageBrush { ImageSource: BitmapSource image } &&
                    image.PixelWidth==width && !ReferenceEquals(image,previous)) return;
                await Task.Delay(15);
            }
            throw new InvalidOperationException($"Thumbnail did not reach {width}px");
        }

        Pages.Insert(0,page);
        Pages.Insert(1,portrait);
        try
        {
            ChangeAlbumSide(1);
            await Settle();
            check(CaptureIsHiddenAndAlbumGetsInput(),"左相册打开时拍摄区收起，相册收到触摸命中");
            SetFullScreen(false);
            Width=1040;
            Height=620;
            PresentationSettings.Save(preferences with { MainInterfacePercent=125 });
            await Settle();
            check(CaptureIsHiddenAndAlbumGetsInput(),"125% 缩放的小窗口中左相册仍可直接操作");
            SetFullScreen(true);
            PresentationSettings.Save(preferences);
            await Settle();
            var view = LeftAlbumView;
            view.ScrollTo(page);
            await Settle();
            var card = FindVisuals<Button>(view).First(button=>button.Content is AlbumTileLayout && ReferenceEquals(button.DataContext,page));
            var thumbnail = FindVisuals<AlbumThumbnail>(card).Single();
            var initial = ((ImageBrush)thumbnail.Background).ImageSource;
            page.ProcessedPath=processed;
            await WaitForThumbnail(thumbnail,192,initial);
            check(!ReferenceEquals(initial,((ImageBrush)thumbnail.Background).ImageSource),"处理完成后，已显示的缩略图切换到处理版");
            PresentationSettings.Save(preferences with { SharpAlbumThumbnails=true });
            await WaitForThumbnail(thumbnail,480);
            check(true,"打开高清设置后，已显示的缩略图升至 480 像素");
            PresentationSettings.Save(preferences with { SharpAlbumThumbnails=false });
            await WaitForThumbnail(thumbnail,192);
            check(true,"关闭高清设置后，缩略图恢复标准尺寸");
            check(view.SelectionModeButton.Icon=="MultiSelect","进入多选的图标不带勾");

            var face = (Grid)card.Parent;
            var tile = (Grid)face.Parent;
            var rail = FindVisuals<Border>(tile).First(border=>border.Name=="PhotoActionRail");
            var more=FindVisuals<Button>(face).First(button=>button.Name=="PhotoMoreButton");
            var initialHeight = tile.ActualHeight;
            more.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,more));
            var slide = (TranslateTransform)face.RenderTransform;
            check(rail.IsVisible && rail.IsHitTestVisible && (double)slide.GetAnimationBaseValue(TranslateTransform.XProperty)==-rail.Width,
                "省略号滑开卡面，露出卡片内部的操作");
            await Task.Delay(150);
            await Settle();
            var railHit = tile.InputHitTest(new Point(tile.ActualWidth-22,tile.ActualHeight/2)) as DependencyObject;
            check(tile.ClipToBounds && Controls.UiTree.Contains(rail,railHit) && Math.Abs(tile.ActualHeight-initialHeight)<1,
                "操作按钮在同一张卡片内可命中，卡片高度和列表位置保持稳定");
            more.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,more));
            check(!rail.IsVisible && slide.X==0,"再次点击省略号合上卡片");
            await Settle();

            var center = new Point(card.ActualWidth/2,50);
            // DiagnosticTouch positions are relative to its element. Use the stationary
            // tile so the finger stays in screen coordinates while the card slides.
            var touch = new DiagnosticTouch(916, tile, PresentationSource.FromVisual(tile)!);
            void Begin() => touch.Down(center);
            void Move(double x, double y) => touch.Move(center+new Vector(x,y));
            Begin();Move(-21,0);
            check(rail.IsVisible && slide.X < -18 && !rail.IsHitTestVisible,"照片跟手向左滑，逐步露出下层操作");
            Move(-5,0);
            touch.Up();
            check(!rail.IsVisible && slide.X==0,"向回拖动后松手，照片回到原位");
            Begin();Move(-21,0);touch.Up();
            check(rail.IsVisible && rail.IsHitTestVisible,"识别横滑并松手后保留卡片内操作");
            view.DismissPhotoActions();
            Begin();Move(-48,0);touch.Capture(null);touch.Up();
            check(rail.IsVisible && rail.IsHitTestVisible,"触摸捕获先于松手丢失时，仍保留已揭开的操作菜单");
            view.DismissPhotoActions();
            await Settle();
            Begin();Move(32,0);
            var preview = view.SwipePreviewImage;
            check(view.SwipePreview.IsOpen && preview.Stretch==Stretch.Uniform &&
                preview.Parent is Border { Opacity: 1 } && Math.Abs(preview.Width/preview.Height-2)<.01 &&
                preview.Width>340,
                "右滑显示更大且不透底的完整横图预览");
            touch.Up();
            check(!view.SwipePreview.IsOpen,"右滑松手收起预览");
            var portraitCard = FindVisuals<Button>(view).First(button=>button.Content is AlbumTileLayout && ReferenceEquals(button.DataContext,portrait));
            var portraitTouch = new DiagnosticTouch(917, portraitCard, PresentationSource.FromVisual(portraitCard)!);
            portraitTouch.Down(new Point(65,40));
            portraitTouch.Move(new Point(97,40));
            check(view.SwipePreview.IsOpen && Math.Abs(preview.Width/preview.Height-1d/3)<.01 &&
                preview.Height>270,"右滑预览竖图时增大预览面积并保持比例");
            portraitTouch.Up();

            Album.ToggleMulti();
            await Settle();
            Begin();Move(-32,0);touch.Up();
            check(page.IsMarked && !rail.IsVisible,"多选模式左滑只勾选当前照片");
            Begin();Move(32,0);
            check(view.SwipePreview.IsOpen,"多选模式仍可右滑预览");
            touch.Up();
            Begin();Move(4,32);touch.Up();
            check(!view.SwipePreview.IsOpen && !rail.IsVisible && page.IsMarked,"纵向拖动不会触发横滑操作");
            Album.EndMulti();

            ChangeAlbumSide(2);
            await Settle();
            var rightView=RightAlbumView;
            rightView.ScrollTo(page);
            await Settle();
            var rightCard=FindVisuals<Button>(rightView).First(button=>button.Content is AlbumTileLayout&&ReferenceEquals(button.DataContext,page));
            var rightFace=(Grid)rightCard.Parent;
            var rightTile=(Grid)rightFace.Parent;
            var rightRail=FindVisuals<Border>(rightTile).Single(border=>border.Name=="PhotoActionRail");
            var rightTouch=new DiagnosticTouch(918,rightTile,PresentationSource.FromVisual(rightTile)!);
            var rightCenter=new Point(rightCard.ActualWidth/2,50);
            rightTouch.Down(rightCenter);
            rightTouch.Move(rightCenter+new Vector(48,0));
            rightTouch.Up();
            check(rightRail.HorizontalAlignment==HorizontalAlignment.Left && rightRail.IsHitTestVisible &&
                rightFace.RenderTransform is TranslateTransform rightSlide &&
                (double)rightSlide.GetAnimationBaseValue(TranslateTransform.XProperty)==rightRail.Width,
                "右相册向右揭开卡片，操作显示于左侧");
            rightView.DismissPhotoActions();
            rightTouch.Down(rightCenter);
            rightTouch.Move(rightCenter+new Vector(-32,0));
            check(rightView.SwipePreview.IsOpen&&rightView.SwipePreview.Placement==PlacementMode.Left,
                "右相册向左滑，在相册内侧预览");
            rightTouch.Up();
            Album.ToggleMulti();
            rightTouch.Down(rightCenter);
            rightTouch.Move(rightCenter+new Vector(32,0));
            rightTouch.Up();
            check(page.IsMarked&&!rightRail.IsVisible,"右相册多选模式向右滑选中照片");
            rightView.RemoveSelectionButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,rightView.RemoveSelectionButton));
            check(rightView.BatchConfirmation.IsVisible&&Equals(rightView.ConfirmBatchActionButton.Content,"确认隐藏")&&Pages.Contains(page),
                "批量隐藏在相册底部先显示确认");
            rightView.ResetBatchConfirmation();
            rightView.DeleteSelectionButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,rightView.DeleteSelectionButton));
            check(rightView.BatchConfirmation.IsVisible&&Equals(rightView.ConfirmBatchActionButton.Content,"确认删除")&&File.Exists(source),
                "批量删除在相册底部先显示确认");
            Album.EndMulti();

            ChangeAlbumSide(1);
            await Settle();
            view.ScrollTo(page);
            await Settle();
            card=FindVisuals<Button>(view).First(button=>button.Content is AlbumTileLayout&&ReferenceEquals(button.DataContext,page));
            face=(Grid)card.Parent;
            rail=FindVisuals<Border>((Grid)face.Parent).Single(border=>border.Name=="PhotoActionRail");
            more=FindVisuals<Button>(face).Single(button=>button.Name=="PhotoMoreButton");
            more.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,more));
            var hide = FindVisuals<Button>(rail).Single(button=>Equals(button.Content,"隐藏"));
            var delete = FindVisuals<Button>(rail).Single(button=>Equals(button.Content,"删除"));
            var confirm = FindVisuals<Button>(rail).Single(button=>button.Name=="ConfirmPhotoActionButton");
            var cancel = FindVisuals<Button>(rail).Single(button=>Equals(button.Content,"取消"));
            delete.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,delete));
            check(Equals(confirm.Content,"确认删除")&&confirm.IsVisible&&File.Exists(source)&&Pages.Contains(page),
                "单张删除在卡片内显示确认，第一次点击不删除");
            cancel.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,cancel));
            check(delete.IsVisible&&!confirm.IsVisible&&File.Exists(source),"取消删除后回到菜单，照片保留");
            hide.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,hide));
            check(confirm.IsVisible&&Equals(confirm.Content,"确认隐藏")&&Pages.Contains(page),"隐藏时卡片内显示确认");
            confirm.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,confirm));
            check(!Pages.Contains(page)&&File.Exists(source),"隐藏只从本次相册移除，保留磁盘原文件");
            var deletePage=new PageDocument("删除测试",trash,new CanvasPage(640,320),page.Thumbnail,root);
            Pages.Insert(0,deletePage);
            view.ScrollTo(deletePage);
            await Settle();
            var deleteCard=FindVisuals<Button>(view).First(button=>button.Content is AlbumTileLayout&&ReferenceEquals(button.DataContext,deletePage));
            var deleteFace=(Grid)deleteCard.Parent;
            var deleteRail=FindVisuals<Border>((Grid)deleteFace.Parent).Single(border=>border.Name=="PhotoActionRail");
            var deleteMore=FindVisuals<Button>(deleteFace).Single(button=>button.Name=="PhotoMoreButton");
            deleteMore.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,deleteMore));
            var deleteAction=FindVisuals<Button>(deleteRail).Single(button=>Equals(button.Content,"删除"));
            deleteAction.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,deleteAction));
            var deleteConfirm=FindVisuals<Button>(deleteRail).Single(button=>button.Name=="ConfirmPhotoActionButton");
            deleteConfirm.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent,deleteConfirm));
            for(var attempt=0;attempt<100&&Album.IsBusy;attempt++)await Task.Delay(25);
            check(!File.Exists(trash) && File.Exists(source),"真正删除仅将指定测试照片移出文件夹");
        }
        finally
        {
            SetFullScreen(true);
            PresentationSettings.Save(preferences);
            Album.EndMulti();
            Pages.Remove(page);
            Pages.Remove(portrait);
            ChangeAlbumSide(0);
        }
    }
}
