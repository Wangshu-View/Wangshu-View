using System;
using System.CodeDom.Compiler;
using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Exhibit.App.Controls;
using Exhibit.App.Pages;
using Exhibit.App.Preferences;

namespace Exhibit.App.Album;

public partial class AlbumView : UserControl, IComponentConnector, IStyleConnector
{
	private enum ConfirmationKind
	{
		None,
		Hide,
		Delete
	}

	private Button? _swipeCard;

	private PageDocument? _swipePage;

	private TouchDevice? _swipeTouch;

	private Point _start;

	private int _swipeDirection;

	private CancellationTokenSource? _previewRequest;

	private Button? _actionsCard;

	private Border? _actionRail;

	private TranslateTransform? _actionSlide;

	private bool _actionsOpen;

	private bool _suppressPromotedMouse;

	private double _actionsScrollOffset;

	private double _lastScrollOffset;

	private ConfirmationKind _photoConfirmation;

	private bool _dragOutside;

	public event Action<PageDocument>? PhotoDraggedOut;

	public static readonly DependencyProperty IsRightSideProperty = DependencyProperty.Register("IsRightSide", typeof(bool), typeof(AlbumView), new PropertyMetadata((object)false));

	private ConfirmationKind _batchConfirmation;

	public bool IsRightSide
	{
		get
		{
			return (bool)GetValue(IsRightSideProperty);
		}
		set
		{
			SetValue(IsRightSideProperty, (object)value);
		}
	}

	private int InwardDirection
	{
		get
		{
			if (!IsRightSide)
			{
				return 1;
			}
			return -1;
		}
	}

	internal bool SuppressesPromotedMouse => _suppressPromotedMouse;

	public AlbumSession Session
	{
		get
		{
			return (AlbumSession)DataContext;
		}
		set
		{
			DataContext = value;
		}
	}

	internal event Action<PageDocument>? SaveOneRequested;

	internal event Action<PageDocument>? HideOneRequested;

	internal event Action<PageDocument>? DeleteOneRequested;

	public event Action<PageDocument>? PreviewRequested;

	public event Action? ReturnLiveRequested;

	public event Action? ExportRequested;

	public event Action? RemoveRequested;

	internal event Action? DeleteMarkedRequested;

	internal void StartTouchContact()
	{
		_suppressPromotedMouse = false;
	}

