using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Exhibit.App.Album;
using Exhibit.App.Pages;
using Exhibit.App.Preferences;
using Exhibit.Core;

namespace Exhibit.App;

public partial class MainWindow
{
    private async Task CheckInterfaceScaleAsync(Action<bool, string> check)
    {
        var reference = new Size(1920, 1080);
        double PhysicalButtonWidth(double dpi)
            => 50 * dpi * InterfaceLayoutFactor(150, dpi, new Size(reference.Width / dpi, reference.Height / dpi));

        check(Math.Abs(PhysicalButtonWidth(1.25) - 75) < .001 &&
              Math.Abs(PhysicalButtonWidth(1.5) - 75) < .001,
              "同样大小的屏幕在系统 125% 和 150% 时都以 75 像素显示主栏按钮");

        var saved = PresentationSettings.Current;
        bool ActualButtonWidthMatches(int percent)
        {
            var left = MenuButton.PointToScreen(new Point());
            var right = MenuButton.PointToScreen(new Point(MenuButton.ActualWidth, 0));
            var dpi = VisualTreeHelper.GetDpi(HostLayout).DpiScaleX;
            var expected = 50 * dpi * InterfaceLayoutFactor(percent, dpi, HostLayout.RenderSize);
            return Math.Abs(right.X - left.X - expected) < 2 && Math.Abs(Surface.ActualWidth - HostLayout.ActualWidth) < 1;
        }
        try
        {
            PreviewInterfaceScale(135);
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
            check(ActualButtonWidthMatches(135) && PresentationSettings.Current.MainInterfacePercent == saved.MainInterfacePercent,
                "拖动时主栏可预览 135% 缩放，无需先保存设置");
            PreviewInterfaceScale(null);
            foreach (int percent in new[] { 110, 125, 150 })
            {
                PresentationSettings.Save(saved with { MainInterfacePercent = percent });
                await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
                check(ActualButtonWidthMatches(percent),
                    $"切换主界面缩放至 {percent}% 立即改变按钮大小，画布仍铺满窗口");
            }
        }
        finally
        {
            PreviewInterfaceScale(null);
            PresentationSettings.Save(saved);
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
        }
    }

    private async Task CheckAlbumStabilityAsync(Action<bool, string> check)
    {
        var view = RightAlbumView;
        var previousSession = view.Session;
        var session = new AlbumSession();
        for (var i = 0; i < 2; i++) AddPage(i);

        void AddPage(int index)
        {
            var width = index % 2 == 0 ? 240 : 320;
            var height = index % 2 == 0 ? 320 : 180;
            var drawing = new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(0, 0, width, height)));
            var image = new DrawingImage(drawing);
            image.Freeze();
            session.Items.Add(new PageDocument($"相册布局检查 {index + 1}", null, new CanvasPage(width, height), image));
        }

        async Task SettleAsync()
        {
            await Dispatcher.InvokeAsync(UpdateLayout, DispatcherPriority.ApplicationIdle);
        }

        try
        {
            view.Session = session;
            await SettleAsync();
            var scroll = FindVisuals<ScrollViewer>(view.Thumbnails).First();
            var first = (ListBoxItem)view.Thumbnails.ItemContainerGenerator.ContainerFromIndex(0)!;
            var threshold = view.ActualHeight - scroll.ViewportHeight + first.ActualHeight * 2;
            view.Height = threshold + 4;
            await SettleAsync();
            var width = first.ActualWidth;
            check(scroll.ScrollableHeight < 1, "4:3 相册能容纳恰好放得下的两张照片");
            view.Height = threshold - 4;
            await SettleAsync();
            first = (ListBoxItem)view.Thumbnails.ItemContainerGenerator.ContainerFromIndex(0)!;
            check(scroll.ScrollableHeight > 1 && Math.Abs(first.ActualWidth - width) < .5,
                "越过 4:3 相册滚动边界，滚动条不会再改变卡片宽度");

            for (var i = 2; i < 200; i++) AddPage(i);
            view.ClearValue(HeightProperty);
            foreach (var index in new[] { 199, 85, 170, 0, 199 })
            {
                view.ScrollTo(session.Items[index]);
                await SettleAsync();
            }
            var last = view.Thumbnails.ItemContainerGenerator.ContainerFromIndex(199) as ListBoxItem;
            var visibleContainers = FindVisuals<ListBoxItem>(view.Thumbnails).Count();
            check(last is not null && scroll.VerticalOffset > 0 && visibleContainers < session.Items.Count / 3,
                $"200 张 4:3 照片可滚动至末尾，列表仍只保留附近的 {visibleContainers} 个卡片容器");

            var changes = 0;
            ScrollChangedEventHandler recordChange = (_, e) =>
            {
                if (e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0 || e.ViewportWidthChange != 0) changes++;
            };
            scroll.ScrollChanged += recordChange;
            try
            {
                await Task.Delay(450);
                await SettleAsync();
                check(changes == 0, "4:3 相册停止滚动后，视口与内容高度不再来回变化");
            }
            finally { scroll.ScrollChanged -= recordChange; }
        }
        finally
        {
            view.ClearValue(HeightProperty);
            view.Session = previousSession;
        }
    }
}
