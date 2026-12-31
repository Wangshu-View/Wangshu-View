using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Exhibit.App.Controls;
using Exhibit.App.Pages;

namespace Exhibit.App.Album;

public partial class AlbumView
{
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
    private double _actionsScrollOffset, _lastScrollOffset;
    private ConfirmationKind _photoConfirmation;

    public static readonly DependencyProperty IsRightSideProperty = DependencyProperty.Register(
        nameof(IsRightSide), typeof(bool), typeof(AlbumView), new PropertyMetadata(false));
    public bool IsRightSide
    {
        get => (bool)GetValue(IsRightSideProperty);
        set => SetValue(IsRightSideProperty, value);
    }
    private int InwardDirection => IsRightSide ? -1 : 1;

    internal void StartTouchContact() => _suppressPromotedMouse = false;
    internal bool SuppressesPromotedMouse => _suppressPromotedMouse;

    internal event Action<PageDocument>? SaveOneRequested, HideOneRequested, DeleteOneRequested;

    private void InitializeGestures()
    {
        AddHandler(PreviewTouchDownEvent, new EventHandler<TouchEventArgs>((_, e) =>
        {
            if (_swipeTouch is not null) { CancelSwipe(); return; }
            if (BeginSwipe(e.OriginalSource, e.GetTouchPoint(this).Position)) _swipeTouch = e.TouchDevice;
        }), true);
        AddHandler(PreviewTouchMoveEvent, new EventHandler<TouchEventArgs>((_, e) =>
        {
            if (e.TouchDevice != _swipeTouch) return;
            if (!MoveSwipe(e.GetTouchPoint(this).Position, () => e.TouchDevice.Capture(this))) return;
            _suppressPromotedMouse = true;
            if (Mouse.Captured is DependencyObject captured && UiTree.Contains(_swipeCard!, captured))
                Mouse.Capture(null);
            e.Handled = true;
        }), true);
        AddHandler(PreviewTouchUpEvent, new EventHandler<TouchEventArgs>((_, e) =>
        {
            if (e.TouchDevice == _swipeTouch && FinishSwipe()) e.Handled = true;
        }), true);
        LostTouchCapture += (_, e) =>
        {
            if (!ReferenceEquals(e.OriginalSource, this) || e.TouchDevice != _swipeTouch) return;
            // The touch stack may release capture before delivering its final up.
            // Commit a recognized reveal while the card is still available.
            if (_swipeDirection != 0) FinishSwipe();
            else CancelSwipe();
        };
        PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Left && _swipeTouch is null) BeginSwipe(e.OriginalSource, e.GetPosition(this));
        };
        PreviewMouseMove += (_, e) =>
        {
            if (_swipeTouch is null && e.LeftButton == MouseButtonState.Pressed &&
                MoveSwipe(e.GetPosition(this), () => CaptureMouse())) e.Handled = true;
        };
        PreviewMouseUp += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Left && _swipeTouch is null && FinishSwipe()) e.Handled = true;
        };
        LostMouseCapture += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, this) && _swipeTouch is null && _swipeCard is not null) CancelSwipe();
        };
        Thumbnails.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
        {
            _lastScrollOffset = e.VerticalOffset;
            if (e.VerticalChange == 0 || _swipeDirection != 0) return;
            if (!_actionsOpen || Math.Abs(e.VerticalOffset - _actionsScrollOffset) >= 16)
                DismissPhotoActions();
        }));
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) return;
            CancelSwipe();
            DismissPhotoActions();
            ResetBatchConfirmation();
        };
        DataContextChanged += (_, e) =>
        {
            CancelSwipe();
            DismissPhotoActions();
            ResetBatchConfirmation();
            if (e.OldValue is AlbumSession oldSession) oldSession.PropertyChanged -= OnAlbumStateChanged;
            if (e.NewValue is AlbumSession newSession) newSession.PropertyChanged += OnAlbumStateChanged;
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || _actionsCard is not { } card) return;
            DismissPhotoActions();
            card.Focus();
            e.Handled = true;
        };
    }

    private void OnAlbumStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        ResetBatchConfirmation();
        if (!Session.IsMulti && !Session.IsBusy) return;
        if (_actionsCard is not null) DismissPhotoActions();
        if (Session.IsBusy) CancelSwipe();
    }

    private static Button? FindPhotoCard(object source)
    {
        for (var current = source as DependencyObject; current is not null; current = UiTree.Parent(current))
            if (current is Button button) return button.Content is AlbumTileLayout ? button : null;
        return null;
    }

    private bool BeginSwipe(object source, Point point)
    {
        CancelSwipe();
        var card = FindPhotoCard(source);
        if (_actionsCard is not null && !UiTree.Contains((Grid)_actionsCard.Parent, source as DependencyObject)
            && !UiTree.Contains(_actionRail!, source as DependencyObject))
            DismissPhotoActions();
        if (DataContext is not AlbumSession session || session.IsBusy || card?.DataContext is not PageDocument page) return false;
        _swipeCard = card;
        _swipePage = page;
        _start = point;
        return true;
    }

    private bool MoveSwipe(Point point, Func<bool> capture)
    {
        if (_swipeCard is null || _swipePage is null || !ReferenceEquals(_swipeCard.DataContext,_swipePage) || Session.IsBusy) return false;
        var delta = point - _start;
        if (_swipeDirection == 0)
        {
            var x = Math.Abs(delta.X);
            var y = Math.Abs(delta.Y);
            if (y >= 12 && y >= x) { CancelSwipe(); DismissPhotoActions(); return false; }
            if (x < 18 || x < y * 1.35 || !capture()) return false;
            _swipeDirection = Math.Sign(delta.X) * InwardDirection;
            if (_swipeDirection > 0) ShowSwipePreview(_swipeCard, _swipePage);
            else if (!Session.IsMulti && !_actionsOpen) PrepareActions(_swipeCard);
        }
        if (_swipeDirection < 0 && !_actionsOpen && _actionSlide is { } slide)
            slide.X = -InwardDirection * Math.Clamp(-delta.X * InwardDirection, 0, _actionRail!.Width);
        return true;
    }

    private bool FinishSwipe()
    {
        var direction = _swipeDirection;
        var card = _swipeCard;
        var page = _swipePage;
        var slideDistance = Math.Abs((_actionSlide?.X ?? 0));
        EndSwipeInput();
        if (direction < 0 && card is not null && page is not null && ReferenceEquals(card.DataContext, page))
        {
            if (Session.IsMulti) { if (!page.IsMarked) Session.ToggleMark(page); }
            else if ((_actionsOpen || slideDistance >= 12) && ReferenceEquals(_actionsCard, card)) OpenActions();
            else DismissPhotoActions();
        }
        return direction != 0;
    }

    private void CancelSwipe()
    {
        if (!_actionsOpen) DismissPhotoActions();
        EndSwipeInput();
    }

    private void EndSwipeInput()
    {
        var touch = _swipeTouch;
        _swipeTouch = null;
        _swipeDirection = 0;
        _swipeCard = null;
        _swipePage = null;
        if (touch?.Captured == this) touch.Capture(null);
        if (IsMouseCaptured) ReleaseMouseCapture();
        _previewRequest?.Cancel();
        SwipePreview.IsOpen = false;
        SwipePreview.PlacementTarget = null;
        SwipePreviewImage.Source = null;
    }

    private async void ShowSwipePreview(Button card, PageDocument page)
    {
        DismissPhotoActions();
        SwipePreview.Placement = IsRightSide ? PlacementMode.Left : PlacementMode.Right;
        SwipePreview.HorizontalOffset = InwardDirection * 8;
        SetSwipePreviewImage(page.Thumbnail);
        SwipePreview.PlacementTarget = card;
        SwipePreview.IsOpen = true;
        if ((page.ProcessedPath ?? page.SourcePath) is not { } path) return;
        using var request = new CancellationTokenSource();
        _previewRequest = request;
        try
        {
            var image = await AlbumImageCache.LoadAsync(path, 960, request.Token);
            if (!request.IsCancellationRequested) SetSwipePreviewImage(image);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (AlbumImageCache.IsImageError(error)) { }
        finally { if (ReferenceEquals(_previewRequest, request)) _previewRequest = null; }
    }

    private void SetSwipePreviewImage(ImageSource image)
    {
        var (width, height) = image is BitmapSource bitmap
            ? ((double)bitmap.PixelWidth, (double)bitmap.PixelHeight)
            : (image.Width, image.Height);
        if (!(width > 0 && height > 0)) return;
        var maxWidth = 720d;
        var maxHeight = 650d;
        if (Window.GetWindow(this) is { } window)
        {
            var topLeft = window.TranslatePoint(new Point(), this);
            var bottomRight = window.TranslatePoint(new Point(window.ActualWidth, window.ActualHeight), this);
            var inwardSpace = IsRightSide ? -topLeft.X : bottomRight.X - ActualWidth;
            maxWidth = Math.Max(1, Math.Min(maxWidth, inwardSpace - 24));
            maxHeight = Math.Max(1, Math.Min(maxHeight, bottomRight.Y - topLeft.Y - 28));
        }
        var scale = Math.Min(maxWidth / width, maxHeight / height);
        SwipePreviewImage.Width = width * scale;
        SwipePreviewImage.Height = height * scale;
        SwipePreviewImage.Source = image;
    }

    private void MoreClick(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (Session.IsMulti || Session.IsBusy || sender is not Button { Parent: Grid face }) return;
        var card = face.Children.OfType<Button>().First(button => button.Content is AlbumTileLayout);
        if (ReferenceEquals(_actionsCard, card)) DismissPhotoActions();
        else
        {
            PrepareActions(card);
            OpenActions();
        }
    }

    private void PrepareActions(Button card)
    {
        DismissPhotoActions();
        var face = (Grid)card.Parent;
        var tile = (Grid)face.Parent;
        _actionsCard = card;
        _actionRail = tile.Children.OfType<Border>().Single();
        if (face.RenderTransform is not TranslateTransform slide)
            face.RenderTransform = slide = new TranslateTransform();
        _actionSlide = slide;
        _actionRail.Visibility = Visibility.Visible;
        _actionsScrollOffset = _lastScrollOffset;
        card.Unloaded += OnActionsCardUnloaded;
        card.DataContextChanged += OnActionsCardChanged;
    }

    private void OpenActions()
    {
        _actionsOpen = true;
        _actionsScrollOffset = _lastScrollOffset;
        _actionRail!.IsHitTestVisible = true;
        KeyboardNavigation.SetTabNavigation(_actionRail, KeyboardNavigationMode.Continue);
        var slide = _actionSlide!;
        var current = slide.X;
        slide.X = -InwardDirection * _actionRail.Width;
        if (!SystemParameters.ClientAreaAnimation || !Preferences.PresentationSettings.Current.InterfaceTransitions)
        {
            slide.BeginAnimation(TranslateTransform.XProperty, null);
            return;
        }
        var settle = new DoubleAnimation(current, slide.X, TimeSpan.FromMilliseconds(115))
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        slide.BeginAnimation(TranslateTransform.XProperty, settle);
    }

    internal void DismissPhotoActions()
    {
        if (_actionsCard is not { } card) return;
        ResetPhotoConfirmation();
        card.Unloaded -= OnActionsCardUnloaded;
        card.DataContextChanged -= OnActionsCardChanged;
        _actionSlide!.BeginAnimation(TranslateTransform.XProperty, null);
        _actionSlide.X = 0;
        _actionRail!.IsHitTestVisible = false;
        KeyboardNavigation.SetTabNavigation(_actionRail, KeyboardNavigationMode.None);
        _actionRail.Visibility = Visibility.Hidden;
        _actionSlide = null;
        _actionRail = null;
        _actionsCard = null;
        _actionsOpen = false;
    }

    private void OnActionsCardUnloaded(object sender, RoutedEventArgs e) => DismissPhotoActions();
    private void OnActionsCardChanged(object sender, DependencyPropertyChangedEventArgs e) => DismissPhotoActions();

    private void SaveOneClick(object sender, RoutedEventArgs e) => RunAction((Button)sender, SaveOneRequested);
    private void HideOneClick(object sender, RoutedEventArgs e) => RequestPhotoConfirmation((Button)sender, ConfirmationKind.Hide);
    private void DeleteOneClick(object sender, RoutedEventArgs e) => RequestPhotoConfirmation((Button)sender, ConfirmationKind.Delete);

    private void RequestPhotoConfirmation(Button button, ConfirmationKind kind)
    {
        if (!_actionsOpen || !button.IsEnabled || !UiTree.Contains(_actionRail!, button)) return;
        _photoConfirmation = kind;
        var content = (Grid)_actionRail!.Child;
        var choices = content.Children.OfType<UniformGrid>().Single();
        var confirmation = content.Children.OfType<Grid>().Single();
        var confirm = confirmation.Children.OfType<Button>().First(b => b.Name == "ConfirmPhotoActionButton");
        var hint = confirmation.Children.OfType<TextBlock>().Single();
        var deleting = kind == ConfirmationKind.Delete;
        confirm.Content = deleting ? "确认删除" : "确认隐藏";
        hint.Text = deleting ? "移到回收站" : "保留原文件";
        if (deleting) confirm.Foreground = new SolidColorBrush(Color.FromRgb(173, 58, 79));
        else confirm.SetResourceReference(ForegroundProperty, "AccentVioletText");
        choices.Visibility = Visibility.Collapsed;
        confirmation.Visibility = Visibility.Visible;
    }

    private void ResetPhotoConfirmation()
    {
        if (_photoConfirmation == ConfirmationKind.None || _actionRail?.Child is not Grid content) return;
        content.Children.OfType<Grid>().Single().Visibility = Visibility.Collapsed;
        content.Children.OfType<UniformGrid>().Single().Visibility = Visibility.Visible;
        _photoConfirmation = ConfirmationKind.None;
    }

    private void CancelPhotoActionClick(object sender, RoutedEventArgs e) => ResetPhotoConfirmation();

    private void ConfirmPhotoActionClick(object sender, RoutedEventArgs e)
    {
        if (_actionsCard?.DataContext is not PageDocument page) return;
        var kind = _photoConfirmation;
        if (kind == ConfirmationKind.Delete && (page.SourcePath is null || page.IsScanPending))
        {
            ResetPhotoConfirmation();
            return;
        }
        if (kind != ConfirmationKind.None)
            RunAction((Button)sender, kind == ConfirmationKind.Delete ? DeleteOneRequested : HideOneRequested);
    }

    private void RunAction(Button button, Action<PageDocument>? action)
    {
        if (!_actionsOpen || !button.IsEnabled || _actionsCard?.DataContext is not PageDocument page ||
            !UiTree.Contains(_actionRail!, button)) return;
        DismissPhotoActions();
        if (!Session.IsBusy && !Session.IsMulti && Session.Items.Contains(page)) action?.Invoke(page);
    }
}
