using Canvas = System.Windows.Controls.Canvas;
using System;
using System.Buffers;
using System.CodeDom.Compiler;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Exhibit.App.Canvas.Dx;
using Exhibit.App.Album;
using Exhibit.App.Annotations;
using Exhibit.App.Assistant;
using Exhibit.App.Audio;
using Exhibit.App.Canvas;
using Exhibit.App.Capture;
using Exhibit.App.Compare;
using Exhibit.App.Controls;
using Exhibit.App.Diagnostics;
using Exhibit.App.Imaging;
using Exhibit.App.Pages;
using Exhibit.App.Preferences;
using Exhibit.App.Scanning;
using Exhibit.Core;
using Exhibit.Scanning.Experimental;
using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32;
using Windows.Security.Authorization.AppCapabilityAccess;

namespace Exhibit.App;

public partial class MainWindow : Window, IComponentConnector
{	internal sealed class DiagnosticTouch : TouchDevice
	{
		private readonly UIElement _surfaceP;

		private readonly PresentationSource _sourceP;

		private readonly double _size;

		private Point _point;

		private TouchAction _action;

		public DiagnosticTouch(int id, UIElement surface, PresentationSource source, double contactSize = 1.0) : base(id)
		{
			_surfaceP = surface;
			_sourceP = source;
			_size = contactSize;
		}

		public void Down(Point point)
		{
			_point = point;
			_action = (TouchAction)0;
			SetActiveSource(_sourceP);
			Activate();
			ReportDown();
		}

		public void Move(Point point)
		{
			_point = point;
			_action = (TouchAction)1;
			ReportMove();
		}

		public void Up()
		{
			_action = (TouchAction)2;
			ReportUp();
			Deactivate();
		}

		public override TouchPoint GetTouchPoint(IInputElement? relativeTo)
		{
			object obj = ((relativeTo is UIElement) ? relativeTo : null);
			if (obj == null)
			{
				PresentationSource activeSource = ActiveSource;
				Visual obj2 = ((activeSource != null) ? activeSource.RootVisual : null);
				obj = ((obj2 is UIElement) ? obj2 : null);
			}
			UIElement val = (UIElement)obj;
			Point val2 = ((val != null) ? _surfaceP.TranslatePoint(_point, val) : _point);
			return new TouchPoint((TouchDevice)(object)this, val2, new Rect(val2, new Size(_size, _size)), _action);
		}

		public override TouchPointCollection GetIntermediateTouchPoints(IInputElement? relativeTo)
		{
			TouchPointCollection val = new TouchPointCollection();
			((Collection<TouchPoint>)val).Add(GetTouchPoint(relativeTo));
			return val;
		}
	}

	private readonly AnnotationStore _annotationStore = new AnnotationStore();

	private readonly AnnotationDocument _liveAnnotationDocument = new AnnotationDocument();

	private const double EraserHoldMilliseconds = 750.0;

	private bool _eraserHoldActive;

	private long _eraserHoldStarted;

	private bool _eraserHoldCompleted;

	private bool _eraserHoldRenderAttached;

	private bool _suppressEraserClick;

	private Point _eraserHoldOrigin;

	private const double EraserHoldMoveTolerance = 18.0;

	private DispatcherTimer? _eraserHoldHideTimer;

	private long _annotationRequest;

	private bool _syncInkWidth;

	private readonly CameraService _camera = new CameraService();

	private CameraPresenter? _presenter;

	private readonly DispatcherTimer _cameraTimer = new DispatcherTimer
	{
		Interval = TimeSpan.FromSeconds(2L)
	};

	private bool _cameraBusy;

	private bool _takingPhoto;

	private bool _closingCamera;

	private bool _cameraClosed;

	private string? _connectedDevice;

	private long _nextRetry;

	private string? _photoNotice;

	private long _photoNoticeUntil;

	private int _retryCount;

	private (string Message, bool Denied, bool NeedsConsent)? _connectionFailure;

	private bool _askingCameraPermission;

	private CameraPreference _cameraPreference = CameraPreferences.Load() ?? new CameraPreference("", null);

	private readonly List<CameraPanel> _cameraPanels = new List<CameraPanel>();

	private IReadOnlyList<CameraDevice> _availableDevices = Array.Empty<CameraDevice>();

	private IReadOnlyList<CameraAdjustment> _adjustments = Array.Empty<CameraAdjustment>();

	private Task? _refreshDevicesTask;

	private readonly SemaphoreSlim _parameterGate = new SemaphoreSlim(1, 1);

	private readonly CancellationTokenSource _cameraLifetime = new CancellationTokenSource();

	private PerformanceJournal? _performanceJournal;

	private bool _reconnectRequested;

	private CameraDevice? _requestedCamera;

	private Exhibit.Core.CaptureMode? _requestedCameraMode;

	private long _startupConnectionStarted;

	private bool _startupPreviewRecorded;

	private bool _cameraInitialized;

	private bool _cameraInitStarted;

	private bool _reconcilingCapture;

	private bool _captureDemandDirty;

	private CancellationTokenSource? _connectionCancellation;

	private FocusCalibrationWindow? _focusCalibrationWindow;

	private bool _layoutQueued;

	private bool _switchingVersion;

	private const double MinimumInterfaceWidth = 820.0;

	private const double MinimumInterfaceHeight = 440.0;

	private readonly ScaleTransform _interfaceTransform = new ScaleTransform();

	private int? _interfaceScalePreview;

	private bool _processingEnabled;

	private readonly ScanQueue _scans = new ScanQueue();

	private readonly Dictionary<PageDocument, ScanJob> _scanJobs = new Dictionary<PageDocument, ScanJob>();

	private int _delaySeconds = ShutterPreferences.LoadDelay();

	private CancellationTokenSource? _countdown;

	private bool _fullScreen;

	private bool _photoMode;

	private bool _wasMulti;

	private bool _compareActive;

	private PageDocument? _comparePending;

	internal bool CompareActive => _compareActive;

	internal CompareView CompareHost => CompareViewHost;

	internal PageDocument? ComparePending => _comparePending;

	private bool _captureHidden;

	private bool _captureSwiping;

	private bool _captureSwipeTouch;

	private bool _captureMouseDown;

	private int _captureSwipeTouchId = -1;

	private Point _captureSwipeStart;

	private const double CaptureEdgeWidth = 26.0;

	private Point _captureEdgeStart;

	private bool _captureEdgeTracking;

	private int _captureEdgeTouchId = -1;

	internal bool CapturePanelHidden => _captureHidden;

	internal double CapturePanelOffset => CapturePanelSlide.X;

	private WindowState _previousState;

	private long _loadVersion;

	private readonly LatestImageRequest _imageRequests = new LatestImageRequest();

	private PageDocument? _requestedPage;

	private PageDocument? _reviewDemo;

	private PageDocument? _activePage;

	private readonly List<PageDocument> _captureRound = new List<PageDocument>();

	private long _captureRoundId;

	private BitmapSource? _activeBitmap;

	private object? _photoTiming;

	private CanvasPage _livePage = new CanvasPage(1080.0, 1920.0);

	private bool CaptureWanted
	{
		get
		{
			// 看图讲解时保持采集：返回实况无需重新打开摄像头，切换即时完成。
			return (int)WindowState != 1 && !_closingCamera;
		}
	}

	private DockFlyout[] Flyouts => new DockFlyout[6] { AppMenu, DetailsPopup, PresetPopup, PhotoProcessPopup, TimerPopup, AnnotationPopup };

	private PageDocument _demoPage => _reviewDemo ?? (_reviewDemo = new PageDocument("示例讲义", null, new CanvasPage(1240.0, 1754.0), Surface.DemoPreview));

	public AlbumSession Album { get; } = new AlbumSession();

	public ObservableCollection<PageDocument> Pages => Album.Items;

	internal FrameworkElement PresetPreviewContent
	{
		get
		{
			return (FrameworkElement)((Decorator)PresetPopup).Child;
		}
	}

	internal FrameworkElement MenuPreviewContent
	{
		get
		{
			return (FrameworkElement)((Decorator)AppMenu).Child;
		}
	}

	internal FrameworkElement SettingsPreviewContent
	{
		get
		{
			return (FrameworkElement)((Decorator)DetailsPopup).Child;
		}
	}

	private void HideMarked()
	{
		if (Album.CanAct)
		{
			IReadOnlyList<PageDocument> readOnlyList = Album.RemoveMarked();
			FinishAlbumRemoval(readOnlyList);
			Status.Text = $"已隐藏 {readOnlyList.Count} 张照片";
		}
	}

	private void HidePhoto(PageDocument page)
	{
		if (!Album.IsBusy && Pages.Remove(page))
		{
			FinishAlbumRemoval(new _003C_003Ez__ReadOnlySingleElementList<PageDocument>(page));
			Status.Text = "已在本次相册隐藏照片";
		}
	}

	private void FinishAlbumRemoval(IReadOnlyList<PageDocument> removed)
	{
		if (_activePage != null && removed.Contains(_activePage))
		{
			ReturnLive(this, new RoutedEventArgs());
		}
		else if (_requestedPage != null && removed.Contains(_requestedPage))
		{
			_loadVersion++;
			_imageRequests.Cancel();
			_requestedPage = null;
		}
		if (Pages.Count == 0)
		{
			Album.EndMulti();
		}
	}

	private async Task SaveAlbumPhotoAsync(PageDocument page)
	{
		if (Album.IsBusy || !Pages.Contains(page))
		{
			return;
		}
		string path = page.ProcessedPath ?? page.SourcePath;
		string text = ((path == null) ? ".png" : Path.GetExtension(path));
		if (string.IsNullOrEmpty(text))
		{
			text = ".png";
		}
		SaveFileDialog val = new SaveFileDialog
		{
			Title = "另存为",
			FileName = Path.GetFileNameWithoutExtension(page.Title),
			Filter = "照片 (*" + text + ")|*" + text,
			DefaultExt = text,
			AddExtension = true
		};
		if (((CommonDialog)val).ShowDialog((Window)(object)this) != true)
		{
			return;
		}
		Album.IsBusy = true;
		try
		{
			string target = Path.GetFullPath(((FileDialog)val).FileName);
			if (new string[2] { page.SourcePath, page.ProcessedPath }.Any((string p) => p != null && string.Equals(Path.GetFullPath(p), target, StringComparison.OrdinalIgnoreCase)))
			{
				Status.Text = "请选择别的文件名，避免覆盖相册中的照片";
				return;
			}
			if (path != null)
			{
				await Task.Run(() =>
				{
					File.Copy(path, target, overwrite: true);
				});
			}
			else
			{
				await File.WriteAllBytesAsync(target, RenderOriginalDemo(page));
			}
			Status.Text = "照片已另存";
		}
		catch (Exception ex) when (ImageError(ex))
		{
			Status.Text = "另存失败：" + ex.Message;
		}
		finally
		{
			Album.IsBusy = false;
		}
	}

	private async Task DeleteAlbumPhotosAsync(IReadOnlyList<PageDocument> selection)
	{
		if (Album.IsBusy || selection.Count == 0)
		{
			return;
		}
		PageDocument[] photos = selection.Where((PageDocument p) => p.SourcePath != null && !p.IsScanPending && Pages.Contains(p)).ToArray();
		if (photos.Length == 0)
		{
			Status.Text = "选中的照片没有可删除的文件，或正在处理";
			return;
		}
		Album.IsBusy = true;
		try
		{
			List<PageDocument> deleted = new List<PageDocument>();
			string failure = null;
			await Task.Run(() =>
			{
				PageDocument[] array = photos;
				foreach (PageDocument pageDocument in array)
				{
					try
					{
						RecycleAlbumFile(pageDocument.SourcePath);
						deleted.Add(pageDocument);
					}
					catch (OperationCanceledException)
					{
						failure = "已取消";
						break;
					}
					catch (Exception ex2) when (ImageError(ex2) || ex2 is Win32Exception)
					{
						if (failure == null)
						{
							failure = ex2.Message;
						}
					}
				}
			});
			foreach (PageDocument item in deleted)
			{
				Pages.Remove(item);
			}
			FinishAlbumRemoval(deleted);
			Status.Text = $"已将 {deleted.Count} 张原照片移到回收站";
			if (failure != null)
			{
				TextBlock status = Status;
				status.Text = status.Text + "。部分项目保留：" + failure;
			}
		}
		finally
		{
			Album.IsBusy = false;
		}
	}

	private static void RecycleAlbumFile(string source)
	{
		FileSystem.DeleteFile(source, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
	}

	private async Task CheckAlbumActionsAsync(string reportPath, Action<bool, string> check)
	{
		string root = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath)), "album-actions-" + Guid.NewGuid().ToString("N").Substring(0, 8));
		Directory.CreateDirectory(root);
		string source = Path.Combine(root, "source.png");
		string processed = Path.Combine(root, "processed.png");
		string trash = Path.Combine(root, "delete-fixture.png");
		BitmapSource val = BitmapSource.Create(640, 320, 96.0, 96.0, PixelFormats.Gray8, (BitmapPalette)null, (Array)new byte[204800], 640);
		PngBitmapEncoder val2 = new PngBitmapEncoder();
		((BitmapEncoder)val2).Frames.Add(BitmapFrame.Create(val));
		using (FileStream fileStream = File.Create(source))
		{
			((BitmapEncoder)val2).Save((Stream)fileStream);
		}
		File.Copy(source, processed);
		File.Copy(source, trash);
		PageDocument page = new PageDocument("相册操作测试照片", source, new CanvasPage(640.0, 320.0), (ImageSource)(object)ImageLoader.LoadThumbnail(source).Thumbnail, root);
		BitmapSource thumbnail = BitmapSource.Create(120, 360, 96.0, 96.0, PixelFormats.Gray8, (BitmapPalette)null, (Array)new byte[43200], 120);
		PageDocument portrait = new PageDocument("竖图预览测试", null, new CanvasPage(120.0, 360.0), (ImageSource)(object)thumbnail, root);
		PresentationPreference preferences = PresentationSettings.Current;
		Pages.Insert(0, page);
		Pages.Insert(1, portrait);
		try
		{
			ChangeAlbumSide(1);
			await Settle();
			check(CaptureIsHiddenAndAlbumGetsInput(), "左相册打开时拍摄区收起，相册收到触摸命中");
			SetFullScreen(fullScreen: false);
			Width = 1040.0;
			Height = 620.0;
			PresentationSettings.Save(preferences with
			{
				MainInterfacePercent = 125
			});
			await Settle();
			check(CaptureIsHiddenAndAlbumGetsInput(), "125% 缩放的小窗口中左相册仍可直接操作");
			SetFullScreen(fullScreen: true);
			PresentationSettings.Save(preferences);
			await Settle();
			AlbumView view = LeftAlbumView;
			view.ScrollTo(page);
			await Settle();
			Button card = FindVisuals<Button>((DependencyObject)(object)view).First((Button button) => ((ContentControl)button).Content is AlbumTileLayout && ((FrameworkElement)button).DataContext == page);
			AlbumThumbnail thumbnail2 = FindVisuals<AlbumThumbnail>((DependencyObject)(object)card).Single();
			ImageSource initial = ((ImageBrush)((Panel)thumbnail2).Background).ImageSource;
			page.ProcessedPath = processed;
			await WaitForThumbnail(thumbnail2, 192, initial);
			check(initial != ((ImageBrush)((Panel)thumbnail2).Background).ImageSource, "处理完成后，已显示的缩略图切换到处理版");
			PresentationSettings.Save(preferences with
			{
				SharpAlbumThumbnails = true
			});
			await WaitForThumbnail(thumbnail2, 480);
			check(arg1: true, "打开高清设置后，已显示的缩略图升至 480 像素");
			PresentationSettings.Save(preferences with
			{
				SharpAlbumThumbnails = false
			});
			await WaitForThumbnail(thumbnail2, 192);
			check(arg1: true, "关闭高清设置后，缩略图恢复标准尺寸");
			check(view.SelectionModeButton.Icon == "MultiSelect", "进入多选的图标不带勾");
			Grid val3 = (Grid)((FrameworkElement)card).Parent;
			Grid tile = (Grid)((FrameworkElement)val3).Parent;
			Border rail = FindVisuals<Border>((DependencyObject)(object)tile).First((Border border) => ((FrameworkElement)border).Name == "PhotoActionRail");
			Button more = FindVisuals<Button>((DependencyObject)(object)val3).First((Button button) => ((FrameworkElement)button).Name == "PhotoMoreButton");
			double initialHeight = ((FrameworkElement)tile).ActualHeight;
			((UIElement)more).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, (object)more));
			TranslateTransform slide = (TranslateTransform)((UIElement)val3).RenderTransform;
			check(((UIElement)rail).IsVisible && ((UIElement)rail).IsHitTestVisible && (double)((Animatable)slide).GetAnimationBaseValue(TranslateTransform.XProperty) == 0.0 - ((FrameworkElement)rail).Width, "省略号滑开卡面，露出卡片内部的操作");
			await Task.Delay(150);
			await Settle();
			IInputElement val4 = ((UIElement)tile).InputHitTest(new Point(((FrameworkElement)tile).ActualWidth - 22.0, ((FrameworkElement)tile).ActualHeight / 2.0));
			DependencyObject source2 = (DependencyObject)(object)((val4 is DependencyObject) ? val4 : null);
			check(((UIElement)tile).ClipToBounds && UiTree.Contains((DependencyObject)(object)rail, source2) && Math.Abs(((FrameworkElement)tile).ActualHeight - initialHeight) < 1.0, "操作按钮在同一张卡片内可命中，卡片高度和列表位置保持稳定");
			((UIElement)more).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, (object)more));
			check(!((UIElement)rail).IsVisible && slide.X == 0.0, "再次点击省略号合上卡片");
			await Settle();
			Point center = new Point(((FrameworkElement)card).ActualWidth / 2.0, 50.0);
			DiagnosticTouch touch = new DiagnosticTouch(916, (UIElement)(object)tile, PresentationSource.FromVisual((Visual)(object)tile));
			Begin();
			Move(-21.0, 0.0);
			check(((UIElement)rail).IsVisible && slide.X < -18.0 && !((UIElement)rail).IsHitTestVisible, "照片跟手向左滑，逐步露出下层操作");
			Move(-5.0, 0.0);
			touch.Up();
			check(!((UIElement)rail).IsVisible && slide.X == 0.0, "向回拖动后松手，照片回到原位");
			Begin();
			Move(-21.0, 0.0);
			touch.Up();
			check(((UIElement)rail).IsVisible && ((UIElement)rail).IsHitTestVisible, "识别横滑并松手后保留卡片内操作");
			view.DismissPhotoActions();
			Begin();
			Move(-48.0, 0.0);
			((TouchDevice)touch).Capture((IInputElement)null);
			touch.Up();
			check(((UIElement)rail).IsVisible && ((UIElement)rail).IsHitTestVisible, "触摸捕获先于松手丢失时，仍保留已揭开的操作菜单");
			view.DismissPhotoActions();
			await Settle();
			Begin();
			Move(32.0, 0.0);
			Image swipePreviewImage = view.SwipePreviewImage;
			int arg;
			if (view.SwipePreview.IsOpen && (int)swipePreviewImage.Stretch == 2)
			{
				DependencyObject parent = ((FrameworkElement)swipePreviewImage).Parent;
				Border val5 = (Border)(object)((parent is Border) ? parent : null);
				if (val5 != null && ((UIElement)val5).Opacity == 1.0 && Math.Abs(((FrameworkElement)swipePreviewImage).Width / ((FrameworkElement)swipePreviewImage).Height - 2.0) < 0.01)
				{
					arg = ((((FrameworkElement)swipePreviewImage).Width > 340.0) ? 1 : 0);
					goto IL_0da5;
				}
			}
			arg = 0;
			goto IL_0da5;
			IL_0da5:
			check((byte)arg != 0, "右滑显示更大且不透底的完整横图预览");
			touch.Up();
			check(!view.SwipePreview.IsOpen, "右滑松手收起预览");
			Button val6 = FindVisuals<Button>((DependencyObject)(object)view).First((Button button) => ((ContentControl)button).Content is AlbumTileLayout && ((FrameworkElement)button).DataContext == portrait);
			DiagnosticTouch diagnosticTouch = new DiagnosticTouch(917, (UIElement)(object)val6, PresentationSource.FromVisual((Visual)(object)val6));
			diagnosticTouch.Down(new Point(65.0, 40.0));
			diagnosticTouch.Move(new Point(97.0, 40.0));
			check(view.SwipePreview.IsOpen && Math.Abs(((FrameworkElement)swipePreviewImage).Width / ((FrameworkElement)swipePreviewImage).Height - 1.0 / 3.0) < 0.01 && ((FrameworkElement)swipePreviewImage).Height > 270.0, "右滑预览竖图时增大预览面积并保持比例");
			diagnosticTouch.Up();
			Album.ToggleMulti();
			await Settle();
			Begin();
			Move(-32.0, 0.0);
			touch.Up();
			check(page.IsMarked && !((UIElement)rail).IsVisible, "多选模式左滑只勾选当前照片");
			Begin();
			Move(32.0, 0.0);
			check(view.SwipePreview.IsOpen, "多选模式仍可右滑预览");
			touch.Up();
			Begin();
			Move(4.0, 32.0);
			touch.Up();
			check(!view.SwipePreview.IsOpen && !((UIElement)rail).IsVisible && page.IsMarked, "纵向拖动不会触发横滑操作");
			Album.EndMulti();
			ChangeAlbumSide(2);
			await Settle();
			AlbumView rightView = RightAlbumView;
			rightView.ScrollTo(page);
			await Settle();
			Button val7 = FindVisuals<Button>((DependencyObject)(object)rightView).First((Button button) => ((ContentControl)button).Content is AlbumTileLayout && ((FrameworkElement)button).DataContext == page);
			Grid val8 = (Grid)((FrameworkElement)val7).Parent;
			Grid val9 = (Grid)((FrameworkElement)val8).Parent;
			Border val10 = FindVisuals<Border>((DependencyObject)(object)val9).Single((Border border) => ((FrameworkElement)border).Name == "PhotoActionRail");
			DiagnosticTouch diagnosticTouch2 = new DiagnosticTouch(918, (UIElement)(object)val9, PresentationSource.FromVisual((Visual)(object)val9));
			Point val11 = new Point(((FrameworkElement)val7).ActualWidth / 2.0, 50.0);
			diagnosticTouch2.Down(val11);
			diagnosticTouch2.Move(val11 + new Vector(48.0, 0.0));
			diagnosticTouch2.Up();
			int arg2;
			if ((int)((FrameworkElement)val10).HorizontalAlignment == 0 && ((UIElement)val10).IsHitTestVisible)
			{
				Transform renderTransform = ((UIElement)val8).RenderTransform;
				TranslateTransform val12 = (TranslateTransform)(object)((renderTransform is TranslateTransform) ? renderTransform : null);
				if (val12 != null)
				{
					arg2 = (((double)((Animatable)val12).GetAnimationBaseValue(TranslateTransform.XProperty) == ((FrameworkElement)val10).Width) ? 1 : 0);
					goto IL_1278;
				}
			}
			arg2 = 0;
			goto IL_1278;
			IL_1278:
			check((byte)arg2 != 0, "右相册向右揭开卡片，操作显示于左侧");
			rightView.DismissPhotoActions();
			diagnosticTouch2.Down(val11);
			diagnosticTouch2.Move(val11 + new Vector(-32.0, 0.0));
			check(rightView.SwipePreview.IsOpen && (int)rightView.SwipePreview.Placement == 9, "右相册向左滑，在相册内侧预览");
			diagnosticTouch2.Up();
			Album.ToggleMulti();
			diagnosticTouch2.Down(val11);
			diagnosticTouch2.Move(val11 + new Vector(32.0, 0.0));
			diagnosticTouch2.Up();
			check(page.IsMarked && !((UIElement)val10).IsVisible, "右相册多选模式向右滑选中照片");
			((UIElement)rightView.RemoveSelectionButton).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, (object)rightView.RemoveSelectionButton));
			check(((UIElement)rightView.BatchConfirmation).IsVisible && object.Equals(((ContentControl)rightView.ConfirmBatchActionButton).Content, "确认隐藏") && Pages.Contains(page), "批量隐藏在相册底部先显示确认");
			rightView.ResetBatchConfirmation();
			((UIElement)rightView.DeleteSelectionButton).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, (object)rightView.DeleteSelectionButton));
			check(((UIElement)rightView.BatchConfirmation).IsVisible && object.Equals(((ContentControl)rightView.ConfirmBatchActionButton).Content, "确认删除") && File.Exists(source), "批量删除在相册底部先显示确认");
			Album.EndMulti();
			ChangeAlbumSide(1);
			await Settle();
			view.ScrollTo(page);
			await Settle();
			card = FindVisuals<Button>((DependencyObject)(object)view).First((Button button) => ((ContentControl)button).Content is AlbumTileLayout && ((FrameworkElement)button).DataContext == page);
			val3 = (Grid)((FrameworkElement)card).Parent;
			rail = FindVisuals<Border>((DependencyObject)(Grid)((FrameworkElement)val3).Parent).Single((Border border) => ((FrameworkElement)border).Name == "PhotoActionRail");
			more = FindVisuals<Button>((DependencyObject)(object)val3).Single((Button button) => ((FrameworkElement)button).Name == "PhotoMoreButton");
			((UIElement)more).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, (object)more));
			Button val13 = FindVisuals<Button>((DependencyObject)(object)rail).Single((Button button) => object.Equals(((ContentControl)button).Content, "隐藏"));
			Button val14 = FindVisuals<Button>((DependencyObject)(object)rail).Single((Button button) => object.Equals(((ContentControl)button).Content, "删除"));
			Button val15 = FindVisuals<Button>((DependencyObject)(object)rail).Single((Button button) => ((FrameworkElement)button).Name == "ConfirmPhotoActionButton");
			Button val16 = FindVisuals<Button>((DependencyObject)(object)rail).Single((Button button) => object.Equals(((ContentControl)button).Content, "取消"));
			((UIElement)val14).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, (object)val14));
			check(object.Equals(((ContentControl)val15).Content, "确认删除") && ((UIElement)val15).IsVisible && File.Exists(source) && Pages.Contains(page), "单张删除在卡片内显示确认，第一次点击不删除");
			((UIElement)val16).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, (object)val16));
			check(((UIElement)val14).IsVisible && !((UIElement)val15).IsVisible && File.Exists(source), "取消删除后回到菜单，照片保留");
			((UIElement)val13).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, (object)val13));
			check(((UIElement)val15).IsVisible && object.Equals(((ContentControl)val15).Content, "确认隐藏") && Pages.Contains(page), "隐藏时卡片内显示确认");
			((UIElement)val15).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, (object)val15));
			check(!Pages.Contains(page) && File.Exists(source), "隐藏只从本次相册移除，保留磁盘原文件");
			PageDocument deletePage = new PageDocument("删除测试", trash, new CanvasPage(640.0, 320.0), page.Thumbnail, root);
			Pages.Insert(0, deletePage);
			view.ScrollTo(deletePage);
			await Settle();
			Grid val17 = (Grid)((FrameworkElement)FindVisuals<Button>((DependencyObject)(object)view).First((Button button) => ((ContentControl)button).Content is AlbumTileLayout && ((FrameworkElement)button).DataContext == deletePage)).Parent;
			Border root2 = FindVisuals<Border>((DependencyObject)(Grid)((FrameworkElement)val17).Parent).Single((Border border) => ((FrameworkElement)border).Name == "PhotoActionRail");
			Button val18 = FindVisuals<Button>((DependencyObject)val17).Single((Button button) => ((FrameworkElement)button).Name == "PhotoMoreButton");
			((UIElement)val18).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, (object)val18));
			Button val19 = FindVisuals<Button>((DependencyObject)(object)root2).Single((Button button) => object.Equals(((ContentControl)button).Content, "删除"));
			((UIElement)val19).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, (object)val19));
			Button val20 = FindVisuals<Button>((DependencyObject)(object)root2).Single((Button button) => ((FrameworkElement)button).Name == "ConfirmPhotoActionButton");
			((UIElement)val20).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, (object)val20));
			for (int attempt = 0; attempt < 100; attempt++)
			{
				if (!Album.IsBusy)
				{
					break;
				}
				await Task.Delay(25);
			}
			check(!File.Exists(trash) && File.Exists(source), "真正删除仅将指定测试照片移出文件夹");
			void Begin()
			{
				touch.Down(center);
			}
			void Move(double x, double y)
			{
				touch.Move(center + new Vector(x, y));
			}
		}
		finally
		{
			SetFullScreen(fullScreen: true);
			PresentationSettings.Save(preferences);
			Album.EndMulti();
			Pages.Remove(page);
			Pages.Remove(portrait);
			ChangeAlbumSide(0);
		}
		bool CaptureIsHiddenAndAlbumGetsInput()
		{
			Point val21 = ((UIElement)LeftAlbumView).TranslatePoint(new Point(40.0, 80.0), (UIElement)(object)InterfaceLayer);
			IInputElement val22 = ((UIElement)InterfaceLayer).InputHitTest(val21);
			DependencyObject source3 = (DependencyObject)(object)((val22 is DependencyObject) ? val22 : null);
			if (!LivePanel.IsOpen && !((UIElement)CaptureCard).IsVisible && !TimerPopup.IsOpen)
			{
				return UiTree.Contains((DependencyObject)(object)LeftAlbumView, source3);
			}
			return false;
		}
		async Task Settle()
		{
			await Dispatcher.InvokeAsync((Action)UpdateLayout, (DispatcherPriority)2);
		}
		static async Task WaitForThumbnail(AlbumThumbnail albumThumbnail, int width, ImageSource? previous = null)
		{
			for (int i = 0; i < 100; i++)
			{
				Brush background = ((Panel)albumThumbnail).Background;
				ImageBrush val21 = (ImageBrush)(object)((background is ImageBrush) ? background : null);
				if (val21 != null)
				{
					ImageSource imageSource = val21.ImageSource;
					BitmapSource val22 = (BitmapSource)(object)((imageSource is BitmapSource) ? imageSource : null);
					if (val22 != null && val22.PixelWidth == width && (object)val22 != previous)
					{
						return;
					}
				}
				await Task.Delay(15);
			}
			throw new InvalidOperationException($"Thumbnail did not reach {width}px");
		}
	}

	internal async Task PrepareAnnotationReviewAsync()
	{
		await Dispatcher.InvokeAsync((Action)(() =>
		{
		}), (DispatcherPriority)2);
		ShowDemo(this, new RoutedEventArgs());
		await WaitForInkAsync();
		CloseFlyouts();
		DockFlyout leftAlbumPanel = LeftAlbumPanel;
		bool isOpen = (AlbumPanel.IsOpen = false);
		leftAlbumPanel.IsOpen = isOpen;
		Surface.SelectAnnotationTool(AnnotationTool.Pen);
		AnnotationPopup.IsOpen = true;
		Status.Text = "照片批注 · 鼠标可写，触屏单指写字、双指移动缩放";
	}

	private async Task WaitForInkAsync()
	{
		Stopwatch clock = Stopwatch.StartNew();
		while (Surface.AnnotationDocument == null)
		{
			if (clock.Elapsed.TotalSeconds > 15.0)
			{
				throw new TimeoutException("批注载入超时：" + Status.Text);
			}
			await Task.Delay(20);
		}
	}

	internal async Task CheckAnnotationsAsync(string root)
	{
		await Dispatcher.InvokeAsync((Action)(() =>
		{
		}), (DispatcherPriority)2);
		root = Path.GetFullPath(root);
		Directory.CreateDirectory(root);
		List<string> passed = new List<string>();
		await CheckInkResponseAsync(root, Check);
		InkSample[] array = Enumerable.Range(0, 241).Select((int i) =>
		{
			return new InkSample(new Point((double)(30 + i * 2), 80.0 + Math.Sin((double)i * 0.075) * 28.0), new Point((double)(30 + i * 2), 80.0 + Math.Sin((double)i * 0.075) * 28.0), i * ((i < 120) ? 12 : 2), null);
		}).ToArray();
		for (int num = 0; num < array.Length; num++)
		{
			array[num] = array[num] with
			{
				TimeMs = ((num <= 120) ? (num * 12) : (1440 + (num - 120) * 2))
			};
		}
		BrushKind[] array2 = new BrushKind[3]
		{
			BrushKind.Hard,
			BrushKind.NativePressure,
			BrushKind.Soft
		};
		InkSample[] array3;
		foreach (BrushKind brushKind in array2)
		{
			BrushSettings settings = new BrushSettings(brushKind, Color.FromRgb((byte)45, (byte)103, (byte)216), 12.0);
			InkBuilder builder = new InkBuilder(settings, PointerSource.Mouse);
			array3 = array;
			foreach (InkSample inkSample in array3)
			{
				builder.Append(new InkSample[] { inkSample });
			}
			builder.Complete(array[^1].TimeMs);
			Dictionary<int, byte[]> dictionary = new int[2] { 96, 144 }.ToDictionary((int dpi) => dpi, (int dpi) => InkPixels((DrawingContext dc) =>
			{
				dc.DrawDrawing((Drawing)(object)builder.Drawing);
			}, dpi));
			CachedInkStroke cachedInkStroke = builder.Finish();
			int[] array4 = new int[2] { 96, 144 };
			foreach (int num4 in array4)
			{
				byte[] array5 = dictionary[num4];
				byte[] array6 = InkPixels((Action<DrawingContext>)((Stroke)cachedInkStroke).Draw, num4);
				Check(array6.Any((byte b2) => b2 != 0), $"{brushKind} 在 {num4} DPI 对照图包含可见墨迹");
				Check(MemoryExtensions.SequenceEqual<byte>(array5, array6), $"{brushKind} 在 {num4} DPI 动态/完成笔迹逐像素一致");
			}
			Check(builder.GeometryPointVisits <= (array.Length + builder.ModeledOutputCount) * 100, $"{brushKind} 每次只重建有限尾段");
			Check(cachedInkStroke.Record.Samples.All((InkSample s) => !s.DevicePressure.HasValue), $"{brushKind} 无压输入未伪造设备压力");
			if (brushKind == BrushKind.Soft)
			{
				Check(cachedInkStroke.Record.Nodes.Skip(50).Take(50).Average((InkNode inkNode) => inkNode.Radius) > cachedInkStroke.Record.Nodes.Skip(180).Average((InkNode inkNode) => inkNode.Radius), "软笔慢写较宽、快写较细");
			}
		}
		InkBuilder inkBuilder = new InkBuilder(new BrushSettings(BrushKind.Soft, Colors.Red, 12.0), PointerSource.Pen);
		inkBuilder.Append(array.Select((InkSample s, int i) => s with
		{
			DevicePressure = (float)i / 240f
		}).ToArray());
		CachedInkStroke cachedInkStroke2 = inkBuilder.Finish();
		Check(cachedInkStroke2.Record.RawSamples[0].DevicePressure == 0f && cachedInkStroke2.Record.RawSamples[^1].DevicePressure == 1f && cachedInkStroke2.Record.Nodes[^30].Radius > cachedInkStroke2.Record.Nodes[40].Radius, "原始零压力保留，软笔使用模型插值后的设备压力（合成数据）");
		BrushSettings settingsHard = new BrushSettings(BrushKind.Hard, Colors.Black, 8.0);
		AnnotationDocument annotationDocument = new AnnotationDocument();
		CachedInkStroke cachedInkStroke3 = Line(100.0);
		annotationDocument.Add(cachedInkStroke3);
		annotationDocument.BeginErase();
		annotationDocument.Erase(new Point(240.0, 0.0), new Point(240.0, 200.0), 10.0);
		annotationDocument.Erase(new Point(360.0, 0.0), new Point(360.0, 200.0), 10.0);
		annotationDocument.EndErase(commit: true);
		Check(((Collection<Stroke>)(object)annotationDocument.Strokes).Count == 3, "快速扫过两个采样点之间的长线也能局部擦除");
		annotationDocument.Undo();
		Check(((Collection<Stroke>)(object)annotationDocument.Strokes).Count == 1 && (object)((Collection<Stroke>)(object)annotationDocument.Strokes)[0] == cachedInkStroke3, "一次连续擦除只需一次撤销，原笔完整恢复");
		annotationDocument.Redo();
		Check(((Collection<Stroke>)(object)annotationDocument.Strokes).Count == 3, "重做恢复所有擦除片段");
		annotationDocument.BeginErase();
		annotationDocument.Erase(new Point(20.0, 0.0), new Point(520.0, 200.0), 1000.0);
		annotationDocument.EndErase(commit: false);
		Check(((Collection<Stroke>)(object)annotationDocument.Strokes).Count == 3, "取消擦除事务恢复擦除前的笔迹");
		AnnotationDocument annotationDocument2 = new AnnotationDocument();
		for (int num5 = 0; num5 < 160; num5++)
		{
			annotationDocument2.Add(Line(num5));
		}
		int num6 = 0;
		while (annotationDocument2.CanUndo)
		{
			annotationDocument2.Undo();
			num6++;
		}
		Check(num6 == 128 && annotationDocument2.HistoryBytes <= 16777216, "撤销历史受次数和内存预算限制");
		string fixture = Path.Combine(root, "synthetic-original.png");
		await File.WriteAllBytesAsync(fixture, RenderOriginalDemo(_demoPage));
		byte[] originalHash = SHA256.HashData(await File.ReadAllBytesAsync(fixture));
		PageDocument document = new PageDocument("批注测试讲义", fixture, new CanvasPage(1240.0, 1754.0), _demoPage.Thumbnail, root);
		Pages.Add(document);
		ActivatePage(document, ImageLoader.Load(fixture));
		await WaitForInkAsync();
		CloseFlyouts();
		DockFlyout leftAlbumPanel = LeftAlbumPanel;
		bool isOpen = (AlbumPanel.IsOpen = false);
		leftAlbumPanel.IsOpen = isOpen;
		AnnotationDocument ink = Surface.AnnotationDocument;
		Surface.SelectAnnotationTool(AnnotationTool.Pen, new BrushSettings(BrushKind.Soft, Color.FromRgb((byte)45, (byte)103, (byte)216), 8.0));
		PresentationSource source = PresentationSource.FromVisual((Visual)(object)Surface);
		DiagnosticTouch a = new DiagnosticTouch(9101, (UIElement)(object)Surface, source);
		DiagnosticTouch b = new DiagnosticTouch(9102, (UIElement)(object)Surface, source);
		DiagnosticTouch diagnosticTouch = new DiagnosticTouch(9103, (UIElement)(object)Surface, source);
		int before = ((Collection<Stroke>)(object)ink.Strokes).Count;
		a.Down(new Point(430.0, 290.0));
		for (int num7 = 1; num7 <= 30; num7++)
		{
			a.Move(new Point((double)(430 + num7 * 3), 290.0 + Math.Sin((double)num7 * 0.2) * 20.0));
		}
		a.Up();
		Check(((Collection<Stroke>)(object)ink.Strokes).Count == before + 1 && !((UIElement)Surface).TouchesCaptured.Any(), "合成 Touch 单指写入一笔并释放捕获");
		double scale = document.Page.View.Scale;
		a.Down(new Point(420.0, 320.0));
		a.Move(new Point(430.0, 325.0));
		b.Down(new Point(600.0, 350.0));
		for (int num8 = 0; num8 < 30; num8++)
		{
			a.Move(new Point((double)(430 - num8), 325.0));
			b.Move(new Point((double)(600 + num8), 350.0));
		}
		diagnosticTouch.Down(new Point(700.0, 400.0));
		diagnosticTouch.Move(new Point(710.0, 420.0));
		diagnosticTouch.Up();
		b.Up();
		a.Move(new Point(470.0, 380.0));
		a.Up();
		Check(((Collection<Stroke>)(object)ink.Strokes).Count == before + 1 && document.Page.View.Scale != scale, "双指快速起手缩放清除短笔迹；余下一指不补写");
		Check(!((UIElement)Surface).TouchesCaptured.Any(), "三指加入/离开后没有残留捕获");
		a.Down(new Point(440.0, 300.0));
		a.Move(new Point(460.0, 320.0));
		((TouchDevice)a).Capture((IInputElement)null);
		a.Up();
		Check(((Collection<Stroke>)(object)ink.Strokes).Count == before + 1, "失去触摸捕获取消未完成笔迹");
		a.Down(new Point(440.0, 300.0));
		a.Move(new Point(460.0, 320.0));
		Surface.SelectAnnotationTool(AnnotationTool.Eraser);
		a.Up();
		Check(((Collection<Stroke>)(object)ink.Strokes).Count == before + 1 && !((UIElement)Surface).TouchesCaptured.Any(), "切换工具取消当前笔并释放捕获");
		Surface.SelectAnnotationTool(AnnotationTool.Pen);
		a.Down(new Point(440.0, 300.0));
		a.Move(new Point(460.0, 320.0));
		Surface.ShowPage(new CanvasPage(1240.0, 1754.0), null);
		a.Up();
		Check(((Collection<Stroke>)(object)ink.Strokes).Count == before + 1 && !((UIElement)Surface).TouchesCaptured.Any(), "切页不会把未完成笔画带到另一页");
		ActivatePage(document, ImageLoader.Load(fixture));
		await WaitForInkAsync();
		Check(Surface.AnnotationDocument == ink && ((Collection<Stroke>)(object)ink.Strokes).Count == before + 1, "返回同一照片恢复同一墨迹文档");
		string text = Path.Combine(root, "synthetic-processed.png");
		File.Copy(fixture, text, overwrite: true);
		document.ProcessedPath = text;
		document.ShowProcessed = true;
		ActivatePage(document, ImageLoader.Load(text));
		await WaitForInkAsync();
		Check(((Collection<Stroke>)(object)Surface.AnnotationDocument.Strokes).Count == 0 && Surface.AnnotationDocument != ink, "处理版和原图的批注层独立");
		document.ShowProcessed = false;
		ActivatePage(document, ImageLoader.Load(fixture));
		await WaitForInkAsync();
		Check(Surface.AnnotationDocument == ink, "切回原图恢复原图批注");
		long renderBefore = Surface.RenderPasses;
		for (int num9 = 0; num9 < 100; num9++)
		{
			Surface.Zoom(1.001);
			document.Page.View.Pan(new PointD(0.1, -0.1));
		}
		await Dispatcher.Yield((DispatcherPriority)4);
		Check(Surface.RenderPasses - renderBefore < 4, "带批注缩放仍只改变共享矩阵，不重建照片场景");
		Surface.Fit();
		double fitScale = document.Page.View.Scale;
		PointD fitOffset = document.Page.View.Offset;
		Surface.Zoom(1.6);
		document.Page.View.Pan(new PointD(120.0, -80.0));
		CenterImage(this, new RoutedEventArgs());
		Check(Math.Abs(document.Page.View.Scale - fitScale) < 1e-9 && Math.Abs(document.Page.View.Offset.X - fitOffset.X) < 1e-9 && Math.Abs(document.Page.View.Offset.Y - fitOffset.Y) < 1e-9, "图像回中按钮把图片恢复到初始位置和大小");
		Check(((UIElement)ImageCenterButton).IsVisible && (string)((ContentControl)ImageCenterButton).Content == "回中", "底部批注栏提供图像回中按钮");
		AnnotationPopup.IsOpen = true;
		RepositionFlyouts();
		UpdateLayout();
		RenderTargetBitmap val = new RenderTargetBitmap((int)((FrameworkElement)HostLayout).ActualWidth, (int)((FrameworkElement)HostLayout).ActualHeight, 96.0, 96.0, PixelFormats.Pbgra32);
		val.Render((Visual)(object)HostLayout);
		PngBitmapEncoder val2 = new PngBitmapEncoder();
		((BitmapEncoder)val2).Frames.Add(BitmapFrame.Create((BitmapSource)(object)val));
		using (FileStream fileStream = File.Create(Path.Combine(root, "integrated-ui.png")))
		{
			((BitmapEncoder)val2).Save((Stream)fileStream);
		}
		Check(((UIElement)PenButton).IsEnabled && ((UIElement)EraserButton).IsEnabled && (int)((UIElement)CenterToolbar).Visibility == 0, "照片模式启用批注工具并保留图标小字");
		Surface.SelectAnnotationTool(AnnotationTool.Pen, new BrushSettings(BrushKind.Soft, Color.FromRgb((byte)45, (byte)103, (byte)216), 8.0));
		int beforePalm = ink.Strokes.Count;
		DiagnosticTouch drawFinger = new DiagnosticTouch(9210, (UIElement)(object)Surface, source);
		drawFinger.Down(new Point(530.0, 760.0));
		for (int i = 1; i <= 10; i++)
		{
			drawFinger.Move(new Point(530.0 + i * 3.0, 760.0));
		}
		drawFinger.Up();
		int afterDraw = ink.Strokes.Count;
		Check(afterDraw == beforePalm + 1, "普通手指接触继续正常书写");
		DiagnosticTouch palmTouch = new DiagnosticTouch(9211, (UIElement)(object)Surface, source, 320.0);
		palmTouch.Down(new Point(530.0, 760.0));
		palmTouch.Move(new Point(560.0, 760.0));
		palmTouch.Up();
		Check(ink.Strokes.Count == afterDraw - 1 && !((UIElement)Surface).TouchesCaptured.Any(), "手掌接触面积达到阈值时作为橡皮擦除笔迹且不新增笔迹");
		ink.Undo();
		Check(ink.Strokes.Count == afterDraw, "手掌橡皮擦除可一次撤销恢复");
		DiagnosticTouch nearPalm = new DiagnosticTouch(9212, (UIElement)(object)Surface, source, 60.0);
		nearPalm.Down(new Point(530.0, 800.0));
		nearPalm.Move(new Point(560.0, 800.0));
		nearPalm.Up();
		Check(ink.Strokes.Count == afterDraw + 1, "接触面积低于手掌阈值时仍按手指书写");
		ink.Undo();
		BeginEraserHold();
		await Task.Delay(220);
		EraserHoldRender(null, EventArgs.Empty);
		double midProgress = EraserHoldRing.Progress;
		Color midColor = EraserHoldRing.CurrentColor;
		Check(((UIElement)EraserHoldRing).Visibility == Visibility.Visible && midProgress > 0.1 && midProgress < 0.95 && midColor.R > 24 && midColor.R < 229 && ink.Strokes.Count == afterDraw, "长按橡皮出现转动闭合的进度环，中途由黑转红且不提前清空");
		EndEraserHold();
		await Task.Delay(60);
		Check(ink.Strokes.Count == afterDraw && (int)EraserHoldRing.Visibility == 2, "未满 0.75 秒松开只取消长按，不清空笔迹");
		BeginEraserHold();
		await Task.Delay(820);
		EraserHoldRender(null, EventArgs.Empty);
		Check(_eraserHoldCompleted && Math.Abs(EraserHoldRing.Progress - 1.0) < 0.001 && EraserHoldRing.CurrentColor == Color.FromRgb((byte)229, (byte)52, (byte)48) && ink.Strokes.Count == 0, "长按满 0.75 秒进度环完全闭合变全红并清空当前笔迹");
		EndEraserHold();
		_suppressEraserClick = false;
		await Task.Delay(520);
		Check((int)EraserHoldRing.Visibility == 2, "松开橡皮后进度环自动隐藏");
		ink.Undo();
		Check(ink.Strokes.Count == afterDraw, "长按清空作为一次编辑可撤销恢复全部笔迹");
		(DrawingGroup Drawing, Size Size) export = Surface.CreateAnnotationExport();
		await Task.Run(() =>
		{
			DrawingVisual val3 = new DrawingVisual();
			DrawingContext val4 = val3.RenderOpen();
			try
			{
				val4.DrawDrawing((Drawing)(object)export.Drawing);
			}
			finally
			{
				((IDisposable)val4)?.Dispose();
			}
			RenderTargetBitmap val5 = new RenderTargetBitmap((int)export.Size.Width, (int)export.Size.Height, 96.0, 96.0, PixelFormats.Pbgra32);
			val5.Render((Visual)(object)val3);
			PngBitmapEncoder val6 = new PngBitmapEncoder();
			((BitmapEncoder)val6).Frames.Add(BitmapFrame.Create((BitmapSource)(object)val5));
			using FileStream fileStream2 = File.Create(Path.Combine(root, "annotated-export.png"));
			((BitmapEncoder)val6).Save((Stream)fileStream2);
		});
		Check(MemoryExtensions.SequenceEqual<byte>(SHA256.HashData(await File.ReadAllBytesAsync(fixture)), originalHash), "另存批注图及编辑均未改写原照片");
		await _annotationStore.FlushAsync();
		AnnotationStore reader = new AnnotationStore();
		AnnotationDocument annotationDocument3 = await reader.OpenAsync(root, fixture, document.Page);
		Check(((Collection<Stroke>)(object)annotationDocument3.Strokes).Count == ((Collection<Stroke>)(object)ink.Strokes).Count, "新建存储实例能从独立侧车恢复批注");
		byte[] array7 = VisibleStroke(((Collection<Stroke>)(object)ink.Strokes)[0]);
		Check(array7.Any((byte b2) => b2 != 0) && MemoryExtensions.SequenceEqual<byte>(array7, VisibleStroke(((Collection<Stroke>)(object)annotationDocument3.Strokes)[0])), "保存并重载后的软笔逐像素一致，且对照图包含可见墨迹");
		await reader.FlushAsync();
		ink.Add(Line(900.0));
		await _annotationStore.FlushAsync();
		await File.WriteAllTextAsync(Directory.GetFiles(Path.Combine(root, ".annotations"), "*.json").Single(), "{broken");
		AnnotationStore fallbackStore = new AnnotationStore();
		Check(((Collection<Stroke>)(object)(await fallbackStore.OpenAsync(root, fixture, document.Page)).Strokes).Count == ((Collection<Stroke>)(object)ink.Strokes).Count - 1, "损坏侧车可以回退到上一份原子备份");
		await fallbackStore.FlushAsync();
		Surface.ShowPage(new CanvasPage(1240.0, 1754.0), null);
		AnnotationDocument routedInk = new AnnotationDocument();
		Surface.SetAnnotationDocument(routedInk);
		Surface.SelectAnnotationTool(AnnotationTool.Pen, new BrushSettings(BrushKind.Soft, Colors.RoyalBlue, 8.0));
		Stopwatch routedClock = Stopwatch.StartNew();
		long routedAllocation = GC.GetTotalAllocatedBytes();
		long routedRender = Surface.RenderPasses;
		for (int round = 0; round < 200; round++)
		{
			a.Down(new Point(600.0, (double)(300 + round % 20 * 8)));
			for (int num10 = 1; num10 <= 50; num10++)
			{
				if (round % 10 == 0 && num10 == 12)
				{
					b.Down(new Point(850.0, 450.0));
				}
				a.Move(new Point((double)(600 + num10 * 4), (double)(300 + round % 20 * 8) + Math.Sin((double)num10 * 0.2) * 15.0));
				if (round % 10 == 0 && num10 > 12 && num10 < 40)
				{
					b.Move(new Point((double)(850 + num10), 450.0));
				}
				if (round % 10 == 0 && num10 == 40)
				{
					b.Up();
				}
			}
			a.Up();
			await Dispatcher.Yield((DispatcherPriority)4);
		}
		Check(((Collection<Stroke>)(object)routedInk.Strokes).Count == 200 && !((UIElement)Surface).TouchesCaptured.Any(), $"一万次批注Touch移动、20次写字转双指后，笔数准确且无残留捕获");
		Check(Surface.RenderPasses - routedRender < 4, "密集批注输入没有逐点重画照片场景");
		int count = ((Collection<Stroke>)(object)routedInk.Strokes).Count;
		a.Down(new Point(610.0, 310.0));
		a.Move(new Point(650.0, 315.0));
		b.Down(new Point(850.0, 450.0));
		b.Move(new Point(852.0, 451.0));
		b.Up();
		a.Move(new Point(680.0, 330.0));
		a.Up();
		Check(((Collection<Stroke>)(object)routedInk.Strokes).Count == count + 1 && !((UIElement)Surface).TouchesCaptured.Any(), "第二触点短暂蹭屏并抬起后主触点继续完成同一笔");
		Surface.SelectAnnotationTool(AnnotationTool.Eraser);
		a.Down(new Point(620.0, 310.0));
		a.Move(new Point(640.0, 315.0));
		b.Down(new Point(850.0, 450.0));
		b.Up();
		Check(routedInk.IsErasing, "误触抬起不会取消主触点的擦除事务");
		a.Move(new Point(680.0, 330.0));
		a.Up();
		Check(!routedInk.IsErasing && !((UIElement)Surface).TouchesCaptured.Any(), "误触后擦除可继续并正常提交，无捕获残留");
		routedInk.Undo();
		Check(((Collection<Stroke>)(object)routedInk.Strokes).Count == count + 1, "误触后的连续擦除仍只需一次撤销");
		var routedResult = new
		{
			Moves = 10000,
			PinchTransitions = 20,
			CommittedStrokes = ((Collection<Stroke>)(object)routedInk.Strokes).Count,
			Seconds = routedClock.Elapsed.TotalSeconds,
			AllocatedMiB = (double)(GC.GetTotalAllocatedBytes() - routedAllocation) / 1048576.0,
			PhotoRenderPasses = Surface.RenderPasses - routedRender
		};
		ReturnLive(this, new RoutedEventArgs());
		Check((int)((UIElement)CenterToolbar).Visibility == 0 && Surface.AnnotationDocument != null && Surface.AnnotationDocument != ink, "返回实况保留批注栏并切换到实况批注层");
		List<object> performance = new List<object>();
		BrushKind[] array8 = new BrushKind[2]
		{
			BrushKind.Hard,
			BrushKind.Soft
		};
		for (int round = 0; round < array8.Length; round++)
		{
			BrushKind kind = array8[round];
			Surface.ShowPage(new CanvasPage(1240.0, 1754.0), null);
			AnnotationDocument load = new AnnotationDocument();
			Surface.SetAnnotationDocument(load);
			Stopwatch clock = Stopwatch.StartNew();
			using Process process = Process.GetCurrentProcess();
			TimeSpan cpu = process.TotalProcessorTime;
			long alloc = GC.GetTotalAllocatedBytes();
			List<double> gaps = new List<double>();
			long last = Stopwatch.GetTimestamp();
			DispatcherTimer heartbeat = new DispatcherTimer((DispatcherPriority)5)
			{
				Interval = TimeSpan.FromMilliseconds(16L)
			};
			heartbeat.Tick += (object? _, EventArgs _) =>
			{
				long timestamp = Stopwatch.GetTimestamp();
				gaps.Add(Stopwatch.GetElapsedTime(last, timestamp).TotalMilliseconds);
				last = timestamp;
			};
			heartbeat.Start();
			int n;
			for (n = 1; n <= 5000; n++)
			{
				InkBuilder inkBuilder2 = new InkBuilder(new BrushSettings(kind, Colors.DodgerBlue, 8.0), PointerSource.Touch);
				InkSample[] array9 = Enumerable.Range(0, 10).Select((int i) =>
				{
					return new InkSample(new Point((double)(3150 + n % 40 * 18 + i * 2), (double)(4200 + n % 50 * 16) + Math.Sin((double)i * 0.3) * 8.0), new Point((double)(i * 2), Math.Sin((double)i * 0.3) * 8.0), i * 8, null);
				}).ToArray();
				inkBuilder2.Append(array9);
				load.Add(inkBuilder2.Finish());
				if (n % 25 == 0)
				{
					await Dispatcher.Yield((DispatcherPriority)4);
				}
				int num2 = n;
				if ((num2 == 100 || num2 == 1000 || num2 == 5000) ? true : false)
				{
					process.Refresh();
					double[] array10 = gaps.Order().ToArray();
					performance.Add(new
					{
						Brush = kind.ToString(),
						Strokes = n,
						InputPoints = n * 10,
						ModeledPoints = load.PointCount,
						Seconds = clock.Elapsed.TotalSeconds,
						CpuPercentAllCores = (process.TotalProcessorTime - cpu).TotalSeconds / clock.Elapsed.TotalSeconds / (double)Environment.ProcessorCount * 100.0,
						PrivateMiB = (double)process.PrivateMemorySize64 / 1048576.0,
						AllocatedMiB = (double)(GC.GetTotalAllocatedBytes() - alloc) / 1048576.0,
						UiHeartbeatP95Ms = ((array10.Length != 0) ? array10[(int)((double)(array10.Length - 1) * 0.95)] : 0.0),
						UiHeartbeatMaxMs = array10.DefaultIfEmpty().Max(),
						HistoryMiB = (double)load.HistoryBytes / 1048576.0
					});
				}
			}
			heartbeat.Stop();
			Check(((Collection<Stroke>)(object)load.Strokes).Count == 5000 && load.HistoryBytes <= 16777216, $"{kind} 5000笔仍保留完整墨迹并限制历史");
		}
		InkBuilder inkBuilder3 = new InkBuilder(new BrushSettings(BrushKind.Soft, Colors.Blue, 8.0), PointerSource.Touch);
		Stopwatch stopwatch = Stopwatch.StartNew();
		for (int num11 = 0; num11 < 20000; num11++)
		{
			inkBuilder3.Append(new InkSample[] { new InkSample(new Point(3000.0 + (double)num11 * 0.01, 4000.0 + Math.Sin((double)num11 * 0.01) * 100.0), new Point((double)num11 * 0.01, Math.Sin((double)num11 * 0.01) * 100.0), num11 * 4, null) });
		}
		CachedInkStroke cachedInkStroke4 = inkBuilder3.Finish();
		array3 = cachedInkStroke4.Record.RawSamples;
		Check(array3 != null && array3.Length == 20000 && inkBuilder3.GeometryPointVisits < (20000 + inkBuilder3.ModeledOutputCount) * 100, "两万输入点长笔画只调整有界尾部，不逐点复制整笔或重算整笔");
		await File.WriteAllTextAsync(Path.Combine(root, "checks.json"), JsonSerializer.Serialize(new
		{
			Passed = passed,
			Performance = performance,
			RoutedInk = routedResult,
			LongStroke = new
			{
				Points = 20000,
				Seconds = stopwatch.Elapsed.TotalSeconds,
				GeometryPointVisits = inkBuilder3.GeometryPointVisits
			},
			Scope = "开发机WPF合成Touch路由及渲染检查；不是学校实体触屏、真实压力或输入到光子的延迟测试"
		}, new JsonSerializerOptions
		{
			WriteIndented = true
		}));
		ReturnLive(this, new RoutedEventArgs());
		await Dispatcher.InvokeAsync((Action)(() =>
		{
		}), (DispatcherPriority)2);
		Check(Surface.AnnotationDocument == _liveAnnotationDocument && (int)((UIElement)CenterToolbar).Visibility == 0 && (int)((UIElement)ReturnLivePanel).Visibility == 2 && ((UIElement)PenButton).IsEnabled, "实况状态显示批注栏并启用批注，隐藏图像处理入口");
		Surface.SelectAnnotationTool(AnnotationTool.Pen, new BrushSettings(BrushKind.Soft, Colors.RoyalBlue, 8.0));
		DiagnosticTouch liveInk = new DiagnosticTouch(9220, (UIElement)(object)Surface, source);
		liveInk.Down(new Point(360.0, 420.0));
		for (int i = 1; i <= 20; i++)
		{
			liveInk.Move(new Point(360.0 + i * 6.0, 420.0 + Math.Sin((double)i * 0.3) * 12.0));
		}
		liveInk.Up();
		Check(_liveAnnotationDocument.Strokes.Count == 1 && !((UIElement)Surface).TouchesCaptured.Any(), "实况预览上可直接书写批注");
		Check(Surface.ClearAnnotationStrokes() && _liveAnnotationDocument.Strokes.Count == 0, "清空逻辑可清空实况批注层");
		_liveAnnotationDocument.Undo();
		Check(_liveAnnotationDocument.Strokes.Count == 1, "实况批注清空后可撤销恢复");
		Surface.SetAnnotationDocument(null);
		void Check(bool condition, string description)
		{
			if (!condition)
			{
				throw new InvalidOperationException(description);
			}
			passed.Add(description);
		}
		CachedInkStroke Line(double y)
		{
			InkBuilder inkBuilder4 = new InkBuilder(settingsHard, PointerSource.Mouse);
			Span<InkSample> buffer = stackalloc InkSample[2];
			buffer[0] = new InkSample(new Point(20.0, y), new Point(20.0, y), 0.0, null);
			buffer[1] = new InkSample(new Point(520.0, y), new Point(520.0, y), 100.0, null);
			inkBuilder4.Append(buffer);
			return inkBuilder4.Finish();
		}
		static byte[] VisibleStroke(Stroke stroke)
		{
			return InkPixels((DrawingContext dc) =>
			{
				Rect inkBounds = ((CachedInkStroke)(object)stroke).InkBounds;
				dc.PushTransform((Transform)new TranslateTransform(20.0 - inkBounds.Left, 20.0 - inkBounds.Top));
				stroke.Draw(dc);
				dc.Pop();
			}, 96);
		}
	}

	private static byte[] InkPixels(Action<DrawingContext> draw, int dpi)
	{
		DrawingVisual val = new DrawingVisual();
		DrawingContext val2 = val.RenderOpen();
		try
		{
			draw(val2);
		}
		finally
		{
			((IDisposable)val2)?.Dispose();
		}
		RenderTargetBitmap val3 = new RenderTargetBitmap(600 * dpi / 96, 180 * dpi / 96, (double)dpi, (double)dpi, PixelFormats.Pbgra32);
		val3.Render((Visual)(object)val);
		byte[] array = new byte[((BitmapSource)val3).PixelWidth * ((BitmapSource)val3).PixelHeight * 4];
		((BitmapSource)val3).CopyPixels((Array)array, ((BitmapSource)val3).PixelWidth * 4, 0);
		return array;
	}

	private void InitializeAnnotations()
	{
		Surface.AnnotationStateChanged += RefreshAnnotationButtons;
		_annotationStore.Notice += (string message) =>
		{
			Status.Text = message;
		};
		Deactivated += (object? _, EventArgs _) =>
		{
			Surface.CancelAnnotationInput();
		};
		StateChanged += (object? _, EventArgs _) =>
		{
			if ((int)WindowState == 1)
			{
				Surface.CancelAnnotationInput();
			}
		};
		InitializeEraserHold();
	}

	private void InitializeEraserHold()
	{
		EraserButton.PreviewMouseLeftButtonDown += (object? _, MouseButtonEventArgs e) =>
		{
			if (((MouseEventArgs)e).StylusDevice == null)
			{
				BeginEraserHold(e.GetPosition(EraserButton));
			}
		};
		EraserButton.PreviewTouchDown += (object? _, TouchEventArgs e) => BeginEraserHold(e.GetTouchPoint(EraserButton).Position);
		EraserButton.PreviewStylusDown += (object? _, StylusDownEventArgs e) => BeginEraserHold(e.GetPosition(EraserButton));
		EraserButton.PreviewMouseMove += (object? _, MouseEventArgs e) => TrackEraserHold(e.GetPosition(EraserButton));
		EraserButton.PreviewTouchMove += (object? _, TouchEventArgs e) => TrackEraserHold(e.GetTouchPoint(EraserButton).Position);
		EraserButton.PreviewStylusMove += (object? _, StylusEventArgs e) => TrackEraserHold(e.GetPosition(EraserButton));
		EraserButton.PreviewMouseLeftButtonUp += (object? _, MouseButtonEventArgs e) => EndEraserHold();
		EraserButton.PreviewTouchUp += (object? _, TouchEventArgs e) => EndEraserHold();
		EraserButton.PreviewStylusUp += (object? _, StylusEventArgs e) => EndEraserHold();
		EraserButton.LostMouseCapture += (object? _, MouseEventArgs e) => EndEraserHold();
		EraserButton.LostTouchCapture += (object? _, TouchEventArgs e) => EndEraserHold();
		EraserButton.LostStylusCapture += (object? _, StylusEventArgs e) => EndEraserHold();
	}

	private void BeginEraserHold()
	{
		BeginEraserHold(new Point(0.0, 0.0));
	}

	private void BeginEraserHold(Point origin)
	{
		if (_eraserHoldActive || !EraserButton.IsEnabled)
		{
			return;
		}
		_eraserHoldHideTimer?.Stop();
		_eraserHoldActive = true;
		_eraserHoldCompleted = false;
		_suppressEraserClick = false;
		_eraserHoldOrigin = origin;
		_eraserHoldStarted = Stopwatch.GetTimestamp();
		EraserHoldRing.Progress = 0.0;
		EraserHoldRing.Rotation = 0.0;
		EraserHoldRing.Visibility = Visibility.Visible;
		if (!_eraserHoldRenderAttached)
		{
			_eraserHoldRenderAttached = true;
			CompositionTarget.Rendering += EraserHoldRender;
		}
	}

	/// <summary>按住期间手指/鼠标移动超过容差即取消长按清空（防误触、也允许按住后划走当普通按压处理）。</summary>
	private void TrackEraserHold(Point current)
	{
		if (!_eraserHoldActive || _eraserHoldCompleted)
		{
			return;
		}
		double dx = current.X - _eraserHoldOrigin.X;
		double dy = current.Y - _eraserHoldOrigin.Y;
		if (dx * dx + dy * dy > EraserHoldMoveTolerance * EraserHoldMoveTolerance)
		{
			CancelEraserHold();
		}
	}

	private void CancelEraserHold()
	{
		if (!_eraserHoldActive)
		{
			return;
		}
		_eraserHoldActive = false;
		if (_eraserHoldRenderAttached)
		{
			_eraserHoldRenderAttached = false;
			CompositionTarget.Rendering -= EraserHoldRender;
		}
		EraserHoldRing.Visibility = Visibility.Collapsed;
		EraserHoldRing.Progress = 0.0;
		EraserHoldRing.Rotation = 0.0;
		_suppressEraserClick = true;
	}

	private void EraserHoldRender(object? sender, EventArgs e)
	{
		if (!_eraserHoldActive)
		{
			return;
		}
		double elapsed = Stopwatch.GetElapsedTime(_eraserHoldStarted).TotalMilliseconds;
		double progress = Math.Clamp(elapsed / 750.0, 0.0, 1.0);
		EraserHoldRing.Progress = progress;
		EraserHoldRing.Rotation = progress * 360.0;
		if (progress >= 1.0 && !_eraserHoldCompleted)
		{
			CompleteEraserHold();
		}
	}

	private void CompleteEraserHold()
	{
		if (_eraserHoldCompleted)
		{
			return;
		}
		_eraserHoldCompleted = true;
		EraserHoldRing.Progress = 1.0;
		EraserHoldRing.Rotation = 0.0;
		bool cleared = ActiveSurface.ClearAnnotationStrokes();
		_suppressEraserClick = true;
		AppLog.Info("eraser", "long-press clear strokes cleared=" + cleared);
		Status.Text = cleared ? "已清空当前页笔迹 · 可撤销" : "当前页没有可清空的笔迹";
	}

	private void EndEraserHold()
	{
		if (!_eraserHoldActive)
		{
			return;
		}
		_eraserHoldActive = false;
		if (_eraserHoldRenderAttached)
		{
			_eraserHoldRenderAttached = false;
			CompositionTarget.Rendering -= EraserHoldRender;
		}
		if (!_eraserHoldCompleted && Stopwatch.GetElapsedTime(_eraserHoldStarted).TotalMilliseconds >= 750.0)
		{
			CompleteEraserHold();
		}
		if (_eraserHoldCompleted)
		{
			EraserHoldRing.Progress = 1.0;
			HideEraserHoldRingSoon();
			return;
		}
		EraserHoldRing.Visibility = Visibility.Collapsed;
		EraserHoldRing.Progress = 0.0;
		EraserHoldRing.Rotation = 0.0;
	}

	private void HideEraserHoldRingSoon()
	{
		if (_eraserHoldHideTimer == null)
		{
			_eraserHoldHideTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
			{
				Interval = TimeSpan.FromMilliseconds(420L)
			};
			_eraserHoldHideTimer.Tick += (object? _, EventArgs _) =>
			{
				_eraserHoldHideTimer?.Stop();
				if (!_eraserHoldActive)
				{
					EraserHoldRing.Visibility = Visibility.Collapsed;
					EraserHoldRing.Progress = 0.0;
					EraserHoldRing.Rotation = 0.0;
				}
			};
		}
		_eraserHoldHideTimer.Stop();
		_eraserHoldHideTimer.Start();
	}

	private static bool IsWithin(DependencyObject? source, DependencyObject? ancestor)
	{
		for (DependencyObject? current = source; current != null; current = VisualTreeHelper.GetParent(current))
		{
			if (object.ReferenceEquals(current, ancestor))
			{
				return true;
			}
		}
		return false;
	}

	private void CaptureCardTouchDown(object sender, TouchEventArgs e)
	{
		if (_captureHidden)
		{
			if (!IsWithin((DependencyObject)e.OriginalSource, CaptureEdgeHandle))
			{
				return;
			}
			_captureEdgeTouchId = e.TouchDevice.Id;
			_captureEdgeTracking = true;
			_captureEdgeStart = e.GetTouchPoint((IInputElement)InterfaceLayer).Position;
			return;
		}
		if (IsWithin((DependencyObject)e.OriginalSource, CaptureModeSlider) || IsWithin((DependencyObject)e.OriginalSource, ShutterButton))
		{
			return;
		}
		_captureSwipeTouch = true;
		_captureSwipeTouchId = e.TouchDevice.Id;
		_captureSwiping = false;
		_captureSwipeStart = e.GetTouchPoint((IInputElement)InterfaceLayer).Position;
	}

	private void CaptureCardTouchMove(object sender, TouchEventArgs e)
	{
		if (_captureHidden)
		{
			if (_captureEdgeTracking && e.TouchDevice.Id == _captureEdgeTouchId && UpdateCaptureEdgeSwipe(e.GetTouchPoint((IInputElement)InterfaceLayer).Position))
			{
				e.Handled = true;
			}
			return;
		}
		if (!_captureSwipeTouch || e.TouchDevice.Id != _captureSwipeTouchId)
		{
			return;
		}
		Point position = e.GetTouchPoint((IInputElement)InterfaceLayer).Position;
		if (BeginCaptureSwipe(position))
		{
			if (!object.ReferenceEquals(e.TouchDevice.Captured, CaptureCard))
			{
				e.TouchDevice.Capture((IInputElement)CaptureCard);
			}
			e.Handled = true;
		}
	}

	private void CaptureCardTouchUp(object sender, TouchEventArgs e)
	{
		if (_captureHidden)
		{
			if (e.TouchDevice.Id == _captureEdgeTouchId)
			{
				_captureEdgeTracking = false;
				_captureEdgeTouchId = -1;
			}
			return;
		}
		if (!_captureSwipeTouch || e.TouchDevice.Id != _captureSwipeTouchId)
		{
			return;
		}
		bool swiping = _captureSwiping;
		FinishCaptureSwipe(e.GetTouchPoint((IInputElement)InterfaceLayer).Position, e.TouchDevice);
		if (swiping)
		{
			e.Handled = true;
		}
	}

	private void CaptureCardLostTouchCapture(object sender, TouchEventArgs e)
	{
		if (e.TouchDevice.Id == _captureSwipeTouchId)
		{
			_captureSwipeTouch = false;
			_captureSwiping = false;
			_captureSwipeTouchId = -1;
		}
		if (e.TouchDevice.Id == _captureEdgeTouchId)
		{
			_captureEdgeTracking = false;
			_captureEdgeTouchId = -1;
		}
	}

	private void CaptureCardMouseDown(object sender, MouseButtonEventArgs e)
	{
		if ((int)e.ChangedButton != 0 || e.StylusDevice != null)
		{
			// 触摸会被 WPF 提升为鼠标事件，统一交给触摸路径处理，避免两套状态互相覆盖。
			return;
		}
		if (_captureHidden)
		{
			_captureEdgeTracking = IsWithin((DependencyObject)e.OriginalSource, CaptureEdgeHandle);
			if (_captureEdgeTracking)
			{
				_captureEdgeStart = e.GetPosition((IInputElement)InterfaceLayer);
			}
			return;
		}
		if (IsWithin((DependencyObject)e.OriginalSource, CaptureModeSlider) || IsWithin((DependencyObject)e.OriginalSource, ShutterButton))
		{
			return;
		}
		_captureSwipeTouch = false;
		_captureSwipeTouchId = -1;
		_captureSwiping = false;
		_captureMouseDown = true;
		_captureSwipeStart = e.GetPosition((IInputElement)InterfaceLayer);
	}

	private void CaptureCardMouseMove(object sender, MouseEventArgs e)
	{
		if (e.StylusDevice != null)
		{
			return;
		}
		if (_captureHidden)
		{
			if (_captureEdgeTracking && (int)e.LeftButton == 1 && UpdateCaptureEdgeSwipe(e.GetPosition((IInputElement)InterfaceLayer)))
			{
				e.Handled = true;
			}
			return;
		}
		if (!_captureMouseDown || (int)e.LeftButton != 1)
		{
			return;
		}
		Point position = e.GetPosition((IInputElement)InterfaceLayer);
		if (BeginCaptureSwipe(position))
		{
			// 捕获到 CaptureCard 自身而不是窗口，确保 MouseUp 仍路由回这里并可靠释放。
			if (!CaptureCard.IsMouseCaptured)
			{
				CaptureCard.CaptureMouse();
			}
			e.Handled = true;
		}
	}

	private void CaptureCardMouseUp(object sender, MouseButtonEventArgs e)
	{
		if ((int)e.ChangedButton != 0 || e.StylusDevice != null)
		{
			return;
		}
		if (_captureHidden)
		{
			_captureEdgeTracking = false;
			return;
		}
		if (!_captureMouseDown)
		{
			return;
		}
		bool swiping = _captureSwiping;
		FinishCaptureSwipe(e.GetPosition((IInputElement)InterfaceLayer), null);
		if (swiping)
		{
			e.Handled = true;
		}
	}

	private void CaptureCardLostMouseCapture(object sender, MouseEventArgs e)
	{
		_captureMouseDown = false;
		_captureSwiping = false;
	}

	private bool UpdateCaptureEdgeSwipe(Point position)
	{
		if (!_captureHidden || !_captureEdgeTracking)
		{
			return false;
		}
		if (position.X - _captureEdgeStart.X >= 20.0)
		{
			_captureEdgeTracking = false;
			_captureEdgeTouchId = -1;
			SetCapturePanelHidden(hidden: false, animate: true);
			return true;
		}
		return false;
	}

	private bool BeginCaptureSwipe(Point position)
	{
		double dx = position.X - _captureSwipeStart.X;
		double dy = position.Y - _captureSwipeStart.Y;
		if (!_captureSwiping)
		{
			if (dx <= -36.0 && Math.Abs(dx) >= Math.Abs(dy) * 1.4)
			{
				_captureSwiping = true;
				return true;
			}
			return false;
		}
		return true;
	}

	private void FinishCaptureSwipe(Point position, TouchDevice? touch)
	{
		double dx = position.X - _captureSwipeStart.X;
		bool hide = _captureSwiping && dx <= -44.0;
		_captureMouseDown = false;
		_captureSwipeTouch = false;
		_captureSwipeTouchId = -1;
		_captureSwiping = false;
		if (touch != null)
		{
			if (object.ReferenceEquals(touch.Captured, CaptureCard))
			{
				touch.Capture((IInputElement)null);
			}
		}
		else if (CaptureCard.IsMouseCaptured)
		{
			CaptureCard.ReleaseMouseCapture();
		}
		if (hide)
		{
			SetCapturePanelHidden(hidden: true, animate: true);
		}
	}

	private void CaptureEdgeTouchDown(object sender, TouchEventArgs e)
	{
		if (!_captureHidden)
		{
			return;
		}
		_captureEdgeTouchId = e.TouchDevice.Id;
		_captureEdgeTracking = true;
		_captureEdgeStart = e.GetTouchPoint((IInputElement)InterfaceLayer).Position;
	}

	private void CaptureEdgeTouchMove(object sender, TouchEventArgs e)
	{
		if (!_captureHidden || !_captureEdgeTracking || e.TouchDevice.Id != _captureEdgeTouchId)
		{
			return;
		}
		Point position = e.GetTouchPoint((IInputElement)InterfaceLayer).Position;
		if (position.X - _captureEdgeStart.X >= 20.0)
		{
			e.Handled = true;
			UpdateCaptureEdgeSwipe(position);
		}
	}

	private void CaptureEdgeMouseDown(object sender, MouseButtonEventArgs e)
	{
		if (!_captureHidden || (int)e.ChangedButton != 0 || e.StylusDevice != null)
		{
			return;
		}
		_captureEdgeTracking = true;
		_captureEdgeStart = e.GetPosition((IInputElement)InterfaceLayer);
	}

	private void CaptureEdgeMouseMove(object sender, MouseEventArgs e)
	{
		if (!_captureHidden || !_captureEdgeTracking || (int)e.LeftButton != 1 || e.StylusDevice != null)
		{
			return;
		}
		Point position = e.GetPosition((IInputElement)InterfaceLayer);
		if (position.X - _captureEdgeStart.X >= 20.0)
		{
			e.Handled = true;
			UpdateCaptureEdgeSwipe(position);
		}
	}

	private void RestoreCaptureClick(object sender, RoutedEventArgs e)
	{
		SetCapturePanelHidden(hidden: false, animate: true);
	}

	internal void SetCapturePanelHidden(bool hidden, bool animate)
	{
		if (_captureHidden == hidden)
		{
			return;
		}
		_captureHidden = hidden;
		if (hidden)
		{
			CloseFlyouts();
		}
		CaptureEdgeHandle.Visibility = hidden ? Visibility.Visible : Visibility.Collapsed;
		double width = ((FrameworkElement)LivePanel).ActualWidth;
		if (width <= CaptureEdgeWidth)
		{
			width = ((FrameworkElement)LivePanel).Width;
		}
		if (double.IsNaN(width) || width <= CaptureEdgeWidth)
		{
			width = 206.0;
		}
		double target = hidden ? (CaptureEdgeWidth - width) : 0.0;
		CapturePanelSlide.BeginAnimation(TranslateTransform.XProperty, null);
		if (!animate || !SystemParameters.ClientAreaAnimation || !PresentationSettings.Current.InterfaceTransitions)
		{
			CapturePanelSlide.X = target;
			return;
		}
		DoubleAnimation animation = new DoubleAnimation(target, TimeSpan.FromMilliseconds(hidden ? 230L : 210L))
		{
			EasingFunction = new CubicEase
			{
				EasingMode = EasingMode.EaseOut
			},
			FillBehavior = FillBehavior.HoldEnd
		};
		animation.Completed += delegate
		{
			CapturePanelSlide.BeginAnimation(TranslateTransform.XProperty, null);
			CapturePanelSlide.X = target;
		};
		CapturePanelSlide.BeginAnimation(TranslateTransform.XProperty, animation);
	}

	private void CenterImage(object sender, RoutedEventArgs e)
	{
		ActiveSurface.Recenter();
		Status.Text = "图像已回中";
	}

	private ZoomCanvas ActiveSurface => ((_compareActive ? CompareViewHost.ActiveCanvas : null) ?? Surface);

	private AnnotationDocument? ActiveDocument => ActiveSurface.AnnotationDocument;

	private void ApplyAnnotationTool(AnnotationTool tool, BrushSettings? settings = null)
	{
		Surface.SelectAnnotationTool(tool, settings);
		if (_compareActive)
		{
			CompareViewHost.ApplyTool(tool, settings ?? Surface.InkSettings);
		}
	}

	private async Task AttachAnnotationsAsync(PageDocument document)
	{
		long request = ++_annotationRequest;
		bool processed = document.ShowProcessed;
		CanvasPage page = (processed ? (document.ProcessedPage ?? document.Page) : document.Page);
		string path = ((document.SourcePath == null) ? null : document.DisplayPath);
		// 批注跟着照片走：原图与处理图共享同一份批注文档（增强不改变像素尺寸时坐标一一对应）。
		// 页面尺寸不同（裁剪/校正类处理）时坐标无法对应，退回按显示版本分开存储。
		string inkSource = document.SourcePath ?? path;
		if (processed && document.ProcessedPage != null && document.Page != null &&
			(document.ProcessedPage.Width != document.Page.Width || document.ProcessedPage.Height != document.Page.Height ||
			 document.ProcessedPage.PixelWidth != document.Page.PixelWidth || document.ProcessedPage.PixelHeight != document.Page.PixelHeight))
		{
			inkSource = path;
		}
		try
		{
			AnnotationDocument annotationDocument = await _annotationStore.OpenAsync(document.ScanRoot, inkSource, page);
			if (request == _annotationRequest && !_closingCamera && _photoMode && _activePage == document && document.ShowProcessed == processed && document.DisplayPath == path)
			{
				Surface.SetAnnotationDocument(annotationDocument);
			}
		}
		catch (Exception ex) when (ImageError(ex))
		{
			if (request == _annotationRequest)
			{
				Status.Text = "批注暂未载入：" + ex.Message;
			}
		}
		RefreshAnnotationButtons();
	}

	private void RefreshAnnotationButtons()
	{
		if (PenButton == null)
		{
			return;
		}
		ZoomCanvas surface = ActiveSurface;
		AnnotationDocument? document = surface.AnnotationDocument;
		bool flag = _compareActive
			? (document != null && !Album.IsBusy)
			: (!_closingCamera && !Album.IsBusy && !Album.IsMulti && document != null && (_photoMode || document == _liveAnnotationDocument));
		if (_compareActive)
		{
			CompareViewHost.SetInputEnabled(!Album.IsBusy);
		}
		surface.InkInputEnabled = flag;
		if (!flag && document != null)
		{
			surface.CancelAnnotationInput();
		}
		ToolButton penButton = PenButton;
		bool isEnabled = (((UIElement)EraserButton).IsEnabled = flag);
		((UIElement)penButton).IsEnabled = isEnabled;
		((UIElement)InkUndoButton).IsEnabled = flag && (document?.CanUndo ?? false);
		((UIElement)InkRedoButton).IsEnabled = flag && (document?.CanRedo ?? false);
		MoveButton.IsActive = surface.Tool == AnnotationTool.Move;
		PenButton.IsActive = surface.Tool == AnnotationTool.Pen;
		EraserButton.IsActive = surface.Tool == AnnotationTool.Eraser;
		foreach (ToolButton item in ((IEnumerable)((Panel)InkColors).Children).OfType<ToolButton>())
		{
			item.IsActive = string.Equals((string)((FrameworkElement)item).Tag, ((object)surface.InkSettings.Color).ToString().Substring(3).Insert(0, "#"), StringComparison.OrdinalIgnoreCase);
		}
		foreach (ToolButton item2 in ((IEnumerable)((Panel)InkWidths).Children).OfType<ToolButton>())
		{
			item2.IsActive = (string)((FrameworkElement)item2).Tag == surface.InkSettings.Width.ToString(CultureInfo.InvariantCulture);
		}
		InkWidthValue.Text = surface.InkSettings.Width.ToString("0", CultureInfo.InvariantCulture) + "px";
		_syncInkWidth = true;
		try
		{
			((RangeBase)InkWidthSlider).Value = surface.InkSettings.Width;
		}
		finally
		{
			_syncInkWidth = false;
		}
	}

	private void SelectPen(object sender, RoutedEventArgs e)
	{
		// 首次点击：从其它工具切到批注（保留当前笔刷/颜色/粗细，不再强制重置为软笔），只切工具；
		// 已是批注时再次点击：展开/收起笔刷设置面板。
		if (Surface.Tool != AnnotationTool.Pen)
		{
			AnnotationPopup.IsOpen = false;
			ApplyAnnotationTool(AnnotationTool.Pen, Surface.InkSettings);
			Status.Text = string.Empty;
			return;
		}
		AnnotationPopup.IsOpen = !AnnotationPopup.IsOpen;
		Status.Text = string.Empty;
	}

	private void SelectEraser(object sender, RoutedEventArgs e)
	{
		if (_suppressEraserClick)
		{
			_suppressEraserClick = false;
			return;
		}
		AnnotationPopup.IsOpen = false;
		ApplyAnnotationTool(AnnotationTool.Eraser);
		Status.Text = SpeedEraserSettings.Current.Enabled
			? "橡皮 · 慢擦小，快擦大 · 长按 0.75 秒清空当前笔迹"
			: "橡皮 · 固定大小 · 长按 0.75 秒清空当前笔迹";
	}

	private void ChooseInkBrush(object sender, RoutedEventArgs e)
	{
		BrushKind brushKind = (((string)((FrameworkElement)(ToolButton)sender).Tag == "Soft") ? BrushKind.Soft : BrushKind.Hard);
		ApplyAnnotationTool(AnnotationTool.Pen, Surface.InkSettings with
		{
			Kind = brushKind
		});
		Status.Text = ((brushKind == BrushKind.Soft) ? "软笔 · 无压触屏和鼠标根据速度模拟粗细；支持时使用设备压力" : "硬笔 · 稳定粗细，适合公式、圈题和下划线");
	}

	private void ChooseInkColor(object sender, RoutedEventArgs e)
	{
		ApplyAnnotationTool(AnnotationTool.Pen, Surface.InkSettings with
		{
			Color = (Color)ColorConverter.ConvertFromString((string)((FrameworkElement)(ToolButton)sender).Tag)
		});
	}

	private void ChooseInkWidth(object sender, RoutedEventArgs e)
	{
		ApplyAnnotationTool(AnnotationTool.Pen, Surface.InkSettings with
		{
			Width = double.Parse((string)((FrameworkElement)(ToolButton)sender).Tag, CultureInfo.InvariantCulture)
		});
	}

	private void InkWidthChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
	{
		if (!_syncInkWidth && IsInitialized && PenButton != null)
		{
			ApplyAnnotationTool(AnnotationTool.Pen, Surface.InkSettings with
			{
				Width = Math.Round(e.NewValue)
			});
		}
	}

	private void UndoInk(object sender, RoutedEventArgs e)
	{
		ZoomCanvas surface = ActiveSurface;
		surface.CancelAnnotationInput();
		surface.AnnotationDocument?.Undo();
	}

	private void RedoInk(object sender, RoutedEventArgs e)
	{
		ZoomCanvas surface = ActiveSurface;
		surface.CancelAnnotationInput();
		surface.AnnotationDocument?.Redo();
	}

	private async void ExportAnnotation(object sender, RoutedEventArgs e)
	{
		ZoomCanvas surface = ActiveSurface;
		PageDocument? activePage = _compareActive ? CompareViewHost.ActivePage : _activePage;
		if ((!(_photoMode || _compareActive)) || activePage == null || Album.IsBusy || surface.AnnotationDocument == null)
		{
			return;
		}
		surface.CancelAnnotationInput();
		SaveFileDialog val = new SaveFileDialog
		{
			Filter = "PNG 图片|*.png",
			FileName = Path.GetFileNameWithoutExtension(activePage.SourcePath ?? "示例讲义") + "-批注.png",
			Title = "另存带批注的图片"
		};
		if (((CommonDialog)val).ShowDialog((Window)(object)this) != true)
		{
			return;
		}
		string full = Path.GetFullPath(((FileDialog)val).FileName);
		if (new string[2] { activePage.SourcePath, activePage.ProcessedPath }.Where((string p) => p != null).Any((string p) => string.Equals(Path.GetFullPath(p), full, StringComparison.OrdinalIgnoreCase)))
		{
			Status.Text = "请选择新文件名，保留原照片和处理图";
			return;
		}
		(DrawingGroup Drawing, Size Size) export = surface.CreateAnnotationExport();
		Album.IsBusy = true;
		Status.Text = "正在另存批注图…";
		try
		{
			await Task.Run(() =>
			{
				DrawingVisual val2 = new DrawingVisual();
				DrawingContext val3 = val2.RenderOpen();
				try
				{
					val3.DrawDrawing((Drawing)(object)export.Drawing);
				}
				finally
				{
					((IDisposable)val3)?.Dispose();
				}
				RenderTargetBitmap val4 = new RenderTargetBitmap((int)export.Size.Width, (int)export.Size.Height, 96.0, 96.0, PixelFormats.Pbgra32);
				val4.Render((Visual)(object)val2);
				PngBitmapEncoder val5 = new PngBitmapEncoder();
				((BitmapEncoder)val5).Frames.Add(BitmapFrame.Create((BitmapSource)(object)val4));
				string text = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
				try
				{
					using (FileStream fileStream = File.Create(text))
					{
						((BitmapEncoder)val5).Save((Stream)fileStream);
					}
					File.Move(text, full, overwrite: true);
				}
				finally
				{
					if (File.Exists(text))
					{
						File.Delete(text);
					}
				}
			});
			Status.Text = "批注图已另存 · 原照片保留";
		}
		catch (Exception ex) when (ImageError(ex))
		{
			Status.Text = "另存失败：" + ex.Message;
		}
		finally
		{
			Album.IsBusy = false;
		}
	}

	internal void AttachClassroomAssistant()
	{
		CancellationTokenSource shutdown = new CancellationTokenSource();
		Closed += (object? _, EventArgs _) =>
		{
			shutdown.Cancel();
		};
		Task.Run(async () =>
		{
			Task server = AssistantConfig.Serve(".main", (string action) =>
			{
				if (!DeckButtons.IsAction(action))
				{
					return "ignored";
				}
				if (!Dispatcher.HasShutdownStarted)
				{
					Dispatcher.BeginInvoke((Delegate)(Action)(() =>
					{
						HandleDeckKey(action);
					}), Array.Empty<object>());
				}
				return "ok";
			}, shutdown.Token);
			try
			{
				await Task.Delay(2200, shutdown.Token);
				AssistantOptions assistantOptions = AssistantConfig.Load();
				bool flag = !assistantOptions.Frozen && !assistantOptions.Preload && assistantOptions.Listen;
				if (flag)
				{
					flag = await AssistantConfig.Request(".control", "status", 400) == null;
				}
				if (flag && !shutdown.IsCancellationRequested)
				{
					AssistantConfig.Start();
				}
			}
			catch (OperationCanceledException)
			{
			}
			catch (Exception error)
			{
				CrashJournal.Write("assistant-open", error);
			}
			await server;
		});
	}

	private async void HandleDeckKey(string action)
	{
		if (_closingCamera || !IsVisible || !IsEnabled)
		{
			return;
		}
		if (action == "打开望舒")
		{
			if ((int)WindowState == 1)
			{
				WindowState = (WindowState)2;
			}
			Activate();
		}
		else
		{
			if (!IsActive || (int)WindowState == 1 || Album.IsBusy || Album.IsMulti)
			{
				return;
			}
			switch (action)
			{
			case "快门":
				if (!_photoMode)
				{
					await ReleaseShutterAsync();
				}
				break;
			case "上一页":
				if (_photoMode)
				{
					NavigatePage(-1);
				}
				break;
			case "下一页":
				if (_photoMode)
				{
					NavigatePage(1);
				}
				break;
			case "返回实况":
				if (_photoMode)
				{
					ReturnLive(this, new RoutedEventArgs());
				}
				break;
			}
		}
	}

	private int PreviewRotation(int width, int height)
	{
		return CameraOrientation.Effective(_cameraPreference, width, height);
	}

	private void InitializeCameraUi()
	{
		_presenter = new CameraPresenter(_camera, Dispatcher);
		_presenter.Updated += (WriteableBitmap bitmap, bool changed) =>
		{
			_retryCount = 0;
			if (!_photoMode)
			{
				int num = PreviewRotation(((BitmapSource)bitmap).PixelWidth, ((BitmapSource)bitmap).PixelHeight);
				_focusCalibrationWindow?.UpdatePreview((BitmapSource?)(object)bitmap, num);
				bool flag = ((num == 90 || num == 270) ? true : false);
				int num2 = (flag ? ((BitmapSource)bitmap).PixelHeight : ((BitmapSource)bitmap).PixelWidth);
				flag = ((num == 90 || num == 270) ? true : false);
				int num3 = (flag ? ((BitmapSource)bitmap).PixelWidth : ((BitmapSource)bitmap).PixelHeight);
				if (changed || _livePage.PixelWidth != (double)num2 || _livePage.PixelHeight != (double)num3)
				{
					_livePage = new CanvasPage(num2, num3);
					Surface.ShowPage(_livePage, (BitmapSource?)(object)bitmap);
					Surface.SetAnnotationDocument(_liveAnnotationDocument);
				}
				Surface.SetImageRotation(num);
				Surface.UpdateLiveFrame((BitmapSource)(object)bitmap);
				UpdateShutter();
				if (StartupTimingJournal.Enabled && !_startupPreviewRecorded && _startupConnectionStarted != 0L)
				{
					_startupPreviewRecorded = true;
					StartupTimingJournal.Record("摄像头首帧交付界面", _startupConnectionStarted, $"{((BitmapSource)bitmap).PixelWidth}×{((BitmapSource)bitmap).PixelHeight}");
				}
			}
		};
		_camera.Failed += (string message) =>
		{
			Dispatcher.BeginInvoke((Delegate)(Action)(() =>
			{
				CancelTimedShutter();
				Status.Text = message;
				SetCameraInfo(message);
				((UIElement)ShutterButton).IsEnabled = false;
				LogCamera(new
				{
					Error = message
				});
			}), Array.Empty<object>());
		};
		InitializeFocusStatusUi();
		AttachCameraPanel(CameraOptions);
		StateChanged += (object? _, EventArgs _) =>
		{
			UpdateCaptureDemand();
		};
		_cameraTimer.Tick += async (object? _, EventArgs _) =>
		{
			await CameraTickAsync();
		};
		Closing += async (object? _, CancelEventArgs e) =>
		{
			if (!_cameraClosed)
			{
				e.Cancel = true;
				if (!_closingCamera)
				{
					foreach (CameraPanel cameraPanel in _cameraPanels)
					{
						cameraPanel.FlushParameters();
					}
					_closingCamera = true;
					FocusCalibrationWindow? focusCalibrationWindow = _focusCalibrationWindow;
					if (focusCalibrationWindow != null)
					{
						((Window)focusCalibrationWindow).Close();
					}
					CancelTimedShutter();
					RefreshShutterPresentation();
					_loadVersion++;
					_imageRequests.Cancel();
					_cameraLifetime.Cancel();
					_cameraTimer.Stop();
					_performanceJournal?.Dispose();
					_presenter.Dispose();
					RefreshAnnotationButtons();
					while (_takingPhoto)
					{
						await Task.Delay(50);
					}
					try
					{
						await _parameterGate.WaitAsync();
						_parameterGate.Release();
						await CameraPreferences.SaveAsync(_cameraPreference);
						Surface.CancelAnnotationInput();
						await _annotationStore.FlushAsync();
						await _camera.DisposeAsync();
						await _scans.DisposeAsync();
					}
					catch (Exception ex)
					{
						LogCamera(new
						{
							Shutdown = ex.Message
						});
					}
					_cameraClosed = true;
					_ = Dispatcher.BeginInvoke((Delegate)new Action(base.Close), Array.Empty<object>());
				}
			}
		};
	}

	internal async Task InitializeCameraAsync()
	{
		if (_cameraInitStarted)
		{
			return;
		}
		_cameraInitStarted = true;
		_performanceJournal = new PerformanceJournal(Dispatcher, () =>
		{
			return new
			{
				PhotoMode = _photoMode,
				Minimized = ((int)WindowState == 1),
				CaptureWanted = CaptureWanted,
				Received = _camera.Received,
				Acquired = _camera.Acquired,
				BackpressureDropped = _camera.BackpressureDropped,
				Dropped = _camera.Dropped,
				CopyMilliseconds = _camera.CopyMilliseconds,
				Mode = _camera.Mode?.Label,
				Presented = _presenter?.Presented,
				BusySkipped = _presenter?.BusySkipped,
				UploadMs = _presenter?.UploadMilliseconds,
				Pages = Pages.Count,
				ImageDecodes = ImageLoader.ActiveLoads,
				RenderTier = RenderCapability.Tier >> 16
			};
		});
		await RefreshCamerasAsync();
		_cameraInitialized = true;
		UpdateCaptureDemand();
		if (_closingCamera)
		{
			return;
		}
		_cameraTimer.Start();
		try
		{
			if (!Directory.Exists(CaptureStore.Folder))
			{
				return;
			}
			AlbumStartupScope scope = AlbumStartupSettings.Load();
			string[] array = await Task.Run(() => CaptureHistory.RecentPaths(CaptureStore.Folder, 200, scope));
			foreach (string path in array)
			{
				(int, int, BitmapSource) tuple = await Task.Run(() => ImageLoader.LoadThumbnail(path));
				if (_closingCamera)
				{
					break;
				}
				Pages.Add(new PageDocument(Path.GetFileName(path), path, new CanvasPage(tuple.Item1, tuple.Item2), (ImageSource)(object)tuple.Item3));
			}
		}
		catch (Exception ex) when (ImageError(ex))
		{
			Status.Text = "部分历史照片无法读取，可通过导入重新打开。";
			LogCamera(new
			{
				Restore = ex.Message
			});
		}
	}

	internal void AttachCameraPanel(CameraPanel panel)
	{
		if (_cameraPanels.Contains(panel))
		{
			return;
		}
		_cameraPanels.Add(panel);
		panel.SetDevices(_availableDevices, CameraOptions.Device?.Id);
		panel.SetModes(_camera.Modes, _camera.Mode);
		panel.SetTransform(_cameraPreference);
		panel.SetAdjustments(_adjustments);
		if (_camera.HasFreshFrame)
		{
			panel.SetInfo(_camera.Mode?.Label + " · 已连接", _camera.FocusSupported);
		}
		else
		{
			(string, bool, bool)? connectionFailure = _connectionFailure;
			if (connectionFailure.HasValue)
			{
				(string, bool, bool) valueOrDefault = connectionFailure.GetValueOrDefault();
				panel.SetInfo(valueOrDefault.Item1);
				panel.ShowRecovery(valueOrDefault.Item2, valueOrDefault.Item3);
			}
		}
		panel.RetryRequested += RetryCameraConnection;
		panel.SetFocusStatus(_camera.FocusStatus);
		panel.SetCalibrationSummary(_connectedDevice, _camera.Mode?.Id);
		panel.CalibrationRequested += () =>
		{
			OpenFocusCalibration(panel);
		};
		panel.ConnectRequested += async () =>
		{
			if ((object)panel.Device != null)
			{
				CancelTimedShutter();
				_requestedCamera = panel.Device;
				_requestedCameraMode = panel.Mode;
				if (!CaptureWanted)
				{
					CameraOptions.SelectDevice(panel.Device);
					CameraOptions.SelectMode(panel.Mode);
					_cameraPreference = _cameraPreference with
					{
						DeviceId = panel.Device.Id,
						ModeId = panel.Mode?.Id
					};
					await CameraPreferences.SaveAsync(_cameraPreference);
				}
				else if (_cameraBusy)
				{
					_reconnectRequested = true;
				}
				else
				{
					CameraOptions.SelectDevice(panel.Device);
					CameraOptions.SelectMode(panel.Mode);
					_retryCount = 0;
					await ConnectCameraAsync();
				}
			}
		};
		panel.LockRequested += async () =>
		{
			await ChangeFocusAsync(locked: true);
		};
		panel.RefocusRequested += async () =>
		{
			await ChangeFocusAsync(locked: false);
		};
		panel.PresentationChanged += async () =>
		{
			CancelTimedShutter();
			_cameraPreference = _cameraPreference with
			{
				Orientation = panel.Direction,
				Rotation = panel.Angle
			};
			foreach (CameraPanel cameraPanel in _cameraPanels)
			{
				cameraPanel.SetTransform(_cameraPreference);
			}
			if (!_photoMode)
			{
				WriteableBitmap val = _presenter?.Bitmap;
				if (val != null)
				{
					int num = PreviewRotation(((BitmapSource)val).PixelWidth, ((BitmapSource)val).PixelHeight);
					bool flag = ((num == 90 || num == 270) ? true : false);
					double pixelWidth = (flag ? ((BitmapSource)val).PixelHeight : ((BitmapSource)val).PixelWidth);
					bool flag2 = ((num == 90 || num == 270) ? true : false);
					_livePage = new CanvasPage(pixelWidth, flag2 ? ((BitmapSource)val).PixelWidth : ((BitmapSource)val).PixelHeight);
					Surface.ShowPage(_livePage, (BitmapSource?)(object)val);
					Surface.SetImageRotation(num);
				}
			}
			await CameraPreferences.SaveAsync(_cameraPreference);
		};
		panel.ParameterChanged += async (string key, CameraParameter value) =>
		{
			string device = _connectedDevice;
			await _parameterGate.WaitAsync();
			try
			{
				if (_cameraBusy || device != _connectedDevice)
				{
					return;
				}
				await _camera.SetAdjustmentAsync(key, value);
				Dictionary<string, CameraParameter> parameters = new Dictionary<string, CameraParameter>(_cameraPreference.Parameters ?? new Dictionary<string, CameraParameter>()) { [key] = value };
				_cameraPreference = _cameraPreference with
				{
					Parameters = parameters
				};
				await CameraPreferences.SaveAsync(_cameraPreference);
				IReadOnlyList<CameraAdjustment> adjustments = await _camera.GetAdjustmentsAsync();
				_adjustments = adjustments;
				foreach (CameraPanel item in _cameraPanels.Where((CameraPanel p) => p != panel))
				{
					item.SetAdjustments(_adjustments);
				}
			}
			catch (Exception ex)
			{
				SetCameraInfo("参数未应用：" + ex.Message, _camera.FocusSupported);
			}
			finally
			{
				_parameterGate.Release();
			}
		};
	}

	private async void RetryCameraConnection()
	{
		if (_cameraBusy || _closingCamera || _takingPhoto || _askingCameraPermission)
		{
			return;
		}
		if (!CaptureWanted)
		{
			SetCameraInfo("请先返回实况，摄像头会自动重新连接。");
			return;
		}
		(string, bool, bool)? connectionFailure = _connectionFailure;
		if (connectionFailure.HasValue && connectionFailure.GetValueOrDefault().Item3)
		{
			_askingCameraPermission = true;
			try
			{
				AppCapability val = AppCapability.Create("webcam");
				AppCapabilityAccessStatus val2 = val.CheckAccess();
				if ((int)val2 == 3)
				{
					val2 = await val.RequestAccessAsync();
				}
				if (_closingCamera || !CaptureWanted)
				{
					return;
				}
				LogCamera(new
				{
					CameraPermission = ((object)val2/*cast due to constrained. prefix*/).ToString()
				});
				if ((int)val2 != 4)
				{
					ShowCameraFailure("相机未获授权，请查看 Windows 相机权限。", denied: true, (int)val2 == 3);
					return;
				}
			}
			catch (Exception e)
			{
				LogCamera(new
				{
					CameraConsentError = CameraService.Describe(e)
				});
				ShowCameraFailure("无法请求权限，请在 Windows 相机权限中查看望舒。", denied: true);
				return;
			}
			finally
			{
				_askingCameraPermission = false;
			}
		}
		_retryCount = 0;
		await RefreshCamerasAsync();
		if (!_cameraBusy && CaptureWanted && !_camera.HasFreshFrame && (object)CameraOptions.Device != null)
		{
			await ConnectCameraAsync();
		}
	}

	private void ShowCameraFailure(string message, bool denied = false, bool needsConsent = false)
	{
		_connectionFailure = (message, denied, needsConsent);
		foreach (CameraPanel cameraPanel in _cameraPanels)
		{
			cameraPanel.SetInfo(message);
			cameraPanel.ShowRecovery(denied, needsConsent);
		}
	}

	private void SetCameraInfo(string message, bool focus = false)
	{
		foreach (CameraPanel cameraPanel in _cameraPanels)
		{
			cameraPanel.SetInfo(message, focus);
		}
	}

	private Task RefreshCamerasAsync()
	{
		Task refreshDevicesTask = _refreshDevicesTask;
		if (refreshDevicesTask == null || refreshDevicesTask.IsCompleted)
		{
			return _refreshDevicesTask = RefreshCamerasCoreAsync();
		}
		return _refreshDevicesTask;
	}

	private async Task RefreshCamerasCoreAsync()
	{
		long started = Stopwatch.GetTimestamp();
		string detail = "";
		bool found = false;
		try
		{
			_availableDevices = await CameraService.EnumerateAsync();
			found = _availableDevices.Count != 0;
			detail = $"发现 {_availableDevices.Count} 台设备";
			foreach (CameraPanel cameraPanel in _cameraPanels)
			{
				cameraPanel.SetDevices(_availableDevices, CameraOptions.Device?.Id);
			}
			if (_availableDevices.Count == 0)
			{
				ShowCameraFailure("未找到摄像头，接入 USB 后会自动重试。");
				if (!_photoMode)
				{
					Status.Text = "未找到摄像头 · 可导入图片讲解";
				}
			}
		}
		catch (Exception ex)
		{
			detail = "枚举失败：" + CameraService.Describe(ex);
			ShowCameraFailure("无法枚举设备：" + CameraService.Describe(ex));
			LogCamera(new
			{
				Enumerate = ex.ToString()
			});
		}
		finally
		{
			if (StartupTimingJournal.RecordOnce("camera-enumeration", "摄像头枚举", started, detail) && !found)
			{
				StartupTimingJournal.RecordDuration("摄像头连接", null, Stopwatch.GetTimestamp(), "未发现可连接设备，本次跳过");
				StartupTimingJournal.CameraReady();
			}
		}
	}

	private async Task ConnectCameraAsync()
	{
		if (_askingCameraPermission)
		{
			return;
		}
		if (_cameraBusy)
		{
			_reconnectRequested = true;
		}
		else
		{
			if (_takingPhoto || !CaptureWanted)
			{
				return;
			}
			CameraDevice device = CameraOptions.Device;
			if ((object)device != null)
			{
				CameraPreference saved = _cameraPreference;
				string modeId;
				if (device.Id == _connectedDevice)
				{
					modeId = CameraOptions.Mode?.Id;
				}
				else
				{
					modeId = (device.Matches(saved.DeviceId) ? saved.ModeId : null);
				}
				_connectionFailure = null;
				_cameraBusy = true;
				UpdateShutter();
				SetCameraInfo("正在连接并等待有效画面…");
				long start = Stopwatch.GetTimestamp();
				if (StartupTimingJournal.Enabled && !_startupPreviewRecorded)
				{
					_startupConnectionStarted = start;
				}
				string timingResult = "连接未完成";
				using CancellationTokenSource connectionCancellation = CancellationTokenSource.CreateLinkedTokenSource(_cameraLifetime.Token);
				_connectionCancellation = connectionCancellation;
				try
				{
					_ = 4;
					try
					{
						if ((int)CameraService.WebcamPermission().GetValueOrDefault() == 3)
						{
							_connectedDevice = device.Id;
							_retryCount = 3;
							_nextRetry = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 15;
							timingResult = "等待用户确认相机访问";
							ShowCameraFailure("等待相机授权\n请点「请求权限」查看 Windows 提示。", denied: true, needsConsent: true);
							Status.Text = "请打开设备面板，点「请求权限」以连接摄像头。";
							LogCamera(new
							{
								WebcamPermission = "UserPromptRequired",
								ConnectionDeferred = true
							});
							return;
						}
						await _camera.StartAsync(device.Id, modeId, connectionCancellation.Token);
						StartupTimingJournal.RecordOnce("camera-valid-frame", "摄像头首帧可用", start, _camera.Mode?.Label);
						long parametersAt = Stopwatch.GetTimestamp();
						if (!CaptureWanted)
						{
							await _camera.StopAsync();
							return;
						}
						_connectedDevice = device.Id;
						_cameraPreference = _cameraPreference with
						{
							DeviceId = device.Id,
							ModeId = _camera.Mode?.Id,
							Parameters = (device.Matches(saved.DeviceId) ? saved.Parameters : null)
						};
						List<string> rejected = new List<string>();
						foreach (KeyValuePair<string, CameraParameter> pair in _cameraPreference.Parameters ?? new Dictionary<string, CameraParameter>())
						{
							try
							{
								await _camera.SetAdjustmentAsync(pair.Key, pair.Value);
							}
							catch (Exception)
							{
								rejected.Add(pair.Key);
							}
						}
						_adjustments = await _camera.GetAdjustmentsAsync();
						foreach (CameraPanel cameraPanel in _cameraPanels)
						{
							cameraPanel.SetDevices(_availableDevices, device.Id);
							cameraPanel.SetModes(_camera.Modes, _camera.Mode);
							cameraPanel.SetAdjustments(_adjustments);
						}
						SetCameraInfo(device.Name + "\n" + _camera.Mode?.Label + (_camera.SharedReadOnly ? " · 共享只读" : "") + ((rejected.Count > 0) ? "\n部分默认参数不受此驱动支持。" : ""), _camera.FocusSupported);
						foreach (CameraPanel cameraPanel2 in _cameraPanels)
						{
							cameraPanel2.SetCalibrationSummary(device.Id, _camera.Mode?.Id);
						}
						if (!_photoMode)
						{
							Status.Text = string.Empty;
						}
						StartupTimingJournal.RecordOnce("camera-parameters", "摄像头参数同步", parametersAt);
						LogCamera(new
						{
							Connected = device.Name,
							Mode = _camera.Mode,
							ConnectionPath = _camera.ConnectionPath,
							Attempts = _camera.Attempts,
							ConnectMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds
						});
						timingResult = "连接成功";
						await CameraPreferences.SaveAsync(_cameraPreference);
					}
					catch (OperationCanceledException) when (_closingCamera || connectionCancellation.IsCancellationRequested)
					{
						timingResult = "连接已取消";
					}
					catch (Exception ex3)
					{
						timingResult = "连接失败：" + CameraService.Describe(ex3);
						_connectedDevice = device.Id;
						foreach (CameraPanel cameraPanel3 in _cameraPanels)
						{
							cameraPanel3.SetModes(_camera.Modes, _camera.Mode);
							cameraPanel3.SetAdjustments(Array.Empty<CameraAdjustment>());
						}
						bool flag = ex3.GetBaseException().HResult == -2147024891;
						string text = (flag ? CameraService.AccessStatus(device.Id) : null);
						AppCapabilityAccessStatus? val = (flag ? CameraService.WebcamPermission() : null);
						bool flag2 = (int)val.GetValueOrDefault() == 3;
						string text2 = ((!flag2) ? (text switch
						{
							"DeniedByUser" => "请检查相机权限，允许桌面应用使用相机。", 
							"DeniedBySystem" => "请在相机权限中检查望舒或未签名应用的访问状态。", 
							"Allowed" => "请检查摄像头隐私键，关闭其他拍摄程序后重试。", 
							_ => "请检查相机权限、隐私键和设备占用。", 
						}) : "请点「请求权限」，在 Windows 提示中选择。");
						string text3 = text2;
						if (flag)
						{
							_retryCount = 3;
						}
						ShowCameraFailure(flag ? ((flag2 ? "等待相机授权" : "访问被拒绝 · 0x80070005") + "\n" + text3) : ("未收到画面：" + ex3.Message), flag, flag2);
						Status.Text = (flag ? ("已识别摄像头，但访问被拒绝 · " + text3) : "摄像头没有有效画面 · 请在设备面板重新连接");
						_nextRetry = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 10;
						LogCamera(new
						{
							ConnectionError = ex3.ToString(),
							AccessStatus = text,
							WebcamPermission = (val.HasValue ? ((object)val.GetValueOrDefault()/*cast due to constrained. prefix*/).ToString() : null),
							Attempts = _camera.Attempts,
							Devices = _availableDevices,
							Os = Environment.OSVersion.ToString()
						});
					}
				}
				finally
				{
					StartupTimingJournal.RecordOnce("camera-connect", "摄像头连接", start, timingResult);
					StartupTimingJournal.CameraReady();
					if (_connectionCancellation == connectionCancellation)
					{
						_connectionCancellation = null;
					}
					_cameraBusy = false;
					UpdateShutter();
					if (_reconnectRequested && CaptureWanted)
					{
						_reconnectRequested = false;
						if ((object)_requestedCamera != null)
						{
							CameraOptions.SelectDevice(_requestedCamera);
							CameraOptions.SelectMode(_requestedCameraMode);
						}
						await ConnectCameraAsync();
					}
				}
				return;
			}
			SetCameraInfo("等待摄像头接入。");
		}
	}

	private async Task ChangeFocusAsync(bool locked)
	{
		try
		{
			await _camera.SetFocusAsync(locked, !locked);
			SetCameraInfo(locked ? "已锁定焦距；拍照不会主动重新对焦。" : "已触发设备重新对焦。", _camera.FocusSupported);
		}
		catch (Exception ex)
		{
			SetCameraInfo(ex.Message, _camera.FocusSupported);
		}
	}

	private void ShowCameraSettings(object sender, RoutedEventArgs e)
	{
		ShowSettings(sender, e);
	}

	private void ModeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
	{
		if (ShutterButton != null && ModeText != null)
		{
			CancelTimedShutter();
			TimerPopup.IsOpen = false;
			RefreshShutterPresentation();
			UpdateShutter();
		}
	}

	private void UpdateShutter()
	{
		if (ShutterButton == null)
		{
			return;
		}
		CaptureButton shutterButton = ShutterButton;
		bool flag = _countdown != null;
		if (!flag)
		{
			bool flag2 = !_takingPhoto;
			if (flag2)
			{
				bool flag3 = !Album.IsMulti && !Album.IsBusy && !_photoMode && !_cameraBusy && !_closingCamera && _camera.HasFreshFrame;
				if (flag3)
				{
					int num = (int)Math.Round(((RangeBase)CaptureModeSlider).Value);
					bool flag4 = (uint)num <= 1u;
					flag3 = flag4;
				}
				flag2 = flag3;
			}
			flag = flag2;
		}
		((UIElement)shutterButton).IsEnabled = flag;
	}

	private async void TakePhoto(object sender, RoutedEventArgs e)
	{
		await ReleaseShutterAsync();
	}

	private async Task<bool> TakePhotoAsync()
	{
		bool flag = Album.IsMulti || Album.IsBusy || _closingCamera || _photoMode || _takingPhoto || _cameraBusy || !_camera.HasFrame;
		if (!flag)
		{
			double num = Math.Round(((RangeBase)CaptureModeSlider).Value);
			bool flag2 = ((num == 0.0 || num == 1.0) ? true : false);
			flag = !flag2;
		}
		if (flag)
		{
			return false;
		}
		ScanTuningState tuning = ScanTuning.Load();
		long captureRound = _captureRoundId;
		bool enqueue = tuning.AutoQueue;
		_takingPhoto = true;
		UpdateShutter();
		long start = Stopwatch.GetTimestamp();
		try
		{
			CameraPreference orientation = _cameraPreference;
			Stopwatch photoStage = Stopwatch.StartNew();
			CameraPhoto photo = await _camera.TakePhotoAsync();
			double cameraMs = photoStage.Elapsed.TotalMilliseconds;
			photoStage.Restart();
			SoundFeedback.Play(SoundCue.Shutter);
			int angle = CameraOrientation.Effective(orientation, photo.Width, photo.Height);
			if (angle != 0)
			{
				photo = await Task.Run(() => CameraOrientation.Rotate(photo, angle));
			}
			double rotateMs = photoStage.Elapsed.TotalMilliseconds;
			photoStage.Restart();
			// 保存 PNG 与生成缩略图并行：缩略图直接从内存中的原生帧缩放，不再回读整张磁盘 PNG 解码。
			Task<string> saveTask = CaptureStore.SaveAsync(photo);
			BitmapSource? thumbnail = null;
			if (photo.Raw != null)
			{
				BitmapSource frame = BitmapSource.Create(photo.Raw.Width, photo.Raw.Height, 96.0, 96.0, PixelFormats.Bgr32, (BitmapPalette)null, (Array)photo.Raw.Pixels, photo.Raw.Width * 4);
				((Freezable)frame).Freeze();
				thumbnail = ImageLoader.CreateThumbnail(frame);
			}
			double thumbMs = photoStage.Elapsed.TotalMilliseconds;
			photoStage.Restart();
			string path = await saveTask;
			double saveMs = photoStage.Elapsed.TotalMilliseconds;
			if (thumbnail == null)
			{
				(int, int, BitmapSource) tuple = await Task.Run(() => ImageLoader.LoadThumbnail(path));
				thumbnail = tuple.Item3;
			}
			_photoTiming = new
			{
				CameraMs = cameraMs,
				RotateMs = rotateMs,
				ThumbMs = thumbMs,
				SaveMs = saveMs
			};
			PageDocument page = new PageDocument(Path.GetFileName(path), path, new CanvasPage(photo.Width, photo.Height), (ImageSource)(object)thumbnail);
			AddCapturedPage(page, enqueue, tuning.Options, captureRound);
			Status.Text = (_photoNotice = $"已保存 {photo.Width} × {photo.Height} · {photo.Method}");
			_photoNoticeUntil = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 4;
			LogCamera(new
			{
				Photo = Path.GetFileName(path),
				Width = photo.Width,
				Height = photo.Height,
				Method = photo.Method,
				TotalMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds,
				Timing = _photoTiming
			});
			return true;
		}
		catch (Exception ex)
		{
			Status.Text = "拍照未完成：" + ex.Message;
			LogCamera(new
			{
				PhotoError = ex.Message
			});
			return false;
		}
		finally
		{
			_takingPhoto = false;
			UpdateShutter();
		}
	}

	private void AddCapturedPage(PageDocument page, bool enqueue, ScanOptions options, long? captureRound = null)
	{
		if (!captureRound.HasValue || captureRound == _captureRoundId)
		{
			_captureRound.Add(page);
		}
		Pages.Add(page);
		if (enqueue)
		{
			SubmitScan(page, options, captured: true);
		}
	}

	private async Task CameraTickAsync()
	{
		if (!CaptureWanted || _cameraBusy || _takingPhoto || _reconcilingCapture)
		{
			return;
		}
		long timestamp = Stopwatch.GetTimestamp();
		if (_photoNotice != null && timestamp >= _photoNoticeUntil)
		{
			if (Status.Text == _photoNotice)
			{
				Status.Text = string.Empty;
			}
			_photoNotice = null;
		}
		UpdateShutter();
		if (!_photoMode && !_camera.HasFreshFrame && timestamp > _nextRetry && (_retryCount < 3 || _connectedDevice == null))
		{
			_retryCount++;
			_nextRetry = timestamp + Stopwatch.Frequency * 15;
			Status.Text = "视频信号停滞，正在尝试重连…";
			await RefreshCamerasAsync();
			await ConnectCameraAsync();
		}
		else if (!_photoMode && !_camera.HasFreshFrame && timestamp > _nextRetry && _retryCount >= 3)
		{
			_nextRetry = timestamp + Stopwatch.Frequency * 15;
			string oldIds = string.Join("|", _availableDevices.Select((CameraDevice d) => d.Id));
			await RefreshCamerasAsync();
			if (oldIds != string.Join("|", _availableDevices.Select((CameraDevice d) => d.Id)))
			{
				_retryCount = 0;
				await ConnectCameraAsync();
			}
		}
	}

	private static void LogCamera(object data)
	{
		try
		{
			string text = Path.Combine(AppContext.BaseDirectory, "data", "diagnostics");
			Directory.CreateDirectory(text);
			File.AppendAllText(Path.Combine(text, "camera.jsonl"), JsonSerializer.Serialize(new
			{
				Utc = DateTimeOffset.UtcNow,
				Data = data
			}) + Environment.NewLine);
		}
		catch (IOException)
		{
		}
		catch (UnauthorizedAccessException)
		{
		}
	}

	internal async Task RunCameraUiProbeAsync(string reportPath, bool verifyPhoto = true)
	{
		Dictionary<string, object?> report = new Dictionary<string, object>();
		Stopwatch started = Stopwatch.StartNew();
		Process process = Process.GetCurrentProcess();
		while (!_camera.HasFreshFrame && started.Elapsed.TotalSeconds < 20.0)
		{
			await Task.Delay(200);
		}
		report["Utc"] = DateTimeOffset.UtcNow;
		report["FirstFrameSecondsIncludingWindowLoad"] = started.Elapsed.TotalSeconds;
		report["Mode"] = _camera.Mode;
		report["ReaderOutput"] = _camera.ReaderOutput;
		report["NativeBitmapFormat"] = _camera.LastPixelFormat;
		List<double> memory = new List<double>();
		TimeSpan cpuStart = process.TotalProcessorTime;
		long captureStart = _camera.Received;
		long acquiredStart = _camera.Acquired;
		long presentStart = _presenter?.Presented ?? 0;
		string imageBefore = SampleCanvas();
		long renderStart = Surface.RenderPasses;
		Stopwatch timer = Stopwatch.StartNew();
		if (_camera.HasFreshFrame)
		{
			for (int n = 0; n < 20; n++)
			{
				await Task.Delay(1000);
				process.Refresh();
				memory.Add((double)process.PrivateMemorySize64 / 1048576.0);
			}
			report["SteadySeconds"] = timer.Elapsed.TotalSeconds;
			report["CanvasRenderPasses"] = Surface.RenderPasses - renderStart;
			report["CaptureFps"] = (double)(_camera.Received - captureStart) / timer.Elapsed.TotalSeconds;
			report["NativeAcquiredFps"] = (double)(_camera.Acquired - acquiredStart) / timer.Elapsed.TotalSeconds;
			report["BackpressureDropped"] = _camera.BackpressureDropped;
			report["DisplayFps"] = (double)((_presenter?.Presented ?? 0) - presentStart) / timer.Elapsed.TotalSeconds;
			report["CpuPercentAllCores"] = (process.TotalProcessorTime - cpuStart).TotalSeconds / timer.Elapsed.TotalSeconds / (double)Environment.ProcessorCount * 100.0;
			report["PrivateMiB"] = memory;
			report["ManagedHeapMiB"] = (double)GC.GetGCMemoryInfo().HeapSizeBytes / 1048576.0;
			report["ManagedCommittedMiB"] = (double)GC.GetGCMemoryInfo().TotalCommittedBytes / 1048576.0;
			report["WorkingSetMiB"] = (double)process.WorkingSet64 / 1048576.0;
			report["RetainedCanvasPixelsChanged"] = imageBefore != SampleCanvas();
			((RangeBase)CaptureModeSlider).Value = 2.0;
			report["UnavailableModeDisablesShutter"] = !((UIElement)ShutterButton).IsEnabled;
			((RangeBase)CaptureModeSlider).Value = 0.0;
			report["NormalModeEnablesShutter"] = ((UIElement)ShutterButton).IsEnabled;
			if (verifyPhoto)
			{
				int n = Pages.Count;
				Stopwatch shutter = Stopwatch.StartNew();
				await TakePhotoAsync();
				report["PhotoWorkflowMs"] = shutter.Elapsed.TotalMilliseconds;
				report["PhotoAddedToAlbum"] = Pages.Count == n + 1;
				report["RemainsLiveAfterCapture"] = !_photoMode;
				ReturnLive(this, new RoutedEventArgs());
				await Task.Delay(1200);
				report["ReturnedToLive"] = !_photoMode && _camera.HasFreshFrame;
			}
		}
		else
		{
			report["CameraUnavailable"] = true;
		}
		await File.WriteAllTextAsync(reportPath, JsonSerializer.Serialize(report, new JsonSerializerOptions
		{
			WriteIndented = true
		}));
	}

	private string SampleCanvas()
	{
		DrawingVisual val = new DrawingVisual();
		DrawingContext val2 = val.RenderOpen();
		try
		{
			val2.DrawRectangle((Brush)new VisualBrush((Visual)(object)Surface), (Pen)null, new Rect(0.0, 0.0, 64.0, 64.0));
		}
		finally
		{
			((IDisposable)val2)?.Dispose();
		}
		RenderTargetBitmap val3 = new RenderTargetBitmap(64, 64, 96.0, 96.0, PixelFormats.Pbgra32);
		val3.Render((Visual)(object)val);
		byte[] array = new byte[16384];
		((BitmapSource)val3).CopyPixels((Array)array, 256, 0);
		return Convert.ToHexString(SHA256.HashData(array));
	}

	private void UpdateCaptureDemand()
	{
		if (!CaptureWanted)
		{
			CancelTimedShutter();
		}
		RefreshShutterPresentation();
		if (_presenter != null)
		{
			_presenter.Enabled = CaptureWanted;
		}
		if (!CaptureWanted)
		{
			_connectionCancellation?.Cancel();
		}
		if (_cameraInitialized && !_closingCamera)
		{
			_captureDemandDirty = true;
			if (!_reconcilingCapture)
			{
				ReconcileCaptureAsync();
			}
		}
	}

	private async Task ReconcileCaptureAsync()
	{
		_reconcilingCapture = true;
		try
		{
			while (_captureDemandDirty && !_closingCamera)
			{
				_captureDemandDirty = false;
				if (!CaptureWanted)
				{
					await _camera.StopAsync();
					_presenter?.Clear();
					SetCameraInfo("已暂停采集 · 返回可见实况后恢复。");
					if (!_photoMode)
					{
						Surface.ShowLivePreview(_livePage);
						Surface.SetAnnotationDocument(_liveAnnotationDocument);
					}
				}
				else
				{
					while (_cameraBusy && !_closingCamera)
					{
						await Task.Delay(25);
					}
					if (_closingCamera)
					{
						break;
					}
					if (!CaptureWanted)
					{
						_captureDemandDirty = true;
						continue;
					}
					if (_presenter != null)
					{
						_presenter.Enabled = true;
					}
					if (!_camera.HasFreshFrame)
					{
						_retryCount = 0;
						await ConnectCameraAsync();
					}
				}
				if (CaptureWanted)
				{
					CameraPresenter? presenter = _presenter;
					if (presenter != null && !presenter.Enabled)
					{
						_captureDemandDirty = true;
					}
				}
			}
		}
		catch (OperationCanceledException) when (_closingCamera)
		{
		}
		catch (Exception ex2)
		{
			LogCamera(new
			{
				CaptureLifecycleError = ex2.Message
			});
		}
		finally
		{
			_reconcilingCapture = false;
		}
	}

	internal void PrepareTimerForReview(bool choices, bool countdown)
	{
		PrepareShutterForReview();
		((RangeBase)CaptureModeSlider).Value = 1.0;
		((UIElement)ShutterButton).IsEnabled = true;
		if (choices)
		{
			TimerPopup.IsOpen = true;
		}
		if (countdown)
		{
			SetCountdownNumber(3);
			ShutterButton.IsRunning = true;
			ModeText.Text = "拍摄中 · 点按停止";
		}
	}

	internal void PrepareProcessingForReview()
	{
		PageDocument pageDocument = new PageDocument("照片处理界面", "processing-review.png", new CanvasPage(1240.0, 1754.0), _demoPage.Thumbnail);
		Pages.Add(pageDocument);
		ActivatePage(pageDocument, null);
		ShowPhotoProcessing(this, new RoutedEventArgs());
	}

	internal async Task RunInkBenchAsync(string reportPath)
	{
		string root = Path.GetDirectoryName(Path.GetFullPath(reportPath)) ?? ".";
		Directory.CreateDirectory(root);
		bool software = Environment.GetEnvironmentVariable("WS_INK_BENCH_SOFTWARE") == "1";
		if (software)
		{
			RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
		}
		await Task.Delay(300);
		Surface.ShowPage(new CanvasPage(1240.0, 1754.0), null);
		Surface.SetAnnotationDocument(_liveAnnotationDocument);
		await Task.Delay(1200);
		Dictionary<string, object?> report = new Dictionary<string, object?>();
		report["RenderTier"] = RenderCapability.Tier >> 16;
		report["SoftwareForced"] = software;
		report["LogicalProcessors"] = Environment.ProcessorCount;
		report["WindowWidth"] = ActualWidth;
		report["WindowHeight"] = ActualHeight;
		PresentationSource source = PresentationSource.FromVisual((Visual)(object)Surface);
		int touchSeed = 7100;
		bool liveCaptured = false;
		async Task<Dictionary<string, object?>> MeasureStrokeAsync(int moves, double yBase)
		{
			DiagnosticTouch touch = new DiagnosticTouch(touchSeed++, (UIElement)(object)Surface, source);
			double x0 = 420.0;
			await Task.Delay(120);
			List<double> moveMs = new List<double>();
			List<double> gaps = new List<double>();
			double previous = (double)Stopwatch.GetTimestamp() * 1000.0 / (double)Stopwatch.Frequency;
			void MarkGap()
			{
				double nowMs = (double)Stopwatch.GetTimestamp() * 1000.0 / (double)Stopwatch.Frequency;
				gaps.Add(nowMs - previous);
				previous = nowMs;
			}
			long t0 = Stopwatch.GetTimestamp();
			touch.Down(new Point(x0, yBase));
			moveMs.Add(Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
			MarkGap();
			for (int i = 1; i <= moves; i++)
			{
				await Task.Delay(8);
				MarkGap();
				t0 = Stopwatch.GetTimestamp();
				touch.Move(new Point(x0 + i * 5.0, yBase + Math.Sin(i * 0.25) * 18.0));
				moveMs.Add(Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
				if (i == 18 && !liveCaptured)
				{
					liveCaptured = true;
					try
					{
						await Task.Delay(40);
						FrameworkElement liveHost = (FrameworkElement)((ContentControl)this).Content;
						RenderTargetBitmap liveShot = new RenderTargetBitmap((int)Math.Max(1.0, liveHost.ActualWidth), (int)Math.Max(1.0, liveHost.ActualHeight), 96.0, 96.0, PixelFormats.Pbgra32);
						liveShot.Render((Visual)(object)liveHost);
						PngBitmapEncoder liveEnc = new PngBitmapEncoder();
						((BitmapEncoder)liveEnc).Frames.Add(BitmapFrame.Create((BitmapSource)(object)liveShot));
						using FileStream liveFs = File.Create(Path.Combine(root, "live-stroke.png"));
						((BitmapEncoder)liveEnc).Save((Stream)liveFs);
					}
					catch
					{
					}
				}
			}
			await Task.Delay(8);
			MarkGap();
			t0 = Stopwatch.GetTimestamp();
			touch.Up();
			moveMs.Add(Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
			for (int w2 = 0; w2 < 8; w2++)
			{
				await Task.Delay(16);
				MarkGap();
			}
			double[] sortedMoves = moveMs.Order().ToArray();
			double[] sortedGaps = gaps.Order().ToArray();
			Dictionary<string, object?> result = new Dictionary<string, object?>
			{
				["MoveAvgMs"] = Math.Round(sortedMoves.Average(), 3),
				["MoveP95Ms"] = Math.Round(sortedMoves[(int)((double)(sortedMoves.Length - 1) * 0.95)], 3),
				["MoveMaxMs"] = Math.Round(sortedMoves[sortedMoves.Length - 1], 3),
				["MoveTotalMs"] = Math.Round(sortedMoves.Sum(), 2),
				["GapP50Ms"] = Math.Round(sortedGaps[(int)((double)(sortedGaps.Length - 1) * 0.5)], 2),
				["GapP95Ms"] = Math.Round(sortedGaps[(int)((double)(sortedGaps.Length - 1) * 0.95)], 2),
				["GapMaxMs"] = Math.Round(sortedGaps[sortedGaps.Length - 1], 2),
				["Ticks"] = sortedGaps.Length
			};
			return result;
		}
		void BulkAdd(int count, BrushKind kind)
		{
			AnnotationDocument doc = Surface.AnnotationDocument;
			if (doc == null)
			{
				return;
			}
			for (int n = 0; n < count; n++)
			{
				int index = ((Collection<Stroke>)(object)doc.Strokes).Count;
				using InkBuilder builder = new InkBuilder(new BrushSettings(kind, Colors.RoyalBlue, 6.0), PointerSource.Touch);
				double ox = 2960.0 + (double)(index % 20) * 30.0;
				double oy = 3860.0 + (double)(index / 20 % 24) * 30.0;
				List<InkSample> samples = new List<InkSample>();
				for (int i = 0; i < 12; i++)
				{
					samples.Add(new InkSample(new Point(ox + (double)i * 2.4, oy + Math.Sin((double)i * 0.5) * 6.0), new Point((double)i * 2.4, Math.Sin((double)i * 0.5) * 6.0), (double)i * 8.0, null));
				}
				builder.Append(CollectionsMarshal.AsSpan(samples));
				doc.Add(builder.Finish());
			}
		}
		Surface.SelectAnnotationTool(AnnotationTool.Pen, new BrushSettings(BrushKind.Soft, Color.FromRgb((byte)45, (byte)103, (byte)216), 8.0));
		List<object> rounds = new List<object>();
		report["Rounds"] = rounds;
		int[] targets = new int[] { 0, 50, 150, 300 };
		int built = 0;
		int roundIndex = 0;
		foreach (int target in targets)
		{
			if (target > built)
			{
				BulkAdd(target - built, BrushKind.Hard);
				built = target;
			}
			await Task.Delay(250);
			List<object> strokes = new List<object>();
			for (int s2 = 0; s2 < 2; s2++)
			{
				strokes.Add(await MeasureStrokeAsync(30, 260.0 + (double)roundIndex * 45.0 + (double)s2 * 22.0));
			}
			rounds.Add(new Dictionary<string, object?>
			{
				["ExistingStrokes"] = target,
				["InkVisuals"] = Surface.InkVisualCount,
				["DocCount"] = ((Surface.AnnotationDocument == null) ? -1 : ((Collection<Stroke>)(object)Surface.AnnotationDocument.Strokes).Count),
				["FullBakes"] = Surface.InkLayer.FullBakes,
				["PatchBakes"] = Surface.InkLayer.PatchBakes,
				["Rendered"] = Surface.InkLayer.RenderedStrokes,
				["Strokes"] = strokes
			});
			roundIndex++;
		}
		InkLayerBase layer = Surface.InkLayer;
		report["LayerType"] = layer.IsGpuBacked ? "gpu" : "cpu";
		layer.Flush();
		report["Layer"] = new Dictionary<string, object?>
		{
			["FullBakes"] = layer.FullBakes,
			["PatchBakes"] = layer.PatchBakes,
			["RegionBakes"] = layer.RegionBakes,
			["RenderedStrokes"] = layer.RenderedStrokes,
			["TotalBakeMs"] = Math.Round(layer.TotalBakeMs, 2),
			["LastBakeMs"] = Math.Round(layer.LastBakeMs, 2),
			["ViewStale"] = layer.IsViewStale
		};
		try
		{
			await Dispatcher.InvokeAsync((Action)(() =>
			{
			}), (DispatcherPriority)2);
			FrameworkElement host = (FrameworkElement)((ContentControl)this).Content;
			RenderTargetBitmap shot = new RenderTargetBitmap((int)Math.Max(1.0, host.ActualWidth), (int)Math.Max(1.0, host.ActualHeight), 96.0, 96.0, PixelFormats.Pbgra32);
			shot.Render((Visual)(object)host);
			PngBitmapEncoder encoder = new PngBitmapEncoder();
			((BitmapEncoder)encoder).Frames.Add(BitmapFrame.Create((BitmapSource)(object)shot));
			using FileStream fs = File.Create(Path.Combine(root, "ink-bench.png"));
			((BitmapEncoder)encoder).Save((Stream)fs);
		}
		catch
		{
		}
		await File.WriteAllTextAsync(reportPath, JsonSerializer.Serialize(report, new JsonSerializerOptions
		{
			WriteIndented = true
		}));
	}

	internal async Task CheckV018Async(string reportPath, string samplePath)
	{
		await Dispatcher.InvokeAsync((Action)(() =>
		{
		}), (DispatcherPriority)2);
		List<string> passed = new List<string>();
		Dictionary<string, object?> metrics = new Dictionary<string, object?>();
		string workDir = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath)) ?? ".", "v018");
		Directory.CreateDirectory(workDir);
		try
		{
			ReturnLive(this, new RoutedEventArgs());
			UpdateLayout();
			RepositionFlyouts();
			UpdateLayout();
			double panelWidth = ((FrameworkElement)LivePanel).ActualWidth;
			bool animations = SystemParameters.ClientAreaAnimation && PresentationSettings.Current.InterfaceTransitions;
			SetCapturePanelHidden(hidden: true, animate: false);
			Check(CapturePanelHidden && (int)((UIElement)CaptureEdgeHandle).Visibility == 0 && Math.Abs(CapturePanelOffset - (26.0 - panelWidth)) < 1.0, "拍摄控件左划隐藏后只露出一小块边");
			CaptureEdgeHandle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
			await Task.Delay(animations ? 330 : 50);
			Check(!CapturePanelHidden && (int)((UIElement)CaptureEdgeHandle).Visibility == 2 && Math.Abs(CapturePanelOffset) < 0.01, "点击露出的边恢复拍摄控件");
			SetCapturePanelHidden(hidden: true, animate: true);
			await Task.Delay(animations ? 330 : 50);
			Check(CapturePanelHidden && Math.Abs(CapturePanelOffset - (26.0 - panelWidth)) < 1.0, "隐藏动画完成后停靠在左边缘");
			SetCapturePanelHidden(hidden: false, animate: true);
			await Task.Delay(animations ? 330 : 50);
			Check(!CapturePanelHidden && Math.Abs(CapturePanelOffset) < 1.0, "展现动画完成后恢复原位");
			if (CaptureSwipeArea.ActualWidth > 10.0)
			{
				// 回归：点击空白（含轻微抖动）不得进入滑动/残留捕获，否则整个窗口会收不到点击。
				PresentationSource cardSource = PresentationSource.FromVisual(CaptureCard);
				DiagnosticTouch tap = new DiagnosticTouch(8811, (UIElement)(object)CaptureCard, cardSource);
				tap.Down(new Point(5.0, ((FrameworkElement)CaptureCard).ActualHeight * 0.5));
				tap.Move(new Point(4.0, ((FrameworkElement)CaptureCard).ActualHeight * 0.5));
				tap.Up();
				await Task.Delay(60);
				Check(!CapturePanelHidden && Mouse.Captured == null && !CaptureCard.IsMouseCaptured && CaptureCard.IsHitTestVisible && tap.Captured == null, "点击拍摄控件空白区域不进入滑动、不遗留捕获");
				PresentationSource swipeSource = PresentationSource.FromVisual(CaptureSwipeArea);
				DiagnosticTouch swipe = new DiagnosticTouch(8801, (UIElement)(object)CaptureSwipeArea, swipeSource);
				swipe.Down(new Point(150.0, 18.0));
				swipe.Move(new Point(110.0, 18.0));
				swipe.Move(new Point(60.0, 18.0));
				swipe.Up();
				await Task.Delay(animations ? 330 : 50);
				Check(CapturePanelHidden, "在拍摄控件上向左滑动即可隐藏");
				Check(Mouse.Captured == null && swipe.Captured == null && !CaptureCard.IsMouseCaptured, "左滑隐藏后不遗留鼠标/触摸捕获");
				_captureEdgeTracking = true;
				_captureEdgeStart = new Point(100.0, 100.0);
				Check(UpdateCaptureEdgeSwipe(new Point(130.0, 100.0)), "在露出的边上向右滑动即可恢复");
				await Task.Delay(animations ? 330 : 50);
				Check(!CapturePanelHidden && (int)((UIElement)CaptureEdgeHandle).Visibility == 2, "右滑恢复后拍摄控件与边缘把手状态正确");
				// 左滑未达阈值不隐藏，且手势状态完全复位
				SetCapturePanelHidden(hidden: false, animate: false);
				DiagnosticTouch shortSwipe = new DiagnosticTouch(8812, (UIElement)(object)CaptureSwipeArea, swipeSource);
				shortSwipe.Down(new Point(150.0, 18.0));
				shortSwipe.Move(new Point(130.0, 18.0));
				shortSwipe.Up();
				await Task.Delay(60);
				Check(!CapturePanelHidden && Mouse.Captured == null && shortSwipe.Captured == null && !_captureSwipeTouch && !_captureSwiping && !_captureMouseDown, "小幅滑动不触发隐藏且手势状态复位");
			}
			SetCapturePanelHidden(hidden: false, animate: false);

			// 墨迹渲染性能：大量笔迹绑定 + 增量添加 + 缩放
			ReturnLive(this, new RoutedEventArgs());
			Surface.ShowPage(new CanvasPage(1240.0, 1754.0), null);
			AnnotationDocument loadDoc = new AnnotationDocument();
			for (int i = 0; i < 1500; i++)
			{
				using InkBuilder builder = new InkBuilder(new BrushSettings(BrushKind.Hard, Colors.RoyalBlue, 8.0), PointerSource.Touch);
				double ox = 100.0 + (i % 40) * 25.0;
				double oy = 200.0 + (i / 40) * 40.0;
				builder.Append(new InkSample[4]
				{
					new InkSample(new Point(ox, oy), new Point(0.0, 0.0), 0.0, null),
					new InkSample(new Point(ox + 8.0, oy + 4.0), new Point(8.0, 4.0), 8.0, null),
					new InkSample(new Point(ox + 16.0, oy + 1.0), new Point(16.0, 1.0), 16.0, null),
					new InkSample(new Point(ox + 24.0, oy + 6.0), new Point(24.0, 6.0), 24.0, null)
				});
				loadDoc.Add(builder.Finish());
			}
			Stopwatch bindClock = Stopwatch.StartNew();
			Surface.SetAnnotationDocument(loadDoc);
			bindClock.Stop();
			Check(loadDoc.Strokes.Count == 1500 && Surface.InkVisualCount == 1500, "1500 条墨迹绑定为独立视觉缓存");
			long visualBefore = Surface.InkVisualChanges;
			Stopwatch addClock = Stopwatch.StartNew();
			for (int i = 0; i < 100; i++)
			{
				using InkBuilder builder = new InkBuilder(new BrushSettings(BrushKind.Hard, Colors.DodgerBlue, 8.0), PointerSource.Touch);
				double ox = 500.0 + (i % 10) * 20.0;
				double oy = 800.0 + (i / 10) * 20.0;
				builder.Append(new InkSample[3]
				{
					new InkSample(new Point(ox, oy), new Point(0.0, 0.0), 0.0, null),
					new InkSample(new Point(ox + 8.0, oy + 4.0), new Point(8.0, 4.0), 8.0, null),
					new InkSample(new Point(ox + 16.0, oy + 2.0), new Point(16.0, 2.0), 16.0, null)
				});
				loadDoc.Add(builder.Finish());
			}
			addClock.Stop();
			Check(Surface.InkVisualCount == 1600 && Surface.InkVisualChanges - visualBefore == 100, "新增墨迹只增量添加对应视觉对象，不重建全部笔迹");
			double zoomBefore = Surface.PhysicalZoom;
			Surface.Zoom(1.05);
			Check(Surface.InkVisualCount == 1600 && Math.Abs(Surface.PhysicalZoom - zoomBefore) > 0.0001, "缩放只更新共享变换，不重建墨迹视觉对象");
			// 位图墨迹层（Draw3 式 L2 分层）：新增只 patch、撤销只重烘焙脏区、缩放停手后整体重烘焙一次
			Surface.InkLayer.Flush();
			long patchBefore = Surface.InkLayer.PatchBakes;
			long fullBefore = Surface.InkLayer.FullBakes;
			using (InkBuilder patchBuilder = new InkBuilder(new BrushSettings(BrushKind.Hard, Colors.OrangeRed, 8.0), PointerSource.Touch))
			{
				patchBuilder.Append(new InkSample[3]
				{
					new InkSample(new Point(3060.0, 4020.0), new Point(3060.0, 4020.0), 0.0, null),
					new InkSample(new Point(3072.0, 4026.0), new Point(3072.0, 4026.0), 8.0, null),
					new InkSample(new Point(3084.0, 4022.0), new Point(3084.0, 4022.0), 16.0, null)
				});
				loadDoc.Add(patchBuilder.Finish());
			}
			Surface.InkLayer.Flush();
			Check(Surface.InkLayer.PatchBakes == patchBefore + 1 && Surface.InkLayer.FullBakes == fullBefore, "新增笔迹只做局部脏矩形 patch 合成，不重建整层位图");
			long regionBefore = Surface.InkLayer.RegionBakes;
			loadDoc.Undo();
			Surface.InkLayer.Flush();
			Check(Surface.InkLayer.RegionBakes == regionBefore + 1 && Surface.InkLayer.FullBakes == fullBefore, "撤销只按脏矩形重烘焙受影响区域");
			long zoomFullBefore = Surface.InkLayer.FullBakes;
			Surface.Zoom(1.05);
			await Task.Delay(280);
			Surface.InkLayer.Flush();
			bool cpuZoomRebaked = Surface.InkLayer.FullBakes == zoomFullBefore + 1;
			bool gpuZoomDirect = Surface.InkLayer.IsGpuBacked && Surface.InkLayer.FullBakes == zoomFullBefore;
			Check(!Surface.InkLayer.IsViewStale && (cpuZoomRebaked || gpuZoomDirect), "缩放期间只变换位图，停手后按新视图重烘焙一次");
			metrics["InkStrokes"] = 1600;
			metrics["InkBindMs"] = bindClock.Elapsed.TotalMilliseconds;
			metrics["InkAdd100Ms"] = addClock.Elapsed.TotalMilliseconds;
			metrics["InkBakeFull"] = Surface.InkLayer.FullBakes;
			metrics["InkBakePatch"] = Surface.InkLayer.PatchBakes;
			metrics["InkBakeRegion"] = Surface.InkLayer.RegionBakes;
			metrics["InkBakeMs"] = Math.Round(Surface.InkLayer.TotalBakeMs, 2);

			// 对比模式
			ReturnLive(this, new RoutedEventArgs());
			Pages.Clear();
			string compareDir = Path.Combine(workDir, "compare");
			Directory.CreateDirectory(compareDir);
			List<PageDocument> comparePages = new List<PageDocument>();
			for (int i = 0; i < 10; i++)
			{
				string copy = Path.Combine(compareDir, $"photo-{i + 1:00}{Path.GetExtension(samplePath)}");
				File.Copy(samplePath, copy, overwrite: true);
				(int, int, BitmapSource) thumb = await Task.Run(() => ImageLoader.LoadThumbnail(copy));
				PageDocument document = new PageDocument($"对比 {i + 1}", copy, new CanvasPage(thumb.Item1, thumb.Item2), (ImageSource)(object)thumb.Item3, compareDir);
				Pages.Add(document);
				comparePages.Add(document);
			}
			ChangeAlbumSide(1);
			await Task.Delay(80);
			UpdateLayout();
			LeftAlbumView.ScrollTo(comparePages[0]);
			await Task.Delay(80);
			UpdateLayout();
			Button dragCard = FindVisuals<Button>((DependencyObject)(object)LeftAlbumView).First((Button button) => ((ContentControl)button).Content is AlbumTileLayout && object.ReferenceEquals(((FrameworkElement)button).DataContext, comparePages[0]));
			Grid cardHost = (Grid)((FrameworkElement)dragCard).Parent;
			Grid cardTile = (Grid)((FrameworkElement)cardHost).Parent;
			DiagnosticTouch dragOut = new DiagnosticTouch(8899, (UIElement)(object)cardTile, PresentationSource.FromVisual((Visual)(object)cardTile));
			Point dragStart = new Point(((FrameworkElement)dragCard).ActualWidth / 2.0, 40.0);
			dragOut.Down(dragStart);
			dragOut.Move(dragStart + new Vector(60.0, 0.0));
			dragOut.Move(dragStart + new Vector(260.0, 0.0));
			dragOut.Up();
			await Task.Delay(200);
			Check(!CompareActive && object.ReferenceEquals(ComparePending, comparePages[0]) && (int)((UIElement)ComparePendingBanner).Visibility == 0, "从相册将照片拖出触发对比准备（1 张，对比最少需要 2 张）");
			await HandlePhotoDraggedOutForTestAsync(comparePages[0]);
			Check(!CompareActive && object.ReferenceEquals(ComparePending, comparePages[0]), "重复拖出同一张照片不会开始对比");
			await HandlePhotoDraggedOutForTestAsync(comparePages[1]);
			Check(CompareActive && CompareHost.Count == 2 && (int)((UIElement)ComparePendingBanner).Visibility == 2, "拖出第 2 张照片进入对比");
			LeftAlbumPanel.IsOpen = false;
			RefreshPanelLayout();
			UpdateLayout();
			Stopwatch readyClock = Stopwatch.StartNew();
			while (!(CompareHost.IsReady(0) && CompareHost.IsReady(1)) && readyClock.Elapsed.TotalSeconds < 15.0)
			{
				await Task.Delay(40);
			}
			Check(CompareHost.IsReady(0) && CompareHost.IsReady(1), "对比区图片与批注异步加载完成");
			Check(CompareHost.GridRows == 1 && CompareHost.GridColumns == 2 && CompareHost.GridChildren == 2, "两张图片横向并排");
			SolidColorBrush divider = CompareHost.DividerBrush as SolidColorBrush;
			Check(divider != null && divider.Color == Color.FromRgb((byte)142, (byte)152, (byte)168), "对比图片之间带灰色分割线");
			ZoomCanvas canvas0 = CompareHost.CanvasAt(0);
			ZoomCanvas canvas1 = CompareHost.CanvasAt(1);
			AnnotationDocument doc0 = CompareHost.DocumentAt(0);
			AnnotationDocument doc1 = CompareHost.DocumentAt(1);
			double zoom0 = canvas0.PhysicalZoom;
			double zoom1 = canvas1.PhysicalZoom;
			canvas0.Zoom(1.5);
			Check(Math.Abs(canvas1.PhysicalZoom - zoom1) < 0.001 && Math.Abs(canvas0.PhysicalZoom - zoom0) > 0.001, "每张对比图片可独立缩放，互不影响");
			CompareHost.SelectPane(comparePages[0]);
			SelectPen(this, new RoutedEventArgs());
			AnnotationPopup.IsOpen = false;
			Check(canvas0.Tool == AnnotationTool.Pen && canvas1.Tool == AnnotationTool.Pen, "批注工具同步到每个对比格子");
			using (InkBuilder strokeBuilder = new InkBuilder(new BrushSettings(BrushKind.Hard, Colors.Red, 6.0), PointerSource.Mouse))
			{
				strokeBuilder.Append(new InkSample[3]
				{
					new InkSample(new Point(100.0, 100.0), new Point(0.0, 0.0), 0.0, null),
					new InkSample(new Point(140.0, 110.0), new Point(40.0, 10.0), 10.0, null),
					new InkSample(new Point(180.0, 100.0), new Point(80.0, 0.0), 20.0, null)
				});
				doc0.Add(strokeBuilder.Finish());
			}
			Check(doc0.Strokes.Count == 1 && doc1.Strokes.Count == 0 && canvas0.InkVisualCount == 1, "每张对比图片拥有独立批注层");
			CompareHost.SelectPane(comparePages[1]);
			Check(object.ReferenceEquals(CompareHost.ActivePage, comparePages[1]), "点击切换活动对比图片");
			InkUndoButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
			Check(doc0.Strokes.Count == 1, "撤销只作用于当前活动图片");
			CompareHost.SelectPane(comparePages[0]);
			InkUndoButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
			Check(doc0.Strokes.Count == 0, "切回第一张后可独立撤销其笔迹");
			canvas0.Zoom(2.0);
			ImageCenterButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
			Check(Status.Text == "图像已回中" && Math.Abs(canvas0.PhysicalZoom - zoom0) < 0.05, "对比中每张图片可单独回中");
			(DrawingGroup Drawing, Size Size) export = canvas0.CreateAnnotationExport();
			Check(export.Size.Width > 0.0 && export.Size.Height > 0.0, "对比中可导出单张批注图");
			await HandlePhotoDraggedOutForTestAsync(comparePages[2]);
			Stopwatch thirdClock = Stopwatch.StartNew();
			while (!CompareHost.IsReady(2) && thirdClock.Elapsed.TotalSeconds < 10.0)
			{
				await Task.Delay(40);
			}
			Check(CompareHost.Count == 3 && CompareHost.GridRows == 1 && CompareHost.GridColumns == 3, "可继续拖入第 3 张图片横向三栏");
			UpdateLayout();
			await Dispatcher.InvokeAsync((Action)(() =>
			{
			}), (DispatcherPriority)2);
			RenderWindowContent(Path.Combine(workDir, "compare-3.png"));
			for (int i = 3; i < 9; i++)
			{
				await HandlePhotoDraggedOutForTestAsync(comparePages[i]);
			}
			Check(CompareHost.Count == 9 && CompareHost.GridRows == 3 && CompareHost.GridColumns == 3, "最多支持 9 张图片并排成 3×3 网格");
			await HandlePhotoDraggedOutForTestAsync(comparePages[9]);
			Check(CompareHost.Count == 9 && Status.Text.Contains("最多支持 9 张"), "拖入第 10 张时拒绝并提示最多 9 张");
			CompareHost.RequestExit();
			Check(!CompareActive && (int)((UIElement)CompareHost).Visibility == 2 && CompareHost.Count == 0, "退出对比清理全部对比格子");
			ReturnLive(this, new RoutedEventArgs());
			Check(!CompareActive && !_photoMode && Surface.AnnotationDocument == _liveAnnotationDocument, "退出对比后可恢复实况");
			Pages.Clear();
			File.WriteAllText(reportPath, JsonSerializer.Serialize(new
			{
				Passed = passed,
				Metrics = metrics
			}, new JsonSerializerOptions
			{
				WriteIndented = true
			}));
		}
		catch (Exception ex)
		{
			Directory.CreateDirectory(workDir);
			File.WriteAllText(Path.Combine(workDir, "failure.txt"), ex.ToString());
			throw;
		}
		void Check(bool condition, string name)
		{
			if (!condition)
			{
				throw new InvalidOperationException(name);
			}
			passed.Add(name);
		}
		void RenderWindowContent(string path)
		{
			FrameworkElement root = (FrameworkElement)Content;
			root.UpdateLayout();
			int width = Math.Max(1, (int)Math.Round(root.ActualWidth));
			int height = Math.Max(1, (int)Math.Round(root.ActualHeight));
			RenderTargetBitmap bitmap = new RenderTargetBitmap(width, height, 96.0, 96.0, PixelFormats.Pbgra32);
			bitmap.Render((Visual)(object)root);
			PngBitmapEncoder encoder = new PngBitmapEncoder();
			((BitmapEncoder)encoder).Frames.Add(BitmapFrame.Create((BitmapSource)(object)bitmap));
			using FileStream stream = File.Create(path);
			((BitmapEncoder)encoder).Save((Stream)stream);
		}
	}

	internal async Task CheckCaptureWorkflowAsync(string reportPath, string samplePath)
	{
		await Dispatcher.InvokeAsync((Action)(() =>
		{
		}), (DispatcherPriority)2);
		List<string> passed = new List<string>();
		ReturnLive(this, new RoutedEventArgs());
		ChangeAlbumSide(0);
		UpdateLayout();
		RepositionFlyouts();
		UpdateLayout();
		Point val = ((UIElement)LivePanel).TranslatePoint(new Point(0.0, ((FrameworkElement)LivePanel).ActualHeight / 2.0), (UIElement)(object)HostLayout);
		double y = val.Y;
		Check(Math.Abs(y - ((FrameworkElement)HostLayout).ActualHeight / 2.0) < 1.0, "拍摄区位于窗口竖直中部");
		Check(FindVisuals<ContentPresenter>((DependencyObject)(object)MenuButton).Any((ContentPresenter p) => object.Equals(p.Content, "菜单") && ((FrameworkElement)p).ActualHeight > 0.0), "底栏保留可见的小字说明");
		Check(((RangeBase)CaptureModeSlider).Maximum == 2.0, "拍摄方式只有普通、延时、自动，没有扫描档位");
		double actualWidth = ((FrameworkElement)CaptureModeSlider).ActualWidth;
		DiagnosticTouch diagnosticTouch = new DiagnosticTouch(941, (UIElement)(object)CaptureModeSlider, PresentationSource.FromVisual((Visual)(object)CaptureModeSlider));
		FrameworkElement val2 = (FrameworkElement)((FrameworkTemplate)((Control)CaptureModeSlider).Template).FindName("PART_Marker", (FrameworkElement)(object)CaptureModeSlider);
		double num = actualWidth / 6.0;
		double num2 = actualWidth / 3.0 * 0.18;
		diagnosticTouch.Down(new Point(num + 8.0, 12.0));
		val = ((UIElement)val2).TranslatePoint(new Point(val2.ActualWidth / 2.0, 0.0), (UIElement)(object)CaptureModeSlider);
		double x = val.X;
		Check(Math.Abs(x - num) < 0.5, "手指偏心按住滑块时不会跳到接触点");
		diagnosticTouch.Move(new Point(num + 8.0 + num2, 12.0));
		val = ((UIElement)val2).TranslatePoint(new Point(val2.ActualWidth / 2.0, 0.0), (UIElement)(object)CaptureModeSlider);
		double x2 = val.X;
		double num3 = num2 - (x2 - num);
		Check(x2 > num && num3 >= 3.0 && num3 <= 7.0, "档位附近有适中的视觉阻力且滑块持续跟手");
		double num4 = x2;
		bool flag = true;
		for (int num5 = 19; num5 <= 40; num5++)
		{
			diagnosticTouch.Move(new Point(num + 8.0 + actualWidth / 3.0 * (double)num5 / 100.0, 12.0));
			val = ((UIElement)val2).TranslatePoint(new Point(val2.ActualWidth / 2.0, 0.0), (UIElement)(object)CaptureModeSlider);
			double x3 = val.X;
			flag &= x3 > num4;
			num4 = x3;
		}
		diagnosticTouch.Move(new Point(num + 8.0 + num2, 12.0));
		val = ((UIElement)val2).TranslatePoint(new Point(val2.ActualWidth / 2.0, 0.0), (UIElement)(object)CaptureModeSlider);
		double x4 = val.X;
		Check(flag && Math.Abs(x4 - x2) < 0.1, "缓慢来回拖动连续跟手，不锁住也不倒跳");
		diagnosticTouch.Up();
		Check(((RangeBase)CaptureModeSlider).Value == 0.0, "小幅拖动松手仍回到原档位");
		diagnosticTouch.Down(new Point(actualWidth / 6.0, 12.0));
		diagnosticTouch.Move(new Point(actualWidth * 0.53, 12.0));
		Check(((RangeBase)CaptureModeSlider).Value == 0.0 && ((UIElement)CaptureModeSlider).TouchesCaptured.Any(), "拖动过程中持续跟手，不逐档切换释放方式");
		val = ((UIElement)val2).TranslatePoint(new Point(val2.ActualWidth / 2.0, 0.0), (UIElement)(object)CaptureModeSlider);
		double x5 = val.X;
		Check(Math.Abs(x5 - actualWidth / 2.0) > 0.0 && Math.Abs(x5 - actualWidth / 2.0) < actualWidth * 0.03, "拖到下一档附近时滑块平滑接近档位");
		diagnosticTouch.Up();
		Check(((RangeBase)CaptureModeSlider).Value == 1.0 && !((UIElement)CaptureModeSlider).TouchesCaptured.Any(), "手指松开后选择延时并释放触摸捕获");
		diagnosticTouch.Down(new Point(actualWidth / 2.0, 12.0));
		diagnosticTouch.Move(new Point(actualWidth, 12.0));
		diagnosticTouch.Up();
		Check(((RangeBase)CaptureModeSlider).Value == 2.0 && !((UIElement)ShutterButton).IsEnabled, "可拖至自动档，未开放功能不会误拍照");
		diagnosticTouch.Down(new Point(actualWidth / 6.0, 12.0));
		diagnosticTouch.Up();
		Check(((RangeBase)CaptureModeSlider).Value == 0.0, "轻触其他档位仍可直接选择");
		((RangeBase)CaptureModeSlider).Value = 0.0;
		diagnosticTouch.Down(new Point(actualWidth / 6.0, 12.0));
		ActivatePage(_demoPage, null);
		Check(!((UIElement)CaptureModeSlider).TouchesCaptured.Any(), "切换看图时清理选择器的触摸捕获");
		diagnosticTouch.Up();
		ReturnLive(this, new RoutedEventArgs());
		((RangeBase)CaptureModeSlider).Value = 1.0;
		UpdateLayout();
		Check(_delaySeconds == 5 && MemoryExtensions.SequenceEqual<int>(ShutterPreferences.Delays, new int[4] { 3, 5, 7, 10 }), "延时默认5秒，提供3/5/7/10秒");
		ChooseDelay(((IEnumerable)((Panel)TimerChoices).Children).OfType<ToolButton>().First((ToolButton p) => (string)((FrameworkElement)p).Tag == "7"), new RoutedEventArgs());
		Check(_delaySeconds == 7 && ShutterPreferences.LoadDelay() == 7 && ModeText.Text.Contains('7'), "时长选择立即生效并可持久保存");
		ChooseDelay(((IEnumerable)((Panel)TimerChoices).Children).OfType<ToolButton>().First((ToolButton p) => (string)((FrameworkElement)p).Tag == "5"), new RoutedEventArgs());
		Check(((UIElement)TimerButton).IsVisible && object.Equals(((FrameworkElement)ShutterButton).Tag, SystemParameters.ClientAreaAnimation ? "Timed" : null), "延时档显示秒表按钮并按系统动画开关启用光效");
		if (SystemParameters.ClientAreaAnimation)
		{
			FrameworkElement flow = (FrameworkElement)((FrameworkTemplate)((Control)ShutterButton).Template).FindName("InnerFlow", (FrameworkElement)(object)ShutterButton);
			double angle = ((RotateTransform)((UIElement)flow).RenderTransform).Angle;
			await Task.Delay(140);
			Check(((UIElement)flow).Opacity > 0.1 && Math.Abs(((RotateTransform)((UIElement)flow).RenderTransform).Angle - angle) > 1.0, "内圈光带实际持续流动，不只是静态高光");
		}
		WindowState = (WindowState)1;
		Check(((FrameworkElement)ShutterButton).Tag == null, "最小化时停止快门循环动效");
		WindowState = (WindowState)2;
		ShowDelayChoices(this, new RoutedEventArgs());
		UpdateLayout();
		RepositionFlyouts();
		UpdateLayout();
		val = ((UIElement)CaptureCard).TranslatePoint(new Point(0.0, ((FrameworkElement)CaptureCard).ActualHeight), (UIElement)(object)InterfaceLayer);
		double y2 = val.Y;
		DockFlyout timerPopup = TimerPopup;
		val = default;
		val = ((UIElement)timerPopup).TranslatePoint(val, (UIElement)(object)InterfaceLayer);
		double y3 = val.Y;
		Check((int)TimerPopup.Placement == 2 && y3 >= y2 + 5.0, "拍摄间隔菜单位于卡片下方向下展开");
		TimerPopup.IsOpen = false;
		List<int> ticks = new List<int>();
		int shots = 0;
		Stopwatch clock = Stopwatch.StartNew();
		await ShutterCountdown.RunAsync(TimeSpan.FromSeconds(3L), ticks.Add, () => true, () =>
		{
			shots++;
			return Task.CompletedTask;
		}, CancellationToken.None);
		Check(shots == 1 && clock.Elapsed.TotalSeconds >= 2.95 && ticks.SequenceEqual(new int[3] { 3, 2, 1 }), "真实三秒倒计时只释放一次快门且数字顺序正确");
		await CheckCancellation(() =>
		{
			CancelTimedShutter();
		}, "主动取消不会留下延迟快门");
		await CheckCancellation(() =>
		{
			((RangeBase)CaptureModeSlider).Value = 0.0;
		}, "切换释放方式取消倒计时");
		await CheckCancellation(() =>
		{
			ActivatePage(_demoPage, null);
		}, "进入看图取消倒计时");
		await CheckCancellation(() =>
		{
			WindowState = (WindowState)1;
			WindowState = (WindowState)2;
		}, "最小化恢复不会补拍过期倒计时");
		await CheckCancellation(() =>
		{
			Album.ToggleMulti();
			Album.EndMulti();
		}, "进入多选取消倒计时");
		await CheckCancellation(() =>
		{
			ReleaseShutterAsync();
		}, "倒计时中再次点快门可以取消");
		Check(!(await ShutterCountdown.RunAsync(TimeSpan.Zero, (int _) =>
		{
		}, () => false, () =>
		{
			shots++;
			return Task.CompletedTask;
		}, CancellationToken.None)) && shots == 1, "相机或模式条件失效时禁止到期拍摄");
		CancellationTokenSource cycling = new CancellationTokenSource();
		try
		{
			List<double> starts = new List<double>();
			List<double> ends = new List<double>();
			Stopwatch elapsed = Stopwatch.StartNew();
			int active = 0;
			int peak = 0;
			try
			{
				await ShutterCountdown.RepeatAsync(TimeSpan.FromMilliseconds(90L), (int _) =>
				{
				}, () => true, async () =>
				{
					active++;
					peak = Math.Max(peak, active);
					starts.Add(elapsed.Elapsed.TotalMilliseconds);
					await Task.Delay(30);
					ends.Add(elapsed.Elapsed.TotalMilliseconds);
					active--;
					if (starts.Count == 3)
					{
						cycling.Cancel();
					}
					return true;
				}, cycling.Token);
			}
			catch (OperationCanceledException) when (cycling.IsCancellationRequested)
			{
			}
			Check(starts.Count == 3 && peak == 1 && starts[1] - ends[0] >= 80.0 && starts[2] - ends[1] >= 80.0, "循环持续拍摄，每张保存完再等待间隔，捕获不重叠");
			await Task.Delay(120);
			Check(starts.Count == 3, "停止后没有遗留的循环拍摄");
		}
		finally
		{
			if (cycling != null)
			{
				((IDisposable)cycling).Dispose();
			}
		}
		int failures = 0;
		await ShutterCountdown.RepeatAsync(TimeSpan.FromMilliseconds(30L), (int _) =>
		{
		}, () => true, () =>
		{
			failures++;
			return Task.FromResult(result: false);
		}, CancellationToken.None);
		Check(failures == 1, "拍照失败时停止循环，避免反复失败与提示音堆积");
		using (CancellationTokenSource countdown = new CancellationTokenSource())
		{
			_countdown = countdown;
			_takingPhoto = true;
			UpdateShutter();
			try
			{
				Check(((UIElement)ShutterButton).IsEnabled, "保存过程中停止按钮仍可响应");
			}
			finally
			{
				_takingPhoto = false;
				_countdown = null;
				RefreshShutterPresentation();
				UpdateShutter();
			}
		}
		((RangeBase)CaptureModeSlider).Value = 0.0;
		CloseFlyouts();
		string root = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath)), "capture-flow");
		Directory.CreateDirectory(root);
		string source = Path.Combine(root, "document" + Path.GetExtension(samplePath));
		File.Copy(samplePath, source, overwrite: true);
		string sourceHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source)));
		(int Width, int Height, BitmapSource Thumbnail) meta = await Task.Run(() => ImageLoader.LoadThumbnail(source));
		PageDocument page = new PageDocument("自动入队样本", source, new CanvasPage(meta.Width, meta.Height), (ImageSource)(object)meta.Thumbnail, root);
		ScanTuningState previous = ScanTuning.Load();
		ScanJob job = null;
		try
		{
			string path = Path.Combine(AppContext.BaseDirectory, "data", "scan-tuning.json");
			Directory.CreateDirectory(Path.GetDirectoryName(path));
			File.WriteAllText(path, JsonSerializer.Serialize(new
			{
				Options = previous.Options,
				AutoQueue = false
			}));
			Check(ScanTuning.Load().AutoQueue && ScanTuning.Load().Options == previous.Options, "旧版关闭入队的配置迁移为所选预设自动处理，并保留原有参数");
			ChooseScanPreset(Preset(2), new RoutedEventArgs());
			Check(ScanTuning.Load().AutoQueue && object.Equals(((ContentControl)PresetButton).Content, "纯净作业"), "选择纯净作业同时打开拍后处理");
			Album.ToggleMulti();
			ScanTuningState scanTuningState = ScanTuning.Load();
			AddCapturedPage(page, scanTuningState.AutoQueue, scanTuningState.Options);
			Album.EndMulti();
			Check(_scanJobs.TryGetValue(page, out job), "即使保存完成时处于多选，拍后仍会自动提交队列");
			ChooseScanPreset(Preset(-1), new RoutedEventArgs());
			Check(!ScanTuning.Load().AutoQueue && object.Equals(((ContentControl)PresetButton).Content, "不处理") && job.Options.Preset == ScanPreset.Clean, "不处理只影响后续拍照，不改变已有任务参数");
			await Wait(() =>
			{
				string state = job.State;
				bool flag2 = ((state == "等待处理" || state == "处理中") ? true : false);
				return !flag2;
			});
			Check(job.State == "处理完成" && (job.Result?.Algorithm.StartsWith("docaligner-") ?? false), "队列实际调用新版DocAligner后端并发布处理图");
			Check(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source))) == sourceHash, "处理后原图哈希保持不变");
			PageDocument raw = new PageDocument("不处理样本", source, new CanvasPage(meta.Width, meta.Height), (ImageSource)(object)meta.Thumbnail, root);
			scanTuningState = ScanTuning.Load();
			AddCapturedPage(raw, scanTuningState.AutoQueue, scanTuningState.Options);
			Check(!_scanJobs.ContainsKey(raw), "不处理预设只保留原图，不进入后台队列");
			PageDocument document = raw;
			ActivatePage(document, await Task.Run(() => ImageLoader.Load(source)));
			PhotoProcessPopup.IsOpen = true;
			RefreshInteraction();
			Check(!((UIElement)VersionAction).IsEnabled && !((UIElement)ReprocessAction).IsEnabled && (int)((UIElement)CancelProcessAction).Visibility == 2, "未处理照片不会显示无效版本或取消操作");
			ChooseScanPreset(Preset(1), new RoutedEventArgs());
			await PreviewPageAsync(page);
			RefreshInteraction();
			Check(((UIElement)VersionAction).IsEnabled && object.Equals(((ContentControl)VersionAction).Content, "处理图") && VersionAction.IsActive, "处理完成后默认打开处理图，原图入口仍可用");
			PhotoProcessPopup.IsOpen = true;
			await SetScanVersionAsync(showProcessed: true);
			Check(page.ShowProcessed && VersionAction.IsActive && PhotoProcessPopup.IsOpen, "查看处理图保留菜单并更新选中态");
			await SetScanVersionAsync(showProcessed: false);
			Check(!page.ShowProcessed && OriginalVersionAction.IsActive, "原图入口明确返回原图");
			await PreviewPageAsync(raw);
			await SetScanVersionAsync(showProcessed: false);
			Reprocess(this, new RoutedEventArgs());
			RefreshInteraction();
			Check((int)((UIElement)CancelProcessAction).Visibility == 0 && (int)((UIElement)ReprocessAction).Visibility == 2, "处理中只显示取消操作，避免重复提交");
			Check(raw.IsScanPending, "处理中相册显示贴边进度条");
			await Wait(() => raw.ShowProcessed && !_switchingVersion);
			Check(VersionAction.IsActive && !raw.IsScanPending && !raw.IsScanProcessing, "当前页处理完成自动切到处理图并隐藏进度条");
			await SetScanVersionAsync(showProcessed: false);
			Check(OriginalVersionAction.IsActive, "自动切换后仍可手动返回原图");
			Reprocess(this, new RoutedEventArgs());
			CancelScan(this, new RoutedEventArgs());
			await Wait(() =>
			{
				string state = _scanJobs[raw].State;
				bool flag2 = ((state == "等待处理" || state == "处理中") ? true : false);
				return !flag2;
			});
			Check(_scanJobs[raw].State.StartsWith("已取消"), "取消后台任务不会发布半成品");
		}
		finally
		{
			ScanTuning.Save(previous);
			RefreshPresetLabel();
		}
		File.WriteAllText(reportPath, JsonSerializer.Serialize(new
		{
			Passed = passed,
			Algorithm = job?.Result?.Algorithm,
			DetectionNote = job?.Result?.DetectionNote,
			ProcessingMs = job?.ProcessingMs,
			PeakProcessMiB = job?.PeakProcessMiB,
			SourceHash = sourceHash
		}, new JsonSerializerOptions
		{
			WriteIndented = true
		}));
		void Check(bool condition, string name)
		{
			if (!condition)
			{
				throw new InvalidOperationException(name);
			}
			passed.Add(name);
		}
		async Task CheckCancellation(Action cancel, string name)
		{
			using CancellationTokenSource cancellation = new CancellationTokenSource();
			_countdown = cancellation;
			int count = 0;
			Task<bool> task = ShutterCountdown.RunAsync(TimeSpan.FromMilliseconds(150L), SetCountdownNumber, () => true, () =>
			{
				count++;
				return Task.CompletedTask;
			}, cancellation.Token);
			cancel();
			try
			{
				await task;
			}
			catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
			{
			}
			Check(cancellation.IsCancellationRequested && count == 0, name);
			_countdown = null;
			((ContentControl)ShutterButton).Content = null;
			ReturnLive(this, new RoutedEventArgs());
			((RangeBase)CaptureModeSlider).Value = 1.0;
			RefreshShutterPresentation();
		}
		ToolButton Preset(int index)
		{
			return ((IEnumerable)((Panel)PresetChoices).Children).OfType<ToolButton>().First((ToolButton p) => int.Parse((string)((FrameworkElement)p).Tag) == index);
		}
		static async Task Wait(Func<bool> done)
		{
			Stopwatch watch = Stopwatch.StartNew();
			while (!done())
			{
				if (watch.Elapsed.TotalSeconds > 40.0)
				{
					throw new TimeoutException("Capture workflow check timed out");
				}
				await Task.Delay(20);
			}
		}
	}

	internal async Task CheckTimedCameraAsync(string reportPath)
	{
		List<string> passed = new List<string>();
		await Ready();
		ScanTuningState previous = ScanTuning.Load();
		int previousDelay = _delaySeconds;
		double timedSeconds = 0.0;
		double timedAnimationAndLiveCpuPercentAllCores = 0.0;
		long num = 0L;
		try
		{
			ScanTuning.Save(new ScanTuningState(ScanOptions.For(ScanPreset.Comfortable)));
			RefreshPresetLabel();
			((RangeBase)CaptureModeSlider).Value = 0.0;
			int before = Pages.Count;
			await ReleaseShutterAsync();
			int condition;
			if (Pages.Count == before + 1)
			{
				Dictionary<PageDocument, ScanJob> scanJobs = _scanJobs;
				ObservableCollection<PageDocument> pages = Pages;
				if (scanJobs.ContainsKey(pages[pages.Count - 1]))
				{
					condition = ((!_photoMode) ? 1 : 0);
					goto IL_0201;
				}
			}
			condition = 0;
			goto IL_0201;
			IL_0201:
			Check((byte)condition != 0, "真实相机普通拍摄自动入队并保持实况");
			((RangeBase)CaptureModeSlider).Value = 1.0;
			_delaySeconds = 3;
			RefreshShutterPresentation();
			before = Pages.Count;
			Stopwatch clock = Stopwatch.StartNew();
			Task pendingCycle = ReleaseShutterAsync();
			while (Pages.Count < before + 2)
			{
				if (clock.Elapsed.TotalSeconds > 20.0)
				{
					throw new TimeoutException("Interval capture did not continue");
				}
				await Task.Delay(25);
			}
			Check(_countdown != null && ShutterButton.IsRunning, "实机连续拍两张后仍在运行，等待主动停止");
			await ReleaseShutterAsync();
			await pendingCycle;
			timedSeconds = clock.Elapsed.TotalSeconds;
			Check(timedSeconds >= 6.0 && Pages.Count == before + 2 && Pages.Skip(before).All(_scanJobs.ContainsKey) && !_photoMode, "实机每3秒间隔持续拍摄并自动入队，停止后留在实况");
			await Task.Delay(300);
			Check(Pages.Count == before + 2 && !ShutterButton.IsRunning, "实机停止后不再额外拍摄，停止状态及时清除");
			before = Pages.Count;
			Task pending = ReleaseShutterAsync();
			await Task.Delay(160);
			await ReleaseShutterAsync();
			await pending;
			Check(Pages.Count == before && _countdown == null, "真实倒计时中再次按快门取消，无新增照片");
			pending = ReleaseShutterAsync();
			await Task.Delay(160);
			WindowState = (WindowState)1;
			await pending;
			WindowState = (WindowState)2;
			await Ready();
			Check(Pages.Count == before && _countdown == null, "真实倒计时最小化后取消，恢复采集不补拍");
			ScanTuning.Save(previous with
			{
				AutoQueue = false
			});
			RefreshPresetLabel();
			((RangeBase)CaptureModeSlider).Value = 0.0;
			before = Pages.Count;
			await ReleaseShutterAsync();
			int condition2;
			if (Pages.Count == before + 1)
			{
				Dictionary<PageDocument, ScanJob> scanJobs2 = _scanJobs;
				ObservableCollection<PageDocument> pages2 = Pages;
				condition2 = ((!scanJobs2.ContainsKey(pages2[pages2.Count - 1])) ? 1 : 0);
			}
			else
			{
				condition2 = 0;
			}
			Check((byte)condition2 != 0, "真实相机不处理只存原图，不入队");
			Stopwatch settle = Stopwatch.StartNew();
			while (_scanJobs.Values.Any((ScanJob j) =>
			{
				string state = j.State;
				return (state == "等待处理" || state == "处理中") ? true : false;
			}) && settle.Elapsed.TotalSeconds < 25.0)
			{
				await Task.Delay(50);
			}
			((RangeBase)CaptureModeSlider).Value = 1.0;
			using Process process = Process.GetCurrentProcess();
			TimeSpan cpu = process.TotalProcessorTime;
			clock.Restart();
			await Task.Delay(4000);
			process.Refresh();
			timedAnimationAndLiveCpuPercentAllCores = (process.TotalProcessorTime - cpu).TotalSeconds / clock.Elapsed.TotalSeconds / (double)Environment.ProcessorCount * 100.0;
			num = process.PrivateMemorySize64;
			Check(_camera.HasFreshFrame && (_presenter?.Enabled ?? false), "延时光效开启时相机仍连续采集");
		}
		finally
		{
			CancelTimedShutter();
			_delaySeconds = previousDelay;
			((RangeBase)CaptureModeSlider).Value = 0.0;
			ScanTuning.Save(previous);
			RefreshPresetLabel();
			RefreshShutterPresentation();
		}
		File.WriteAllText(reportPath, JsonSerializer.Serialize(new
		{
			Passed = passed,
			Mode = _camera.Mode?.Label,
			TimedSeconds = timedSeconds,
			TimedAnimationAndLiveCpuPercentAllCores = timedAnimationAndLiveCpuPercentAllCores,
			SamplePrivateMiB = (double)num / 1048576.0
		}, new JsonSerializerOptions
		{
			WriteIndented = true
		}));
		void Check(bool flag, string name)
		{
			if (!flag)
			{
				throw new InvalidOperationException(name + ": " + Status.Text);
			}
			passed.Add(name);
		}
		async Task Ready()
		{
			Stopwatch clock2 = Stopwatch.StartNew();
			while (!_camera.HasFreshFrame || _cameraBusy || _reconcilingCapture)
			{
				if (clock2.Elapsed.TotalSeconds > 25.0)
				{
					throw new TimeoutException("Waiting for physical camera");
				}
				await Task.Delay(50);
			}
		}
	}

	private static async Task WaitDocResAsync(Func<bool> done)
	{
		Stopwatch watch = Stopwatch.StartNew();
		while (!done())
		{
			if (watch.Elapsed.TotalSeconds > 60.0)
			{
				throw new TimeoutException("DocRes integration check timed out");
			}
			await Task.Delay(25);
		}
	}

	internal async Task CheckDocResUiAsync(string reportPath, string english, string math)
	{
		await Dispatcher.InvokeAsync((Action)(() =>
		{
		}), (DispatcherPriority)2);
		string root = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath)), "ui-paper-light");
		Directory.CreateDirectory(root);
		List<string> passed = new List<string>();
		List<object> measurements = new List<object>();
		List<double> gaps = new List<double>();
		long last = Stopwatch.GetTimestamp();
		DispatcherTimer heartbeat = new DispatcherTimer((DispatcherPriority)5)
		{
			Interval = TimeSpan.FromMilliseconds(16L)
		};
		heartbeat.Tick += (object? _, EventArgs _) =>
		{
			long timestamp = Stopwatch.GetTimestamp();
			gaps.Add(Stopwatch.GetElapsedTime(last, timestamp).TotalMilliseconds);
			last = timestamp;
		};
		heartbeat.Start();
		ScanTuningState previous = ScanTuning.Load();
		PageDocument first = null;
		try
		{
			int index = 0;
			string[] array = new string[2] { english, math };
			foreach (string sourceFileName in array)
			{
				ReturnLive(this, new RoutedEventArgs());
				DefaultInterpolatedStringHandler defaultInterpolatedStringHandler = new DefaultInterpolatedStringHandler(11, 1);
				defaultInterpolatedStringHandler.AppendLiteral("sample-");
				int num2 = index + 1;
				index = num2;
				defaultInterpolatedStringHandler.AppendFormatted(num2);
				defaultInterpolatedStringHandler.AppendLiteral(".jpg");
				string copied = Path.Combine(root, defaultInterpolatedStringHandler.ToStringAndClear());
				File.Copy(sourceFileName, copied, overwrite: true);
				string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(copied)));
				(int, int, BitmapSource) tuple = await Task.Run(() => ImageLoader.LoadThumbnail(copied));
				PageDocument page = new PageDocument("光照增强检查" + index, copied, new CanvasPage(tuple.Item1, tuple.Item2), (ImageSource)(object)tuple.Item3, root);
				if (first == null)
				{
					first = page;
				}
				ScanOptions scanOptions = ScanOptions.For(ScanPreset.Clean) with
				{
					DocResPaperLight = true
				};
				ScanTuning.Save(new ScanTuningState(scanOptions));
				RefreshPresetLabel();
				AddCapturedPage(page, enqueue: true, scanOptions);
				ScanJob job = _scanJobs[page];
				ScanTuning.Save(new ScanTuningState(scanOptions with
				{
					DocResPaperLight = false
				}));
				RefreshPresetLabel();
				Stopwatch watch = Stopwatch.StartNew();
				int interactions = 0;
				while (true)
				{
					string state = job.State;
					if ((!(state == "等待处理") && !(state == "处理中")) || 1 == 0)
					{
						break;
					}
					if (watch.Elapsed.TotalSeconds > 60.0)
					{
						throw new TimeoutException();
					}
					ShowMenu(this, new RoutedEventArgs());
					CloseFlyouts();
					Surface.Zoom(1.001);
					interactions++;
					await Task.Delay(100);
				}
				await Task.Delay(30);
				int condition;
				if (job.State == "处理完成")
				{
					ScanVersion? result = job.Result;
					condition = (((object)result != null && result.PaperLight?.Applied == true) ? 1 : 0);
				}
				else
				{
					condition = 0;
				}
				Check((byte)condition != 0, "样本" + index + "：应用后台队列实际完成DocRes光照增强");
				Check(!_photoMode && _activePage == null && interactions > 1, "样本" + index + "：处理期间界面可交互且保持实况");
				Check(job.Options.DocResPaperLight && !ScanTuning.Load().Options.DocResPaperLight, "样本" + index + "：提交后关闭开关不改变已有任务");
				await PreviewPageAsync(page);
				PhotoProcessPopup.IsOpen = true;
				await SetScanVersionAsync(showProcessed: true);
				int condition2;
				if (page.ShowProcessed)
				{
					BitmapSource? activeBitmap = _activeBitmap;
					if (((activeBitmap != null) ? new int?(activeBitmap.PixelWidth) : ((int?)null)) == job.Result.OutputWidth)
					{
						condition2 = ((_activeBitmap.PixelHeight == job.Result.OutputHeight) ? 1 : 0);
						goto IL_0784;
					}
				}
				condition2 = 0;
				goto IL_0784;
				IL_0784:
				Check((byte)condition2 != 0, "样本" + index + "：相册可切换到完整尺寸处理图");
				Check(PhotoProcessStatus.Text.Contains("光照"), "样本" + index + "：处理菜单说明已应用光照增强");
				await SetScanVersionAsync(showProcessed: false);
				Check(!page.ShowProcessed && Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(copied))) == hash, "样本" + index + "：可返回原图且源文件未变");
				measurements.Add(new
				{
					Sample = index,
					ProcessingMs = job.ProcessingMs,
					PeakProcessMiB = job.PeakProcessMiB,
					PaperLight = job.PaperLight,
					SourceHash = hash,
					OutputWidth = job.Result.OutputWidth,
					OutputHeight = job.Result.OutputHeight
				});
			}
			await PreviewPageAsync(first);
			string oldOutput = first.ProcessedPath;
			int count = ScanQueue.Versions(root, first.SourcePath).Length;
			SubmitScan(first, ScanOptions.For(ScanPreset.Clean) with
			{
				DocResPaperLight = true
			});
			CancelScan(this, new RoutedEventArgs());
			ScanJob cancelled = _scanJobs[first];
			await WaitDocResAsync(() =>
			{
				string state2 = cancelled.State;
				bool flag = ((state2 == "等待处理" || state2 == "处理中") ? true : false);
				return !flag;
			});
			Check(cancelled.State.StartsWith("已取消") && first.ProcessedPath == oldOutput && ScanQueue.Versions(root, first.SourcePath).Length == count, "取消新任务保留此前处理版，不发布半成品");
			using DocResPaperLight missing = new DocResPaperLight(Path.Combine(root, "absent-model.onnx"));
			await using ScanQueue fallbackQueue = new ScanQueue(missing);
			ScanJob fallback = new ScanJob(first.SourcePath, root, ScanOptions.For(ScanPreset.Clean) with
			{
				DocResPaperLight = true
			});
			fallbackQueue.TrySubmit(fallback);
			await WaitDocResAsync(() =>
			{
				string state2 = fallback.State;
				bool flag = ((state2 == "等待处理" || state2 == "处理中") ? true : false);
				return !flag;
			});
			int condition3;
			if (fallback.State == "处理完成")
			{
				PaperLightReport paperLight = fallback.PaperLight;
				condition3 = (((object)paperLight != null && !paperLight.Applied) ? 1 : 0);
			}
			else
			{
				condition3 = 0;
			}
			Check((byte)condition3 != 0, "模型缺失时应用队列仍发布常规纯净处理图");
			_scanJobs[first] = fallback;
			first.ProcessedPath = fallback.Result.Output;
			RefreshPhotoProcessingStatus();
			Check(PhotoProcessStatus.Text.Contains("常规纯净"), "菜单如实标明光照回退");
		}
		finally
		{
			heartbeat.Stop();
			ScanTuning.Save(previous);
			RefreshPresetLabel();
		}
		gaps.Sort();
		File.WriteAllText(reportPath, JsonSerializer.Serialize(new
		{
			Passed = passed,
			Samples = measurements,
			UiTicks = gaps.Count,
			UiGapP95Ms = gaps.ElementAtOrDefault((int)((double)gaps.Count * 0.95)),
			UiGapMaxMs = gaps.DefaultIfEmpty().Max()
		}, new JsonSerializerOptions
		{
			WriteIndented = true
		}));
		void Check(bool flag, string name)
		{
			if (!flag)
			{
				throw new InvalidOperationException(name);
			}
			passed.Add(name);
		}
	}

	internal async Task CheckDocResLiveAsync(string reportPath, string english)
	{
		await WaitDocResAsync(() => _camera.HasFreshFrame && !_cameraBusy && !_reconcilingCapture);
		ScanTuningState previous = ScanTuning.Load();
		int delay = _delaySeconds;
		List<string> passed = new List<string>();
		string root = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath)), "live-paper-light");
		Directory.CreateDirectory(root);
		string source = Path.Combine(root, "english.jpg");
		File.Copy(english, source, overwrite: true);
		(int, int, BitmapSource) tuple = await Task.Run(() => ImageLoader.LoadThumbnail(source));
		List<PageDocument> known = new List<PageDocument>();
		Stopwatch start = Stopwatch.StartNew();
		long frames = _camera.Received;
		try
		{
			ScanOptions options = ScanOptions.For(ScanPreset.Clean) with
			{
				DocResPaperLight = true
			};
			ScanTuning.Save(new ScanTuningState(options));
			RefreshPresetLabel();
			for (int num = 0; num < 3; num++)
			{
				PageDocument pageDocument = new PageDocument("后台增强样本" + num, source, new CanvasPage(tuple.Item1, tuple.Item2), (ImageSource)(object)tuple.Item3, root);
				known.Add(pageDocument);
				AddCapturedPage(pageDocument, enqueue: true, options);
			}
			((RangeBase)CaptureModeSlider).Value = 1.0;
			_delaySeconds = 3;
			RefreshShutterPresentation();
			int before = Pages.Count;
			Task cycling = ReleaseShutterAsync();
			await WaitDocResAsync(() => Pages.Count >= before + 2 || _countdown == null);
			await ReleaseShutterAsync();
			await cycling;
			Check(Pages.Count == before + 2 && !_photoMode, "DocRes任务并行时真实相机仍可持续间隔拍两张");
			Check(_camera.HasFreshFrame && _camera.Received > frames + 10, "后台增强期间真实采集帧持续到达");
			await WaitDocResAsync(() => known.All((PageDocument p) =>
			{
				string state = _scanJobs[p].State;
				bool flag = ((state == "等待处理" || state == "处理中") ? true : false);
				return !flag;
			}));
			Check(known.All((PageDocument p) =>
			{
				ScanVersion? result = _scanJobs[p].Result;
				return (object)result != null && result.PaperLight?.Applied == true;
			}), "同时排队的三个DocRes样本均完成");
		}
		finally
		{
			CancelTimedShutter();
			foreach (ScanJob item in _scanJobs.Values.Where((ScanJob j) =>
			{
				string state = j.State;
				return (state == "等待处理" || state == "处理中") ? true : false;
			}))
			{
				item.Cancellation.Cancel();
			}
			_delaySeconds = delay;
			((RangeBase)CaptureModeSlider).Value = 0.0;
			ScanTuning.Save(previous);
			RefreshPresetLabel();
			RefreshShutterPresentation();
		}
		File.WriteAllText(reportPath, JsonSerializer.Serialize(new
		{
			Passed = passed,
			Seconds = start.Elapsed.TotalSeconds,
			CaptureFrames = _camera.Received - frames,
			Mode = _camera.Mode?.Label,
			Jobs = known.Select((PageDocument p) => new
			{
				_scanJobs[p].State,
				_scanJobs[p].ProcessingMs,
				_scanJobs[p].PeakProcessMiB,
				_scanJobs[p].PaperLight
			})
		}, new JsonSerializerOptions
		{
			WriteIndented = true
		}));
		void Check(bool condition, string name)
		{
			if (!condition)
			{
				throw new InvalidOperationException(name);
			}
			passed.Add(name);
		}
	}

	private void InitializeFlyoutInput()
	{
		AddHandler(Mouse.PreviewMouseDownEvent, (Delegate)(MouseButtonEventHandler)((object _, MouseButtonEventArgs e) =>
		{
			if (IsPromotedAlbumSwipe((MouseEventArgs)(object)e))
			{
				((RoutedEventArgs)e).Handled = true;
			}
			else
			{
				object originalSource = ((RoutedEventArgs)e).OriginalSource;
				DismissOutsideFlyouts((DependencyObject?)((originalSource is DependencyObject) ? originalSource : null), ((MouseEventArgs)e).GetPosition((IInputElement)(object)HostLayout));
			}
		}), true);
		AddHandler(Mouse.PreviewMouseUpEvent, (Delegate)(MouseButtonEventHandler)((object _, MouseButtonEventArgs e) =>
		{
			if (IsPromotedAlbumSwipe((MouseEventArgs)(object)e))
			{
				((RoutedEventArgs)e).Handled = true;
			}
		}), true);
		AddHandler(UIElement.PreviewTouchDownEvent, (Delegate)(EventHandler<TouchEventArgs>)((object? _, TouchEventArgs e) =>
		{
			LeftAlbumView.StartTouchContact();
			RightAlbumView.StartTouchContact();
			object originalSource = ((RoutedEventArgs)e).OriginalSource;
			DismissOutsideFlyouts((DependencyObject?)((originalSource is DependencyObject) ? originalSource : null), e.GetTouchPoint((IInputElement)(object)HostLayout).Position);
		}), true);
		AddHandler(Stylus.PreviewStylusDownEvent, (Delegate)(StylusDownEventHandler)((object _, StylusDownEventArgs e) =>
		{
			object originalSource = ((RoutedEventArgs)e).OriginalSource;
			DismissOutsideFlyouts((DependencyObject?)((originalSource is DependencyObject) ? originalSource : null), ((StylusEventArgs)e).GetPosition((IInputElement)(object)HostLayout));
		}), true);
		AddHandler(ButtonBase.ClickEvent, (Delegate)new RoutedEventHandler(OnDockButtonClick), true);
		Deactivated += (object? _, EventArgs _) =>
		{
			CloseFlyouts();
		};
	}

	private bool IsPromotedAlbumSwipe(MouseEventArgs e)
	{
		StylusDevice stylusDevice = e.StylusDevice;
		if (stylusDevice != null && (int)stylusDevice.TabletDevice.Type == 1)
		{
			if (!LeftAlbumView.SuppressesPromotedMouse)
			{
				return RightAlbumView.SuppressesPromotedMouse;
			}
			return true;
		}
		return false;
	}

	private DockFlyout? TriggerFlyout(DependencyObject? source)
	{
		if (UiTree.Contains((DependencyObject)(object)MenuButton, source))
		{
			return AppMenu;
		}
		if (UiTree.Contains((DependencyObject)(object)CameraSettingsButton, source))
		{
			return DetailsPopup;
		}
		if (UiTree.Contains((DependencyObject)(object)PhotoProcessButton, source))
		{
			return PhotoProcessPopup;
		}
		if (UiTree.Contains((DependencyObject)(object)PresetButton, source) || UiTree.Contains((DependencyObject)(object)PhotoPresetButton, source))
		{
			return PresetPopup;
		}
		if (UiTree.Contains((DependencyObject)(object)TimerButton, source))
		{
			return TimerPopup;
		}
		if (UiTree.Contains((DependencyObject)(object)PenButton, source))
		{
			return AnnotationPopup;
		}
		if (UiTree.Contains((DependencyObject)(object)PageNumberButton, source))
		{
			return LeftAlbumPanel;
		}
		if (UiTree.Contains((DependencyObject)(object)RightPageNumberButton, source))
		{
			return AlbumPanel;
		}
		return null;
	}

	private bool SameFlyoutBranch(DockFlyout candidate, DockFlyout? leaf)
	{
		if (candidate != leaf)
		{
			if (leaf == PresetPopup && (object)PresetPopup.PlacementTarget == PhotoProcessPopup)
			{
				return candidate == PhotoProcessPopup;
			}
			return false;
		}
		return true;
	}

	private void DismissOutsideFlyouts(DependencyObject? originalSource, Point point)
	{
		if (DetailsPopup.IsOpen && CameraOptions.OwnsDropDownInput(originalSource))
		{
			return;
		}
		IInputElement val = ((UIElement)HostLayout).InputHitTest(point);
		DependencyObject source = (DependencyObject)(((object)((val is DependencyObject) ? val : null)) ?? ((object)originalSource));
		if (LeftAlbumPanel.IsOpen && !UiTree.Contains((DependencyObject)(object)LeftAlbumView, source))
		{
			LeftAlbumView.DismissPhotoActions();
			LeftAlbumView.ResetBatchConfirmation();
		}
		if (AlbumPanel.IsOpen && !UiTree.Contains((DependencyObject)(object)RightAlbumView, source))
		{
			RightAlbumView.DismissPhotoActions();
			RightAlbumView.ResetBatchConfirmation();
		}
		DockFlyout leaf = TriggerFlyout(source);
		DockFlyout leaf2 = Flyouts.FirstOrDefault((DockFlyout p) => p.IsOpen && UiTree.Contains((DependencyObject)(object)p, source));
		DockFlyout[] flyouts = Flyouts;
		foreach (DockFlyout dockFlyout in flyouts)
		{
			if (dockFlyout.IsOpen && !SameFlyoutBranch(dockFlyout, leaf2) && !SameFlyoutBranch(dockFlyout, leaf))
			{
				dockFlyout.IsOpen = false;
			}
		}
	}

	private void OnDockButtonClick(object sender, RoutedEventArgs e)
	{
		object originalSource = e.OriginalSource;
		DependencyObject source = (DependencyObject)((originalSource is DependencyObject) ? originalSource : null);
		if (UiTree.Contains((DependencyObject)(object)LeftToolbar, source) || UiTree.Contains((DependencyObject)(object)RightToolbar, source) || UiTree.Contains((DependencyObject)(object)CenterToolbar, source))
		{
			CloseDockPanelsExcept(TriggerFlyout(source));
		}
	}

	private void CloseDockPanelsExcept(DockFlyout? keep)
	{
		DockFlyout[] flyouts = Flyouts;
		foreach (DockFlyout dockFlyout in flyouts)
		{
			if (!SameFlyoutBranch(dockFlyout, keep))
			{
				dockFlyout.IsOpen = false;
			}
		}
		if (keep != LeftAlbumPanel)
		{
			LeftAlbumPanel.IsOpen = false;
		}
		if (keep != AlbumPanel)
		{
			AlbumPanel.IsOpen = false;
		}
	}

	private async Task CheckFlyoutInputAsync(List<string> passed)
	{
		ReturnLive(this, new RoutedEventArgs());
		ChangeAlbumSide(0);
		CloseFlyouts();
		double mode = ((RangeBase)CaptureModeSlider).Value;
		try
		{
			Click((Button)(object)MenuButton);
			Check(AppMenu.IsOpen && MenuButton.IsActive, "底栏点击打开菜单并高亮");
			Layout();
			Check(((Decorator)AppMenu).Child.Opacity == 1.0 && !((Decorator)AppMenu).Child.HasAnimatedProperties, "菜单从首帧起保持纸面不透明度，过渡仅移动位置");
			List<TimeSpan> frameTimes = new List<TimeSpan>();
			CompositionTarget.Rendering += Sample;
			try
			{
				await Task.Delay(165);
			}
			finally
			{
				CompositionTarget.Rendering -= Sample;
			}
			if (frameTimes.Count > 1)
			{
				double[] array = frameTimes.Zip(frameTimes.Skip(1), (TimeSpan a, TimeSpan b) => (b - a).TotalMilliseconds).Order().ToArray();
				passed.Add($"菜单展开期间 WPF 渲染回调样本 {frameTimes.Count} 帧，中位间隔 {array[array.Length / 2]:F1} ms");
			}
			Layout();
			DismissOutsideFlyouts((DependencyObject?)(object)MenuButton, ((UIElement)MenuButton).TranslatePoint(new Point(12.0, 12.0), (UIElement)(object)HostLayout));
			Check(AppMenu.IsOpen, "按下当前菜单按钮不会提前关闭导致再次打开");
			Click((Button)(object)MenuButton);
			Check(!AppMenu.IsOpen && !MenuButton.IsActive, "同一底栏按钮再次点击只收起一次");
			Click((Button)(object)PageNumberButton);
			Album.ToggleMulti();
			Click((Button)(object)MenuButton);
			Check(AppMenu.IsOpen && !LeftAlbumPanel.IsOpen && !Album.IsMulti, "菜单按钮收起相册并退出多选");
			Click((Button)(object)RightPageNumberButton);
			Check(!AppMenu.IsOpen && AlbumPanel.IsOpen && RightPageNumberButton.IsActive, "页码按钮收起菜单并打开对应相册");
			CanvasTouch();
			Check(AlbumPanel.IsOpen, "触摸画布保持相册打开");
			Click((Button)(object)PageNumberButton);
			Check(LeftAlbumPanel.IsOpen && !AlbumPanel.IsOpen, "切换相册底栏按钮收起原相册");
			Click((Button)(object)MenuButton);
			bool reached = false;
			EventHandler<TouchEventArgs> eventHandler = (object? _, TouchEventArgs _) =>
			{
				reached = true;
			};
			((UIElement)Surface).PreviewTouchDown += eventHandler;
			try
			{
				CanvasTouch();
			}
			finally
			{
				((UIElement)Surface).PreviewTouchDown -= eventHandler;
			}
			Check((!AppMenu.IsOpen & reached) && !((UIElement)Surface).TouchesCaptured.Any(), "触摸画布收起菜单且原次触摸仍传给画布");
			Click((Button)(object)MenuButton);
			Layout();
			Touch((FrameworkElement)((Decorator)AppMenu).Child, new Point(3.0, 3.0));
			Check(AppMenu.IsOpen, "菜单内部触摸不误收起");
			Check(((UIElement)MenuImportButton).IsVisible && ((UIElement)MenuImportButton).IsEnabled && object.Equals(((ContentControl)MenuImportButton).Content, "导入"), "左侧菜单提供可用的导入入口");
			((RangeBase)CaptureModeSlider).Value = 1.0;
			Click(TimerButton);
			Check(TimerPopup.IsOpen && !AppMenu.IsOpen, "间隔菜单自动收起旧菜单");
			Layout();
			Button cameraSettingsButton = CameraSettingsButton;
			Point val = default;
			Point val2 = ((UIElement)cameraSettingsButton).TranslatePoint(val, (UIElement)(object)CaptureCard);
			Button timerButton = TimerButton;
			val = default;
			Point val3 = ((UIElement)timerButton).TranslatePoint(val, (UIElement)(object)CaptureCard);
			Check(Math.Abs(val2.Y - val3.Y) < 1.0 && ((FrameworkElement)CameraSettingsButton).ActualWidth == ((FrameworkElement)TimerButton).ActualWidth && Math.Abs(val2.X + val3.X + ((FrameworkElement)TimerButton).ActualWidth - ((FrameworkElement)CaptureCard).ActualWidth) < 2.0, "设备与延时按钮位于拍摄卡底部且左右对称");
			Click((Button)(object)PresetButton);
			Check(PresetPopup.IsOpen && !TimerPopup.IsOpen, "预设菜单收起间隔菜单");
			Layout();
			Touch((FrameworkElement)((Decorator)PresetPopup).Child, new Point(3.0, 3.0));
			Check(PresetPopup.IsOpen, "预设内部触摸保留菜单");
			CanvasTouch();
			Check(!PresetPopup.IsOpen && LivePanel.IsOpen, "点击外部收起预设但保留拍摄操作区");
			Click(TimerButton);
			CanvasTouch();
			Check(!TimerPopup.IsOpen, "点击外部收起间隔菜单");
			DetailsPopup.IsOpen = true;
			Layout();
			Touch((FrameworkElement)((Decorator)DetailsPopup).Child, new Point(3.0, 3.0));
			Check(DetailsPopup.IsOpen, "设备面板内部触摸不误收起");
			DockFlyout detailsPopup = DetailsPopup;
			val = default;
			Point val4 = ((UIElement)detailsPopup).TranslatePoint(val, (UIElement)(object)InterfaceLayer);
			Point val5 = ((UIElement)CaptureCard).TranslatePoint(new Point(((FrameworkElement)CaptureCard).ActualWidth, ((FrameworkElement)CaptureCard).ActualHeight), (UIElement)(object)InterfaceLayer);
			bool flag = val5.Y + 6.0 + ((FrameworkElement)DetailsPopup).ActualHeight <= ((FrameworkElement)InterfaceLayer).ActualHeight - 70.0;
			MainWindow mainWindow = this;
			int value;
			if (flag ? (val4.Y >= val5.Y + 5.0) : (val4.X >= val5.X + 6.0))
			{
				val = ((UIElement)DetailsPopup).TranslatePoint(new Point(0.0, ((FrameworkElement)DetailsPopup).ActualHeight), (UIElement)(object)InterfaceLayer);
				double y = val.Y;
				Border leftToolbar = LeftToolbar;
				val = default;
				val = ((UIElement)leftToolbar).TranslatePoint(val, (UIElement)(object)InterfaceLayer);
				value = ((y < val.Y) ? 1 : 0);
			}
			else
			{
				value = 0;
			}
			Check((byte)value != 0, "设备面板优先向下展开，空间不足时从侧面展开，避开主栏");
			Check(CameraOptions.IsQuickPanel && ((UIElement)CameraOptions.Devices).IsVisible && !((UIElement)CameraOptions.Formats).IsVisible && !((UIElement)CameraOptions.Orientation).IsVisible && !((UIElement)CameraOptions.Rotation).IsVisible, "快捷设备卡只保留必要的设备选择");
			Check(((IEnumerable<Button>)new Button[4] { CameraOptions.LockButton, CameraOptions.FocusButton, CameraOptions.RotateLeftButton, CameraOptions.RotateRightButton }).All((Func<Button, bool>)((Button button) => ((UIElement)button).IsVisible && ((FrameworkElement)button).ActualHeight >= 44.0)), "锁焦、对焦与左右旋转有足够触摸区域");
			CameraOptions.SetAdjustments(new CameraAdjustment[2]
			{
				new CameraAdjustment("exposure", "曝光", -10.0, 0.0, 1.0, -5.0, -5.0, AutoSupported: true, Automatic: false),
				new CameraAdjustment("brightness", "亮度", 0.0, 100.0, 1.0, 50.0, 50.0, AutoSupported: false, Automatic: false)
			});
			Layout();
			Check(((Panel)CameraOptions.Parameters).Children.Count == 0, "快捷设备卡不展示曝光及其他参数");
			CameraOptions.SetAdjustments(_adjustments);
			CameraPanel cameraPanel = new CameraPanel();
			cameraPanel.SetAdjustments(new CameraAdjustment[1]
			{
				new CameraAdjustment("exposure", "曝光", -10.0, 0.0, 1.0, -5.0, -5.0, AutoSupported: true, Automatic: false)
			});
			CameraParameter submitted = null;
			string submittedKey = null;
			cameraPanel.ParameterChanged += (string key, CameraParameter cameraParameter) =>
			{
				submittedKey = key;
				submitted = cameraParameter;
			};
			Slider val6 = ((IEnumerable)((Panel)cameraPanel.Parameters).Children).OfType<Slider>().First();
			((RangeBase)val6).Value = -6.0;
			cameraPanel.FlushParameters();
			Check(submittedKey == "exposure" && (object)submitted != null && submitted.Value == -6.0 && !submitted.Automatic, "曝光滑杆通过原有设备参数事件提交数值");
			((ToggleButton)((IEnumerable)((Panel)((IEnumerable)((Panel)cameraPanel.Parameters).Children).OfType<DockPanel>().First()).Children).OfType<CheckBox>().First()).IsChecked = true;
			cameraPanel.FlushParameters();
			Check((object)submitted != null && submitted.Automatic && !((UIElement)val6).IsEnabled, "曝光自动模式通过原有设备参数事件提交");
			CameraPreference cameraPreference = _cameraPreference;
			CameraPanel cameraPanel2 = new CameraPanel();
			AttachCameraPanel(cameraPanel2);
			try
			{
				CameraOptions.SetTransform(cameraPreference with
				{
					Rotation = 0
				});
				Click(CameraOptions.RotateLeftButton);
				Check(CameraOptions.Angle == 270 && _cameraPreference.Rotation == 270 && cameraPanel2.Angle == 270, "向左旋转同步相机默认设置");
				Click(CameraOptions.RotateRightButton);
				Check(CameraOptions.Angle == 0 && _cameraPreference.Rotation == 0 && cameraPanel2.Angle == 0, "向右旋转可回到原方向并同步设置");
			}
			finally
			{
				_cameraPanels.Remove(cameraPanel2);
				_cameraPreference = cameraPreference;
				foreach (CameraPanel cameraPanel3 in _cameraPanels)
				{
					cameraPanel3.SetTransform(cameraPreference);
				}
				await CameraPreferences.SaveAsync(cameraPreference);
			}
			ComboBox combo = CameraOptions.Devices;
			((FrameworkElement)combo).ApplyTemplate();
			combo.IsDropDownOpen = true;
			await Dispatcher.InvokeAsync((Action)(() =>
			{
			}), (DispatcherPriority)6);
			UIElement child = ((Popup)((FrameworkTemplate)((Control)combo).Template).FindName("PART_Popup", (FrameworkElement)(object)combo)).Child;
			Check(CameraOptions.OwnsDropDownInput((DependencyObject?)(object)child), "识别独立窗口中的设备下拉框内容");
			DismissOutsideFlyouts((DependencyObject?)(object)child, Outside());
			Check(DetailsPopup.IsOpen && combo.IsDropDownOpen, "下拉列表输入不收起设备面板");
			DismissOutsideFlyouts((DependencyObject?)(object)Surface, Outside());
			Check(!DetailsPopup.IsOpen && !combo.IsDropDownOpen, "点击设备外部同时关闭下拉框和面板");
			PageDocument pageDocument = new PageDocument("弹窗检查", "flyout-probe.png", new CanvasPage(1240.0, 1754.0), _demoPage.Thumbnail);
			Pages.Add(pageDocument);
			ActivatePage(pageDocument, null);
			Click((Button)(object)PhotoProcessButton);
			Layout();
			DockFlyout photoProcessPopup = PhotoProcessPopup;
			val = default;
			val = ((UIElement)photoProcessPopup).TranslatePoint(val, (UIElement)(object)InterfaceLayer);
			double x = val.X;
			ToolButton photoProcessButton = PhotoProcessButton;
			val = default;
			val = ((UIElement)photoProcessButton).TranslatePoint(val, (UIElement)(object)InterfaceLayer);
			double x2 = val.X;
			double max = ((FrameworkElement)InterfaceLayer).ActualWidth - ((FrameworkElement)PhotoProcessPopup).ActualWidth - 8.0;
			Check(Math.Abs(x - Math.Clamp(x2, 8.0, max)) < 1.0, "画面调节固定在按钮上方并限制在窗口内");
			Surface.Zoom(4.0);
			Layout();
			MainWindow mainWindow2 = this;
			DockFlyout photoProcessPopup2 = PhotoProcessPopup;
			val = default;
			val = ((UIElement)photoProcessPopup2).TranslatePoint(val, (UIElement)(object)InterfaceLayer);
			Check(Math.Abs(val.X - x) < 1.0, "放大照片时画面调节不会横向跳动");
			pageDocument.Page.View.Pan(new PointD(-400.0, 0.0));
			Click((Button)(object)PhotoProcessButton);
			Click((Button)(object)PhotoProcessButton);
			Layout();
			MainWindow mainWindow3 = this;
			int value2;
			if (PhotoProcessPopup.IsOpen)
			{
				DockFlyout photoProcessPopup3 = PhotoProcessPopup;
				val = default;
				val = ((UIElement)photoProcessPopup3).TranslatePoint(val, (UIElement)(object)InterfaceLayer);
				value2 = ((Math.Abs(val.X - x) < 1.0) ? 1 : 0);
			}
			else
			{
				value2 = 0;
			}
			Check((byte)value2 != 0, "平移照片后再次打开画面调节仍在原位");
			Surface.Fit();
			Layout();
			Click((Button)(object)PhotoPresetButton);
			Layout();
			Check(PhotoProcessPopup.IsOpen && PresetPopup.IsOpen, "照片处理中的预设保留父面板");
			MainWindow mainWindow4 = this;
			DockFlyout presetPopup = PresetPopup;
			val = default;
			val = ((UIElement)presetPopup).TranslatePoint(val, (UIElement)(object)InterfaceLayer);
			double x3 = val.X;
			DockFlyout photoProcessPopup4 = PhotoProcessPopup;
			val = default;
			val = ((UIElement)photoProcessPopup4).TranslatePoint(val, (UIElement)(object)InterfaceLayer);
			Check(Math.Abs(x3 - val.X) < 2.0, "预设菜单和画面调节面板保持对齐");
			Touch((FrameworkElement)((Decorator)PresetPopup).Child, new Point(3.0, 3.0));
			Check(PhotoProcessPopup.IsOpen && PresetPopup.IsOpen, "子菜单内部触摸保留父子面板");
			Touch((FrameworkElement)(object)PhotoProcessStatus);
			Check(PhotoProcessPopup.IsOpen && !PresetPopup.IsOpen, "回到照片处理面板时收起子预设");
			Click((Button)(object)PhotoPresetButton);
			CanvasTouch();
			Check(!PhotoProcessPopup.IsOpen && !PresetPopup.IsOpen, "点击画布同时收起父子弹窗");
			Click((Button)(object)PhotoProcessButton);
			Click((Button)(object)MenuButton);
			Check(AppMenu.IsOpen && !PhotoProcessPopup.IsOpen, "切换底栏按钮替换照片处理窗口");
			Click((Button)(object)LeftPrevious);
			Check(!AppMenu.IsOpen && !LeftAlbumPanel.IsOpen && !AlbumPanel.IsOpen, "导航底栏按钮也收起已打开窗口");
			Click((Button)(object)MenuButton);
			OnDeactivated(EventArgs.Empty);
			Check(!AppMenu.IsOpen, "切换到其他应用时收起临时窗口");
			Pages.Remove(pageDocument);
			void Check(bool flag2, string name)
			{
				if (!flag2)
				{
					throw new InvalidOperationException(name);
				}
				passed.Add(name);
			}
			void Sample(object? sender, EventArgs args)
			{
				TimeSpan renderingTime = ((RenderingEventArgs)args).RenderingTime;
				if (frameTimes.Count != 0)
				{
					List<TimeSpan> list = frameTimes;
					if (!(list[list.Count - 1] != renderingTime))
					{
						return;
					}
				}
				frameTimes.Add(renderingTime);
			}
		}
		finally
		{
			CloseFlyouts();
			ChangeAlbumSide(0);
			((RangeBase)CaptureModeSlider).Value = mode;
			ReturnLive(this, new RoutedEventArgs());
		}
		void CanvasTouch()
		{
			Touch((FrameworkElement)(object)Surface, ((UIElement)HostLayout).TranslatePoint(Outside(), (UIElement)(object)Surface));
		}
		static void Click(Button button)
		{
			((UIElement)button).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, (object)button));
		}
		void Layout()
		{
			UpdateLayout();
			RepositionFlyouts();
			UpdateLayout();
		}
		Point Outside()
		{
			return new Point(((FrameworkElement)HostLayout).ActualWidth * 0.6, ((FrameworkElement)HostLayout).ActualHeight * 0.3);
		}
		void Touch(FrameworkElement element, Point? local = null)
		{
			Layout();
			DiagnosticTouch diagnosticTouch = new DiagnosticTouch(910, (UIElement)(object)element, PresentationSource.FromVisual((Visual)(object)element));
			diagnosticTouch.Down(local ?? new Point(Math.Max(2.0, element.ActualWidth / 2.0), Math.Max(2.0, element.ActualHeight / 2.0)));
			diagnosticTouch.Up();
		}
	}

	private void InitializeFocusStatusUi()
	{
		_camera.FocusStatusChanged += (CameraFocusStatus state) =>
		{
			if (!_closingCamera && !Dispatcher.HasShutdownStarted)
			{
				Dispatcher.BeginInvoke((DispatcherPriority)4, (Delegate)(Action)(() =>
				{
					if (!_closingCamera)
					{
						foreach (CameraPanel cameraPanel in _cameraPanels)
						{
							cameraPanel.SetFocusStatus(state);
						}
						_focusCalibrationWindow?.UpdateFocus(state);
						LogCamera(new
						{
							Focus = state
						});
					}
				}));
			}
		};
	}

	private void OpenFocusCalibration(CameraPanel panel)
	{
		if (_focusCalibrationWindow != null)
		{
			((Window)_focusCalibrationWindow).Activate();
			return;
		}
		if (_takingPhoto || _cameraBusy || !CaptureWanted || !_camera.HasFreshFrame || _connectedDevice == null || (object)_camera.Mode == null)
		{
			panel.SetInfo("请先返回可见实况，连接设备并等待画面，再开始对焦校准。", _camera.FocusSupported);
			return;
		}
		CancelTimedShutter();
		long session = _camera.Session;
		FocusCalibrationWindow focusCalibrationWindow = new FocusCalibrationWindow(_connectedDevice, _camera.Mode.Id, (panel.Device?.Name ?? "当前摄像头") + " · " + _camera.Mode.Label, _camera.FocusSupported ? new Func<Action<long>, CancellationToken, Task>(_camera.RefocusForCalibrationAsync) : null);
		((Window)focusCalibrationWindow).Owner = (Window)(((object)Window.GetWindow((DependencyObject)(object)panel)) ?? ((object)this));
		FocusCalibrationWindow window = focusCalibrationWindow;
		_focusCalibrationWindow = window;
		window.UpdateFocus(_camera.FocusStatus);
		WriteableBitmap val = _presenter?.Bitmap;
		if (val != null)
		{
			window.UpdatePreview((BitmapSource?)(object)val, PreviewRotation(((BitmapSource)val).PixelWidth, ((BitmapSource)val).PixelHeight));
		}
		DispatcherTimer val2 = new DispatcherTimer((DispatcherPriority)4)
		{
			Interval = TimeSpan.FromMilliseconds(250L)
		};
		val2.Tick += (object? _, EventArgs _) =>
		{
			if (!CaptureWanted || _camera.Session != session || !_camera.FocusStatus.Connected || (int)((Window)window).WindowState == 1)
			{
				window.InvalidateConnection();
			}
			else
			{
				window.UpdateFreshness(_camera.HasFreshFrame);
			}
		};
		val2.Start();
		try
		{
			((Window)window).ShowDialog();
		}
		finally
		{
			val2.Stop();
			_focusCalibrationWindow = null;
			foreach (CameraPanel cameraPanel in _cameraPanels)
			{
				cameraPanel.SetCalibrationSummary(_connectedDevice, _camera.Mode?.Id);
			}
			if (window.Saved)
			{
				LogCamera(new
				{
					FocusCalibration = FocusCalibrationStore.Find(_connectedDevice, _camera.Mode.Id)
				});
			}
		}
	}

	private static async Task CheckGoogleModelAsync(string root, Action<bool, string> check)
	{
		List<object> metrics = new List<object>();
		List<(string Label, InkSample[] Raw, CachedInkStroke Stroke)> pictures = new List<(string, InkSample[], CachedInkStroke)>();
		int[] array = new int[3] { 60, 120, 240 };
		Vector val;
		foreach (int hz in array)
		{
			InkSample[] raw = Enumerable.Range(0, hz * 2 + 1).Select((int num5) =>
			{
				return new InkSample(new Point(35.0 + 400.0 * (double)num5 / (double)(hz * 2), 80.0 + 1.5 * Math.Sin((double)num5 * 2.3)), new Point(35.0 + 400.0 * (double)num5 / (double)(hz * 2), 80.0 + 1.5 * Math.Sin((double)num5 * 2.3)), (double)num5 * 1000.0 / (double)hz, null);
			}).ToArray();
			using InkBuilder builder = new InkBuilder(new BrushSettings(BrushKind.Soft, Colors.RoyalBlue, 5.0), PointerSource.Touch);
			Stopwatch stopwatch = Stopwatch.StartNew();
			InkSample[] array2 = raw;
			foreach (InkSample inkSample in array2)
			{
				builder.Append(new InkSample[] { inkSample });
			}
			builder.Complete(raw[^1].TimeMs);
			CachedInkStroke stroke = builder.Finish();
			double rms = Math.Sqrt(stroke.Record.Nodes.Where((InkNode n) =>
			{
				Point position = n.Position;
				double x = position.X;
				return x > 80.0 && x < 380.0;
			}).Average((InkNode n) =>
			{
				Point position = n.Position;
				return Math.Pow(position.Y - 80.0, 2.0);
			}));
			val = stroke.Record.Nodes[^1].Position - raw[^1].Position;
			double endError = val.Length;
			metrics.Add(new
			{
				InputHz = hz,
				Inputs = raw.Length,
				Nodes = stroke.Record.Nodes.Length,
				JitterRmsPx = rms,
				EndErrorPx = endError,
				ProcessingMs = stopwatch.Elapsed.TotalMilliseconds,
				GeometryPointVisits = builder.GeometryPointVisits
			});
			await File.WriteAllTextAsync(Path.Combine(root, "google-model-progress.json"), JsonSerializer.Serialize(metrics));
			check(rms < 0.65, $"Google软笔在{hz}Hz合成触摸下将±1.5px抖动降到RMS .65px以内");
			check(MemoryExtensions.SequenceEqual<InkSample>(stroke.Record.RawSamples, raw) && stroke.Record.Samples.All((InkSample p) => !p.DevicePressure.HasValue), $"{hz}Hz原始输入完整保留，没有把模拟粗细写成真实压力");
			check(endError < 0.5, $"{hz}Hz实际Up经模型平顺追赶到落点附近（误差小于0.5px）");
			pictures.Add(($"{hz}Hz 模拟手抖：灰色输入 / 蓝色 Google 软笔", raw, stroke));
		}
		InkSample[] curve = Enumerable.Range(0, 241).Select((int num5) =>
		{
			return new InkSample(new Point(35.0 + (double)num5 * 1.6, 75.0 + 28.0 * Math.Sin((double)num5 * 0.045)), new Point(35.0 + (double)num5 * 1.6, 75.0 + 28.0 * Math.Sin((double)num5 * 0.045)), num5 * 6, null);
		}).ToArray();
		CachedInkStroke cachedInkStroke = Replay(preview: true);
		CachedInkStroke withoutPreview = Replay(preview: false);
		check(MemoryExtensions.SequenceEqual<InkNode>(cachedInkStroke.Record.Nodes, withoutPreview.Record.Nodes), "显示帧数和预测刷新不改变实际完成的笔迹");
		check(MemoryExtensions.SequenceEqual<byte>(InkPixels((Action<DrawingContext>)((Stroke)cachedInkStroke).Draw, 96), InkPixels((Action<DrawingContext>)((Stroke)InkBuilder.Restore(cachedInkStroke.Record)).Draw, 96)), "Google曲线的缓存恢复逐像素一致，不重新运行模型");
		pictures.Add(("弧线、停笔：预测不会进入最终保存的笔迹", curve, cachedInkStroke));
		InkSample[] flick = Enumerable.Range(0, 121).Select((int num5) =>
		{
			return new InkSample(new Point((double)(25 + num5 * 3), 90.0), new Point((double)(25 + num5 * 3), 90.0), num5 * 3, null);
		}).ToArray();
		using (InkBuilder builder = new InkBuilder(new BrushSettings(BrushKind.Soft, Colors.Blue, 8.0), PointerSource.Touch))
		{
			builder.Append(flick);
			List<double> radii = new List<double> { builder.LiveTipRadius };
			int[] array3 = new int[10] { 8, 16, 24, 32, 40, 48, 56, 72, 100, 160 };
			foreach (int num2 in array3)
			{
				builder.Advance(flick[^1].TimeMs + (double)num2);
				radii.Add(builder.LiveTipRadius);
			}
			await File.WriteAllTextAsync(Path.Combine(root, "idle-nib-radii.json"), JsonSerializer.Serialize(radii));
			check(radii[radii.Count - 1] > radii[0] * 2.0 && radii.Zip(radii.Skip(1), (double a, double b) => Math.Abs(b - a)).Max() < 1.1, "停笔笔锋按真实运动年龄平滑回圆，合成预测时间不会让笔尖一直保持尖锐");
		}
		double? referenceBody = null;
		List<object> physicalWidths = new List<object>();
		double[] array4 = new double[3] { 0.25, 1.0, 3.5 };
		foreach (double endError in array4)
		{
			double[] array5 = new double[3] { 1.0, 1.5, 2.0 };
			foreach (double dpi in array5)
			{
				double scale = endError * dpi;
				BrushSettings settings = new BrushSettings(BrushKind.Soft, Colors.Blue, InkMetrics.CanvasWidth(5.0, endError, dpi));
				using InkBuilder builder = new InkBuilder(settings, PointerSource.Touch, 1.0 / endError, dpi);
				InkSample[] array6 = flick.Select((InkSample p) =>
				{
					Point val2 = p.Position;
					double num5 = 300.0 + val2.X / scale;
					val2 = p.Position;
					Point position = new Point(num5, 500.0 + val2.Y / scale);
					val2 = p.ScreenPosition;
					double num6 = val2.X / dpi;
					val2 = p.ScreenPosition;
					return new InkSample(position, new Point(num6, val2.Y / dpi), p.TimeMs, null);
				}).ToArray();
				builder.Append(array6);
				CachedInkStroke cachedInkStroke2 = builder.Finish();
				double rms = cachedInkStroke2.Record.Nodes.Where((InkNode n) =>
				{
					Point position = n.Position;
					if (position.X > 300.0 + 100.0 / scale)
					{
						position = n.Position;
						return position.X < 300.0 + 200.0 / scale;
					}
					return false;
				}).Average((InkNode n) => n.Radius) * 2.0 * scale;
				val = cachedInkStroke2.Record.Nodes[^1].Position - array6[^1].Position;
				double error = val.Length * scale;
				referenceBody.GetValueOrDefault();
				if (!referenceBody.HasValue)
				{
					referenceBody = rms;
				}
				physicalWidths.Add(new
				{
					Zoom = endError,
					Dpi = dpi,
					PhysicalBodyWidthPx = rms,
					EndErrorPx = error
				});
				await File.WriteAllTextAsync(Path.Combine(root, "google-physical-widths.json"), JsonSerializer.Serialize(physicalWidths));
				check(rms > 3.99 && rms < 4.4 && Math.Abs(rms - referenceBody.Value) < 0.03 && error < 0.5, $"Google软笔在画布{endError}倍/DPI{dpi}倍保持所选物理像素基准和页面坐标");
			}
		}
		using (InkBuilder inkBuilder = new InkBuilder(new BrushSettings(BrushKind.Soft, Colors.Blue, 5.0), PointerSource.Touch))
		{
			Point[] source = Enumerable.Range(0, 61).Select((Func<int, Point>)((int num5) =>
			{
				return new Point((double)(40 + num5 * 2), 60.0);
			})).Concat(Enumerable.Range(1, 61).Select((Func<int, Point>)((int num5) =>
			{
				return new Point(160.0, (double)(60 + num5 * 2));
			})))
				.ToArray();
			inkBuilder.Append(source.Select((Point p, int num5) =>
			{
				return new InkSample(p, p, num5 * 8, null);
			}).ToArray());
			CachedInkStroke cachedInkStroke3 = inkBuilder.Finish();
			check(cachedInkStroke3.Record.Nodes.Min((InkNode n) =>
			{
				Vector val2 = n.Position - new Point(160.0, 60.0);
				return val2.Length;
			}) < 6.0 && cachedInkStroke3.Record.Nodes.All((InkNode n) =>
			{
				Point position = n.Position;
				double x = position.X;
				return x >= 39.0 && x <= 163.0;
			}), "直角书写只做有限圆顺，保持转折位置且不出现明显回勾过冲");
		}
		for (int num4 = 0; num4 < 100; num4++)
		{
			using InkBuilder inkBuilder2 = new InkBuilder(new BrushSettings(BrushKind.Soft, Colors.Blue, 8.0), PointerSource.Touch);
			inkBuilder2.Append(curve.AsSpan(0, 8));
		}
		check(GoogleInkModel.LiveModels() == 0, "连续取消100次、完成和恢复笔迹后，原生模型句柄全部释放");
		using (InkBuilder inkBuilder3 = new InkBuilder(new BrushSettings(BrushKind.Soft, Colors.Blue, 8.0), PointerSource.Mouse))
		{
			inkBuilder3.Append(curve.AsSpan(0, 20));
			Stopwatch stopwatch2 = Stopwatch.StartNew();
			inkBuilder3.Complete(3600000.0);
			CachedInkStroke cachedInkStroke4 = inkBuilder3.Finish();
			check(stopwatch2.ElapsedMilliseconds < 150 && cachedInkStroke4.Record.Nodes.Length < 300, "一小时暂停后抬笔的补算有界，不阻塞输入线程");
		}
		AnnotationDocument annotationDocument = new AnnotationDocument();
		annotationDocument.Add(withoutPreview);
		annotationDocument.BeginErase();
		annotationDocument.Erase(new Point(240.0, 0.0), new Point(240.0, 180.0), 10.0);
		annotationDocument.EndErase(commit: true);
		check(((Collection<Stroke>)(object)annotationDocument.Strokes).Count == 2 && ((IEnumerable)annotationDocument.Strokes).Cast<CachedInkStroke>().All((CachedInkStroke s) => s.Record.Algorithm == 3), "重采样后的软笔仍按显示轮廓局部擦除，片段保留算法版本");
		annotationDocument.Undo();
		check((object)((Collection<Stroke>)(object)annotationDocument.Strokes)[0] == withoutPreview, "Google软笔擦除一次撤销恢复原笔");
		string persistenceRoot = Path.Combine(root, "google-sidecar");
		Directory.CreateDirectory(persistenceRoot);
		string photo = Path.Combine(persistenceRoot, "fixture.bin");
		await File.WriteAllBytesAsync(photo, new byte[3] { 1, 2, 3 });
		AnnotationStore store = new AnnotationStore();
		CanvasPage page = new CanvasPage(1000.0, 1000.0);
		(await store.OpenAsync(persistenceRoot, photo, page)).Add(withoutPreview);
		await store.FlushAsync();
		AnnotationStore reader = new AnnotationStore();
		AnnotationDocument annotationDocument2 = await reader.OpenAsync(persistenceRoot, photo, page);
		check(((Collection<Stroke>)(object)annotationDocument2.Strokes).Count == 1 && MemoryExtensions.SequenceEqual<InkSample>(((CachedInkStroke)(object)((Collection<Stroke>)(object)annotationDocument2.Strokes)[0]).Record.RawSamples, curve) && MemoryExtensions.SequenceEqual<byte>(InkPixels((Action<DrawingContext>)((Collection<Stroke>)(object)annotationDocument2.Strokes)[0].Draw, 96), InkPixels((Action<DrawingContext>)((Stroke)withoutPreview).Draw, 96)), "格式3侧车重开后原始输入和最终软笔形状均保留");
		await reader.FlushAsync();
		await File.WriteAllTextAsync(Path.Combine(root, "google-model-metrics.json"), JsonSerializer.Serialize(new
		{
			Metrics = metrics,
			LiveNativeModels = GoogleInkModel.LiveModels(),
			ModelRevision = "2cd45e8683025c28fa2efcf672ad46607e8af869",
			Scope = "开发机合成轨迹；不代表学校实体触屏验证"
		}, new JsonSerializerOptions
		{
			WriteIndented = true
		}));
		RenderGoogleInkReview(Path.Combine(root, "google-ink-review.png"), pictures);
		CachedInkStroke Replay(bool preview)
		{
			using InkBuilder inkBuilder4 = new InkBuilder(new BrushSettings(BrushKind.Soft, Colors.MediumPurple, 8.0), PointerSource.Mouse);
			InkSample[] array7 = curve;
			foreach (InkSample inkSample2 in array7)
			{
				inkBuilder4.Append(new InkSample[] { inkSample2 });
			}
			long modeledOutputCount = inkBuilder4.ModeledOutputCount;
			if (preview)
			{
				inkBuilder4.Advance(curve[^1].TimeMs + 12.0);
				inkBuilder4.Advance(curve[^1].TimeMs + 40.0);
				inkBuilder4.Advance(curve[^1].TimeMs + 90.0);
				check(inkBuilder4.ModeledOutputCount == modeledOutputCount, "静止追赶和预测只更新显示，没有增加正式模型输出");
			}
			inkBuilder4.Complete(curve[^1].TimeMs + 100.0);
			return inkBuilder4.Finish();
		}
	}

	private static void RenderGoogleInkReview(string path, List<(string Label, InkSample[] Raw, CachedInkStroke Stroke)> rows)
	{
		DrawingVisual val = new DrawingVisual();
		DrawingContext dc = val.RenderOpen();
		try
		{
			dc.DrawRectangle((Brush)(object)Brushes.White, (Pen)null, new Rect(0.0, 0.0, 900.0, 760.0));
			Text("望舒展台 · Google 墨迹模型合成对照", 28.0, 20.0, 22.0);
			for (int i = 0; i < rows.Count; i++)
			{
				(string, InkSample[], CachedInkStroke) tuple = rows[i];
				int num = 65 + i * 165;
				Text(tuple.Item1, 28.0, num, 15.0);
				dc.PushTransform((Transform)new TranslateTransform(0.0, (double)(num - 10)));
				for (int j = 1; j < tuple.Item2.Length; j++)
				{
					dc.DrawLine(new Pen((Brush)(object)Brushes.LightGray, 1.0), tuple.Item2[j - 1].Position, tuple.Item2[j].Position);
				}
				dc.PushTransform((Transform)new TranslateTransform(0.0, 35.0));
				((Stroke)tuple.Item3).Draw(dc);
				dc.Pop();
				dc.Pop();
			}
		}
		finally
		{
			if (dc != null)
			{
				((IDisposable)dc).Dispose();
			}
		}
		RenderTargetBitmap val2 = new RenderTargetBitmap(900, 760, 96.0, 96.0, PixelFormats.Pbgra32);
		val2.Render((Visual)(object)val);
		PngBitmapEncoder val3 = new PngBitmapEncoder();
		((BitmapEncoder)val3).Frames.Add(BitmapFrame.Create((BitmapSource)(object)val2));
		using (FileStream fileStream = File.Create(path))
		{
			((BitmapEncoder)val3).Save((Stream)fileStream);
		}
		void Text(string s, double x, double y, double size)
		{
			dc.DrawText(new FormattedText(s, CultureInfo.GetCultureInfo("zh-CN"), (FlowDirection)0, new Typeface("Microsoft YaHei UI"), size, (Brush)(object)Brushes.DarkSlateGray, 1.0), new Point(x, y));
		}
	}

	private static async Task CheckInkResponseAsync(string root, Action<bool, string> check)
	{
		List<object> widths = new List<object>();
		double[] array = new double[3] { 0.25, 1.0, 3.5 };
		foreach (double num in array)
		{
			double[] array2 = new double[3] { 1.0, 1.5, 2.0 };
			foreach (double num2 in array2)
			{
				double scale = num * num2;
				InkBuilder inkBuilder = new InkBuilder(new BrushSettings(BrushKind.Hard, Colors.Black, InkMetrics.CanvasWidth(8.0, num, num2)), PointerSource.Mouse, 1.0 / num, num2);
				Span<InkSample> buffer = stackalloc InkSample[2];
				buffer[0] = new InkSample(new Point(20.0 / scale, 70.5 / scale), new Point(20.0 / num2, 70.5 / num2), 0.0, null);
				buffer[1] = new InkSample(new Point(220.0 / scale, 70.5 / scale), new Point(220.0 / num2, 70.5 / num2), 100.0, null);
				inkBuilder.Append(buffer);
				CachedInkStroke stroke = inkBuilder.Finish();
				byte[] pixels = InkPixels((DrawingContext dc) =>
				{
					dc.PushTransform((Transform)new ScaleTransform(scale, scale));
					((Stroke)stroke).Draw(dc);
					dc.Pop();
				}, 96);
				int rasterRowsIncludingAntialiasing = Enumerable.Range(0, 180).Count((int y) => pixels[(y * 600 + 120) * 4 + 3] > 127);
				double num3 = Enumerable.Range(0, 180).Sum((int y) => (double)(int)pixels[(y * 600 + 120) * 4 + 3] / 255.0);
				check(Math.Abs(num3 - 8.0) < 0.12, $"8px 硬笔在画布 {num} 倍、DPI {num2} 倍时覆盖8物理像素（含抗锯齿边缘）");
				widths.Add(new
				{
					Zoom = num,
					DpiScale = num2,
					EquivalentCoveragePx = num3,
					RasterRowsIncludingAntialiasing = rasterRowsIncludingAntialiasing
				});
			}
		}
		InkSample[] noisy = Enumerable.Range(0, 201).Select((int num7) =>
		{
			return new InkSample(new Point((double)(30 + num7 * 2), (double)(100 + ((num7 % 2 == 0) ? 2 : (-2)))), new Point((double)(30 + num7 * 2), (double)(100 + ((num7 % 2 == 0) ? 2 : (-2)))), num7 * 8, null);
		}).ToArray();
		InkBuilder inkBuilder2 = new InkBuilder(new BrushSettings(BrushKind.Hard, Colors.RoyalBlue, 8.0), PointerSource.Touch);
		InkSample[] array3 = noisy;
		foreach (InkSample inkSample in array3)
		{
			inkBuilder2.Append(new InkSample[] { inkSample });
		}
		CachedInkStroke smooth = inkBuilder2.Finish();
		double rms = Math.Sqrt(smooth.Record.Nodes.Skip(20).Take(160).Average((InkNode n) =>
		{
			Point position = n.Position;
			return Math.Pow(position.Y - 100.0, 2.0);
		}));
		check(rms < 1.0, "无压触摸的±2px模拟抖动被压到RMS 1px以内，且末端保持实际落点");
		check(smooth.Record.Nodes[^1].Position == noisy[^1].Position, "平滑没有移动最终落点或向轨迹外预测");
		InkSample[] array4 = Enumerable.Range(0, 201).Select((int num7) =>
		{
			return new InkSample(new Point((double)(30 + num7 * 2), 90.0), new Point((double)(30 + num7 * 2), 90.0), num7 * 2, null);
		}).ToArray();
		InkBuilder movingBuilder = new InkBuilder(new BrushSettings(BrushKind.Soft, Colors.RoyalBlue, 8.0), PointerSource.Touch);
		array3 = array4;
		foreach (InkSample inkSample2 in array3)
		{
			movingBuilder.Append(new InkSample[] { inkSample2 });
		}
		check(movingBuilder.UsesGoogleModel, "软笔实际调用Google C++ Ink Stroke Modeler，没有降级到旧滤波器");
		movingBuilder.Complete(array4[^1].TimeMs);
		byte[] array5 = InkPixels((DrawingContext dc) =>
		{
			dc.DrawDrawing((Drawing)(object)movingBuilder.Drawing);
		}, 96);
		CachedInkStroke moving = movingBuilder.Finish();
		double body = moving.Record.Nodes.Skip(40).Take(80).Average((InkNode n) => n.Radius);
		double num4 = body * 2.0;
		check(num4 > 6.3 && num4 <= 8.01 && moving.Record.Nodes[^1].Radius < body * 0.5, "软笔主体保持接近所选粗细，快速收笔只在末尾形成笔锋");
		check(MemoryExtensions.SequenceEqual<byte>(array5, InkPixels((Action<DrawingContext>)((Stroke)moving).Draw, 96)), "实际Up完成的实时尾部与提交后的墨迹逐像素一致");
		check(MemoryExtensions.SequenceEqual<byte>(InkPixels((Action<DrawingContext>)((Stroke)moving).Draw, 96), InkPixels((Action<DrawingContext>)((Stroke)InkBuilder.Restore(moving.Record)).Draw, 96)), "带笔锋的短尾缓存可以逐像素重建");
		InkBuilder inkBuilder3 = new InkBuilder(new BrushSettings(BrushKind.Soft, Colors.RoyalBlue, 8.0), PointerSource.Touch);
		inkBuilder3.Append(array4);
		inkBuilder3.Advance(array4[^1].TimeMs + 250.0);
		CachedInkStroke stopped = inkBuilder3.Finish();
		check(stopped.Record.Nodes[^1].Radius > moving.Record.Nodes[^1].Radius * 2.0, "停笔后笔尖连续回到正常宽度，不把停顿误作尖锐甩笔");
		InkBuilder inkBuilder4 = new InkBuilder(new BrushSettings(BrushKind.Soft, Colors.Red, 8.0), PointerSource.Mouse);
		InlineArray2<InkSample> buffer2 = default;
		_003CPrivateImplementationDetails_003E.InlineArrayElementRef<InlineArray2<InkSample>, InkSample>(ref buffer2, 0) = new InkSample(new Point(20.0, 80.0), new Point(20.0, 80.0), 0.0, null);
		_003CPrivateImplementationDetails_003E.InlineArrayElementRef<InlineArray2<InkSample>, InkSample>(ref buffer2, 1) = new InkSample(new Point(520.0, 80.0), new Point(520.0, 80.0), 250.0, null);
		inkBuilder4.Append(_003CPrivateImplementationDetails_003E.InlineArrayAsReadOnlySpan<InlineArray2<InkSample>, InkSample>(in buffer2, 2));
		CachedInkStroke sparse = inkBuilder4.Finish();
		string path = Path.Combine(root, "sparse-metrics.json");
		int nodes = sparse.Record.Nodes.Length;
		int? raw = sparse.Record.RawSamples?.Length;
		Vector val = sparse.Record.Nodes[^1].Position - new Point(520.0, 80.0);
		await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new
		{
			Nodes = nodes,
			Raw = raw,
			EndError = val.Length,
			MinBodyRadius = (from n in sparse.Record.Nodes.Where((InkNode n) =>
				{
					Point position = n.Position;
					double x = position.X;
					return x > 100.0 && x < 350.0;
				})
				select n.Radius).DefaultIfEmpty().Min()
		}));
		int arg;
		if (sparse.Record.Nodes.Length > 50)
		{
			array3 = sparse.Record.RawSamples;
			if (array3 != null && array3.Length == 2)
			{
				val = sparse.Record.Nodes[^1].Position - new Point(520.0, 80.0);
				if (val.Length < 0.1)
				{
					arg = (sparse.Record.Nodes.Where((InkNode n) =>
					{
						Point position = n.Position;
						double x = position.X;
						return x > 100.0 && x < 350.0;
					}).All((InkNode n) => n.Radius > 3.0) ? 1 : 0);
					goto IL_0a79;
				}
			}
		}
		arg = 0;
		goto IL_0a79;
		IL_0a79:
		check((byte)arg != 0, "稀疏鼠标输入由真实模型重采样，收锋不把整条长线变成锥形");
		await CheckGoogleModelAsync(root, check);
		List<(double Time, double Diameter)> trace = EraserTrace(8, 16);
		List<(double Time, double Diameter)> other = EraserTrace(16, 8);
		SpeedEraserDynamics speedEraserDynamics = new SpeedEraserDynamics();
		speedEraserDynamics.Reset(new Point(800.0, 600.0), 0.0);
		double num5 = 0.0;
		for (int num6 = 8; num6 <= 1600; num6 += 8)
		{
			speedEraserDynamics.Observe(new Point(800.0 + 2.0 * Math.Sin(num6), 600.0 + 2.0 * Math.Cos(num6)), num6);
			num5 = Math.Max(num5, speedEraserDynamics.Advance(num6) * 2.0);
		}
		check(num5 < 55.0, "原地±2DIP触点抖动不会让橡皮明显变大");
		speedEraserDynamics.Reset(new Point(100.0, 100.0), 2000.0);
		speedEraserDynamics.Observe(new Point(101.0, 100.0), 2008.0);
		check(speedEraserDynamics.Advance(2016.0) * 2.0 < 50.0, "橡皮跨位置重新落下会清空上一次速度和平滑状态");
		double large = trace.First(((double Time, double Diameter) p) => p.Time >= 1150.0).Diameter;
		double maxStep = trace.Zip(trace.Skip(1), ((double Time, double Diameter) a, (double Time, double Diameter) b) => Math.Abs(b.Diameter - a.Diameter)).Max();
		await File.WriteAllTextAsync(Path.Combine(root, "eraser-trace.json"), JsonSerializer.Serialize(new
		{
			LargeDiameter = large,
			MaxStep = maxStep,
			DiameterAt1240 = trace.First(((double Time, double Diameter) p) => p.Time >= 1240.0).Diameter,
			IdleDiameter = trace[trace.Count - 1].Diameter,
			Points = trace.Select(((double Time, double Diameter) p) => new { p.Time, p.Diameter })
		}));
		check(large > 280.0, "笔速橡皮快擦可扩大到约320 DIP，明显超过旧版92 DIP上限");
		check(maxStep < 20.0 && trace.First(((double Time, double Diameter) p) => p.Time >= 1240.0).Diameter > large * 0.9, "橡皮直径按帧连续变化，短暂停顿不突然缩小");
		check(trace[trace.Count - 1].Diameter < 50.0, "没有新输入时橡皮仍会平滑缩回小尺寸");
		check(Math.Abs(large - other.First(((double Time, double Diameter) p) => p.Time >= 1150.0).Diameter) < 8.0, "不同输入/显示频率下橡皮稳态尺寸接近");
		SpeedEraserDynamics speedEraserDynamics2 = new SpeedEraserDynamics();
		speedEraserDynamics2.Reset(default, 0.0);
		Stopwatch stopwatch = Stopwatch.StartNew();
		speedEraserDynamics2.Advance(3600000.0);
		check(stopwatch.ElapsedMilliseconds < 100 && Math.Abs(speedEraserDynamics2.Radius - 24.0) < 1E-09, "长时间停笔后不会在输入线程补算整段等待时间");
		string legacyRoot = Path.Combine(root, "legacy");
		Directory.CreateDirectory(legacyRoot);
		string source = Path.Combine(legacyRoot, "fixture.bin");
		await File.WriteAllBytesAsync(source, new byte[3] { 1, 2, 3 });
		FileInfo fileInfo = new FileInfo(source);
		CanvasPage page = new CanvasPage(1000.0, 1000.0);
		string text = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("FIXTURE.BIN")));
		string sidecar = Path.Combine(legacyRoot, ".annotations", text + ".json");
		Directory.CreateDirectory(Path.GetDirectoryName(sidecar));
		double[][] points = (from num7 in Enumerable.Range(0, 30)
			select new double[8]
			{
				30 + num7 * 3,
				80.0,
				30 + num7 * 3,
				80.0,
				num7 * 8,
				-1.0,
				4.0,
				0.5
			}).ToArray();
		await File.WriteAllTextAsync(sidecar, JsonSerializer.Serialize(new
		{
			Format = 1,
			Algorithm = 1,
			Stamp = fileInfo.Length + ":" + fileInfo.LastWriteTimeUtc.Ticks,
			Width = page.Width,
			Height = page.Height,
			PixelWidth = page.PixelWidth,
			PixelHeight = page.PixelHeight,
			Strokes = new[]
			{
				new
				{
					Kind = 2,
					Color = "#FF2D67D8",
					Width = 8,
					Source = 1,
					Points = points
				}
			}
		}));
		byte[] beforeHash = SHA256.HashData(await File.ReadAllBytesAsync(sidecar));
		AnnotationStore store = new AnnotationStore();
		AnnotationDocument annotationDocument = await store.OpenAsync(legacyRoot, source, page);
		check(((Collection<Stroke>)(object)annotationDocument.Strokes).Count == 1 && ((CachedInkStroke)(object)((Collection<Stroke>)(object)annotationDocument.Strokes)[0]).Record.Algorithm == 1, "旧版8列侧车按旧笔迹版本读取，不重新平滑或收锋");
		await store.FlushAsync();
		byte[] array6 = SHA256.HashData(await File.ReadAllBytesAsync(sidecar));
		check(MemoryExtensions.SequenceEqual<byte>(beforeHash, array6), "仅打开旧批注不会改写旧侧车");
		RenderResponseComparison(Path.Combine(root, "ink-response-comparison.png"), noisy, smooth, moving, stopped, trace);
		await File.WriteAllTextAsync(Path.Combine(root, "response-metrics.json"), JsonSerializer.Serialize(new
		{
			Widths = widths,
			FilteredJitterRmsPx = rms,
			MovingTipRadius = moving.Record.Nodes[^1].Radius,
			BodyRadius = body,
			EraserMaxDiameterDip = large,
			EraserMaxStepDipAt16ms = maxStep,
			EraserIdleDiameterDip = trace[trace.Count - 1].Diameter
		}, new JsonSerializerOptions
		{
			WriteIndented = true
		}));
		static List<(double Time, double Diameter)> EraserTrace(int inputInterval, int frameInterval)
		{
			SpeedEraserDynamics speedEraserDynamics3 = new SpeedEraserDynamics();
			speedEraserDynamics3.Reset(default, 0.0);
			List<(double, double)> list = new List<(double, double)>();
			for (int k = 1; k <= 2400; k++)
			{
				if (k <= 1200 && k % inputInterval == 0)
				{
					speedEraserDynamics3.Observe(new Point((double)k * 2.2, 0.0), k);
				}
				if (k % frameInterval == 0)
				{
					list.Add((k, speedEraserDynamics3.Advance(k) * 2.0));
				}
			}
			return list;
		}
	}

	private static void RenderResponseComparison(string path, InkSample[] raw, CachedInkStroke smooth, CachedInkStroke moving, CachedInkStroke stopped, List<(double Time, double Diameter)> trace)
	{
		DrawingVisual val = new DrawingVisual();
		DrawingContext dc = val.RenderOpen();
		try
		{
			dc.DrawRectangle((Brush)(object)Brushes.White, (Pen)null, new Rect(0.0, 0.0, 900.0, 650.0));
			Text("批注响应调整 · 合成轨迹对照", 28.0, 22.0, 22.0);
			Text("灰色：输入轨迹\u3000蓝色：平滑后的硬笔", 28.0, 66.0);
			for (int i = 1; i < raw.Length; i++)
			{
				dc.DrawLine(new Pen((Brush)(object)Brushes.LightGray, 1.0), raw[i - 1].Position, raw[i].Position);
			}
			dc.PushTransform((Transform)new TranslateTransform(0.0, 35.0));
			((Stroke)smooth).Draw(dc);
			dc.Pop();
			Text("Google 模型软笔：快速抬笔（时间窗口笔锋）", 28.0, 182.0);
			dc.PushTransform((Transform)new TranslateTransform(0.0, 130.0));
			((Stroke)moving).Draw(dc);
			dc.Pop();
			Text("软笔：停顿后抬笔（自然圆收）", 28.0, 260.0);
			dc.PushTransform((Transform)new TranslateTransform(0.0, 210.0));
			((Stroke)stopped).Draw(dc);
			dc.Pop();
			Text("橡皮直径：快速扫擦 1.2 秒，再停住；灰线为旧版上限", 28.0, 352.0);
			dc.DrawLine(new Pen((Brush)(object)Brushes.LightGray, 1.0), new Point(35.0, 544.0), new Point(850.0, 544.0));
			for (int j = 1; j < trace.Count; j++)
			{
				dc.DrawLine(new Pen((Brush)(object)Brushes.RoyalBlue, 2.0), new Point(35.0 + trace[j - 1].Time / 3.0, 590.0 - trace[j - 1].Diameter * 0.5), new Point(35.0 + trace[j].Time / 3.0, 590.0 - trace[j].Diameter * 0.5));
			}
			Text("0 s", 30.0, 600.0, 12.0);
			Text("1.2 s 停止移动", 410.0, 600.0, 12.0);
			Text("2.4 s", 805.0, 600.0, 12.0);
		}
		finally
		{
			if (dc != null)
			{
				((IDisposable)dc).Dispose();
			}
		}
		RenderTargetBitmap val2 = new RenderTargetBitmap(900, 650, 96.0, 96.0, PixelFormats.Pbgra32);
		val2.Render((Visual)(object)val);
		PngBitmapEncoder val3 = new PngBitmapEncoder();
		((BitmapEncoder)val3).Frames.Add(BitmapFrame.Create((BitmapSource)(object)val2));
		using (FileStream fileStream = File.Create(path))
		{
			((BitmapEncoder)val3).Save((Stream)fileStream);
		}
		void Text(string text, double x, double y, double size = 15.0)
		{
			dc.DrawText(new FormattedText(text, CultureInfo.GetCultureInfo("zh-CN"), (FlowDirection)0, new Typeface("Microsoft YaHei UI"), size, (Brush)(object)Brushes.DarkSlateGray, 1.0), new Point(x, y));
		}
	}

	private void InitializePanelLayout()
	{
		foreach (DockFlyout flyout in ((IEnumerable)((Panel)OverlayLayer).Children).OfType<DockFlyout>())
		{
			if (flyout == LivePanel)
			{
				continue;
			}
			flyout.Opened += (object? _, EventArgs _) =>
			{
				if (MemoryExtensions.Contains<DockFlyout>((ReadOnlySpan<DockFlyout>)Flyouts, flyout, (IEqualityComparer<DockFlyout>)null))
				{
					DockFlyout[] flyouts = Flyouts;
					foreach (DockFlyout dockFlyout in flyouts)
					{
						if (!SameFlyoutBranch(dockFlyout, flyout))
						{
							dockFlyout.IsOpen = false;
						}
					}
				}
				RefreshPanelLayout();
			};
			flyout.Closed += (object? _, EventArgs _) =>
			{
				if (flyout == PhotoProcessPopup && (object)PresetPopup.PlacementTarget == PhotoProcessPopup)
				{
					PresetPopup.IsOpen = false;
				}
				if (flyout == DetailsPopup)
				{
					CameraOptions.CloseDropDowns();
				}
				if (flyout == LeftAlbumPanel || flyout == AlbumPanel)
				{
					Album.EndMulti();
				}
				RefreshPanelLayout();
			};
		}
		InitializeFlyoutInput();
		((FrameworkElement)InterfaceLayer).SizeChanged += (object _, SizeChangedEventArgs _) =>
		{
			QueuePanelPosition();
		};
		Loaded += (object _, RoutedEventArgs _) =>
		{
			QueuePanelPosition();
		};
		RefreshPanelLayout();
	}

	private void QueuePanelPosition()
	{
		if (!_layoutQueued)
		{
			_layoutQueued = true;
			Dispatcher.BeginInvoke((DispatcherPriority)6, (Delegate)(Action)(() =>
			{
				_layoutQueued = false;
				RepositionFlyouts();
			}));
		}
	}

	internal void RepositionFlyouts()
	{
		foreach (DockFlyout item in ((IEnumerable)((Panel)OverlayLayer).Children).OfType<DockFlyout>())
		{
			item.Reposition();
		}
		if (PresetPopup.IsOpen)
		{
			PresetPopup.Reposition();
		}
	}

	private void RefreshPanelLayout()
	{
		if (CaptureCard == null)
		{
			return;
		}
		bool flag = !_photoMode && !LeftAlbumPanel.IsOpen && !_compareActive;
		LivePanel.IsOpen = flag;
		if (!flag)
		{
			DetailsPopup.IsOpen = false;
			TimerPopup.IsOpen = false;
			if ((object)PresetPopup.PlacementTarget == CaptureCard)
			{
				PresetPopup.IsOpen = false;
			}
		}
		PageNumberButton.IsActive = LeftAlbumPanel.IsOpen;
		RightPageNumberButton.IsActive = AlbumPanel.IsOpen;
		MenuButton.IsActive = AppMenu.IsOpen;
		if (DetailsPopup.IsOpen)
		{
			((FrameworkElement)CameraSettingsButton).SetResourceReference(Control.BackgroundProperty, (object)"ActiveBackground");
		}
		else
		{
			((DependencyObject)CameraSettingsButton).ClearValue(Control.BackgroundProperty);
		}
		PhotoProcessButton.IsActive = PhotoProcessPopup.IsOpen;
		ToolButton presetButton = PresetButton;
		bool isActive = (PhotoPresetButton.IsActive = PresetPopup.IsOpen);
		presetButton.IsActive = isActive;
		if (TimerPopup.IsOpen)
		{
			((FrameworkElement)TimerButton).SetResourceReference(Control.BackgroundProperty, (object)"ActiveBackground");
		}
		else
		{
			((DependencyObject)TimerButton).ClearValue(Control.BackgroundProperty);
		}
	}

	private void CloseFlyouts()
	{
		DockFlyout[] flyouts = Flyouts;
		for (int i = 0; i < flyouts.Length; i++)
		{
			flyouts[i].IsOpen = false;
		}
	}

	private void CloseTopFlyout()
	{
		DockFlyout dockFlyout = Flyouts.Where((DockFlyout p) => p.IsOpen).MaxBy((Func<DockFlyout, int>)Panel.GetZIndex);
		if (dockFlyout != null)
		{
			dockFlyout.IsOpen = false;
		}
	}

	private void ToggleFlyout(DockFlyout flyout)
	{
		if (flyout == AppMenu || flyout == DetailsPopup || flyout == PhotoProcessPopup)
		{
			CloseDockPanelsExcept(flyout);
		}
		flyout.IsOpen = !flyout.IsOpen;
	}

	private void RefreshInteraction()
	{
		if (PhotoProcessButton != null)
		{
			bool flag = !Album.IsMulti && !Album.IsBusy && !_compareActive;
			int num = ((_activePage == null) ? (-1) : Pages.IndexOf(_activePage));
			ToolButton leftNext = LeftNext;
			bool isEnabled = (((UIElement)RightNext).IsEnabled = flag && num >= 0 && num < Pages.Count - 1);
			((UIElement)leftNext).IsEnabled = isEnabled;
			ToolButton leftPrevious = LeftPrevious;
			isEnabled = (((UIElement)RightPrevious).IsEnabled = flag && num > 0);
			((UIElement)leftPrevious).IsEnabled = isEnabled;
			ToolButton leftEnter = LeftEnter;
			isEnabled = (((UIElement)RightEnter).IsEnabled = flag && _captureRound.Count > 0);
			((UIElement)leftEnter).IsEnabled = isEnabled;
			ToolButton importButton = ImportButton;
			isEnabled = (((UIElement)MenuImportButton).IsEnabled = flag);
			((UIElement)importButton).IsEnabled = isEnabled;
			((UIElement)PhotoProcessButton).IsEnabled = flag && _activePage?.SourcePath != null;
			if (!flag)
			{
				CancelTimedShutter();
			}
			RefreshPhotoProcessingStatus();
			UpdateShutter();
			RefreshAnnotationButtons();
		}
	}

	internal void PrepareDemoForReview()
	{
		ShowDemo(this, new RoutedEventArgs());
	}

	internal void PrepareShutterForReview()
	{
		ReturnLive(this, new RoutedEventArgs());
		((UIElement)ShutterButton).IsEnabled = true;
	}

	internal void PreparePresetLayoutForReview(int width, int height)
	{
		PrepareShutterForReview();
		FrameworkElement val = (FrameworkElement)Content;
		((UIElement)val).Measure(new Size((double)width, (double)height));
		((UIElement)val).Arrange(new Rect(0.0, 0.0, (double)width, (double)height));
		((UIElement)val).UpdateLayout();
		Border captureCard = CaptureCard;
		Point val2 = default;
		val2 = ((UIElement)captureCard).TranslatePoint(val2, (UIElement)(object)InterfaceLayer);
		double y = val2.Y;
		((FrameworkElement)PresetChoicesScroll).MaxHeight = Math.Clamp(y - 66.0, 48.0, 208.0);
		PresetPopup.IsOpen = true;
		RepositionFlyouts();
	}

	internal void PrepareMixedAlbumForReview()
	{
		ReturnLive(this, new RoutedEventArgs());
		Pages.Clear();
		ChangeAlbumSide(1);
		for (int i = 0; i < 14; i++)
		{
			bool flag = i % 4 == 0;
			int num = (flag ? 240 : 320);
			int num2 = (flag ? 320 : 180);
			DrawingGroup val = new DrawingGroup();
			DrawingContext val2 = val.Open();
			try
			{
				val2.DrawRectangle((Brush)(object)Brushes.White, (Pen)null, new Rect(0.0, 0.0, (double)num, (double)num2));
				Pen val3 = new Pen((Brush)(object)Brushes.SlateGray, 2.0);
				for (int j = 0; j < 5; j++)
				{
					val2.DrawLine(val3, new Point(24.0, (double)(32 + j * 22)), new Point((double)(num - 24), (double)(32 + j * 22)));
				}
			}
			finally
			{
				((IDisposable)val2)?.Dispose();
			}
			((Freezable)val).Freeze();
			DrawingImage val4 = new DrawingImage((Drawing)(object)val);
			((Freezable)val4).Freeze();
			Pages.Add(new PageDocument($"{i + 1:00} · {(flag ? "竖版讲义" : "横版题目")}", null, new CanvasPage(num, num2), (ImageSource)(object)val4));
		}
	}

	internal void PrepareDockedToolForReview(bool camera)
	{
		ReturnLive(this, new RoutedEventArgs());
		ChangeAlbumSide(0);
		if (camera)
		{
			CameraDevice cameraDevice = new CameraDevice("review-device", "USB2.0 高清展台摄像头");
			CameraOptions.SetDevices(new CameraDevice[1] { cameraDevice }, cameraDevice.Id);
			CameraOptions.SetInfo(cameraDevice.Name + "\n1280 × 720 · 30 fps", focusSupported: true);
			CameraOptions.SetAdjustments(new CameraAdjustment[1]
			{
				new CameraAdjustment("exposure", "曝光", -10.0, 0.0, 1.0, -5.0, -5.0, AutoSupported: true, Automatic: false)
			});
		}
		(camera ? DetailsPopup : AppMenu).IsOpen = true;
	}

	internal void PrepareCurrentAlbumForReview()
	{
		PrepareMixedAlbumForReview();
		Pages.Insert(0, _demoPage);
		ActivatePage(_demoPage, null);
		ChangeAlbumSide(1);
	}

	internal void FitCurrentAlbumForReview()
	{
		Surface.Fit();
	}

	internal void PrepareBalancedDockForReview(bool multi)
	{
		PrepareMixedAlbumForReview();
		ChangeAlbumSide(2);
		_captureRound.Add(Pages[0]);
		RefreshInteraction();
		Surface.ShowPage(_demoPage.Page, null);
		((UIElement)ShutterButton).IsEnabled = true;
		if (multi)
		{
			Album.ToggleMulti();
			Album.ToggleMark(Pages[1]);
			Album.ToggleMark(Pages[2]);
		}
	}

	internal async Task CheckInteractionAsync(string reportPath)
	{
		await Dispatcher.InvokeAsync((Action)(() =>
		{
		}), (DispatcherPriority)2);
		List<string> passed = new List<string>();
		Check(Pages.Count == 0 && _activePage == null && _reviewDemo == null && !_photoMode, "正常启动不创建示例讲义、不占相册页码，直接进入实况");
		Check(object.Equals(((ContentControl)PageNumberButton).Content, "0/0") && !((UIElement)LeftEnter).IsEnabled && !((UIElement)RightEnter).IsEnabled, "空相册启动页码为0/0且讲解入口禁用");
		PrepareDemoForReview();
		ReturnLive(this, new RoutedEventArgs());
		UpdateLayout();
		RepositionFlyouts();
		UpdateLayout();
		Check((int)((UIElement)PageNumberButton).Visibility == 0 && ((UIElement)CameraSettingsButton).IsVisible && UiTree.Contains((DependencyObject)(object)CaptureCard, (DependencyObject?)(object)CameraSettingsButton) && (int)((UIElement)LeftEnter).Visibility == 0 && ((FrameworkElement)LeftEnter).Width == 2.0 * ((FrameworkElement)MenuButton).Width && (int)((UIElement)LeftNext).Visibility == 2, "实况左底栏为菜单、页码、双位讲解，设备移至拍摄区");
		Check((int)((UIElement)RightEnter).Visibility == 0 && ((FrameworkElement)RightEnter).Width == 2.0 * ((FrameworkElement)MenuButton).Width && (int)((UIElement)RightPageNumberButton).Visibility == 0 && (int)((UIElement)ImportButton).Visibility == 0, "实况右底栏为双位讲解、页码、导入");
		Check((int)((UIElement)CenterToolbar).Visibility == 0 && (int)((UIElement)ReturnLivePanel).Visibility == 2 && ((UIElement)PenButton).IsEnabled && ((UIElement)EraserButton).IsEnabled, "实况显示批注栏并启用批注工具，同时隐藏图像处理入口");
		Point val;
		int condition;
		if (Math.Abs(((FrameworkElement)Surface).ActualWidth - ((FrameworkElement)HostLayout).ActualWidth) < 1.0)
		{
			ZoomCanvas surface = Surface;
			val = default;
			val = ((UIElement)surface).TranslatePoint(val, (UIElement)(object)HostLayout);
			condition = ((val.X == 0.0) ? 1 : 0);
		}
		else
		{
			condition = 0;
		}
		Check((byte)condition != 0, "画布铺满窗口，右相册不占用或截断画面");
		await CheckInterfaceScaleAsync(Check);
		Check(Math.Abs(((FrameworkElement)LeftToolbar).ActualWidth - 206.0) < 1.0 && ((FrameworkElement)RightToolbar).ActualWidth == ((FrameworkElement)LeftToolbar).ActualWidth, "两侧底栏均为四按钮宽度");
		Check(!((UIElement)LeftEnter).IsEnabled && !((UIElement)RightEnter).IsEnabled, "本轮尚未拍摄时禁用讲解入口");
		ChangeAlbumSide(0);
		ToggleAlbum(this, new RoutedEventArgs());
		ToggleLeftAlbum(this, new RoutedEventArgs());
		Check(LeftAlbumPanel.IsOpen && !AlbumPanel.IsOpen && !LivePanel.IsOpen, "切换左相册同时收起右相册和拍摄区");
		ShowMenu(this, new RoutedEventArgs());
		Check(!LeftAlbumPanel.IsOpen && !AlbumPanel.IsOpen && LivePanel.IsOpen && AppMenu.IsOpen, "菜单收起相册但保留拍摄区");
		CloseTopFlyout();
		Check(!AppMenu.IsOpen && LivePanel.IsOpen, "关闭菜单保留拍摄区");
		ToggleLeftAlbum(this, new RoutedEventArgs());
		Check(LeftAlbumPanel.IsOpen && !AlbumPanel.IsOpen && !LivePanel.IsOpen, "底栏重新打开左相册时收起拍摄区");
		ToggleLeftAlbum(this, new RoutedEventArgs());
		Check(!LeftAlbumPanel.IsOpen && LivePanel.IsOpen, "收起左相册后原位恢复拍摄区");
		ShowMenu(this, new RoutedEventArgs());
		ShowPresets(this, new RoutedEventArgs());
		Check(PresetPopup.IsOpen && !AppMenu.IsOpen, "预设打开时收起旧菜单");
		await Dispatcher.InvokeAsync((Action)(() =>
		{
		}), (DispatcherPriority)2);
		RepositionFlyouts();
		UpdateLayout();
		Check(Math.Abs(((FrameworkElement)((Decorator)PresetPopup).Child).ActualWidth - ((FrameworkElement)CaptureCard).ActualWidth) < 1.0, "预设与拍摄区等宽");
		DockFlyout presetPopup = PresetPopup;
		val = default;
		Point val2 = ((Visual)presetPopup).PointToScreen(val);
		Border captureCard = CaptureCard;
		val = default;
		Point val3 = ((Visual)captureCard).PointToScreen(val);
		Check(Math.Abs(val2.X - val3.X) < 2.0 && val2.Y < val3.Y, "预设向上弹出并左对齐");
		Check((int)((UIElement)ScanQueueSummary).Visibility == 2, "空闲队列不占位");
		DetailsPopup.IsOpen = true;
		UpdateLayout();
		RepositionFlyouts();
		UpdateLayout();
		Check(!AppMenu.IsOpen && !PresetPopup.IsOpen && DetailsPopup.IsOpen, "设备面板打开时收起菜单和预设");
		Check(new DockFlyout[7] { LivePanel, LeftAlbumPanel, AlbumPanel, AppMenu, DetailsPopup, PresetPopup, PhotoProcessPopup }.All((DockFlyout p) => ((FrameworkElement)p).Width == ((FrameworkElement)LeftToolbar).Width), "所有侧栏、拍摄区和浮层使用共同宽度");
		Check(Panel.GetZIndex((UIElement)(object)DetailsPopup) > Panel.GetZIndex((UIElement)(object)AppMenu), "后打开的面板在最上层");
		IInputElement val4 = ((UIElement)HostLayout).InputHitTest(((UIElement)DetailsPopup).TranslatePoint(new Point(24.0, 24.0), (UIElement)(object)HostLayout));
		DependencyObject val5 = (DependencyObject)(object)((val4 is DependencyObject) ? val4 : null);
		while (val5 != null && (object)val5 != DetailsPopup)
		{
			val5 = VisualTreeHelper.GetParent(val5);
		}
		Check((object)val5 == DetailsPopup, "覆盖区域的输入命中最上层设备面板");
		AlbumPanel.IsOpen = true;
		SetFullScreen(fullScreen: false);
		Width = 1040.0;
		Height = 620.0;
		await Dispatcher.InvokeAsync((Action)(() =>
		{
		}), (DispatcherPriority)2);
		RepositionFlyouts();
		UpdateLayout();
		Check((from p in ((IEnumerable)((Panel)OverlayLayer).Children).OfType<DockFlyout>()
			where p.IsOpen
			select p).All((DockFlyout p) =>
		{
			Point val19 = ((UIElement)p).TranslatePoint(default(Point), (UIElement)(object)InterfaceLayer);
			return val19.X >= 7.5 && val19.Y >= 7.5 && val19.X + ((FrameworkElement)p).ActualWidth <= ((FrameworkElement)InterfaceLayer).ActualWidth - 7.5 && val19.Y + ((FrameworkElement)p).ActualHeight <= ((FrameworkElement)InterfaceLayer).ActualHeight - 7.5;
		}), "最小窗口中所有已打开面板均保持在屏幕内");
		val = ((UIElement)DetailsPopup).TranslatePoint(new Point(0.0, ((FrameworkElement)DetailsPopup).ActualHeight), (UIElement)(object)InterfaceLayer);
		double y = val.Y;
		Border leftToolbar = LeftToolbar;
		val = default;
		val = ((UIElement)leftToolbar).TranslatePoint(val, (UIElement)(object)InterfaceLayer);
		Check(y <= val.Y - 4.0, "小窗口中设备弹层与主栏保持间距");
		Border leftToolbar2 = LeftToolbar;
		val = default;
		val = ((UIElement)leftToolbar2).TranslatePoint(val, (UIElement)(object)HostLayout);
		double x = val.X;
		DockFlyout appMenu = AppMenu;
		val = default;
		val = ((UIElement)appMenu).TranslatePoint(val, (UIElement)(object)HostLayout);
		int condition2;
		if (Math.Abs(x - val.X) < 1.0)
		{
			Border rightToolbar = RightToolbar;
			val = default;
			val = ((UIElement)rightToolbar).TranslatePoint(val, (UIElement)(object)HostLayout);
			double x2 = val.X;
			DockFlyout albumPanel = AlbumPanel;
			val = default;
			val = ((UIElement)albumPanel).TranslatePoint(val, (UIElement)(object)HostLayout);
			condition2 = ((Math.Abs(x2 - val.X) < 1.0) ? 1 : 0);
		}
		else
		{
			condition2 = 0;
		}
		Check((byte)condition2 != 0, "窗口尺寸变化后左右面板仍对齐各自底栏");
		SetFullScreen(fullScreen: true);
		CloseTopFlyout();
		Check(!DetailsPopup.IsOpen && !PresetPopup.IsOpen && !AppMenu.IsOpen, "Escape关闭当前设备面板");
		await CheckFlyoutInputAsync(passed);
		int[] array = new int[2] { 1, 2 };
		for (int num = 0; num < array.Length; num++)
		{
			int side = array[num];
			ChangeAlbumSide(side);
			AlbumView view = ((side == 1) ? LeftAlbumView : RightAlbumView);
			await Dispatcher.InvokeAsync((Action)UpdateLayout, (DispatcherPriority)2);
			Button val6 = FindVisuals<Button>((DependencyObject)(object)view).First((Button button) => ((ContentControl)button).Content is AlbumTileLayout && ((FrameworkElement)button).ActualWidth > 0.0);
			Grid val7 = FindVisuals<Grid>((DependencyObject)(object)val6).First((Grid grid) => ((FrameworkElement)grid).Name == "ThumbnailViewport");
			Check(Math.Abs(((FrameworkElement)val7).ActualWidth / ((FrameworkElement)val7).ActualHeight - 1.3333333333333333) < 0.03, "相册直接显示 4:3 横版图片：" + side);
			Brush background = ((Panel)val7).Background;
			ImageBrush val8 = (ImageBrush)(object)((background is ImageBrush) ? background : null);
			Check(val8 != null && (int)((TileBrush)val8).Stretch == 3 && (int)((TileBrush)val8).AlignmentX == 1 && (int)((TileBrush)val8).AlignmentY == 0, "相册裁剪缩略图时优先保留画面上方：" + side);
			PageDocument pageDocument = (PageDocument)((FrameworkElement)val6).DataContext;
			string scanState = pageDocument.ScanState;
			double actualHeight = ((FrameworkElement)val6).ActualHeight;
			try
			{
				pageDocument.ScanState = "等待处理";
				UpdateLayout();
				Border val9 = FindVisuals<Border>((DependencyObject)(object)val6).First((Border border) => ((FrameworkElement)border).Name == "PhotoCaption");
				TextBlock val10 = FindVisuals<TextBlock>((DependencyObject)(object)val9).First((TextBlock text) => ((FrameworkElement)text).Name == "CaptionScanState");
				Check(((FrameworkElement)val9).ActualHeight <= 26.0 && ((UIElement)val10).IsVisible && Grid.GetRow((UIElement)(object)val10) == 0 && Grid.GetColumn((UIElement)(object)val10) == 1 && Math.Abs(((FrameworkElement)val6).ActualHeight - actualHeight) < 1.0 && FindVisuals<ProgressBar>((DependencyObject)(object)val6).Any((ProgressBar bar) => ((FrameworkElement)bar).Height == 3.0 && ((UIElement)bar).IsVisible), "处理状态与照片名称同排，细名称条和卡片高度保持稳定：" + side);
			}
			finally
			{
				pageDocument.ScanState = scanState;
			}
		}
		await CheckAlbumStabilityAsync(Check);
		ChangeAlbumSide(0);
		await CheckAlbumActionsAsync(reportPath, Check);
		array = new int[2] { 1, 2 };
		for (int num = 0; num < array.Length; num++)
		{
			int side = array[num];
			ActivatePage(_demoPage, null);
			ChangeAlbumSide(side);
			AlbumView view = ((side == 1) ? LeftAlbumView : RightAlbumView);
			view.ScrollTo(_demoPage);
			await Dispatcher.InvokeAsync((Action)(() =>
			{
			}), (DispatcherPriority)2);
			UpdateLayout();
			Button val11 = FindVisuals<Button>((DependencyObject)(object)view).First((Button button) => ((ContentControl)button).Content is AlbumTileLayout && ((FrameworkElement)button).DataContext == _demoPage);
			Border val12 = FindVisuals<Border>((DependencyObject)(object)val11).First((Border border) => ((FrameworkElement)border).Name == "CurrentPhotoOverlay");
			Check(((UIElement)val12).IsVisible, "当前照片显示再次点击回到实况提示：" + side);
			((UIElement)val11).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, (object)val11));
			UpdateLayout();
			Check(!_photoMode && _activePage == null && !_demoPage.IsCurrent && ((side == 1) ? LeftAlbumPanel.IsOpen : AlbumPanel.IsOpen), "点击当前照片回到实况并保留相册：" + side);
			ActivatePage(_demoPage, null);
			Album.ToggleMulti();
			UpdateLayout();
			Check(!((UIElement)val12).IsVisible, "多选时隐藏返回实况提示：" + side);
			((UIElement)val11).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, (object)val11));
			Check(_photoMode && _activePage == _demoPage && _demoPage.IsMarked, "多选点击当前照片只切换勾选：" + side);
			Album.EndMulti();
			ReturnLive(this, new RoutedEventArgs());
		}
		array = new int[2] { 1, 2 };
		for (int num = 0; num < array.Length; num++)
		{
			int side = array[num];
			ChangeAlbumSide(side);
			AlbumView view2 = ((side == 1) ? LeftAlbumView : RightAlbumView);
			await Dispatcher.InvokeAsync((Action)(() =>
			{
			}), (DispatcherPriority)2);
			UpdateLayout();
			ToolButton selectionModeButton = view2.SelectionModeButton;
			val = default;
			val = ((UIElement)selectionModeButton).TranslatePoint(val, (UIElement)(object)view2);
			double before = val.Y;
			Check(((FrameworkElement)view2).ActualHeight - before - ((FrameworkElement)view2.SelectionModeButton).ActualHeight < 12.0 && ((FrameworkElement)view2.SelectionModeButton).ActualHeight >= 44.0, "相册多选入口位于底部可触及区域：" + side);
			Album.ToggleMulti();
			await Dispatcher.InvokeAsync((Action)(() =>
			{
			}), (DispatcherPriority)2);
			UpdateLayout();
			ToolButton selectionModeButton2 = view2.SelectionModeButton;
			val = default;
			val = ((UIElement)selectionModeButton2).TranslatePoint(val, (UIElement)(object)view2);
			double y2 = val.Y;
			Check(Math.Abs(before - y2) < 1.0 && object.Equals(((ContentControl)view2.SelectionModeButton).Content, "完成"), "进入多选后完成按钮仍在同一低位：" + side);
			Check(new ToolButton[4] { view2.SelectAllButton, view2.ExportSelectionButton, view2.RemoveSelectionButton, view2.DeleteSelectionButton }.All((ToolButton button) =>
			{
				Point val19 = default;
				val19 = ((UIElement)button).TranslatePoint(val19, (UIElement)(object)view2);
				return val19.Y >= ((FrameworkElement)view2).ActualHeight - 120.0 && ((FrameworkElement)button).ActualHeight >= 44.0 && ((FrameworkElement)button).ActualWidth >= 44.0;
			}), "全部批量操作保持在相册底部：" + side);
			Album.EndMulti();
		}
		ChangeAlbumSide(0);
		CloseFlyouts();
		ActivatePage(_demoPage, null);
		RefreshInteraction();
		Check(!((UIElement)PhotoProcessButton).IsEnabled, "示例页不提供无效处理操作");
		Check((int)((UIElement)LeftPrevious).Visibility == 0 && (int)((UIElement)LeftNext).Visibility == 0 && (int)((UIElement)CameraSettingsButton).Visibility == 2 && (int)((UIElement)CenterToolbar).Visibility == 0, "看图左底栏为菜单、页码、上一页、下一页，并显示中栏");
		Check((int)((UIElement)RightPrevious).Visibility == 0 && (int)((UIElement)RightNext).Visibility == 0 && (int)((UIElement)RightEnter).Visibility == 2 && (int)((UIElement)RightPageNumberButton).Visibility == 0 && (int)((UIElement)ImportButton).Visibility == 0, "看图右底栏为上一页、下一页、页码、导入");
		Check(!LivePanel.IsOpen && !PresetPopup.IsOpen, "看图状态隐藏拍摄区和预设");
		ChangeAlbumSide(1);
		Album.ToggleMulti();
		Check(!((UIElement)LeftNext).IsEnabled && !((UIElement)LeftPrevious).IsEnabled && !((UIElement)PhotoProcessButton).IsEnabled && !((UIElement)ShutterButton).IsEnabled && !((UIElement)ImportButton).IsEnabled, "多选隔离导航处理拍照和导入");
		ToggleAlbum(this, new RoutedEventArgs());
		Check(!Album.IsMulti && !LeftAlbumPanel.IsOpen && AlbumPanel.IsOpen, "操作另一侧相册收起原相册并退出多选");
		int condition3;
		if ((string)((ContentControl)FullScreenButton).Content == "窗口化")
		{
			Color color = ((SolidColorBrush)((Control)ExitAction).Foreground).Color;
			condition3 = ((color.R > 150) ? 1 : 0);
		}
		else
		{
			condition3 = 0;
		}
		Check((byte)condition3 != 0, "窗口化命名与退出警示色");
		string root = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath)), "ui-flow-" + Guid.NewGuid().ToString("N").Substring(0, 6));
		Directory.CreateDirectory(root);
		string source = Path.Combine(root, "original.png");
		string output = Path.Combine(root, "processed.png");
		BitmapSource bitmap = BitmapSource.Create(2, 2, 96.0, 96.0, PixelFormats.Bgr32, (BitmapPalette)null, (Array)new byte[16], 8);
		((Freezable)bitmap).Freeze();
		string[] array2 = new string[2] { source, output };
		foreach (string path in array2)
		{
			PngBitmapEncoder val13 = new PngBitmapEncoder();
			((BitmapEncoder)val13).Frames.Add(BitmapFrame.Create(bitmap));
			using FileStream fileStream = File.Create(path);
			((BitmapEncoder)val13).Save((Stream)fileStream);
		}
		PageDocument page = new PageDocument("流程检查", source, new CanvasPage(2.0, 2.0), (ImageSource)(object)bitmap, root);
		Pages.Add(page);
		ActivatePage(page, bitmap);
		Check(!((UIElement)LeftNext).IsEnabled && !((UIElement)RightNext).IsEnabled, "最后一页禁用下一页");
		ReturnLive(this, new RoutedEventArgs());
		Surface.Zoom(1.2);
		double physicalZoom = Surface.PhysicalZoom;
		int count = Pages.Count;
		PageDocument firstCapture = new PageDocument("本轮第一张", source, new CanvasPage(2.0, 2.0), (ImageSource)(object)bitmap, root);
		ScanOptions scanOptions = ScanOptions.For(ScanPreset.Comfortable);
		AddCapturedPage(firstCapture, enqueue: false, scanOptions);
		AddCapturedPage(new PageDocument("本轮第二张", source, new CanvasPage(2.0, 2.0), (ImageSource)(object)bitmap, root), enqueue: false, scanOptions);
		Check(Pages.Count == count + 2 && !_photoMode && _activePage == null && Surface.PhysicalZoom == physicalZoom, "拍照加入相册但保持实况与缩放");
		Check(((UIElement)LeftEnter).IsEnabled && ((UIElement)RightEnter).IsEnabled, "拍摄后两侧讲解入口同时启用");
		WindowState windowState = WindowState;
		WindowState = (WindowState)1;
		WindowState = windowState;
		Check(_captureRound.Count == 2, "最小化恢复保留本轮拍摄记录");
		await EnterCaptureRoundAsync();
		Check(_activePage == firstCapture && _photoMode, "讲解从本次进入拍摄状态的第一张照片开始");
		ReturnLive(this, new RoutedEventArgs());
		Check(_captureRound.Count == 0 && !((UIElement)LeftEnter).IsEnabled && !((UIElement)RightEnter).IsEnabled, "再次进入拍摄状态开始新一轮，不沿用本次启动时的旧照片");
		AddCapturedPage(new PageDocument("上一轮延迟保存", source, new CanvasPage(2.0, 2.0), (ImageSource)(object)bitmap, root), enqueue: false, scanOptions, _captureRoundId - 1);
		Check(_captureRound.Count == 0 && !((UIElement)LeftEnter).IsEnabled, "上一轮异步保存晚完成时不会污染新一轮入口");
		Pages.Add(new PageDocument("导入照片", source, new CanvasPage(2.0, 2.0), (ImageSource)(object)bitmap, root));
		await EnterCaptureRoundAsync();
		Check(!_photoMode && _captureRound.Count == 0 && !((UIElement)LeftEnter).IsEnabled, "历史与导入照片不计入本轮拍摄");
		PageDocument pageDocument2 = new PageDocument("第二轮被移除的第一张", source, new CanvasPage(2.0, 2.0), (ImageSource)(object)bitmap, root);
		PageDocument secondRound = new PageDocument("第二轮保留的第一张", source, new CanvasPage(2.0, 2.0), (ImageSource)(object)bitmap, root);
		AddCapturedPage(pageDocument2, enqueue: false, scanOptions);
		AddCapturedPage(secondRound, enqueue: false, scanOptions);
		Pages.Remove(pageDocument2);
		await EnterCaptureRoundAsync();
		Check(_activePage == secondRound, "移除本轮第一张后从本轮仍保留的第一张开始");
		Check(object.Equals(((ContentControl)PageNumberButton).Content, ((ContentControl)RightPageNumberButton).Content), "左右页码保持同步");
		ReturnLive(this, new RoutedEventArgs());
		ActivatePage(page, bitmap);
		string path2 = ScanQueue.Manifest(root, source);
		Directory.CreateDirectory(Path.GetDirectoryName(path2));
		string sourceHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(source)));
		ScanVersion scanVersion = new ScanVersion(output, sourceHash, ScanOptions.For(ScanPreset.Comfortable), 1, Array.Empty<double[]>(), DateTimeOffset.UtcNow);
		File.WriteAllText(path2, JsonSerializer.Serialize(new ScanVersion[1] { scanVersion }));
		page.ProcessedPath = output;
		ToggleScanVersion(this, new RoutedEventArgs());
		ReturnLive(this, new RoutedEventArgs());
		while (_switchingVersion)
		{
			await Task.Delay(10);
		}
		Check(!_photoMode && _activePage == null, "异步版本加载不能抢回已返回的实况");
		await PreviewPageAsync(page);
		ToggleScanVersion(this, new RoutedEventArgs());
		while (_switchingVersion)
		{
			await Task.Delay(10);
		}
		Check(page.ShowProcessed && _activePage == page, "处理版切换成功");
		ToggleScanVersion(this, new RoutedEventArgs());
		while (_switchingVersion)
		{
			await Task.Delay(10);
		}
		Check(!page.ShowProcessed && _activePage == page, "原图切换成功");
		BitmapSource previous = _activeBitmap;
		File.Delete(output);
		ToggleScanVersion(this, new RoutedEventArgs());
		while (_switchingVersion)
		{
			await Task.Delay(10);
		}
		Check(!page.ShowProcessed && previous == _activeBitmap, "处理版缺失时保留原图与状态");
		ActivatePage(_demoPage, null);
		RefreshInteraction();
		Check(!((UIElement)LeftPrevious).IsEnabled && !((UIElement)RightPrevious).IsEnabled, "第一页两侧均禁用上一页");
		Check((int)((UIElement)PageNumberButton).Visibility == 0 && (int)((UIElement)CameraSettingsButton).Visibility == 2 && (int)((UIElement)LeftNext).Visibility == 0, "看图保留页码及翻页按钮，隐藏设备按钮");
		string theme = PresentationSettings.Current.Theme;
		try
		{
			foreach (ThemeChoice choice in ThemeManager.Choices)
			{
				ThemeManager.Apply(choice.Id);
				Check(((SolidColorBrush)FindResource((object)"Accent")).Color == (Color)ColorConverter.ConvertFromString(choice.Accent), "主题实时切换：" + choice.Name);
				Check(FindResource((object)"ActiveBackground") is SolidColorBrush && FindResource((object)"AccentLine") is SolidColorBrush, "独立纯色与浅色底：" + choice.Id);
				object obj = FindResource((object)"PanelBackground");
				LinearGradientBrush val14 = (LinearGradientBrush)((obj is LinearGradientBrush) ? obj : null);
				Check(val14 != null && ((IEnumerable<GradientStop>)((GradientBrush)val14).GradientStops).All((GradientStop stop) =>
				{
					Color color2 = stop.Color;
					if (color2.A >= 248)
					{
						color2 = stop.Color;
						return color2.A < byte.MaxValue;
					}
					return false;
				}), "纸感浮层限制底图透出：" + choice.Id);
				Brush background2 = LeftToolbar.Background;
				LinearGradientBrush val15 = (LinearGradientBrush)(object)((background2 is LinearGradientBrush) ? background2 : null);
				Check(val15 != null && ((IEnumerable<GradientStop>)((GradientBrush)val15).GradientStops).All((GradientStop stop) =>
				{
					Color color2 = stop.Color;
					byte a = color2.A;
					return a >= 225 && a <= 242;
				}) && (object)RightToolbar.Background == val15 && ((UIElement)LeftToolbar).Opacity == 1.0 && ((UIElement)RightToolbar).Opacity == 1.0, "左右主栏仅底板半透明，内容保持实色：" + choice.Id);
				Check(Contrast(ColorOf("ToolbarInk"), ColorOf("SelectionBackground")) >= 7.0 && new string[3] { "IconBlueSelectedEdge", "IconVioletSelectedEdge", "IconPinkSelectedEdge" }.All((string key) =>
				{
					return Contrast(ColorOf(key), ColorOf("SelectionBackground")) >= 4.5;
				}), "底栏文字与三种图标轮廓在选中背景上清晰可辨：" + choice.Id);
				if (choice.Id == "sky")
				{
					Check(new string[3] { "IconBlueBase", "IconVioletBase", "IconPinkBase" }.Select(ColorOf).All((Color val19) => val19.B >= val19.R && val19.B >= val19.G), "天空蓝主题的 B 图标全部使用蓝色系");
				}
				if (choice.Id == "qinghui")
				{
					Check(ColorOf("IconBlueBase") != ColorOf("IconVioletBase") && ColorOf("IconVioletBase") != ColorOf("IconPinkBase"), "默认主题的 B 图标分别使用蓝紫粉");
				}
				Check(Contrast(ColorOf("ActiveForeground"), ColorOf("ActiveBackground")) >= 4.5 && Contrast(ColorOf("AccentVioletText"), ColorOf("SelectionBackground")) >= 4.5, "浅色底上的小字对比度：" + choice.Id);
				LinearGradientBrush val16 = (LinearGradientBrush)FindResource((object)"ShutterBackground");
				Check(((GradientBrush)val16).GradientStops.Count == 3 && ((GradientBrush)val16).GradientStops[0].Color == Colors.White, "快门只用白色到浅主色渐变：" + choice.Id);
				GradientRing gradientRing = new GradientRing
				{
					First = (Color)FindResource((object)"ShutterRingFirst"),
					Second = (Color)FindResource((object)"ShutterRingSecond"),
					Third = (Color)FindResource((object)"ShutterRingThird")
				};
				Check(gradientRing.ColorAt(0.0) == gradientRing.First && gradientRing.ColorAt(1.0 / 3.0) == gradientRing.Second && gradientRing.ColorAt(2.0 / 3.0) == gradientRing.Third && gradientRing.ColorAt(1.0) == gradientRing.First, "快门环沿圆周经过三种主题色并闭合：" + choice.Id);
			}
		}
		finally
		{
			ThemeManager.Apply(theme);
		}
		Check(Album.Items.Count > 0 && Album.Summary.Contains("张照片"), "相册普通状态显示照片计数");
		PrepareMixedAlbumForReview();
		UpdateLayout();
		ScrollBar val17 = FindVisuals<ScrollBar>((DependencyObject)(object)LeftAlbumView).First((ScrollBar b) =>
		{
			return (int)b.Orientation == 1;
		});
		Check(((FrameworkElement)val17).ActualWidth <= 9.0 && !ContextMenuService.GetIsEnabled((DependencyObject)(object)val17), "相册使用紧凑滚动条并关闭系统滚动菜单");
		ScrollViewer val18 = FindVisuals<ScrollViewer>((DependencyObject)(object)LeftAlbumView).First();
		val18.ScrollToBottom();
		UpdateLayout();
		Check(val18.VerticalOffset > 0.0, "更换滚动条后相册仍可滚动至末尾");
		File.WriteAllText(reportPath, JsonSerializer.Serialize(new
		{
			Passed = passed
		}, new JsonSerializerOptions
		{
			WriteIndented = true
		}));
		void Check(bool flag, string name)
		{
			if (!flag)
			{
				throw new InvalidOperationException(name);
			}
			passed.Add(name);
		}
		Color ColorOf(string key)
		{
			return ((SolidColorBrush)FindResource((object)key)).Color;
		}
	}

	private static double Contrast(Color a, Color b)
	{
		double val = L(a);
		double val2 = L(b);
		return (Math.Max(val, val2) + 0.05) / (Math.Min(val, val2) + 0.05);
		static double Channel(byte v)
		{
			double num = (double)(int)v / 255.0;
			if (!(num <= 0.04045))
			{
				return Math.Pow((num + 0.055) / 1.055, 2.4);
			}
			return num / 12.92;
		}
		static double L(Color c)
		{
			return 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
		}
	}

	private static IEnumerable<T> FindVisuals<T>(DependencyObject root) where T : DependencyObject
	{
		for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
		{
			DependencyObject child = VisualTreeHelper.GetChild(root, i);
			T val = (T)(object)((child is T) ? child : null);
			if (val != null)
			{
				yield return val;
			}
			foreach (T item in FindVisuals<T>(child))
			{
				yield return item;
			}
		}
	}

	private void InitializeInterfaceScale()
	{
		((FrameworkElement)InterfaceLayer).LayoutTransform = (Transform)(object)_interfaceTransform;
		PresentationSettings.Changed += ApplyInterfaceScale;
		Closed += (object? _, EventArgs _) =>
		{
			PresentationSettings.Changed -= ApplyInterfaceScale;
		};
		Loaded += (object _, RoutedEventArgs _) =>
		{
			ApplyInterfaceScale();
		};
		((FrameworkElement)HostLayout).SizeChanged += (object _, SizeChangedEventArgs e) =>
		{
			ApplyInterfaceScale(VisualTreeHelper.GetDpi((Visual)(object)HostLayout), e.NewSize);
		};
		DpiChanged += (object _, DpiChangedEventArgs e) =>
		{
			ApplyInterfaceScale(e.NewDpi, ((UIElement)HostLayout).RenderSize);
		};
		ApplyInterfaceScale();
	}

	private void ApplyInterfaceScale()
	{
		ApplyInterfaceScale(VisualTreeHelper.GetDpi((Visual)(object)HostLayout), ((UIElement)HostLayout).RenderSize);
	}

	internal void PreviewInterfaceScale(int? percent)
	{
		if (_interfaceScalePreview != percent)
		{
			_interfaceScalePreview = percent;
			ApplyInterfaceScale();
		}
	}

	private void ApplyInterfaceScale(DpiScale dpi, Size available)
	{
		double num = InterfaceLayoutFactor(_interfaceScalePreview ?? PresentationSettings.Current.MainInterfacePercent, dpi.DpiScaleX, available);
		if (!(Math.Abs(_interfaceTransform.ScaleX - num) < 0.0001))
		{
			ScaleTransform interfaceTransform = _interfaceTransform;
			double scaleX = (_interfaceTransform.ScaleY = num);
			interfaceTransform.ScaleX = scaleX;
		}
	}

	private static double InterfaceLayoutFactor(int percent, double monitorScale, Size available)
	{
		if (!double.IsFinite(monitorScale) || monitorScale <= 0.0)
		{
			monitorScale = 1.0;
		}
		double width = available.Width;
		double height = available.Height;
		double physicalWidth = width * monitorScale;
		double physicalHeight = height * monitorScale;
		// 分辨率系数：以 1920×1080 为 1.0，2K≈1.33，4K=2.0。高分辨率屏幕自动放大界面，
		// 同时完整保留系统 DPI 缩放，不再除以 monitorScale 抵消系统缩放。
		double resolutionScale = 1.0;
		if (physicalWidth > 0.0 && physicalHeight > 0.0)
		{
			resolutionScale = Math.Clamp(Math.Sqrt(physicalWidth * physicalHeight / (1920.0 * 1080.0)), 1.0, 2.6);
		}
		double autoPhysical = Math.Max(monitorScale, resolutionScale);
		double num = autoPhysical * ((double)percent / 100.0) / monitorScale;
		if (width > 0.0)
		{
			num = Math.Min(num, width / 820.0);
		}
		if (height > 0.0)
		{
			num = Math.Min(num, height / 440.0);
		}
		return Math.Max(0.4, num);
	}

	private async Task CheckInterfaceScaleAsync(Action<bool, string> check)
	{
		check(PhysicalButtonWidth(1.0, 1920.0, 1080.0) < PhysicalButtonWidth(1.25, 1536.0, 864.0) && PhysicalButtonWidth(1.25, 1536.0, 864.0) < PhysicalButtonWidth(1.5, 1280.0, 720.0) && PhysicalButtonWidth(1.5, 2560.0, 1440.0) > PhysicalButtonWidth(1.5, 1280.0, 720.0), "系统缩放越高按钮物理尺寸越大，4K 高分辨率屏幕自动放大控件与点击区域");
		check(Math.Abs(PhysicalButtonWidth(1.0, 3840.0, 2160.0) - 110.0) < 0.5, "4K 100% 不手动调整也自动放大到约两倍物理尺寸");
		check(InterfaceLayoutFactor(110, 3.0, new Size(1280.0, 720.0)) >= 1.0 && PhysicalButtonWidth(3.0, 1280.0, 720.0) >= 150.0, "系统缩放 300% 且逻辑空间变小时控件仍保持可读易点的物理尺寸");
		PresentationPreference saved = PresentationSettings.Current;
		try
		{
			PreviewInterfaceScale(135);
			await Dispatcher.InvokeAsync((Action)UpdateLayout, (DispatcherPriority)2);
			check(ActualButtonWidthMatches(135) && PresentationSettings.Current.MainInterfacePercent == saved.MainInterfacePercent, "拖动时主栏可预览 135% 缩放，无需先保存设置");
			PreviewInterfaceScale(null);
			int[] array = new int[3] { 110, 125, 150 };
			foreach (int percent in array)
			{
				PresentationSettings.Save(saved with
				{
					MainInterfacePercent = percent
				});
				await Dispatcher.InvokeAsync((Action)UpdateLayout, (DispatcherPriority)2);
				check(ActualButtonWidthMatches(percent), $"切换主界面缩放至 {percent}% 立即改变按钮大小，画布仍铺满窗口");
			}
		}
		finally
		{
			PreviewInterfaceScale(null);
			PresentationSettings.Save(saved);
			await Dispatcher.InvokeAsync((Action)UpdateLayout, (DispatcherPriority)2);
		}
		bool ActualButtonWidthMatches(int percent2)
		{
			Point val = ((Visual)MenuButton).PointToScreen(default(Point));
			Point val2 = ((Visual)MenuButton).PointToScreen(new Point(((FrameworkElement)MenuButton).ActualWidth, 0.0));
			DpiScale dpi = VisualTreeHelper.GetDpi((Visual)(object)HostLayout);
			double expected = 50.0 * dpi.DpiScaleX * InterfaceLayoutFactor(percent2, dpi.DpiScaleX, ((UIElement)HostLayout).RenderSize);
			if (Math.Abs(val2.X - val.X - expected) < 2.0)
			{
				return Math.Abs(((FrameworkElement)Surface).ActualWidth - ((FrameworkElement)HostLayout).ActualWidth) < 1.0;
			}
			return false;
		}
		static double PhysicalButtonWidth(double dpiScale, double logicalWidth, double logicalHeight)
		{
			return 50.0 * dpiScale * InterfaceLayoutFactor(110, dpiScale, new Size(logicalWidth, logicalHeight));
		}
	}

	private async Task CheckAlbumStabilityAsync(Action<bool, string> check)
	{
		AlbumView view = RightAlbumView;
		AlbumSession previousSession = view.Session;
		AlbumSession session = new AlbumSession();
		for (int i = 0; i < 2; i++)
		{
			AddPage(i);
		}
		try
		{
			view.Session = session;
			await SettleAsync();
			ScrollViewer scroll = FindVisuals<ScrollViewer>((DependencyObject)(object)view.Thumbnails).First();
			ListBoxItem first = (ListBoxItem)((ItemsControl)view.Thumbnails).ItemContainerGenerator.ContainerFromIndex(0);
			double threshold = ((FrameworkElement)view).ActualHeight - scroll.ViewportHeight + ((FrameworkElement)first).ActualHeight * 2.0;
			((FrameworkElement)view).Height = threshold + 4.0;
			await SettleAsync();
			double width = ((FrameworkElement)first).ActualWidth;
			check(scroll.ScrollableHeight < 1.0, "4:3 相册能容纳恰好放得下的两张照片");
			((FrameworkElement)view).Height = threshold - 4.0;
			await SettleAsync();
			first = (ListBoxItem)((ItemsControl)view.Thumbnails).ItemContainerGenerator.ContainerFromIndex(0);
			check(scroll.ScrollableHeight > 1.0 && Math.Abs(((FrameworkElement)first).ActualWidth - width) < 0.5, "越过 4:3 相册滚动边界，滚动条不会再改变卡片宽度");
			for (int j = 2; j < 200; j++)
			{
				AddPage(j);
			}
			((DependencyObject)view).ClearValue(FrameworkElement.HeightProperty);
			int[] array = new int[5] { 199, 85, 170, 0, 199 };
			foreach (int index in array)
			{
				view.ScrollTo(session.Items[index]);
				await SettleAsync();
			}
			DependencyObject val = ((ItemsControl)view.Thumbnails).ItemContainerGenerator.ContainerFromIndex(199);
			ListBoxItem val2 = (ListBoxItem)(object)((val is ListBoxItem) ? val : null);
			int num = FindVisuals<ListBoxItem>((DependencyObject)(object)view.Thumbnails).Count();
			check(val2 != null && scroll.VerticalOffset > 0.0 && num < session.Items.Count / 3, $"200 张 4:3 照片可滚动至末尾，列表仍只保留附近的 {num} 个卡片容器");
			int changes = 0;
			ScrollChangedEventHandler recordChange = (object _, ScrollChangedEventArgs e) =>
			{
				if (e.ExtentHeightChange != 0.0 || e.ViewportHeightChange != 0.0 || e.ViewportWidthChange != 0.0)
				{
					changes++;
				}
			};
			scroll.ScrollChanged += recordChange;
			try
			{
				await Task.Delay(450);
				await SettleAsync();
				check(changes == 0, "4:3 相册停止滚动后，视口与内容高度不再来回变化");
			}
			finally
			{
				scroll.ScrollChanged -= recordChange;
			}
		}
		finally
		{
			((DependencyObject)view).ClearValue(FrameworkElement.HeightProperty);
			view.Session = previousSession;
		}
		void AddPage(int num3)
		{
			int num2 = ((num3 % 2 == 0) ? 240 : 320);
			int num4 = ((num3 % 2 == 0) ? 320 : 180);
			DrawingImage val3 = new DrawingImage((Drawing)new GeometryDrawing((Brush)(object)Brushes.White, (Pen)null, (Geometry)new RectangleGeometry(new Rect(0.0, 0.0, (double)num2, (double)num4))));
			((Freezable)val3).Freeze();
			session.Items.Add(new PageDocument($"相册布局检查 {num3 + 1}", null, new CanvasPage(num2, num4), (ImageSource)(object)val3));
		}
		async Task SettleAsync()
		{
			await Dispatcher.InvokeAsync((Action)UpdateLayout, (DispatcherPriority)2);
		}
	}

	internal async Task RunSoakProbeAsync(string path)
	{
		Stopwatch start = Stopwatch.StartNew();
		while (!_camera.HasFreshFrame && start.Elapsed.TotalSeconds < 20.0)
		{
			await Task.Delay(100);
		}
		if (!_camera.HasFreshFrame)
		{
			throw new InvalidOperationException("No physical camera for soak check");
		}
		List<object> points = new List<object>();
		List<double> gaps = new List<double>();
		long last = Stopwatch.GetTimestamp();
		using Process process = Process.GetCurrentProcess();
		TimeSpan cpu = process.TotalProcessorTime;
		start.Restart();
		DispatcherTimer heartbeat = new DispatcherTimer((DispatcherPriority)5)
		{
			Interval = TimeSpan.FromMilliseconds(16L)
		};
		heartbeat.Tick += (object? _, EventArgs _) =>
		{
			long timestamp = Stopwatch.GetTimestamp();
			gaps.Add(Stopwatch.GetElapsedTime(last, timestamp).TotalMilliseconds);
			last = timestamp;
		};
		heartbeat.Start();
		DiagnosticTouch a = new DiagnosticTouch(801, (UIElement)(object)Surface, PresentationSource.FromVisual((Visual)(object)Surface));
		DiagnosticTouch b = new DiagnosticTouch(802, (UIElement)(object)Surface, PresentationSource.FromVisual((Visual)(object)Surface));
		int moves = 0;
		for (int round = 0; round < 180; round++)
		{
			a.Down(new Point(300.0, 300.0));
			b.Down(new Point(500.0, 400.0));
			for (int num = 0; num < 40; num++)
			{
				a.Move(new Point((double)(300 + num), 300.0 + (double)num * 0.2));
				b.Move(new Point(500.0 + (double)num * 0.6, 400.0 - (double)num * 0.1));
				moves += 2;
			}
			b.Up();
			a.Up();
			ShowMenu(this, new RoutedEventArgs());
			CloseFlyouts();
			ToggleLeftAlbum(this, new RoutedEventArgs());
			ToggleLeftAlbum(this, new RoutedEventArgs());
			await Task.Delay(1000);
			if (round % 10 == 0)
			{
				process.Refresh();
				points.Add(new
				{
					Second = start.Elapsed.TotalSeconds,
					PrivateMiB = (double)process.PrivateMemorySize64 / 1048576.0,
					ManagedMiB = (double)GC.GetTotalMemory(forceFullCollection: false) / 1048576.0,
					Received = _camera.Received,
					Presented = _presenter?.Presented
				});
			}
		}
		heartbeat.Stop();
		gaps.Sort();
		double totalSeconds = start.Elapsed.TotalSeconds;
		int touchMoveEvents = moves;
		double cpuPercentAllCores = (process.TotalProcessorTime - cpu).TotalSeconds / start.Elapsed.TotalSeconds / (double)Environment.ProcessorCount * 100.0;
		double uiGapP95Ms = gaps[(int)((double)(gaps.Count - 1) * 0.95)];
		List<double> list = gaps;
		await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new
		{
			Seconds = totalSeconds,
			TouchMoveEvents = touchMoveEvents,
			MenuAndAlbumCycles = 180,
			CpuPercentAllCores = cpuPercentAllCores,
			UiGapP95Ms = uiGapP95Ms,
			UiGapMaxMs = list[list.Count - 1],
			FreshFrameAtEnd = _camera.HasFreshFrame,
			NoCapturedTouches = !((UIElement)Surface).TouchesCaptured.Any(),
			Samples = points
		}, new JsonSerializerOptions
		{
			WriteIndented = true
		}));
	}

	internal async Task CheckCaptureLifecycleAsync(string path)
	{
		List<string> passed = new List<string>();
		await Wait(() => _camera.HasFreshFrame);
		Exhibit.Core.CaptureMode native = _camera.Mode;
		Check((object)native != null, "真实相机开始采集");
		await Task.Delay(600);
		long first = _camera.Received;
		await Task.Delay(600);
		Check(_camera.Received > first, "实况帧持续到达");
		ActivatePage(_demoPage, null);
		await Wait(() => !_reconcilingCapture && !_cameraBusy);
		Check(_camera.HasFreshFrame && _presenter?.Bitmap != null, "照片模式保持采集与视频缓冲，返回实况无需重连");
		first = _camera.Received;
		await Task.Delay(1000);
		Check(_camera.Received > first, "照片模式仍持续接收新帧");
		long sessionBeforeReturn = _camera.Session;
		ReturnLive(this, new RoutedEventArgs());
		Check(_camera.HasFreshFrame, "返回实况立即可用，无需等待重新连接");
		await Task.Delay(300);
		Check(_camera.Session == sessionBeforeReturn && _camera.Mode?.Width == native.Width && _camera.Mode?.Height == native.Height, "返回实况沿用同一采集会话与原生分辨率");
		WindowState = (WindowState)1;
		await Wait(() => !_reconcilingCapture && !_cameraBusy);
		Check(!_camera.HasFrame && _presenter?.Bitmap == null, "最小化停止采集并清空视频缓冲");
		first = _camera.Received;
		await Task.Delay(1200);
		Check(_camera.Received == first, "最小化不再采集新帧");
		WindowState = (WindowState)2;
		await Wait(() => _camera.HasFreshFrame);
		Check(!_photoMode && (_presenter?.Enabled ?? false), "恢复窗口重新开始实况");
		for (int num = 0; num < 8; num++)
		{
			ActivatePage(_demoPage, null);
			ReturnLive(this, new RoutedEventArgs());
			WindowState = (WindowState)1;
			WindowState = (WindowState)2;
		}
		await Wait(() => !_reconcilingCapture && !_cameraBusy && _camera.HasFreshFrame, 25);
		Check(CaptureWanted && (_presenter?.Enabled ?? false), "快速切换模式和最小化后最终采集状态正确");
		await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new
		{
			Passed = passed,
			Mode = _camera.Mode
		}, new JsonSerializerOptions
		{
			WriteIndented = true
		}));
		void Check(bool value, string name)
		{
			if (!value)
			{
				throw new InvalidOperationException(name);
			}
			passed.Add(name);
		}
		static async Task Wait(Func<bool> done, int seconds = 15)
		{
			Stopwatch clock = Stopwatch.StartNew();
			while (!done())
			{
				if (clock.Elapsed.TotalSeconds > (double)seconds)
				{
					throw new TimeoutException("Capture transition timed out");
				}
				await Task.Delay(50);
			}
		}
	}

	internal async Task RunInteractionStressAsync(string path)
	{
		List<string> passed = new List<string>();
		await Dispatcher.InvokeAsync((Action)(() =>
		{
		}), (DispatcherPriority)2);
		CanvasPage page = new CanvasPage(3840.0, 2160.0);
		Surface.ShowPage(page, null);
		PresentationSource source = PresentationSource.FromVisual((Visual)(object)Surface);
		DiagnosticTouch a = new DiagnosticTouch(701, (UIElement)(object)Surface, source);
		DiagnosticTouch b = new DiagnosticTouch(702, (UIElement)(object)Surface, source);
		Stopwatch elapsed = Stopwatch.StartNew();
		using (Process process = Process.GetCurrentProcess())
		{
			TimeSpan cpu = process.TotalProcessorTime;
			long allocation = GC.GetTotalAllocatedBytes();
			List<double> gaps = new List<double>();
			long last = Stopwatch.GetTimestamp();
			DispatcherTimer heartbeat = new DispatcherTimer((DispatcherPriority)5)
			{
				Interval = TimeSpan.FromMilliseconds(16L)
			};
			heartbeat.Tick += (object? _, EventArgs _) =>
			{
				long timestamp = Stopwatch.GetTimestamp();
				gaps.Add(Stopwatch.GetElapsedTime(last, timestamp).TotalMilliseconds);
				last = timestamp;
			};
			heartbeat.Start();
			long sceneStart = Surface.RenderPasses;
			for (int round = 0; round < 100; round++)
			{
				a.Down(new Point(300.0, 300.0));
				b.Down(new Point(500.0, 400.0));
				for (int num = 0; num < 50; num++)
				{
					a.Move(new Point((double)(300 + num), 300.0 + (double)num * 0.2));
					b.Move(new Point(500.0 + (double)num * 0.6, 400.0 - (double)num * 0.1));
				}
				b.Up();
				a.Up();
				ShowMenu(this, new RoutedEventArgs());
				CloseFlyouts();
				ToggleLeftAlbum(this, new RoutedEventArgs());
				ToggleLeftAlbum(this, new RoutedEventArgs());
				await Dispatcher.Yield((DispatcherPriority)4);
			}
			heartbeat.Stop();
			Check(!TouchesCaptured.Any() && !((UIElement)Surface).TouchesCaptured.Any(), "一万次触摸移动后无残留捕获");
			Check(Surface.RenderPasses - sceneStart < 10, "缩放平移仅更新变换，不重建照片绘制内容");
			Check(double.IsFinite(page.View.Scale) && page.View.Offset.X <= 0.0 && page.View.Offset.Y <= 0.0, "密集双指操作后画布坐标与边界有效");
			Surface.Fit();
			PointD startOffset = page.View.Offset;
			double startScale = page.View.Scale;
			a.Down(new Point(300.0, 300.0));
			b.Down(new Point(500.0, 300.0));
			for (int round = 1; round <= 40; round++)
			{
				a.Move(new Point(300.0 + (double)round * 0.5, 300.0));
				b.Move(new Point(500.0 + (double)round * 0.5, 300.0));
				if (round % 10 == 0)
				{
					await Task.Delay(20);
				}
			}
			b.Up();
			a.Up();
			Check(Math.Abs(page.View.Scale - startScale) < 1E-08 && Math.Abs(page.View.Offset.X - startOffset.X - 20.0) < 0.05, $"双指半像素慢拖累计位移准确，交错上报不改变倍率 (dx={page.View.Offset.X - startOffset.X:F3}, scale={page.View.Scale / startScale:F5})");
			a.Down(new Point(300.0, 300.0));
			b.Down(new Point(500.0, 300.0));
			for (int round = 1; round <= 16; round++)
			{
				a.Move(new Point(300.0 - (double)round * 0.5, 300.0));
				b.Move(new Point(500.0 + (double)round * 0.5, 300.0));
				if (round % 4 == 0)
				{
					await Task.Delay(20);
				}
			}
			b.Up();
			a.Up();
			Check(Math.Abs(page.View.Scale / startScale - 1.07) < 0.001, "双指慢速捏合可累积小位移，缩放不丢步");
			DiagnosticTouch c = new DiagnosticTouch(703, (UIElement)(object)Surface, source);
			PointD offset = page.View.Offset;
			double scale = page.View.Scale;
			a.Down(new Point(300.0, 300.0));
			b.Down(new Point(500.0, 300.0));
			c.Down(new Point(600.0, 450.0));
			c.Move(new Point(630.0, 462.0));
			c.Up();
			b.Up();
			a.Up();
			Check(Math.Abs(page.View.Offset.X - offset.X - 10.0) < 0.01 && Math.Abs(page.View.Offset.Y - offset.Y - 4.0) < 0.01 && page.View.Scale == scale, "三指按所有触点中心平移，增减手指不跳变");
			ZoomCanvas.PanSpeed panSpeed = default;
			panSpeed.Reset(new Point(0.0, 0.0), 0.0);
			panSpeed.Sample(new Point(2.0, 0.0), 40.0);
			Vector val = panSpeed.Release(45.0);
			Check(val.Length == 0.0, "慢速定位松手即停");
			panSpeed.Sample(new Point(24.0, 0.0), 60.0);
			Vector val2 = panSpeed.Release(60.0);
			panSpeed.Sample(new Point(68.0, 0.0), 80.0);
			Vector speed = panSpeed.Release(80.0);
			int value;
			if (speed.X > val2.X && val2.X > 0.0)
			{
				val = panSpeed.Release(180.0);
				value = ((val.Length == 0.0) ? 1 : 0);
			}
			else
			{
				value = 0;
			}
			Check((byte)value != 0, "加速拖动带来更快滑行，停稳后松手不滑");
			Vector speed2 = speed;
			double num2 = Travel(ref speed, 1.0 / 60.0);
			Check(num2 > 0.0 && Math.Abs(num2 - Travel(ref speed2, 1.0 / 30.0)) < 0.1 && speed.Length == 0.0 && speed2.Length == 0.0, "30帧与60帧惯性滑行距离一致且自然停止");
			Surface.Fit();
			a.Down(new Point(300.0, 300.0));
			b.Down(new Point(500.0, 300.0));
			for (int round = 0; round < 8; round++)
			{
				double num3 = ((round % 2 == 0) ? 0.8 : (-0.8));
				a.Move(new Point(300.0 + num3, 300.0));
				b.Move(new Point(500.0 - num3, 300.0));
				await Task.Delay(18);
			}
			a.Up();
			b.Up();
			Check(page.View.Scale == startScale && !Surface.IsCoasting, "双指静止时的小幅反复抖动不会缩放或触发滑行");
			a.Down(new Point(260.0, 300.0));
			b.Down(new Point(460.0, 300.0));
			for (int round = 1; round <= 5; round++)
			{
				await Task.Delay(16);
				a.Move(new Point((double)(260 + 20 * round), 300.0));
				b.Move(new Point((double)(460 + 20 * round), 300.0));
			}
			b.Up();
			a.Up();
			double released = page.View.Offset.X;
			await Task.Delay(70);
			Check(page.View.Offset.X > released + 1.0 && Surface.IsCoasting, "双指快速平移后先后抬手，画面沿拖动方向继续滑动");
			c.Down(new Point(400.0, 300.0));
			PointD stopped = page.View.Offset;
			await Task.Delay(60);
			c.Up();
			Check(page.View.Offset == stopped && !Surface.IsCoasting, "再次按下立即截停，抬手不会恢复旧惯性");
			a.Down(new Point(300.0, 300.0));
			await Task.Delay(20);
			a.Move(new Point(350.0, 300.0));
			await Task.Delay(130);
			a.Up();
			Check(!Surface.IsCoasting && !((UIElement)Surface).TouchesCaptured.Any(), "快速拖动后停住再松手，画面保持定位");
			await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new
			{
				Passed = passed,
				TouchMoveEvents = 10000,
				MenuAndAlbumCycles = 100,
				Seconds = elapsed.Elapsed.TotalSeconds,
				CpuPercentAllCores = (process.TotalProcessorTime - cpu).TotalSeconds / elapsed.Elapsed.TotalSeconds / (double)Environment.ProcessorCount * 100.0,
				AllocatedMiB = (double)(GC.GetTotalAllocatedBytes() - allocation) / 1048576.0,
				UiGapMaxMs = gaps.DefaultIfEmpty().Max(),
				CanvasRenderPasses = Surface.RenderPasses - sceneStart
			}, new JsonSerializerOptions
			{
				WriteIndented = true
			}));
		}
		void Check(bool flag, string name)
		{
			if (!flag)
			{
				throw new InvalidOperationException(name);
			}
			passed.Add(name);
		}
		static double Travel(ref Vector reference, double interval)
		{
			double num4 = 0.0;
			for (int i = 0; i < 100; i++)
			{
				if (!(reference.Length > 0.0))
				{
					break;
				}
				double num5 = num4;
				Vector val3 = ZoomCanvas.PanSpeed.Advance(ref reference, interval);
				num4 = num5 + val3.X;
			}
			return num4;
		}
	}

	internal async Task RunPerformanceProbeAsync(string reportPath)
	{
		string root = Path.GetDirectoryName(Path.GetFullPath(reportPath));
		Directory.CreateDirectory(root);
		string input = Path.Combine(root, "synthetic-4k.png");
		if (!File.Exists(input))
		{
			await Task.Run(() =>
			{
				byte[] array2 = new byte[33177600];
				for (int i = 0; i < 2160; i++)
				{
					for (int j = 0; j < 3840; j++)
					{
						int num3 = (i * 3840 + j) * 4;
						array2[num3] = (byte)(j % 251);
						array2[num3 + 1] = (byte)(i % 251);
						array2[num3 + 2] = (byte)((j + i) % 251);
						array2[num3 + 3] = byte.MaxValue;
					}
				}
				BitmapSource val = BitmapSource.Create(3840, 2160, 96.0, 96.0, PixelFormats.Bgra32, (BitmapPalette)null, (Array)array2, 15360);
				((Freezable)val).Freeze();
				PngBitmapEncoder val2 = new PngBitmapEncoder();
				((BitmapEncoder)val2).Frames.Add(BitmapFrame.Create(val));
				using FileStream fileStream = File.Create(input);
				((BitmapEncoder)val2).Save((Stream)fileStream);
			});
		}
		Process process = Process.GetCurrentProcess();
		try
		{
			Dictionary<string, object?> report = new Dictionary<string, object>
			{
				["RenderTier"] = RenderCapability.Tier >> 16,
				["LogicalProcessors"] = Environment.ProcessorCount
			};
			(int Width, int Height, BitmapSource Thumbnail) thumbnail = await Task.Run(() => ImageLoader.LoadThumbnail(input));
			PageDocument[] pages = (from n in Enumerable.Range(0, 24)
				select new PageDocument("压力图" + n, input, new CanvasPage(3840.0, 2160.0), (ImageSource)(object)thumbnail.Thumbnail, root)).ToArray();
			PageDocument[] array = pages;
			foreach (PageDocument item in array)
			{
				Pages.Add(item);
			}
			ImageLoader.PeakLoads = (ImageLoader.CompletedLoads = 0);
			Dictionary<string, object?> dictionary = report;
			dictionary["RapidPhotoSelection"] = await Measure(async () =>
			{
				await Task.WhenAll(pages.Select(PreviewPageAsync));
			});
			report["PeakConcurrentDecodes"] = ImageLoader.PeakLoads;
			report["CompletedDecodes"] = ImageLoader.CompletedLoads;
			report["LastSelectedPageWon"] = _activePage == pages[^1];
			ReturnLive(this, new RoutedEventArgs());
			await Task.Delay(300);
			dictionary = report;
			dictionary["Video4k30Synthetic"] = await Measure(async () =>
			{
				await Task.Run(async () =>
				{
					for (int n = 0; n < 180; n++)
					{
						byte[] array2 = ArrayPool<byte>.Shared.Rent(33177600);
						array2[0] = (byte)n;
						using CameraFrame frame = new CameraFrame(array2, 3840, 2160, _camera.Session);
						_camera.PublishDiagnosticFrame(frame);
						await Task.Delay(33);
					}
				});
			});
			report["Presented"] = _presenter?.Presented;
			ActivatePage(_demoPage, null);
			Pages.Clear();
			for (int num2 = 0; num2 < 1000; num2++)
			{
				Pages.Add(new PageDocument(num2.ToString(), null, new CanvasPage(2.0, 2.0), (ImageSource)(object)thumbnail.Thumbnail));
			}
			int notifications = 0;
			PropertyChangedEventHandler handler = (object? _, PropertyChangedEventArgs _) =>
			{
				notifications++;
			};
			Album.PropertyChanged += handler;
			Album.ToggleMulti();
			dictionary = report;
			dictionary["AlbumSelectAll1000"] = await Measure(() =>
			{
				Album.ToggleAll();
				return Task.CompletedTask;
			});
			Album.PropertyChanged -= handler;
			report["AlbumNotifications"] = notifications;
			Album.EndMulti();
			await File.WriteAllTextAsync(reportPath, JsonSerializer.Serialize(report, new JsonSerializerOptions
			{
				WriteIndented = true
			}));
		}
		finally
		{
			if (process != null)
			{
				((IDisposable)process).Dispose();
			}
		}
		async Task<object> Measure(Func<Task> action)
		{
			process.Refresh();
			long peak;
			long startPrivate = (peak = process.PrivateMemorySize64);
			TimeSpan cpu = process.TotalProcessorTime;
			long allocation = GC.GetTotalAllocatedBytes();
			Stopwatch elapsed = Stopwatch.StartNew();
			List<double> gaps = new List<double>();
			long last = Stopwatch.GetTimestamp();
			DispatcherTimer heartbeat = new DispatcherTimer((DispatcherPriority)5)
			{
				Interval = TimeSpan.FromMilliseconds(16L)
			};
			heartbeat.Tick += (object? _, EventArgs _) =>
			{
				long timestamp = Stopwatch.GetTimestamp();
				gaps.Add(Stopwatch.GetElapsedTime(last, timestamp).TotalMilliseconds);
				last = timestamp;
			};
			heartbeat.Start();
			CancellationTokenSource stop = new CancellationTokenSource();
			try
			{
				Task sample = Task.Run(async () =>
				{
					try
					{
						while (true)
						{
							process.Refresh();
							peak = Math.Max(peak, process.PrivateMemorySize64);
							await Task.Delay(20, stop.Token);
						}
					}
					catch (OperationCanceledException)
					{
					}
				});
				try
				{
					await action();
					await Task.Delay(200);
				}
				finally
				{
					heartbeat.Stop();
					stop.Cancel();
					await sample;
				}
				elapsed.Stop();
				process.Refresh();
				gaps.Sort();
				double totalSeconds = elapsed.Elapsed.TotalSeconds;
				double cpuPercent = (process.TotalProcessorTime - cpu).TotalSeconds / elapsed.Elapsed.TotalSeconds / (double)Environment.ProcessorCount * 100.0;
				double startPrivateMiB = (double)startPrivate / 1048576.0;
				double peakPrivateMiB = (double)peak / 1048576.0;
				double endPrivateMiB = (double)process.PrivateMemorySize64 / 1048576.0;
				double allocatedMiB = (double)(GC.GetTotalAllocatedBytes() - allocation) / 1048576.0;
				double inputHeartbeatP95Ms = ((gaps.Count == 0) ? 0.0 : gaps[(int)((double)(gaps.Count - 1) * 0.95)]);
				double inputHeartbeatMaxMs;
				if (gaps.Count != 0)
				{
					List<double> list = gaps;
					inputHeartbeatMaxMs = list[list.Count - 1];
				}
				else
				{
					inputHeartbeatMaxMs = 0.0;
				}
				return new
				{
					Seconds = totalSeconds,
					CpuPercent = cpuPercent,
					StartPrivateMiB = startPrivateMiB,
					PeakPrivateMiB = peakPrivateMiB,
					EndPrivateMiB = endPrivateMiB,
					AllocatedMiB = allocatedMiB,
					InputHeartbeatP95Ms = inputHeartbeatP95Ms,
					InputHeartbeatMaxMs = inputHeartbeatMaxMs
				};
			}
			finally
			{
				if (stop != null)
				{
					((IDisposable)stop).Dispose();
				}
			}
		}
	}

	private void RefreshPresetLabel()
	{
		ScanTuningState scanTuningState = ScanTuning.Load();
		_processingEnabled = scanTuningState.AutoQueue;
		int num = (int)(scanTuningState.AutoQueue ? scanTuningState.Options.Preset : ((ScanPreset)(-1)));
		string[] array = new string[4] { "自然作业", "自然作业", "纯净作业", "自然作业" };
		string text = ((num < 0) ? "不处理" : array[num]);
		ToolButton presetButton = PresetButton;
		object content = (((ContentControl)PhotoPresetButton).Content = text);
		((ContentControl)presetButton).Content = content;
		ToolButton presetButton2 = PresetButton;
		content = (((FrameworkElement)PhotoPresetButton).ToolTip = text + " · 选择处理预设");
		((FrameworkElement)presetButton2).ToolTip = content;
		foreach (ToolButton item in ((IEnumerable)((Panel)PresetChoices).Children).OfType<ToolButton>())
		{
			item.IsActive = int.Parse((string)((FrameworkElement)item).Tag) == num;
		}
	}

	private void ShowPresets(object sender, RoutedEventArgs e)
	{
		RefreshPresetLabel();
		PresetPopup.PlacementTarget = _photoMode ? (FrameworkElement)(object)PhotoProcessPopup : (FrameworkElement)(object)CaptureCard;
		UpdateLayout();
		RepositionFlyouts();
		UpdateLayout();
		FrameworkElement? placementTarget = PresetPopup.PlacementTarget;
		Point val = default;
		val = ((UIElement)placementTarget).TranslatePoint(val, (UIElement)(object)InterfaceLayer);
		double y = val.Y;
		((FrameworkElement)PresetChoicesScroll).MaxHeight = Math.Clamp(y - 60.0, 48.0, 208.0);
		ToggleFlyout(PresetPopup);
	}

	private void ChooseScanPreset(object sender, RoutedEventArgs e)
	{
		int num = int.Parse((string)((FrameworkElement)(Button)sender).Tag);
		try
		{
			ScanTuningState scanTuningState = ScanTuning.Load();
			if (num < 0)
			{
				ScanTuning.Save(scanTuningState with
				{
					AutoQueue = false
				});
			}
			else
			{
				ScanPreset preset = (ScanPreset)num;
				ScanTuning.Save(new ScanTuningState(ScanTuning.ForPreset(scanTuningState, preset)));
				ScanPreferences.Save((ScanPresetChoice)num);
			}
			RefreshPresetLabel();
			RefreshInteraction();
			PresetPopup.IsOpen = false;
		}
		catch (Exception ex)
		{
			Status.Text = "预设未保存：" + ex.Message;
		}
	}

	internal async Task CheckScanIsolationUiAsync(string reportPath, string source)
	{
		List<string> passed = new List<string>();
		List<double> gaps = new List<double>();
		long last = Stopwatch.GetTimestamp();
		DispatcherTimer timer = new DispatcherTimer((DispatcherPriority)5)
		{
			Interval = TimeSpan.FromMilliseconds(16L)
		};
		timer.Tick += (object? _, EventArgs _) =>
		{
			long timestamp = Stopwatch.GetTimestamp();
			gaps.Add(Stopwatch.GetElapsedTime(last, timestamp).TotalMilliseconds);
			last = timestamp;
		};
		timer.Start();
		string root = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath)), "fault-ui-pages");
		Directory.CreateDirectory(root);
		string path = Path.Combine(root, "paper.png");
		File.Copy(source, path, overwrite: true);
		string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
		(int Width, int Height, BitmapSource Thumbnail) meta = await Task.Run(() => ImageLoader.LoadThumbnail(path));
		bool killed = false;
		_scans.ObserveWorkerStages((ScanJob job) =>
		{
			if (!killed && job.LastStage == "detect-model-inference")
			{
				killed = true;
				using Process process = Process.GetProcessById(job.WorkerProcessId.Value);
				process.Kill(entireProcessTree: true);
			}
		});
		try
		{
			ReturnLive(this, new RoutedEventArgs());
			PageDocument first = Add("首张处理故障");
			PageDocument second = Add("故障后的下一张");
			int interactions = 0;
			Stopwatch watch = Stopwatch.StartNew();
			while (new ScanJob[2]
			{
				_scanJobs[first],
				_scanJobs[second]
			}.Any((ScanJob j) =>
			{
				string state = j.State;
				return (state == "等待处理" || state == "处理中") ? true : false;
			}))
			{
				if (watch.Elapsed.TotalSeconds > 30.0)
				{
					throw new TimeoutException();
				}
				ShowMenu(this, new RoutedEventArgs());
				CloseFlyouts();
				Surface.Zoom(1.001);
				interactions++;
				await Task.Delay(30);
			}
			await Task.Delay(50);
			Check(killed, "真实窗口中主动终止正在推理的算法进程");
			Check(IsVisible && !_closingCamera && interactions > 2 && gaps.Count > 2, "主窗口存活且菜单和画布持续响应");
			Check(!_photoMode && Pages.Contains(first) && Pages.Contains(second), "算法故障不切走实况或移除原图");
			Check(_scanJobs[first].Result?.Algorithm.Contains("worker-recovery") ?? false, "首张自动改用传统检测并完成");
			Check((object)_scanJobs[second].Result != null, "下一张继续排队完成");
			Check(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))) == hash, "原图哈希保持不变");
			await PreviewPageAsync(second);
			await SetScanVersionAsync(showProcessed: true);
			Check(second.ShowProcessed && _activeBitmap != null, "故障恢复后相册可查看完整处理版");
			await SetScanVersionAsync(showProcessed: false);
			Check(!second.ShowProcessed, "恢复后仍可返回原图");
		}
		finally
		{
			_scans.ObserveWorkerStages(null);
			timer.Stop();
		}
		gaps.Sort();
		File.WriteAllText(reportPath, JsonSerializer.Serialize(new
		{
			Passed = passed,
			UiTicks = gaps.Count,
			UiGapP95Ms = gaps.ElementAtOrDefault((int)((double)gaps.Count * 0.95)),
			UiGapMaxMs = gaps.DefaultIfEmpty().Max()
		}, new JsonSerializerOptions
		{
			WriteIndented = true
		}));
		PageDocument Add(string name)
		{
			PageDocument pageDocument = new PageDocument(name, path, new CanvasPage(meta.Width, meta.Height), (ImageSource)(object)meta.Thumbnail, root);
			AddCapturedPage(pageDocument, enqueue: true, ScanOptions.For(ScanPreset.OriginalColor));
			return pageDocument;
		}
		void Check(bool value, string name)
		{
			if (!value)
			{
				throw new InvalidOperationException(name);
			}
			passed.Add(name);
		}
	}

	private void ShowPhotoProcessing(object sender, RoutedEventArgs e)
	{
		RefreshPhotoProcessingStatus();
		RefreshInteraction();
		ToggleFlyout(PhotoProcessPopup);
	}

	private void RefreshPhotoProcessingStatus()
	{
		if (PhotoProcessStatus != null)
		{
			PageDocument activePage = _activePage;
			bool flag = !Album.IsMulti && !Album.IsBusy;
			ScanJob value = null;
			if (activePage != null)
			{
				_scanJobs.TryGetValue(activePage, out value);
			}
			string text = value?.State;
			bool flag2 = ((text == "等待处理" || text == "处理中") ? true : false);
			bool flag3 = flag2;
			bool processingEnabled = _processingEnabled;
			bool flag4 = activePage?.ProcessedPath != null;
			OriginalVersionAction.IsActive = activePage != null && !activePage.ShowProcessed;
			VersionAction.IsActive = activePage?.ShowProcessed ?? false;
			((UIElement)OriginalVersionAction).IsEnabled = flag && !_switchingVersion && activePage?.SourcePath != null;
			((UIElement)VersionAction).IsEnabled = (flag && !_switchingVersion) & flag4;
			((UIElement)ReprocessAction).Visibility = (Visibility)(flag3 ? 2 : 0);
			((UIElement)ReprocessAction).IsEnabled = (flag & processingEnabled) && activePage?.SourcePath != null;
			ContentControl val = ReprocessAction;
			string content;
			if ((value != null && value.State.StartsWith("处理失败")) || (value != null && value.State.StartsWith("已取消")))
			{
				content = "重试处理";
			}
			else
			{
				content = (flag4 ? "重新处理" : "开始处理");
			}
			((ContentControl)val).Content = content;
			((FrameworkElement)ReprocessAction).ToolTip = (processingEnabled ? "使用上方预设处理这张照片" : "先选择一个处理预设");
			((UIElement)CancelProcessAction).Visibility = (Visibility)((!flag3) ? 2 : 0);
			((UIElement)CancelProcessAction).IsEnabled = (flag & flag3) && (value == null || !value.Cancellation.IsCancellationRequested);
			((ContentControl)CancelProcessAction).Content = ((value != null && value.Cancellation.IsCancellationRequested) ? "正在取消…" : "取消处理");
			((UIElement)PhotoPresetButton).IsEnabled = flag;
			((ContentControl)PhotoProcessButton).Content = (flag3 ? "处理中" : "处理");
			PhotoProcessButton.Icon = (flag3 ? "Timer" : "Adjust");
			LineIcon photoStateIcon = PhotoStateIcon;
			string kind;
			if (flag3)
			{
				kind = "Timer";
			}
			else
			{
				kind = (flag4 ? "Check" : "Image");
			}
			photoStateIcon.Kind = kind;
			PaperLightReport paperLightReport = value?.Result?.PaperLight;
			string text2;
			if ((object)paperLightReport != null && paperLightReport.Applied)
			{
				text2 = "光照已增强";
			}
			else
			{
				text2 = (((object)paperLightReport != null) ? "已使用常规纯净" : "处理完成");
			}
			text2 += ((value != null && value.Result?.Algorithm.Contains("uncropped") == true) ? " · 保留整幅" : " · 原图保留");
			var val2 = PhotoProcessStatus;
			string text3;
			if (activePage == null)
			{
				text3 = "请选择照片";
			}
			else if (flag3)
			{
				text3 = value.State;
			}
			else if (value != null && value.State.StartsWith("处理失败"))
			{
				text3 = "处理失败 · 可重试";
			}
			else if (value != null && value.State.StartsWith("已取消"))
			{
				text3 = "已取消 · 原图保留";
			}
			else
			{
				text3 = (flag4 ? text2 : "原图 · 尚未处理");
			}
			((TextBlock)val2).Text = text3;
			TextBlock photoProcessStatus = PhotoProcessStatus;
			string obj = value?.State ?? PhotoProcessStatus.Text;
			string text4 = value?.RecoveryNote;
			((FrameworkElement)photoProcessStatus).ToolTip = obj + ((text4 != null) ? ("\n" + text4) : "") + (((object)paperLightReport != null && !paperLightReport.Applied) ? "\n额外光照增强暂不可用，本张已采用常规纯净效果。" : "");
			int num = Enumerable.Count(_scanJobs.Values, (ScanJob j) => j.State == "等待处理");
			int num2 = Enumerable.Count(_scanJobs.Values, (ScanJob j) => j.State == "处理中");
			PhotoQueueStatus.Text = $"队列 · {num} 等待 / {num2} 处理中";
			((UIElement)PhotoQueueStatus).Visibility = (Visibility)((num + num2 <= 0) ? 2 : 0);
		}
	}

	private void InitializeScanning()
	{
		Pages.CollectionChanged += (object? _, NotifyCollectionChangedEventArgs e) =>
		{
			object obj;
			if (e.Action != NotifyCollectionChangedAction.Reset)
			{
				IList? oldItems = e.OldItems;
				obj = ((oldItems != null) ? oldItems.Cast<PageDocument>().ToArray() : null) ?? Array.Empty<PageDocument>();
			}
			else
			{
				obj = _scanJobs.Keys.ToArray();
			}
			PageDocument[] array = (PageDocument[])obj;
			foreach (PageDocument key in array)
			{
				if (_scanJobs.Remove(key, out ScanJob value))
				{
					string state = value.State;
					if ((state == "等待处理" || state == "处理中") ? true : false)
					{
						value.Cancellation.Cancel();
					}
				}
			}
		};
		_scans.Changed += (ScanJob job) =>
		{
			if (!_closingCamera && !Dispatcher.HasShutdownStarted)
			{
				Dispatcher.BeginInvoke((DispatcherPriority)4, (Delegate)(Func<Task>)(async () =>
				{
					if (!_closingCamera)
					{
						PageDocument key = _scanJobs.FirstOrDefault((KeyValuePair<PageDocument, ScanJob> pair) => pair.Value == job).Key;
						if (key != null)
						{
							bool num = job.State == "处理完成" && (object)job.Result != null && key.ProcessedPath != job.Result.Output;
							key.ScanState = job.State;
							if (num)
							{
								key.ProcessedPath = job.Result.Output;
								key.ProcessedPage = null;
								if (_activePage != key)
								{
									key.ShowProcessed = true;
								}
							}
							ScanStatus.Text = $"{Enumerable.Count(_scanJobs.Values, (ScanJob j) => j.State == "等待处理")} 等待 · {Enumerable.Count(_scanJobs.Values, (ScanJob j) => j.State == "处理中")} 处理中";
							((UIElement)ScanQueueSummary).Visibility = (Visibility)((!_scanJobs.Values.Any((ScanJob j) =>
							{
								string state = j.State;
								return (state == "等待处理" || state == "处理中") ? true : false;
							}) && !job.State.StartsWith("处理失败")) ? 2 : 0);
							((FrameworkElement)ScanStatus).ToolTip = $"处理期间进程私有内存采样峰值 {job.PeakProcessMiB:0.0}MiB（非算法独占）";
							RefreshPhotoProcessingStatus();
							RefreshInteraction();
							if (num && _photoMode && _activePage == key && _requestedPage == null)
							{
								await SetScanVersionAsync(showProcessed: true);
							}
						}
					}
				}));
			}
		};
	}

	private void SubmitScan(PageDocument page, ScanOptions options, bool captured = false)
	{
		if (!captured && (Album.IsMulti || Album.IsBusy))
		{
			return;
		}
		if (page.SourcePath == null)
		{
			Status.Text = "示例页不能扫描，请拍照或导入图片";
			return;
		}
		bool flag = _scanJobs.TryGetValue(page, out ScanJob value);
		if (flag)
		{
			string state = value.State;
			bool flag2 = ((state == "等待处理" || state == "处理中") ? true : false);
			flag = flag2;
		}
		if (flag)
		{
			Status.Text = "这张照片已在队列中";
			return;
		}
		ScanJob scanJob = new ScanJob(page.SourcePath, page.ScanRoot, options);
		_scanJobs[page] = scanJob;
		if (!_scans.TrySubmit(scanJob))
		{
			_scanJobs.Remove(page);
			page.ScanState = "队列已满，原图保留，可稍后重试";
			Status.Text = page.ScanState;
		}
		else
		{
			page.ScanState = "等待处理";
		}
		RefreshInteraction();
	}

	private void Reprocess(object sender, RoutedEventArgs e)
	{
		ScanTuningState scanTuningState = ScanTuning.Load();
		if (!scanTuningState.AutoQueue)
		{
			Status.Text = "先选择一个处理预设";
		}
		else if (_activePage != null)
		{
			SubmitScan(_activePage, scanTuningState.Options);
		}
		else
		{
			Status.Text = "先打开要处理的照片";
		}
	}

	private async void ShowOriginalVersion(object sender, RoutedEventArgs e)
	{
		if (_activePage?.ShowProcessed ?? false)
		{
			await SetScanVersionAsync(showProcessed: false);
		}
	}

	private async void ShowProcessedVersion(object sender, RoutedEventArgs e)
	{
		PageDocument activePage = _activePage;
		if (activePage != null && !activePage.ShowProcessed && activePage.ProcessedPath != null)
		{
			await SetScanVersionAsync(showProcessed: true);
		}
	}

	private async void ToggleScanVersion(object sender, RoutedEventArgs e)
	{
		MainWindow mainWindow = this;
		PageDocument? activePage = _activePage;
		await mainWindow.SetScanVersionAsync(activePage == null || !activePage.ShowProcessed);
	}

	private async Task SetScanVersionAsync(bool showProcessed)
	{
		PageDocument page = _activePage;
		if (page?.SourcePath == null || Album.IsMulti || Album.IsBusy || _switchingVersion)
		{
			return;
		}
		long request = ++_loadVersion;
		_switchingVersion = true;
		RefreshInteraction();
		try
		{
			_requestedPage = null;
			(BitmapSource, string) tuple = await _imageRequests.RunAsync((CancellationToken ct) =>
			{
				ScanVersion scanVersion = ScanQueue.Versions(page.ScanRoot, page.SourcePath).LastOrDefault();
				if (showProcessed && (object)scanVersion == null)
				{
					throw new InvalidOperationException("尚无处理版，请先扫描");
				}
				if (showProcessed)
				{
					using FileStream source = File.OpenRead(page.SourcePath);
					if (Convert.ToHexString(SHA256.HashData(source)) != scanVersion.SourceHash)
					{
						throw new InvalidOperationException("原图已改变，请重新处理");
					}
				}
				ct.ThrowIfCancellationRequested();
				return (Bitmap: ImageLoader.Load(showProcessed ? scanVersion.Output : page.SourcePath), Path: scanVersion?.Output);
			});
			if (request == _loadVersion && _activePage == page && !Album.IsMulti && Pages.Contains(page))
			{
				page.ProcessedPath = tuple.Item2;
				page.ShowProcessed = showProcessed;
				ActivatePage(page, tuple.Item1, playFeedback: false);
				RefreshPhotoProcessingStatus();
			}
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex2) when (ImageError(ex2))
		{
			if (request == _loadVersion)
			{
				Status.Text = "切换未完成，已保留当前画面：" + ex2.Message;
			}
		}
		finally
		{
			_switchingVersion = false;
			RefreshInteraction();
		}
	}

	private void CancelScan(object sender, RoutedEventArgs e)
	{
		if (_activePage != null && _scanJobs.TryGetValue(_activePage, out ScanJob value))
		{
			value.Cancellation.Cancel();
			_activePage.ScanState = "正在取消…";
			RefreshPhotoProcessingStatus();
			RefreshInteraction();
		}
	}

	internal async Task ProbeScanningAsync(string input, string report)
	{
		string root = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(report)), "scan-ui-" + Guid.NewGuid().ToString("N").Substring(0, 6));
		Directory.CreateDirectory(root);
		string source = Path.Combine(root, "原始样本" + Path.GetExtension(input));
		File.Copy(input, source);
		BitmapSource val = await Task.Run(() => ImageLoader.Load(source));
		PageDocument page = new PageDocument("扫描测试", source, new CanvasPage(val.PixelWidth, val.PixelHeight), (ImageSource)(object)ImageLoader.CreateThumbnail(val), root);
		Pages.Add(page);
		ReturnLive(this, new RoutedEventArgs());
		for (int n = 0; n < 50; n++)
		{
			if (_camera.HasFreshFrame)
			{
				break;
			}
			await Task.Delay(100);
		}
		List<double> gaps = new List<double>();
		long last = Stopwatch.GetTimestamp();
		DispatcherTimer timer = new DispatcherTimer((DispatcherPriority)5)
		{
			Interval = TimeSpan.FromMilliseconds(16L)
		};
		timer.Tick += (object? _, EventArgs _) =>
		{
			long timestamp = Stopwatch.GetTimestamp();
			gaps.Add((double)(timestamp - last) * 1000.0 / (double)Stopwatch.Frequency);
			last = timestamp;
		};
		timer.Start();
		Stopwatch started = Stopwatch.StartNew();
		long frames = _camera.Received;
		SubmitScan(page, ScanOptions.For(ScanPreset.Comfortable));
		while (true)
		{
			string state = _scanJobs[page].State;
			if ((!(state == "等待处理") && !(state == "处理中")) || 1 == 0)
			{
				break;
			}
			if (started.Elapsed.TotalSeconds > 30.0)
			{
				throw new TimeoutException("Pipeline did not finish");
			}
			await Task.Delay(20);
		}
		await Task.Delay(100);
		ScanJob first = _scanJobs[page];
		await PreviewPageAsync(page);
		ToggleScanVersion(this, new RoutedEventArgs());
		await Task.Delay(250);
		bool switched = page.ShowProcessed && _activePage == page;
		ToggleScanVersion(this, new RoutedEventArgs());
		await Task.Delay(250);
		bool original = !page.ShowProcessed;
		ReturnLive(this, new RoutedEventArgs());
		SubmitScan(page, ScanOptions.For(ScanPreset.Pencil));
		while (true)
		{
			string state = _scanJobs[page].State;
			if ((!(state == "等待处理") && !(state == "处理中")) || 1 == 0)
			{
				break;
			}
			if (started.Elapsed.TotalSeconds > 30.0)
			{
				throw new TimeoutException();
			}
			await Task.Delay(20);
		}
		await Task.Delay(100);
		timer.Stop();
		int burstPages = Pages.Count;
		Stopwatch burstClock = Stopwatch.StartNew();
		((RangeBase)CaptureModeSlider).Value = 0.0;
		ScanTuning.Save(new ScanTuningState(ScanOptions.For(ScanPreset.Comfortable)));
		RefreshPresetLabel();
		for (int n = 0; n < 100; n++)
		{
			if (!_cameraBusy && _camera.HasFreshFrame)
			{
				break;
			}
			await Task.Delay(100);
		}
		bool scanShutter = ((UIElement)ShutterButton).IsEnabled;
		if (_camera.HasFreshFrame)
		{
			await TakePhotoAsync();
			await TakePhotoAsync();
		}
		var value = new
		{
			FirstState = first.State,
			SecondState = _scanJobs[page].State,
			OriginalSwitch = original,
			ProcessedSwitch = switched,
			Versions = ScanQueue.Versions(root, source).Length,
			UiTicks = gaps.Count,
			UiGapMaxMs = gaps.DefaultIfEmpty().Max(),
			UiGapP95Ms = gaps.Order().ElementAtOrDefault((int)((double)gaps.Count * 0.95)),
			CaptureFramesDuring = _camera.Received - frames,
			TotalMs = started.Elapsed.TotalMilliseconds,
			FirstProcessingMs = first.ProcessingMs,
			FirstProcessPrivatePeakMiB = first.PeakProcessMiB,
			ScanShutterEnabled = scanShutter,
			ScanBurstAdded = Pages.Count - burstPages,
			BurstRemainsLive = !_photoMode,
			BurstCaptureMs = burstClock.Elapsed.TotalMilliseconds
		};
		File.WriteAllText(report, JsonSerializer.Serialize(value, new JsonSerializerOptions
		{
			WriteIndented = true
		}));
	}

	private void RefreshShutterPresentation()
	{
		if (ShutterButton == null || TimerButton == null)
		{
			return;
		}
		bool flag = (int)((RangeBase)CaptureModeSlider).Value == 1;
		((UIElement)TimerButton).Visibility = (Visibility)((!flag) ? 2 : 0);
		((UIElement)TimerButton).IsEnabled = _countdown == null && !_takingPhoto;
		((FrameworkElement)TimerButton).ToolTip = $"拍摄间隔 {_delaySeconds} 秒 · 设置间隔";
		var val = ModeText;
		string text;
		if (_countdown == null)
		{
			if (flag)
			{
				text = $"{_delaySeconds} 秒 · 轻触开始";
			}
			else
			{
				text = ((((RangeBase)CaptureModeSlider).Value == 2.0) ? "自动 · 待开放" : "轻触拍照");
			}
		}
		else
		{
			text = (_countdown.IsCancellationRequested ? "正在停止…" : "拍摄中 · 点按停止");
		}
		((TextBlock)val).Text = text;
		var val2 = ShutterButton;
		object toolTip;
		if (_countdown != null)
		{
			toolTip = "停止间隔拍摄 · 空格";
		}
		else
		{
			toolTip = (flag ? $"每 {_delaySeconds} 秒拍摄 · 空格开始" : "拍照 · 空格");
		}
		((FrameworkElement)val2).ToolTip = toolTip;
		ShutterButton.IsRunning = _countdown != null;
		CaptureButton shutterButton = ShutterButton;
		string text2;
		if (_countdown != null)
		{
			text2 = "停止间隔拍摄";
		}
		else
		{
			text2 = (flag ? "开始间隔拍摄" : "拍照");
		}
		AutomationProperties.SetName((DependencyObject)(object)shutterButton, text2);
		string text3 = ((flag && !_photoMode && (int)WindowState != 1 && !_closingCamera && SystemParameters.ClientAreaAnimation) ? "Timed" : null);
		if (!object.Equals(((FrameworkElement)ShutterButton).Tag, text3))
		{
			((FrameworkElement)ShutterButton).Tag = text3;
		}
		foreach (ToolButton item in ((IEnumerable)((Panel)TimerChoices).Children).OfType<ToolButton>())
		{
			item.IsActive = int.Parse((string)((FrameworkElement)item).Tag) == _delaySeconds;
		}
	}

	private void ShowDelayChoices(object sender, RoutedEventArgs e)
	{
		RefreshShutterPresentation();
		ToggleFlyout(TimerPopup);
	}

	private void ChooseDelay(object sender, RoutedEventArgs e)
	{
		int num = int.Parse((string)((FrameworkElement)(Button)sender).Tag);
		try
		{
			ShutterPreferences.SaveDelay(num);
			_delaySeconds = num;
			TimerPopup.IsOpen = false;
			RefreshShutterPresentation();
		}
		catch (Exception ex)
		{
			Status.Text = "延时时长未保存：" + ex.Message;
		}
	}

	private void CancelTimedShutter(bool feedback = false)
	{
		CancellationTokenSource? countdown = _countdown;
		if (countdown == null)
		{
			return;
		}
		try
		{
			if (!countdown.IsCancellationRequested)
			{
				countdown.Cancel();
				RefreshShutterPresentation();
			}
		}
		catch (ObjectDisposedException)
		{
			// 倒计时任务已经结束并释放了取消源：清掉残留引用，避免关闭窗口等路径重复触发崩溃。
			if (_countdown == countdown)
			{
				_countdown = null;
				RefreshShutterPresentation();
			}
		}
	}

	private void SetCountdownNumber(int seconds)
	{
		((ContentControl)ShutterButton).Content = seconds.ToString();
		object obj = ((FrameworkTemplate)((Control)ShutterButton).Template).FindName("Counter", (FrameworkElement)(object)ShutterButton);
		FrameworkElement val = (FrameworkElement)((obj is FrameworkElement) ? obj : null);
		if (val == null || !SystemParameters.ClientAreaAnimation)
		{
			return;
		}
		((UIElement)val).BeginAnimation(UIElement.OpacityProperty, (AnimationTimeline)new DoubleAnimation(0.45, 1.0, TimeSpan.FromMilliseconds(180L))
		{
			FillBehavior = (FillBehavior)1
		});
		Transform renderTransform = ((UIElement)val).RenderTransform;
		ScaleTransform val2 = (ScaleTransform)(object)((renderTransform is ScaleTransform) ? renderTransform : null);
		if (val2 != null)
		{
			if (((Freezable)val2).IsFrozen)
			{
				val2 = (ScaleTransform)(object)(((UIElement)val).RenderTransform = (Transform)(object)val2.Clone());
			}
			DoubleAnimation val4 = new DoubleAnimation(1.14, 1.0, TimeSpan.FromMilliseconds(220L))
			{
				EasingFunction = (IEasingFunction)new QuadraticEase
				{
					EasingMode = (EasingMode)1
				},
				FillBehavior = (FillBehavior)1
			};
			((Animatable)val2).BeginAnimation(ScaleTransform.ScaleXProperty, (AnimationTimeline)(object)val4);
			((Animatable)val2).BeginAnimation(ScaleTransform.ScaleYProperty, (AnimationTimeline)(object)val4);
		}
	}

	private async Task ReleaseShutterAsync()
	{
		if (_countdown != null)
		{
			CancelTimedShutter(feedback: true);
		}
		else
		{
			if (!((UIElement)ShutterButton).IsEnabled || !CaptureWanted || _takingPhoto)
			{
				return;
			}
			TimerPopup.IsOpen = false;
			PresetPopup.IsOpen = false;
			if ((int)((RangeBase)CaptureModeSlider).Value == 1)
			{
				long round = _captureRoundId;
				CancellationTokenSource countdown = (_countdown = new CancellationTokenSource());
				RefreshShutterPresentation();
				try
				{
					bool captureFailed = false;
					await ShutterCountdown.RepeatAsync(TimeSpan.FromSeconds((long)_delaySeconds), SetCountdownNumber, () => round == _captureRoundId && CaptureWanted && !Album.IsMulti && !Album.IsBusy && !_cameraBusy && !_takingPhoto && _camera.HasFreshFrame && (int)((RangeBase)CaptureModeSlider).Value == 1, async () =>
					{
						((ContentControl)ShutterButton).Content = "…";
						bool flag = await TakePhotoAsync();
						captureFailed = !flag;
						return flag;
					}, countdown.Token);
					if (!captureFailed && !_closingCamera)
					{
						Status.Text = "间隔拍摄已停止，请确认相机画面后再开始";
					}
					return;
				}
				catch (OperationCanceledException) when (countdown.IsCancellationRequested)
				{
					if (CaptureWanted)
					{
						Status.Text = "已停止间隔拍摄";
					}
					return;
				}
				catch (Exception ex2)
				{
					Status.Text = "间隔拍摄未完成：" + ex2.Message;
					return;
				}
				finally
				{
					if (_countdown == countdown)
					{
						_countdown = null;
						((ContentControl)ShutterButton).Content = null;
						RefreshShutterPresentation();
						UpdateShutter();
					}
					countdown.Dispose();
				}
			}
			await TakePhotoAsync();
		}
	}

	private WsDrawZoomHost? _dxZoom;

	private WsDrawCompareHost? _dxCompare;

	private CompareChromeLayer? _dxCompareChrome;

	private WsDrawAirspacePopup? _dxPopup;

	private bool _dxPopupSingle;

	private bool _dxPopupCompare;

	internal WsDrawZoomHost? DxOverlayHost => _dxZoom;

	internal WsDrawCompareHost? DxCompareHost => _dxCompare;

	internal CompareChromeLayer? DxCompareChrome => _dxCompareChrome;

	internal bool DxOverlayActiveForTest => _dxZoom?.IsActive == true;

	internal bool DxCompareActiveForTest => _dxCompare?.IsActive == true;

	/// <summary>设置页“性能”检测读取的实时计数器（相机交付、DX 渲染统计与硬件加速状态）。</summary>
	internal PerformanceCounters GetPerformanceCounters()
	{
		return new PerformanceCounters(
			_camera.Received,
			_presenter?.Presented ?? 0L,
			_presenter?.BusySkipped ?? 0L,
			_presenter?.UploadMilliseconds ?? 0.0,
			_presenter?.Enabled == true,
			_dxZoom?.IsActive == true,
			_dxZoom?.IsActive == true ? _dxZoom.GetStats() : null,
			WsDrawCanvasHost.IsHardwareAvailable);
	}

	internal bool DxPopupActiveForTest => _dxPopup?.IsActive == true;

	internal WsDrawAirspacePopup? DxPopupForTest => _dxPopup;

	/// <summary>单页/对比两处 DX 接管共用同一个透明浮层窗口：任一接管即开启；对比接管时附加窗格隔框/角标/标题条层。</summary>
	private void RefreshDxPopup()
	{
		try
		{
			WsDrawAirspacePopup? popup = _dxPopup;
			if (popup == null)
			{
				return;
			}
			if (_dxPopupCompare)
			{
				_dxCompareChrome?.SetActive(true);
				popup.ExtraLayout = delegate
				{
					_dxCompareChrome?.Update();
				};
				popup.SetExtra(_dxCompareChrome, CompareViewHost.PaneGridElement);
			}
			else
			{
				popup.ExtraLayout = null;
				popup.SetExtra(null, null);
				_dxCompareChrome?.SetActive(false);
			}
			bool any = _dxPopupSingle || _dxPopupCompare;
			popup.SetActive(any);
			if (any)
			{
				popup.ForcePlaceNow();
			}
		}
		catch (Exception)
		{
		}
	}

	/// <summary>阶段② D5：仅当 WS_INK_DX=1 时给单页画布与对比区挂 DX 覆盖层（默认完全关闭，不改变正式路径）。</summary>
	private void InitializeDxOverlay()
	{
		try
		{
			if (!WsDrawCanvasHost.IsExperimentEnabled)
			{
				return;
			}
			_dxZoom = new WsDrawZoomHost();
			HostLayout.Children.Insert(1, _dxZoom);
			_dxPopup = new WsDrawAirspacePopup(this, HostLayout, InterfaceLayer);
			_dxPopup.KeyForwarded = delegate(KeyEventArgs e)
			{
				OnKeyDown(this, e);
			};
			_dxZoom.ActiveChanged += delegate(bool on)
			{
				// DX 接管时把浮层搬进透明 Popup（解决子窗口空气域遮挡）；回退时搬回原层级
				_dxPopupSingle = on;
				RefreshDxPopup();
			};
			_dxZoom.Attach(Surface);

			_dxCompare = new WsDrawCompareHost();
			_dxCompareChrome = new CompareChromeLayer(CompareViewHost);
			CompareViewHost.InstallDxOverlay(_dxCompare);
			_dxCompare.ActiveChanged += delegate(bool on)
			{
				_dxPopupCompare = on;
				RefreshDxPopup();
			};
			_dxCompare.Attach(CompareViewHost);

			Closed += delegate
			{
				try
				{
					_dxPopup?.Dispose();
				}
				catch (Exception)
				{
				}
				_dxZoom?.Detach();
				_dxCompare?.Detach();
			};
		}
		catch (Exception)
		{
			_dxZoom = null;
			_dxCompare = null;
		}
	}

	public MainWindow(bool initializeCamera = true)
	{
		MainWindow mainWindow = this;
		InitializeComponent();
		InitializeInterfaceScale();
		InitializeAnnotations();
		InitializeDxOverlay();
		CompareViewHost.Store = _annotationStore;
		CompareViewHost.RotationProvider = (BitmapSource bitmap) => PreviewRotation(bitmap.PixelWidth, bitmap.PixelHeight);
		CompareViewHost.ExitRequested += delegate
		{
			CloseCompare();
		};
		CompareViewHost.StateChanged += RefreshAnnotationButtons;
		InitializePanelLayout();
		RefreshPresetLabel();
		InitializeCameraUi();
		RefreshShutterPresentation();
		InitializeScanning();
		AlbumView[] array = new AlbumView[2] { LeftAlbumView, RightAlbumView };
		foreach (AlbumView obj in array)
		{
			obj.Session = Album;
			obj.PreviewRequested += async (PageDocument page) =>
			{
				await mainWindow.PreviewPageAsync(page);
			};
			obj.ReturnLiveRequested += () =>
			{
				mainWindow.ReturnLive(mainWindow, new RoutedEventArgs());
			};
			obj.ExportRequested += async () =>
			{
				await mainWindow.ExportMarkedAsync();
			};
			obj.RemoveRequested += HideMarked;
			obj.HideOneRequested += (PageDocument page) =>
			{
				mainWindow.HidePhoto(page);
			};
			obj.SaveOneRequested += async (PageDocument page) =>
			{
				await mainWindow.SaveAlbumPhotoAsync(page);
			};
			obj.DeleteOneRequested += async (PageDocument page) =>
			{
				await mainWindow.DeleteAlbumPhotosAsync(new _003C_003Ez__ReadOnlySingleElementList<PageDocument>(page));
			};
			obj.DeleteMarkedRequested += async () =>
			{
				await mainWindow.DeleteAlbumPhotosAsync(mainWindow.Album.Marked);
			};
			obj.PhotoDraggedOut += (PageDocument page) =>
			{
				_ = mainWindow.HandlePhotoDraggedOutAsync(page);
			};
		}
		DataContext = this;
		Album.PropertyChanged += (object? _, PropertyChangedEventArgs _) =>
		{
			if (mainWindow.Album.IsMulti && !mainWindow._wasMulti)
			{
				mainWindow._loadVersion++;
			}
			mainWindow._wasMulti = mainWindow.Album.IsMulti;
			mainWindow.RefreshInteraction();
		};
		Pages.CollectionChanged += (object? _, NotifyCollectionChangedEventArgs args) =>
		{
			if (args.Action == NotifyCollectionChangedAction.Reset)
			{
				mainWindow._captureRound.Clear();
			}
			else if (args.OldItems != null)
			{
				foreach (PageDocument oldItem in args.OldItems)
				{
					mainWindow._captureRound.Remove(oldItem);
				}
			}
			mainWindow.UpdatePageNumber();
			mainWindow.RefreshInteraction();
		};
		Surface.ShowLivePreview(_livePage);
		Surface.SetAnnotationDocument(_liveAnnotationDocument);
		UpdatePageNumber();
		RefreshInteraction();
		Loaded += async (object _, RoutedEventArgs _) =>
		{
			try
			{
				mainWindow.SetFullScreen(fullScreen: true);
				mainWindow.ReturnLive(mainWindow, new RoutedEventArgs());
				if (initializeCamera)
				{
					await mainWindow.InitializeCameraAsync();
				}
			}
			catch (Exception error)
			{
				CrashJournal.Write("main-loaded", error);
			}
		};
	}

	private void Fit(object sender, RoutedEventArgs e)
	{
		Surface.Fit();
	}

	private void ActualSize(object sender, RoutedEventArgs e)
	{
		Surface.ActualSize();
	}

	private void ZoomIn(object sender, RoutedEventArgs e)
	{
		Surface.Zoom(1.25);
	}

	private void ZoomOut(object sender, RoutedEventArgs e)
	{
		Surface.Zoom(0.8);
	}

	private void ShowDemo(object sender, RoutedEventArgs e)
	{
		_loadVersion++;
		if (!Pages.Contains(_demoPage))
		{
			Pages.Add(_demoPage);
		}
		ActivatePage(_demoPage, null);
	}

	private async void OpenImage(object sender, RoutedEventArgs e)
	{
		if (Album.IsBusy || Album.IsMulti)
		{
			return;
		}
		CloseDockPanelsExcept(null);
		OpenFileDialog picker = new OpenFileDialog
		{
			Filter = "图片|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff",
			Multiselect = true
		};
		if (((CommonDialog)picker).ShowDialog((Window)(object)this) != true)
		{
			return;
		}
		long version = ++_loadVersion;
		int failed = 0;
		int added = 0;
		PageDocument first = null;
		Album.IsBusy = true;
		try
		{
			foreach (string path in ((FileDialog)picker).FileNames.Distinct(StringComparer.OrdinalIgnoreCase))
			{
				Status.Text = $"正在导入 {added + failed + 1} / {((FileDialog)picker).FileNames.Length}…";
				PageDocument pageDocument = Pages.FirstOrDefault((PageDocument p) => string.Equals(p.SourcePath, path, StringComparison.OrdinalIgnoreCase));
				if (pageDocument != null)
				{
					if (first == null)
					{
						first = pageDocument;
					}
					continue;
				}
				try
				{
					(int, int, BitmapSource) tuple = await Task.Run(() => ImageLoader.LoadThumbnail(path));
					PageDocument pageDocument2 = new PageDocument(Path.GetFileName(path), path, new CanvasPage(tuple.Item1, tuple.Item2), (ImageSource)(object)tuple.Item3);
					Pages.Add(pageDocument2);
					if (first == null)
					{
						first = pageDocument2;
					}
					added++;
				}
				catch (Exception e2) when (ImageError(e2))
				{
					failed++;
				}
				if (!_closingCamera)
				{
					continue;
				}
				return;
			}
			if (version == _loadVersion && first != null)
			{
				BitmapSource image = await _imageRequests.RunAsync((CancellationToken _) => ImageLoader.Load(first.DisplayPath));
				if (version == _loadVersion)
				{
					ActivatePage(first, image);
				}
			}
			if (version == _loadVersion)
			{
				Status.Text = $"已导入 {added} 张" + ((failed > 0) ? $" · {failed} 张无法读取，当前画面已保留" : "");
			}
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex2) when (ImageError(ex2))
		{
			if (version == _loadVersion)
			{
				Status.Text = "打开失败，已保留当前画面：" + ex2.Message;
			}
		}
		finally
		{
			Album.IsBusy = false;
		}
	}

	private void ActivatePage(PageDocument document, BitmapSource? image, bool playFeedback = true)
	{
		ClearComparePending();
		if (document.ShowProcessed && image != null && (document.ProcessedPage == null || document.ProcessedPage.PixelWidth != (double)image.PixelWidth || document.ProcessedPage.PixelHeight != (double)image.PixelHeight))
		{
			document.ProcessedPage = new CanvasPage(image.PixelWidth, image.PixelHeight);
		}
		bool flag = _activePage != document;
		Surface.ShowPage(document.ShowProcessed ? (document.ProcessedPage ?? document.Page) : document.Page, image);
		_activePage = document;
		_activeBitmap = image;
		Album.SetCurrent(document);
		if (IsLoaded & playFeedback & flag)
		{
			SoundFeedback.Play(SoundCue.Page);
		}
		LeftAlbumView.ScrollTo(document);
		RightAlbumView.ScrollTo(document);
		Status.Text = string.Empty;
		SetPhotoMode(photo: true);
		AttachAnnotationsAsync(document);
	}

	private async Task PreviewPageAsync(PageDocument document)
	{
		if (Album.IsMulti || Album.IsBusy || !Pages.Contains(document))
		{
			return;
		}
		if (_compareActive)
		{
			CloseCompare();
		}
		ClearComparePending();
		long version = ++_loadVersion;
		_requestedPage = document;
		_imageRequests.Cancel();
		if (document == _activePage)
		{
			_requestedPage = null;
			Status.Text = string.Empty;
			return;
		}
		Status.Text = "正在打开页面…";
		try
		{
			if (document.SourcePath != null && document.ProcessedPath == null)
			{
				ScanVersion scanVersion = await Task.Run(() => ScanQueue.Versions(document.ScanRoot, document.SourcePath).LastOrDefault());
				if (version != _loadVersion || _closingCamera)
				{
					return;
				}
				if (document.ProcessedPath == null && (object)scanVersion != null)
				{
					document.ProcessedPath = scanVersion.Output;
					document.ShowProcessed = true;
				}
			}
			string path = document.DisplayPath;
			BitmapSource val = ((document.SourcePath != null) ? (await _imageRequests.RunAsync((CancellationToken _) => ImageLoader.Load(path))) : null);
			BitmapSource image = val;
			if (version != _loadVersion || _closingCamera)
			{
				return;
			}
			if (document.SourcePath != null && path != document.DisplayPath)
			{
				image = await _imageRequests.RunAsync((CancellationToken _) => ImageLoader.Load(document.DisplayPath));
			}
			if (version == _loadVersion && Pages.Contains(document))
			{
				ActivatePage(document, image);
			}
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception ex2) when (ImageError(ex2))
		{
			if (version == _loadVersion)
			{
				Status.Text = "打开失败，已保留原页：" + ex2.Message;
			}
		}
		finally
		{
			if (version == _loadVersion)
			{
				_requestedPage = null;
			}
		}
	}

	private static bool ImageError(Exception e)
	{
		if (e is IOException || e is UnauthorizedAccessException || e is NotSupportedException || e is ArgumentException || e is InvalidOperationException || e is COMException)
		{
			return true;
		}
		return false;
	}

	private async Task ExportMarkedAsync()
	{
		if (!Album.CanAct)
		{
			return;
		}
		OpenFolderDialog picker = new OpenFolderDialog
		{
			Title = "选择导出文件夹"
		};
		if (((CommonDialog)picker).ShowDialog((Window)(object)this) != true)
		{
			return;
		}
		PageDocument[] array = Album.Marked.ToArray();
		Album.IsBusy = true;
		Status.Text = $"正在导出 {array.Length} 项…";
		try
		{
			BatchExportItem[] items = array.Select((PageDocument p) => new BatchExportItem(p.Title, p.SourcePath, (p.SourcePath == null) ? RenderOriginalDemo(p) : null)).ToArray();
			BatchExportResult batchExportResult = await Task.Run(() => BatchExporter.Export(items, picker.FolderName));
			Status.Text = $"已导出 {batchExportResult.Exported} 项" + ((batchExportResult.Failed.Count == 0) ? "，原文件未改动" : $"，{batchExportResult.Failed.Count} 项失败（请检查源文件和文件夹权限）");
		}
		catch (Exception ex) when (ImageError(ex))
		{
			Status.Text = "导出失败：" + ex.Message;
		}
		finally
		{
			Album.IsBusy = false;
		}
	}

	private static byte[] RenderOriginalDemo(PageDocument document)
	{
		int num = (int)document.Page.PixelWidth;
		int num2 = (int)document.Page.PixelHeight;
		DrawingVisual val = new DrawingVisual();
		DrawingContext val2 = val.RenderOpen();
		try
		{
			val2.DrawImage(document.Thumbnail, new Rect(0.0, 0.0, (double)num, (double)num2));
		}
		finally
		{
			((IDisposable)val2)?.Dispose();
		}
		RenderTargetBitmap val3 = new RenderTargetBitmap(num, num2, 96.0, 96.0, PixelFormats.Pbgra32);
		val3.Render((Visual)(object)val);
		PngBitmapEncoder val4 = new PngBitmapEncoder();
		((BitmapEncoder)val4).Frames.Add(BitmapFrame.Create((BitmapSource)(object)val3));
		using MemoryStream memoryStream = new MemoryStream();
		((BitmapEncoder)val4).Save((Stream)memoryStream);
		return memoryStream.ToArray();
	}

	internal void SetFullScreen(bool fullScreen)
	{
		if (fullScreen != _fullScreen)
		{
			if (fullScreen)
			{
				_previousState = WindowState;
				WindowState = (WindowState)0;
				WindowStyle = (WindowStyle)0;
				ResizeMode = (ResizeMode)0;
				WindowState = (WindowState)2;
			}
			else
			{
				WindowState = (WindowState)0;
				WindowStyle = (WindowStyle)1;
				ResizeMode = (ResizeMode)2;
				WindowState = _previousState;
			}
			_fullScreen = fullScreen;
			((ContentControl)FullScreenButton).Content = (fullScreen ? "窗口化" : "全屏显示");
			FullScreenButton.Icon = (fullScreen ? "Window" : "Fullscreen");
		}
	}

	private void Minimize(object sender, RoutedEventArgs e)
	{
		AppMenu.IsOpen = false;
		WindowState = (WindowState)1;
	}

	private void Exit(object sender, RoutedEventArgs e)
	{
		Close();
	}

	private void SelectMove(object sender, RoutedEventArgs e)
	{
		ApplyAnnotationTool(AnnotationTool.Move);
		ActiveSurface.Focus();
	}

	private void ShowMenu(object sender, RoutedEventArgs e)
	{
		ToggleFlyout(AppMenu);
	}

	private void OpenPreferences(object sender, RoutedEventArgs e)
	{
		CancelTimedShutter();
		CloseFlyouts();
		long settingsOpenStart = Stopwatch.GetTimestamp();
		SettingsWindow settingsWindow = new SettingsWindow();
		((Window)settingsWindow).Owner = (Window)(object)this;
		SettingsWindow settingsWindow2 = settingsWindow;
		AttachCameraPanel(settingsWindow2.CameraDefaults);
		AppLog.Info("settings", $"window built {Stopwatch.GetElapsedTime(settingsOpenStart).TotalMilliseconds:0.0}ms");
		((Window)settingsWindow2).ShowDialog();
		AppLog.Info("settings", $"closed after {Stopwatch.GetElapsedTime(settingsOpenStart).TotalMilliseconds:0.0}ms");
		settingsWindow2.CameraDefaults.FlushParameters();
		_cameraPanels.Remove(settingsWindow2.CameraDefaults);
		RefreshPresetLabel();
		RefreshInteraction();
	}

	private async void ShowSettings(object sender, RoutedEventArgs e)
	{
		CloseDockPanelsExcept(DetailsPopup);
		if (DetailsPopup.IsOpen)
		{
			DetailsPopup.IsOpen = false;
			return;
		}
		DetailsTitle.Text = "设备";
		DetailsPopup.IsOpen = true;
		await RefreshCamerasAsync();
		if (!_camera.HasFreshFrame && !_cameraBusy)
		{
			_retryCount = 0;
			await ConnectCameraAsync();
		}
	}

	private void ToggleFullScreen(object sender, RoutedEventArgs e)
	{
		CloseFlyouts();
		SetFullScreen(!_fullScreen);
	}

	private void ToggleLeftAlbum(object sender, RoutedEventArgs e)
	{
		Album.EndMulti();
		CloseDockPanelsExcept(LeftAlbumPanel);
		LeftAlbumPanel.IsOpen = !LeftAlbumPanel.IsOpen;
	}

	private void ToggleAlbum(object sender, RoutedEventArgs e)
	{
		Album.EndMulti();
		CloseDockPanelsExcept(AlbumPanel);
		AlbumPanel.IsOpen = !AlbumPanel.IsOpen;
	}

	private void ChangeAlbumSide(int side)
	{
		Album.EndMulti();
		DockFlyout dockFlyout;
		switch (side)
		{
		case 0:
			LeftAlbumPanel.IsOpen = false;
			AlbumPanel.IsOpen = false;
			return;
		default:
			dockFlyout = AlbumPanel;
			break;
		case 1:
			dockFlyout = LeftAlbumPanel;
			break;
		}
		DockFlyout dockFlyout2 = dockFlyout;
		CloseDockPanelsExcept(dockFlyout2);
		dockFlyout2.IsOpen = true;
		dockFlyout2.BringForward();
	}

	private void CancelComparePending(object sender, RoutedEventArgs e)
	{
		ClearComparePending();
	}

	private void ClearComparePending()
	{
		_comparePending = null;
		if (ComparePendingBanner != null)
		{
			ComparePendingBanner.Visibility = Visibility.Collapsed;
		}
	}

	private async Task HandlePhotoDraggedOutAsync(PageDocument page)
	{
		if (Album.IsBusy || Album.IsMulti)
		{
			return;
		}
		if (_compareActive)
		{
			if (CompareViewHost.Contains(page))
			{
				Status.Text = "这张照片已经在对比中";
				return;
			}
			if (CompareViewHost.Count >= 9)
			{
				Status.Text = "对比最多支持 9 张照片";
				return;
			}
			await CompareViewHost.AddPageAsync(page);
			CompareViewHost.ApplyTool(Surface.Tool, Surface.InkSettings);
			CompareViewHost.SetInputEnabled(!Album.IsBusy);
			Status.Text = $"对比模式 · {CompareViewHost.Count} 张 · 可继续从相册拖入（最多 9 张）";
			RefreshAnnotationButtons();
			RefreshInteraction();
			return;
		}
		if (_comparePending == null)
		{
			_comparePending = page;
			ComparePendingText.Text = $"已选择「{page.Title}」（1 / 9），再拖出一张照片开始对比";
			ComparePendingBanner.Visibility = Visibility.Visible;
			Status.Text = "对比：再拖入一张照片开始对比（最少 2 张）";
			return;
		}
		if (object.ReferenceEquals(_comparePending, page))
		{
			Status.Text = "再拖入一张不同的照片开始对比";
			return;
		}
		PageDocument first = _comparePending;
		ClearComparePending();
		await EnterCompareAsync(new PageDocument[2] { first, page });
	}

	private async Task<bool> EnterCompareAsync(IReadOnlyList<PageDocument> pages)
	{
		if (Album.IsBusy || Album.IsMulti || pages.Count < 2 || pages.Count > 9)
		{
			return false;
		}
		ClearComparePending();
		CancelTimedShutter();
		CloseFlyouts();
		Surface.CancelAnnotationInput();
		Surface.InkInputEnabled = false;
		CompareViewHost.Clear();
		CompareViewHost.Visibility = Visibility.Visible;
		_compareActive = true;
		RefreshPanelLayout();
		foreach (PageDocument page in pages)
		{
			if (CompareViewHost.Count >= 9)
			{
				break;
			}
			await CompareViewHost.AddPageAsync(page);
		}
		if (CompareViewHost.Count < 2)
		{
			CloseCompare();
			return false;
		}
		CompareViewHost.ApplyTool(Surface.Tool, Surface.InkSettings);
		CompareViewHost.SetInputEnabled(!Album.IsBusy);
		Status.Text = $"对比模式 · {CompareViewHost.Count} 张 · 从相册继续拖入可添加（最多 9 张）";
		RefreshAnnotationButtons();
		RefreshInteraction();
		return true;
	}

	internal void CloseCompare()
	{
		if (!_compareActive)
		{
			return;
		}
		_compareActive = false;
		CompareViewHost.Clear();
		CompareViewHost.Visibility = Visibility.Collapsed;
		Status.Text = string.Empty;
		RefreshPanelLayout();
		RefreshAnnotationButtons();
		RefreshInteraction();
	}

	internal Task<bool> EnterCompareForTestAsync(params PageDocument[] pages)
	{
		return EnterCompareAsync(pages);
	}

	internal Task HandlePhotoDraggedOutForTestAsync(PageDocument page)
	{
		return HandlePhotoDraggedOutAsync(page);
	}

	private void ReturnLive(object sender, RoutedEventArgs e)
	{
		if (_compareActive)
		{
			CloseCompare();
		}
		ClearComparePending();
		_loadVersion++;
		_imageRequests.Cancel();
		_requestedPage = null;
		Album.EndMulti();
		_activePage = null;
		_activeBitmap = null;
		Surface.ShowLivePreview(_livePage);
		WriteableBitmap val = _presenter?.Bitmap;
		if (val != null && _presenter.BitmapSession == _camera.Session && _camera.HasFrame)
		{
			Surface.SetImageRotation(PreviewRotation(((BitmapSource)val).PixelWidth, ((BitmapSource)val).PixelHeight));
			Surface.UpdateLiveFrame((BitmapSource)(object)val);
		}
		Surface.SetAnnotationDocument(_liveAnnotationDocument);
		Album.SetCurrent(null);
		SetPhotoMode(photo: false);
		Status.Text = string.Empty;
	}

	internal void PrepareLivePreviewForReview()
	{
		ReturnLive(this, new RoutedEventArgs());
	}

	internal void PrepareAlbumForReview(bool left, bool multi)
	{
		ChangeAlbumSide(left ? 1 : 2);
		if (multi)
		{
			Album.ToggleMulti();
			Album.ToggleAll();
		}
	}

	private void SetPhotoMode(bool photo)
	{
		if (_photoMode && !photo)
		{
			_captureRound.Clear();
			_captureRoundId++;
		}
		_photoMode = photo;
		if (!photo)
		{
			AnnotationPopup.IsOpen = false;
		}
		UpdateCaptureDemand();
		((UIElement)Surface).Visibility = (Visibility)0;
		if (photo)
		{
			CancelTimedShutter();
			PresetPopup.IsOpen = false;
			TimerPopup.IsOpen = false;
		}
		else
		{
			PhotoProcessPopup.IsOpen = false;
		}
		((UIElement)CenterToolbar).Visibility = (Visibility)0;
		Border returnLivePanel = ReturnLivePanel;
		ToolButton returnLiveButton = ReturnLiveButton;
		int num = ((!photo) ? 2 : 0);
		Visibility visibility = (Visibility)num;
		((UIElement)returnLiveButton).Visibility = (Visibility)num;
		((UIElement)returnLivePanel).Visibility = visibility;
		ToolButton leftPrevious = LeftPrevious;
		ToolButton leftNext = LeftNext;
		ToolButton rightPrevious = RightPrevious;
		ToolButton rightNext = RightNext;
		int num2 = ((!photo) ? 2 : 0);
		Visibility val = (Visibility)num2;
		((UIElement)rightNext).Visibility = (Visibility)num2;
		Visibility val2 = (((UIElement)rightPrevious).Visibility = val);
		visibility = (((UIElement)leftNext).Visibility = val2);
		((UIElement)leftPrevious).Visibility = visibility;
		ToolButton leftEnter = LeftEnter;
		ToolButton rightEnter = RightEnter;
		Button cameraSettingsButton = CameraSettingsButton;
		int num3 = (photo ? 2 : 0);
		val2 = (Visibility)num3;
		((UIElement)cameraSettingsButton).Visibility = (Visibility)num3;
		visibility = (((UIElement)rightEnter).Visibility = val2);
		((UIElement)leftEnter).Visibility = visibility;
		UpdatePageNumber();
		RefreshPanelLayout();
		RefreshInteraction();
	}

	private void UpdatePageNumber()
	{
		if (PageNumberButton != null)
		{
			int val = ((_photoMode && _activePage != null) ? (Pages.IndexOf(_activePage) + 1) : 0);
			ToolButton pageNumberButton = PageNumberButton;
			object content = (((ContentControl)RightPageNumberButton).Content = $"{Math.Max(0, val)}/{Pages.Count}");
			((ContentControl)pageNumberButton).Content = content;
		}
	}

	private async void EnterCaptureRound(object sender, RoutedEventArgs e)
	{
		await EnterCaptureRoundAsync();
	}

	private Task EnterCaptureRoundAsync()
	{
		if (!_photoMode && !Album.IsBusy && !Album.IsMulti && _captureRound.Count != 0)
		{
			return PreviewPageAsync(_captureRound[0]);
		}
		return Task.CompletedTask;
	}

	private void PreviousPage(object sender, RoutedEventArgs e)
	{
		NavigatePage(-1);
	}

	private void NextPage(object sender, RoutedEventArgs e)
	{
		NavigatePage(1);
	}

	private async void NavigatePage(int direction)
	{
		if (!Album.IsMulti && !Album.IsBusy && Pages.Count != 0)
		{
			int num = ((_activePage == null) ? (-1) : Pages.IndexOf(_requestedPage ?? _activePage));
			await PreviewPageAsync(Pages[(num >= 0) ? Math.Clamp(num + direction, 0, Pages.Count - 1) : 0]);
		}
	}

	private void OnKeyDown(object sender, KeyEventArgs e)
	{
		if (CameraOptions.HasOpenDropDown)
		{
			return;
		}
		bool flag = _photoMode && (int)Keyboard.Modifiers == 2;
		if (flag)
		{
			Key key = e.Key;
			bool flag2 = (int)key == 68 || (int)key == 69;
			flag = flag2;
		}
		if (flag)
		{
			if ((int)e.Key == 69)
			{
				UndoInk(sender, (RoutedEventArgs)(object)e);
			}
			else
			{
				RedoInk(sender, (RoutedEventArgs)(object)e);
			}
			((RoutedEventArgs)e).Handled = true;
			return;
		}
		flag = DetailsPopup.IsOpen || PresetPopup.IsOpen || PhotoProcessPopup.IsOpen || TimerPopup.IsOpen;
		if (flag)
		{
			Key key = e.Key;
			bool flag2 = (((int)key == 13 || (int)key == 100) ? true : false);
			flag = !flag2;
		}
		if (flag)
		{
			return;
		}
		if ((int)e.Key == 18 && !_photoMode && !DetailsPopup.IsOpen && !AppMenu.IsOpen)
		{
			ReleaseShutterAsync();
		}
		else if ((int)e.Key == 13 && _countdown != null)
		{
			CancelTimedShutter(feedback: true);
		}
		else if ((int)e.Key == 13 && Flyouts.Any((DockFlyout p) => p.IsOpen))
		{
			CloseTopFlyout();
		}
		else if ((int)e.Key == 13 && Album.IsMulti)
		{
			Album.EndMulti();
		}
		else if ((int)e.Key == 100)
		{
			SetFullScreen(!_fullScreen);
		}
		else if ((int)e.Key == 13)
		{
			SetFullScreen(fullScreen: false);
		}
		else if ((int)e.Key == 58 && (int)Keyboard.Modifiers == 2)
		{
			OpenImage(sender, (RoutedEventArgs)(object)e);
		}
		else
		{
			if ((int)e.Key != 49 || (int)Keyboard.Modifiers != 0)
			{
				return;
			}
			Surface.Fit();
		}
		((RoutedEventArgs)e).Handled = true;
	}

}