	private void InitializeGestures()
	{
		AddHandler(UIElement.PreviewTouchDownEvent, (Delegate)(EventHandler<TouchEventArgs>)((object? _, TouchEventArgs e) =>
		{
			if (_swipeTouch != null)
			{
				CancelSwipe();
			}
			else if (BeginSwipe(((RoutedEventArgs)e).OriginalSource, e.GetTouchPoint((IInputElement)(object)this).Position))
			{
				_swipeTouch = e.TouchDevice;
			}
		}), true);
		AddHandler(UIElement.PreviewTouchMoveEvent, (Delegate)(EventHandler<TouchEventArgs>)((object? _, TouchEventArgs e) =>
		{
			if (e.TouchDevice == _swipeTouch && MoveSwipe(e.GetTouchPoint((IInputElement)(object)this).Position, () => e.TouchDevice.Capture((IInputElement)(object)this)))
			{
				_suppressPromotedMouse = true;
				IInputElement captured = Mouse.Captured;
				DependencyObject val = (DependencyObject)(object)((captured is DependencyObject) ? captured : null);
				if (val != null && UiTree.Contains((DependencyObject)(object)_swipeCard, val))
				{
					Mouse.Capture((IInputElement)null);
				}
				((RoutedEventArgs)e).Handled = true;
			}
		}), true);
		AddHandler(UIElement.PreviewTouchUpEvent, (Delegate)(EventHandler<TouchEventArgs>)((object? _, TouchEventArgs e) =>
		{
			if (e.TouchDevice == _swipeTouch && FinishSwipe())
			{
				((RoutedEventArgs)e).Handled = true;
			}
		}), true);
		LostTouchCapture += (object? _, TouchEventArgs e) =>
		{
			if (((RoutedEventArgs)e).OriginalSource == this && e.TouchDevice == _swipeTouch)
			{
				if (_swipeDirection != 0)
				{
					FinishSwipe();
				}
				else
				{
					CancelSwipe();
				}
			}
		};
		PreviewMouseDown += (object _, MouseButtonEventArgs e) =>
		{
			if ((int)e.ChangedButton == 0 && _swipeTouch == null)
			{
				BeginSwipe(((RoutedEventArgs)e).OriginalSource, ((MouseEventArgs)e).GetPosition((IInputElement)(object)this));
			}
		};
		PreviewMouseMove += (object _, MouseEventArgs e) =>
		{
			if (_swipeTouch == null && (int)e.LeftButton == 1 && MoveSwipe(e.GetPosition((IInputElement)(object)this), () => CaptureMouse()))
			{
				((RoutedEventArgs)e).Handled = true;
			}
		};
		PreviewMouseUp += (object _, MouseButtonEventArgs e) =>
		{
			if ((int)e.ChangedButton == 0 && _swipeTouch == null && FinishSwipe())
			{
				((RoutedEventArgs)e).Handled = true;
			}
		};
		LostMouseCapture += (object _, MouseEventArgs e) =>
		{
			if (((RoutedEventArgs)e).OriginalSource == this && _swipeTouch == null && _swipeCard != null)
			{
				CancelSwipe();
			}
		};
		((UIElement)Thumbnails).AddHandler(ScrollViewer.ScrollChangedEvent, (Delegate)(ScrollChangedEventHandler)((object _, ScrollChangedEventArgs e) =>
		{
			_lastScrollOffset = e.VerticalOffset;
			if (e.VerticalChange != 0.0 && _swipeDirection == 0 && (!_actionsOpen || Math.Abs(e.VerticalOffset - _actionsScrollOffset) >= 16.0))
			{
				DismissPhotoActions();
			}
		}));
		IsVisibleChanged += (object _, DependencyPropertyChangedEventArgs _) =>
		{
			if (!IsVisible)
			{
				CancelSwipe();
				DismissPhotoActions();
				ResetBatchConfirmation();
			}
		};
		DataContextChanged += (object _, DependencyPropertyChangedEventArgs e) =>
		{
			CancelSwipe();
			DismissPhotoActions();
			ResetBatchConfirmation();
			if (e.OldValue is AlbumSession albumSession)
			{
				albumSession.PropertyChanged -= OnAlbumStateChanged;
			}
			if (e.NewValue is AlbumSession albumSession2)
			{
				albumSession2.PropertyChanged += OnAlbumStateChanged;
			}
		};
		PreviewKeyDown += (object _, KeyEventArgs e) =>
		{
			if ((int)e.Key == 13)
			{
				Button actionsCard = _actionsCard;
				if (actionsCard != null)
				{
					DismissPhotoActions();
					((UIElement)actionsCard).Focus();
					((RoutedEventArgs)e).Handled = true;
				}
			}
		};
	}

	private void OnAlbumStateChanged(object? sender, PropertyChangedEventArgs e)
	{
		ResetBatchConfirmation();
		if (Session.IsMulti || Session.IsBusy)
		{
			if (_actionsCard != null)
			{
				DismissPhotoActions();
			}
			if (Session.IsBusy)
			{
				CancelSwipe();
			}
		}
	}

	private static Button? FindPhotoCard(object source)
	{
		for (DependencyObject val = (DependencyObject)((source is DependencyObject) ? source : null); val != null; val = UiTree.Parent(val))
		{
			Button val2 = (Button)(object)((val is Button) ? val : null);
			if (val2 != null)
			{
				if (!(((ContentControl)val2).Content is AlbumTileLayout))
				{
					return null;
				}
				return val2;
			}
		}
		return null;
	}

	private bool BeginSwipe(object source, Point point)
	{
		CancelSwipe();
		_dragOutside = false;
		Button val = FindPhotoCard(source);
		if (_actionsCard != null && !UiTree.Contains((DependencyObject)(Grid)((FrameworkElement)_actionsCard).Parent, (DependencyObject?)((source is DependencyObject) ? source : null)) && !UiTree.Contains((DependencyObject)(object)_actionRail, (DependencyObject?)((source is DependencyObject) ? source : null)))
		{
			DismissPhotoActions();
		}
		if (!(DataContext is AlbumSession { IsBusy: false }) || !(((val != null) ? ((FrameworkElement)val).DataContext : null) is PageDocument swipePage))
		{
			return false;
		}
		_swipeCard = val;
		_swipePage = swipePage;
		_start = point;
		return true;
	}

