using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using System.Collections.ObjectModel;
using Exhibit.App.Album;
using Exhibit.App.Imaging;
using Exhibit.App.Pages;
using Exhibit.Core;
namespace Exhibit.App;
public partial class MainWindow : Window
{
    private bool _fullScreen, _photoMode, _wasMulti;
    private WindowState _previousState;
    private long _loadVersion;
    private readonly LatestImageRequest _imageRequests = new();
    private PageDocument? _requestedPage;
    // Only explicit diagnostic/review fixtures request the sample document.
    private PageDocument? _reviewDemo;
    private PageDocument _demoPage => _reviewDemo ??= new("示例讲义", null, new CanvasPage(1240, 1754), Surface.DemoPreview);
    private PageDocument? _activePage;
    private readonly List<PageDocument> _captureRound = new();
    private long _captureRoundId;
    private BitmapSource? _activeBitmap;
    private CanvasPage _livePage = new(1080, 1920);
    public AlbumSession Album { get; } = new();
    public ObservableCollection<PageDocument> Pages => Album.Items;
    public MainWindow(bool initializeCamera = true)
    {
        InitializeComponent();
        InitializeInterfaceScale();
        InitializeAnnotations();
        InitializePanelLayout();
        RefreshPresetLabel();
        InitializeCameraUi();RefreshShutterPresentation();
        InitializeScanning();
        foreach (var view in new[] { LeftAlbumView, RightAlbumView })
        {
            view.Session = Album;
            view.PreviewRequested += async page => await PreviewPageAsync(page);
            view.ReturnLiveRequested += () => ReturnLive(this, new RoutedEventArgs());
            view.ExportRequested += async () => await ExportMarkedAsync();
            view.RemoveRequested += HideMarked;
            view.HideOneRequested += page => HidePhoto(page);
            view.SaveOneRequested += async page => await SaveAlbumPhotoAsync(page);
            view.DeleteOneRequested += async page => await DeleteAlbumPhotosAsync([page]);
            view.DeleteMarkedRequested += async () => await DeleteAlbumPhotosAsync(Album.Marked);
        }
        DataContext = this;
        Album.PropertyChanged += (_, _) =>
        {
            if (Album.IsMulti && !_wasMulti) ++_loadVersion;
            _wasMulti = Album.IsMulti;
            RefreshInteraction();
        };
        Pages.CollectionChanged += (_, args) =>
        {
            if(args.Action==System.Collections.Specialized.NotifyCollectionChangedAction.Reset)_captureRound.Clear();
            else if(args.OldItems is not null)foreach(PageDocument removed in args.OldItems)_captureRound.Remove(removed);
            UpdatePageNumber();RefreshInteraction();
        };
        Surface.ShowLivePreview(_livePage);
        UpdatePageNumber();
        RefreshInteraction();
        Loaded += async (_, _) => { SetFullScreen(true); ReturnLive(this, new RoutedEventArgs()); if(initializeCamera)await InitializeCameraAsync(); };
    }
    private void Fit(object sender, RoutedEventArgs e) => Surface.Fit();
    private void ActualSize(object sender, RoutedEventArgs e) => Surface.ActualSize();
    private void ZoomIn(object sender, RoutedEventArgs e) => Surface.Zoom(1.25);
    private void ZoomOut(object sender, RoutedEventArgs e) => Surface.Zoom(0.8);
    private void ShowDemo(object sender, RoutedEventArgs e)
    { ++_loadVersion; if (!Pages.Contains(_demoPage)) Pages.Add(_demoPage); ActivatePage(_demoPage, null); }
    private async void OpenImage(object sender, RoutedEventArgs e)
    {
        if (Album.IsBusy || Album.IsMulti) return;
        CloseDockPanelsExcept(null);
        var picker = new OpenFileDialog { Filter = "图片|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff", Multiselect = true };
        if(picker.ShowDialog(this)!=true)return;
        var version=++_loadVersion;var failed=0;var added=0;PageDocument? first=null;
        Album.IsBusy=true;
        try
        {
            foreach(var path in picker.FileNames.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                Status.Text=$"正在导入 {added+failed+1} / {picker.FileNames.Length}…";
                var existing=Pages.FirstOrDefault(p=>string.Equals(p.SourcePath,path,StringComparison.OrdinalIgnoreCase));
                if(existing is not null){first??=existing;continue;}
                try
                {
                    var meta=await Task.Run(()=>ImageLoader.LoadThumbnail(path));
                    var page=new PageDocument(Path.GetFileName(path),path,new CanvasPage(meta.Width,meta.Height),meta.Thumbnail);
                    Pages.Add(page);first??=page;added++;
                }
                catch(Exception error)when(ImageError(error)){failed++;}
                if(_closingCamera)return;
            }
            if(version==_loadVersion && first is not null)
            {
                var bitmap=await _imageRequests.RunAsync(_=>ImageLoader.Load(first.DisplayPath));
                if(version==_loadVersion)ActivatePage(first,bitmap);
            }
            if(version==_loadVersion)Status.Text=$"已导入 {added} 张"+(failed>0?$" · {failed} 张无法读取，当前画面已保留":"");
        }
        catch(OperationCanceledException) { }
        catch(Exception error)when(ImageError(error)){if(version==_loadVersion)Status.Text="打开失败，已保留当前画面："+error.Message;}
        finally{Album.IsBusy=false;}
    }
    private void ActivatePage(PageDocument document, BitmapSource? image,bool playFeedback=true)
    {
        if(document.ShowProcessed && image is not null && (document.ProcessedPage is null || document.ProcessedPage.PixelWidth != image.PixelWidth || document.ProcessedPage.PixelHeight != image.PixelHeight)) document.ProcessedPage = new CanvasPage(image.PixelWidth,image.PixelHeight);
        var changedPage = _activePage != document;
        Surface.ShowPage(document.ShowProcessed ? document.ProcessedPage ?? document.Page : document.Page, image);
        _activePage = document; _activeBitmap = image;
        Album.SetCurrent(document);
        if(IsLoaded && playFeedback && changedPage)Audio.SoundFeedback.Play(Audio.SoundCue.Page);
        LeftAlbumView.ScrollTo(document); RightAlbumView.ScrollTo(document);
        Status.Text = string.Empty;
        SetPhotoMode(true);
        _ = AttachAnnotationsAsync(document);
    }
    private async Task PreviewPageAsync(PageDocument document)
    {
        if (Album.IsMulti || Album.IsBusy || !Pages.Contains(document)) return;
        var version = ++_loadVersion;
        _requestedPage = document;
        _imageRequests.Cancel();
        if (document == _activePage) { _requestedPage=null;Status.Text=string.Empty;return; }
        Status.Text = "正在打开页面…";
        try
        {
            if(document.SourcePath is not null && document.ProcessedPath is null)
            {
                var latest=await Task.Run(()=>Scanning.ScanQueue.Versions(document.ScanRoot,document.SourcePath).LastOrDefault());
                if(version!=_loadVersion || _closingCamera)return;
                if(document.ProcessedPath is null && latest is not null)
                {
                    document.ProcessedPath=latest.Output;
                    document.ShowProcessed=true;
                }
            }
            var path = document.DisplayPath;
            var image = document.SourcePath is null ? null : await _imageRequests.RunAsync(_ => ImageLoader.Load(path));
            if(version!=_loadVersion || _closingCamera)return;
            // Completion may change the preferred version while the bitmap is loading.
            if(document.SourcePath is not null && path!=document.DisplayPath)
                image=await _imageRequests.RunAsync(_=>ImageLoader.Load(document.DisplayPath));
            if (version == _loadVersion && Pages.Contains(document)) ActivatePage(document, image);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (ImageError(error)) { if (version == _loadVersion) Status.Text = $"打开失败，已保留原页：{error.Message}"; }
        finally { if(version==_loadVersion)_requestedPage=null; }
    }
    private static bool ImageError(Exception e) => e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException;
    private async Task ExportMarkedAsync()
    {
        if (!Album.CanAct) return;
        var picker = new OpenFolderDialog { Title = "选择导出文件夹" };
        if (picker.ShowDialog(this) != true) return;
        var snapshot = Album.Marked.ToArray();
        Album.IsBusy = true;
        Status.Text = $"正在导出 {snapshot.Length} 项…";
        try
        {
            var items = snapshot.Select(p => new BatchExportItem(p.Title, p.SourcePath,
                p.SourcePath is null ? RenderOriginalDemo(p) : null)).ToArray();
            var result = await Task.Run(() => BatchExporter.Export(items, picker.FolderName));
            Status.Text = $"已导出 {result.Exported} 项" + (result.Failed.Count == 0 ? "，原文件未改动" : $"，{result.Failed.Count} 项失败（请检查源文件和文件夹权限）");
        }
        catch (Exception error) when (ImageError(error)) { Status.Text = $"导出失败：{error.Message}"; }
        finally { Album.IsBusy = false; }
    }
    private static byte[] RenderOriginalDemo(PageDocument document)
    {
        var width = (int)document.Page.PixelWidth; var height = (int)document.Page.PixelHeight;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) dc.DrawImage(document.Thumbnail, new Rect(0, 0, width, height));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream(); encoder.Save(stream); return stream.ToArray();
    }
    internal void SetFullScreen(bool fullScreen)
    {
        if (fullScreen == _fullScreen) return;
        if (fullScreen)
        { _previousState = WindowState; WindowState = WindowState.Normal; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; WindowState = WindowState.Maximized; }
        else
        { WindowState = WindowState.Normal; WindowStyle = WindowStyle.SingleBorderWindow; ResizeMode = ResizeMode.CanResize; WindowState = _previousState; }
        _fullScreen = fullScreen; FullScreenButton.Content = fullScreen ? "窗口化" : "全屏显示"; FullScreenButton.Icon = fullScreen ? "Window" : "Fullscreen";
    }
    private void Minimize(object sender, RoutedEventArgs e) { AppMenu.IsOpen = false; WindowState = WindowState.Minimized; }
    private void Exit(object sender, RoutedEventArgs e) => Close();
    private void SelectMove(object sender, RoutedEventArgs e) { Surface.SelectAnnotationTool(Canvas.AnnotationTool.Move); Surface.Focus(); }
    private void ShowMenu(object sender, RoutedEventArgs e) => ToggleFlyout(AppMenu);
    private void OpenPreferences(object sender, RoutedEventArgs e)
    {
        CancelTimedShutter();CloseFlyouts();
        var settings = new SettingsWindow { Owner = this };
        AttachCameraPanel(settings.CameraDefaults);
        settings.ShowDialog();
        settings.CameraDefaults.FlushParameters(); _cameraPanels.Remove(settings.CameraDefaults);
        RefreshPresetLabel();RefreshInteraction();
    }
    private async void ShowSettings(object sender, RoutedEventArgs e)
    {
        CloseDockPanelsExcept(DetailsPopup);
        if(DetailsPopup.IsOpen){DetailsPopup.IsOpen=false;return;}
        DetailsTitle.Text="设备";DetailsPopup.IsOpen=true;
        await RefreshCamerasAsync();
        if(!_camera.HasFreshFrame && !_cameraBusy){_retryCount=0;await ConnectCameraAsync();}
    }
    private void ToggleFullScreen(object sender,RoutedEventArgs e){CloseFlyouts();SetFullScreen(!_fullScreen);}
    private void ToggleLeftAlbum(object sender, RoutedEventArgs e)
    { Album.EndMulti();CloseDockPanelsExcept(LeftAlbumPanel);LeftAlbumPanel.IsOpen=!LeftAlbumPanel.IsOpen; }
    private void ToggleAlbum(object sender, RoutedEventArgs e)
    { Album.EndMulti();CloseDockPanelsExcept(AlbumPanel);AlbumPanel.IsOpen=!AlbumPanel.IsOpen; }
    private void ChangeAlbumSide(int side)
    {
        Album.EndMulti();
        if(side==0){LeftAlbumPanel.IsOpen=false;AlbumPanel.IsOpen=false;}
        else {var album=side==1?LeftAlbumPanel:AlbumPanel;CloseDockPanelsExcept(album);album.IsOpen=true;album.BringForward();}
    }
    private void ReturnLive(object sender, RoutedEventArgs e)
    { ++_loadVersion; _imageRequests.Cancel(); _requestedPage=null; Album.EndMulti(); _activePage = null; _activeBitmap = null; Surface.ShowLivePreview(_livePage); if (_presenter?.Bitmap is { } bitmap && _presenter.BitmapSession==_camera.Session && _camera.HasFrame) { Surface.SetImageRotation(PreviewRotation(bitmap.PixelWidth,bitmap.PixelHeight));Surface.UpdateLiveFrame(bitmap); } Album.SetCurrent(null); SetPhotoMode(false); Status.Text = string.Empty; }
    internal void PrepareLivePreviewForReview() => ReturnLive(this, new RoutedEventArgs());
    internal FrameworkElement PresetPreviewContent => (FrameworkElement)PresetPopup.Child;
    internal FrameworkElement MenuPreviewContent => (FrameworkElement)AppMenu.Child;
    internal FrameworkElement SettingsPreviewContent => (FrameworkElement)DetailsPopup.Child;
    internal void PrepareAlbumForReview(bool left, bool multi)
    {
        ChangeAlbumSide(left ? 1 : 2);
        if (multi) { Album.ToggleMulti(); Album.ToggleAll(); }
    }
    private void SetPhotoMode(bool photo)
    {
        // Only a photo-to-live transition starts a new capture round. Camera
        // suspension (e.g. minimizing) does not change the interaction mode.
        if(_photoMode&&!photo){_captureRound.Clear();++_captureRoundId;}
        _photoMode = photo;
        if(!photo)AnnotationPopup.IsOpen=false;
        UpdateCaptureDemand();
        Surface.Visibility = Visibility.Visible;
        if(photo){PresetPopup.IsOpen=false;TimerPopup.IsOpen=false;}else PhotoProcessPopup.IsOpen=false;
        CenterToolbar.Visibility=photo?Visibility.Visible:Visibility.Collapsed;
        ReturnLivePanel.Visibility = ReturnLiveButton.Visibility = photo ? Visibility.Visible : Visibility.Collapsed;
        LeftPrevious.Visibility=LeftNext.Visibility=RightPrevious.Visibility=RightNext.Visibility=photo?Visibility.Visible:Visibility.Collapsed;
        LeftEnter.Visibility=RightEnter.Visibility=CameraSettingsButton.Visibility=photo?Visibility.Collapsed:Visibility.Visible;
        UpdatePageNumber();
        RefreshPanelLayout();
        RefreshInteraction();
    }
    private void UpdatePageNumber()
    {
        if (PageNumberButton is null) return;
        var index = _photoMode && _activePage is not null ? Pages.IndexOf(_activePage) + 1 : 0;
        PageNumberButton.Content=RightPageNumberButton.Content=$"{Math.Max(0,index)}/{Pages.Count}";
    }
    private async void EnterCaptureRound(object sender,RoutedEventArgs e) => await EnterCaptureRoundAsync();
    private Task EnterCaptureRoundAsync() => _photoMode||Album.IsBusy||Album.IsMulti||_captureRound.Count==0
        ? Task.CompletedTask : PreviewPageAsync(_captureRound[0]);
    private void PreviousPage(object sender, RoutedEventArgs e) => NavigatePage(-1);
    private void NextPage(object sender, RoutedEventArgs e) => NavigatePage(1);
    private async void NavigatePage(int direction)
    { if (Album.IsMulti || Album.IsBusy || Pages.Count == 0) return; var index = _activePage is null ? -1 : Pages.IndexOf(_requestedPage ?? _activePage); await PreviewPageAsync(Pages[index < 0 ? 0 : Math.Clamp(index + direction, 0, Pages.Count - 1)]); }
    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        // Let a native combo consume Escape/type-ahead before global shortcuts.
        if (CameraOptions.HasOpenDropDown) return;
        if (_photoMode && Keyboard.Modifiers == ModifierKeys.Control && e.Key is Key.Z or Key.Y)
        { if(e.Key==Key.Z)UndoInk(sender,e);else RedoInk(sender,e);e.Handled=true;return; }
        if ((DetailsPopup.IsOpen || PresetPopup.IsOpen || PhotoProcessPopup.IsOpen || TimerPopup.IsOpen) && e.Key is not (Key.Escape or Key.F11)) return;
        if (e.Key == Key.Space && !_photoMode && !DetailsPopup.IsOpen && !AppMenu.IsOpen) { _ = ReleaseShutterAsync(); }
        else if(e.Key==Key.Escape&&_countdown is not null)CancelTimedShutter(true);
        else if (e.Key == Key.Escape && Flyouts.Any(p=>p.IsOpen)) CloseTopFlyout();
        else if (e.Key == Key.Escape && Album.IsMulti) Album.EndMulti();
        else if (e.Key == Key.F11) SetFullScreen(!_fullScreen);
        else if (e.Key == Key.Escape) SetFullScreen(false);
        else if (e.Key == Key.O && Keyboard.Modifiers == ModifierKeys.Control) OpenImage(sender, e);
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.None) Surface.Fit();
        else return;
        e.Handled = true;
    }
}