	private bool MoveSwipe(Point point, Func<bool> capture)
	{
		if (_swipeCard == null || _swipePage == null || ((FrameworkElement)_swipeCard).DataContext != _swipePage || Session.IsBusy)
		{
			return false;
		}
		Vector val = point - _start;
		if (_swipeDirection == 0)
		{
			double num = Math.Abs(val.X);
			double num2 = Math.Abs(val.Y);
			if (num2 >= 12.0 && num2 >= num)
			{
				CancelSwipe();
				DismissPhotoActions();
				return false;
			}
			if (num < 18.0 || num < num2 * 1.35 || !capture())
			{
				return false;
			}
			_swipeDirection = Math.Sign(val.X) * InwardDirection;
			if (_swipeDirection > 0)
			{
				ShowSwipePreview(_swipeCard, _swipePage);
			}
			else if (!Session.IsMulti && !_actionsOpen)
			{
				PrepareActions(_swipeCard);
			}
		}
		if (_swipeDirection < 0 && !_actionsOpen)
		{
			TranslateTransform actionSlide = _actionSlide;
			if (actionSlide != null)
			{
				actionSlide.X = (double)(-InwardDirection) * Math.Clamp((0.0 - val.X) * (double)InwardDirection, 0.0, ((FrameworkElement)_actionRail).Width);
			}
		}
		else if (_swipeDirection > 0)
		{
			// 向画布方向拖出相册边界，松手后触发对比。
			double outside = IsRightSide ? (0.0 - 14.0 - point.X) : (point.X - (ActualWidth + 14.0));
			if (outside > 0.0)
			{
				_dragOutside = true;
			}
		}
		return true;
	}

	private bool FinishSwipe()
	{
		int swipeDirection = _swipeDirection;
		Button swipeCard = _swipeCard;
		PageDocument swipePage = _swipePage;
		bool dragOutside = _dragOutside;
		TranslateTransform? actionSlide = _actionSlide;
		double num = Math.Abs((actionSlide != null) ? actionSlide.X : 0.0);
		EndSwipeInput();
		if (swipeDirection > 0 && dragOutside && swipePage != null)
		{
			PhotoDraggedOut?.Invoke(swipePage);
			return true;
		}
		if (swipeDirection < 0 && swipeCard != null && swipePage != null && ((FrameworkElement)swipeCard).DataContext == swipePage)
		{
			if (Session.IsMulti)
			{
				if (!swipePage.IsMarked)
				{
					Session.ToggleMark(swipePage);
				}
			}
			else if ((_actionsOpen || num >= 12.0) && _actionsCard == swipeCard)
			{
				OpenActions();
			}
			else
			{
				DismissPhotoActions();
			}
		}
		return swipeDirection != 0;
	}

	private void CancelSwipe()
	{
		if (!_actionsOpen)
		{
			DismissPhotoActions();
		}
		EndSwipeInput();
	}

	private void EndSwipeInput()
	{
		TouchDevice swipeTouch = _swipeTouch;
		_swipeTouch = null;
		_swipeDirection = 0;
		_swipeCard = null;
		_swipePage = null;
		if ((object)((swipeTouch != null) ? swipeTouch.Captured : null) == this)
		{
			swipeTouch.Capture((IInputElement)null);
		}
		if (IsMouseCaptured)
		{
			ReleaseMouseCapture();
		}
		_dragOutside = false;
		_previewRequest?.Cancel();
		SwipePreview.IsOpen = false;
		SwipePreview.PlacementTarget = null;
		SwipePreviewImage.Source = null;
	}

	private async void ShowSwipePreview(Button card, PageDocument page)
	{
		DismissPhotoActions();
		SwipePreview.Placement = (PlacementMode)(IsRightSide ? 9 : 4);
		SwipePreview.HorizontalOffset = InwardDirection * 8;
		SetSwipePreviewImage(page.Thumbnail);
		SwipePreview.PlacementTarget = (UIElement)(object)card;
		SwipePreview.IsOpen = true;
		string text = page.ProcessedPath ?? page.SourcePath;
		if (text == null)
		{
			return;
		}
		using CancellationTokenSource request = new CancellationTokenSource();
		_previewRequest = request;
		try
		{
			BitmapSource swipePreviewImage = await AlbumImageCache.LoadAsync(text, 960, request.Token);
			if (!request.IsCancellationRequested)
			{
				SetSwipePreviewImage((ImageSource)(object)swipePreviewImage);
			}
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception error) when (AlbumImageCache.IsImageError(error))
		{
		}
		finally
		{
			if (_previewRequest == request)
			{
				_previewRequest = null;
			}
		}
	}

	private void SetSwipePreviewImage(ImageSource image)
	{
		BitmapSource val = (BitmapSource)(object)((image is BitmapSource) ? image : null);
		double num;
		double num2;
		if (val == null)
		{
			double width = image.Width;
			double height = image.Height;
			num = height;
			num2 = width;
		}
		else
		{
			double num3 = val.PixelWidth;
			double height = val.PixelHeight;
			num = height;
			num2 = num3;
		}
		if (num2 > 0.0 && num > 0.0)
		{
			double num4 = 720.0;
			double num5 = 650.0;
			Window window = Window.GetWindow((DependencyObject)(object)this);
			if (window != null)
			{
				Point val2 = ((UIElement)window).TranslatePoint(default(Point), (UIElement)(object)this);
				Point val3 = ((UIElement)window).TranslatePoint(new Point(((FrameworkElement)window).ActualWidth, ((FrameworkElement)window).ActualHeight), (UIElement)(object)this);
				double num6 = (IsRightSide ? (0.0 - val2.X) : (val3.X - ActualWidth));
				num4 = Math.Max(1.0, Math.Min(num4, num6 - 24.0));
				num5 = Math.Max(1.0, Math.Min(num5, val3.Y - val2.Y - 28.0));
			}
			double num7 = Math.Min(num4 / num2, num5 / num);
			((FrameworkElement)SwipePreviewImage).Width = num2 * num7;
			((FrameworkElement)SwipePreviewImage).Height = num * num7;
			SwipePreviewImage.Source = image;
		}
	}

	private void MoreClick(object sender, RoutedEventArgs e)
	{
		e.Handled = true;
		if (Session.IsMulti || Session.IsBusy)
		{
			return;
		}
		Button val = (Button)((sender is Button) ? sender : null);
		if (val == null)
		{
			return;
		}
		DependencyObject parent = ((FrameworkElement)val).Parent;
		Grid val2 = (Grid)(object)((parent is Grid) ? parent : null);
		if (val2 != null)
		{
			Button val3 = ((IEnumerable)((Panel)val2).Children).OfType<Button>().First((Button button) => ((ContentControl)button).Content is AlbumTileLayout);
			if (_actionsCard == val3)
			{
				DismissPhotoActions();
				return;
			}
			PrepareActions(val3);
			OpenActions();
		}
	}

	private void PrepareActions(Button card)
	{
		DismissPhotoActions();
		Grid val = (Grid)((FrameworkElement)card).Parent;
		Grid val2 = (Grid)((FrameworkElement)val).Parent;
		_actionsCard = card;
		_actionRail = ((IEnumerable)((Panel)val2).Children).OfType<Border>().Single();
		Transform renderTransform = ((UIElement)val).RenderTransform;
		TranslateTransform val3 = (TranslateTransform)(object)((renderTransform is TranslateTransform) ? renderTransform : null);
		if (val3 == null)
		{
			TranslateTransform val4 = new TranslateTransform();
			val3 = val4;
			((UIElement)val).RenderTransform = (Transform)val4;
		}
		_actionSlide = val3;
		((UIElement)_actionRail).Visibility = (Visibility)0;
		_actionsScrollOffset = _lastScrollOffset;
		((FrameworkElement)card).Unloaded += OnActionsCardUnloaded;
		((FrameworkElement)card).DataContextChanged += OnActionsCardChanged;
	}

	private void OpenActions()
	{
		_actionsOpen = true;
		_actionsScrollOffset = _lastScrollOffset;
		((UIElement)_actionRail).IsHitTestVisible = true;
		KeyboardNavigation.SetTabNavigation((DependencyObject)(object)_actionRail, (KeyboardNavigationMode)0);
		TranslateTransform actionSlide = _actionSlide;
		double x = actionSlide.X;
		actionSlide.X = (double)(-InwardDirection) * ((FrameworkElement)_actionRail).Width;
		if (!SystemParameters.ClientAreaAnimation || !PresentationSettings.Current.InterfaceTransitions)
		{
			((Animatable)actionSlide).BeginAnimation(TranslateTransform.XProperty, (AnimationTimeline)null);
			return;
		}
		DoubleAnimation val = new DoubleAnimation(x, actionSlide.X, TimeSpan.FromMilliseconds(115L))
		{
			EasingFunction = (IEasingFunction)new QuadraticEase
			{
				EasingMode = (EasingMode)1
			},
			FillBehavior = (FillBehavior)1
		};
		((Animatable)actionSlide).BeginAnimation(TranslateTransform.XProperty, (AnimationTimeline)(object)val);
	}

	internal void DismissPhotoActions()
	{
		Button actionsCard = _actionsCard;
		if (actionsCard != null)
		{
			ResetPhotoConfirmation();
			((FrameworkElement)actionsCard).Unloaded -= OnActionsCardUnloaded;
			((FrameworkElement)actionsCard).DataContextChanged -= OnActionsCardChanged;
			((Animatable)_actionSlide).BeginAnimation(TranslateTransform.XProperty, (AnimationTimeline)null);
			_actionSlide.X = 0.0;
			((UIElement)_actionRail).IsHitTestVisible = false;
			KeyboardNavigation.SetTabNavigation((DependencyObject)(object)_actionRail, (KeyboardNavigationMode)3);
			((UIElement)_actionRail).Visibility = (Visibility)1;
			_actionSlide = null;
			_actionRail = null;
			_actionsCard = null;
			_actionsOpen = false;
		}
	}

	private void OnActionsCardUnloaded(object sender, RoutedEventArgs e)
	{
		DismissPhotoActions();
	}

	private void OnActionsCardChanged(object sender, DependencyPropertyChangedEventArgs e)
	{
		DismissPhotoActions();
	}

	private void SaveOneClick(object sender, RoutedEventArgs e)
	{
		RunAction((Button)sender, SaveOneRequested);
	}

	private void HideOneClick(object sender, RoutedEventArgs e)
	{
		RequestPhotoConfirmation((Button)sender, ConfirmationKind.Hide);
	}

	private void DeleteOneClick(object sender, RoutedEventArgs e)
	{
		RequestPhotoConfirmation((Button)sender, ConfirmationKind.Delete);
	}

	private void RequestPhotoConfirmation(Button button, ConfirmationKind kind)
	{
		if (_actionsOpen && ((UIElement)button).IsEnabled && UiTree.Contains((DependencyObject)(object)_actionRail, (DependencyObject?)(object)button))
		{
			_photoConfirmation = kind;
			Grid val = (Grid)((Decorator)_actionRail).Child;
			UniformGrid val2 = ((IEnumerable)((Panel)val).Children).OfType<UniformGrid>().Single();
			Grid val3 = ((IEnumerable)((Panel)val).Children).OfType<Grid>().Single();
			Button val4 = ((IEnumerable)((Panel)val3).Children).OfType<Button>().First((Button b) => ((FrameworkElement)b).Name == "ConfirmPhotoActionButton");
			TextBlock val5 = ((IEnumerable)((Panel)val3).Children).OfType<TextBlock>().Single();
			bool flag = kind == ConfirmationKind.Delete;
			((ContentControl)val4).Content = (flag ? "确认删除" : "确认隐藏");
			val5.Text = (flag ? "移到回收站" : "保留原文件");
			if (flag)
			{
				((Control)val4).Foreground = (Brush)new SolidColorBrush(Color.FromRgb((byte)173, (byte)58, (byte)79));
			}
			else
			{
				((FrameworkElement)val4).SetResourceReference(Control.ForegroundProperty, (object)"AccentVioletText");
			}
			((UIElement)val2).Visibility = (Visibility)2;
			((UIElement)val3).Visibility = (Visibility)0;
		}
	}

	private void ResetPhotoConfirmation()
	{
		if (_photoConfirmation != ConfirmationKind.None)
		{
			Border? actionRail = _actionRail;
			UIElement obj = ((actionRail != null) ? ((Decorator)actionRail).Child : null);
			Grid val = (Grid)(object)((obj is Grid) ? obj : null);
			if (val != null)
			{
				((UIElement)((IEnumerable)((Panel)val).Children).OfType<Grid>().Single()).Visibility = (Visibility)2;
				((UIElement)((IEnumerable)((Panel)val).Children).OfType<UniformGrid>().Single()).Visibility = (Visibility)0;
				_photoConfirmation = ConfirmationKind.None;
			}
		}
	}

	private void CancelPhotoActionClick(object sender, RoutedEventArgs e)
	{
		ResetPhotoConfirmation();
	}

	private void ConfirmPhotoActionClick(object sender, RoutedEventArgs e)
	{
		Button? actionsCard = _actionsCard;
		if (((actionsCard != null) ? ((FrameworkElement)actionsCard).DataContext : null) is PageDocument pageDocument)
		{
			ConfirmationKind photoConfirmation = _photoConfirmation;
			if (photoConfirmation == ConfirmationKind.Delete && (pageDocument.SourcePath == null || pageDocument.IsScanPending))
			{
				ResetPhotoConfirmation();
			}
			else if (photoConfirmation != ConfirmationKind.None)
			{
				RunAction((Button)sender, (photoConfirmation == ConfirmationKind.Delete) ? DeleteOneRequested : HideOneRequested);
			}
		}
	}

	private void RunAction(Button button, Action<PageDocument>? action)
	{
		if (!_actionsOpen || !((UIElement)button).IsEnabled)
		{
			return;
		}
		Button? actionsCard = _actionsCard;
		if (((actionsCard != null) ? ((FrameworkElement)actionsCard).DataContext : null) is PageDocument pageDocument && UiTree.Contains((DependencyObject)(object)_actionRail, (DependencyObject?)(object)button))
		{
			DismissPhotoActions();
			if (!Session.IsBusy && !Session.IsMulti && Session.Items.Contains(pageDocument))
			{
				action?.Invoke(pageDocument);
			}
		}
	}

	public AlbumView()
	{
		InitializeComponent();
		InitializeGestures();
		IsVisibleChanged += (object _, DependencyPropertyChangedEventArgs _) =>
		{
			if (IsVisible && DataContext is AlbumSession { Items: var items })
			{
				PageDocument pageDocument = items.FirstOrDefault((PageDocument p) => p.IsCurrent);
				if (pageDocument != null)
				{
					ScrollTo(pageDocument);
				}
			}
		};
	}

	private void PageClick(object sender, RoutedEventArgs e)
	{
		if (sender != e.Source || _swipeDirection != 0)
		{
			return;
		}
		Button val = (Button)((sender is Button) ? sender : null);
		if (val != null && ((FrameworkElement)val).DataContext is PageDocument pageDocument)
		{
			if (_actionsCard == sender)
			{
				DismissPhotoActions();
			}
			else if (Session.IsMulti)
			{
				Session.ToggleMark(pageDocument);
			}
			else if (pageDocument.IsCurrent)
			{
				ReturnLiveRequested?.Invoke();
			}
			else
			{
				PreviewRequested?.Invoke(pageDocument);
			}
		}
	}

	public void ScrollTo(PageDocument page)
	{
		if (IsVisible)
		{
			Thumbnails.ScrollIntoView((object)page);
		}
	}

	private void MultiClick(object sender, RoutedEventArgs e)
	{
		Session.ToggleMulti();
	}

	private void AllClick(object sender, RoutedEventArgs e)
	{
		Session.ToggleAll();
	}

	private void ExportClick(object sender, RoutedEventArgs e)
	{
		ExportRequested?.Invoke();
	}

	private void RemoveClick(object sender, RoutedEventArgs e)
	{
		RequestBatchConfirmation(ConfirmationKind.Hide);
	}

	private void DeleteMarkedClick(object sender, RoutedEventArgs e)
	{
		RequestBatchConfirmation(ConfirmationKind.Delete);
	}

	private void RequestBatchConfirmation(ConfirmationKind kind)
	{
		if (Session.IsMulti && Session.CanAct)
		{
			_batchConfirmation = kind;
			((ContentControl)ConfirmBatchActionButton).Content = ((kind == ConfirmationKind.Delete) ? "确认删除" : "确认隐藏");
			((FrameworkElement)ConfirmBatchActionButton).ToolTip = ((kind == ConfirmationKind.Delete) ? "将可删除的原照片移到回收站" : "保留原文件");
			((UIElement)BatchActions).Visibility = (Visibility)2;
			((UIElement)BatchConfirmation).Visibility = (Visibility)0;
		}
	}

	internal void ResetBatchConfirmation()
	{
		if (_batchConfirmation != ConfirmationKind.None)
		{
			_batchConfirmation = ConfirmationKind.None;
			((UIElement)BatchConfirmation).Visibility = (Visibility)2;
			((UIElement)BatchActions).Visibility = (Visibility)0;
		}
	}

	private void CancelBatchActionClick(object sender, RoutedEventArgs e)
	{
		ResetBatchConfirmation();
	}

	private void ConfirmBatchActionClick(object sender, RoutedEventArgs e)
	{
		ConfirmationKind batchConfirmation = _batchConfirmation;
		ResetBatchConfirmation();
		if (Session.IsMulti && Session.CanAct)
		{
			if (batchConfirmation == ConfirmationKind.Delete)
			{
				DeleteMarkedRequested?.Invoke();
			}
			if (batchConfirmation == ConfirmationKind.Hide)
			{
				RemoveRequested?.Invoke();
			}
		}
	}

	static AlbumView()
	{
	}
}
