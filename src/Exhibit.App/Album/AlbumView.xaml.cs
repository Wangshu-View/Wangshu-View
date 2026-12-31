using System.Windows;
using System.Windows.Controls;
using Exhibit.App.Pages;
namespace Exhibit.App.Album;
public partial class AlbumView : UserControl
{
    public AlbumView()
    {
        InitializeComponent();
        InitializeGestures();
        IsVisibleChanged+=(_,_)=>{if(IsVisible&&DataContext is AlbumSession session && session.Items.FirstOrDefault(p=>p.IsCurrent) is {} page)ScrollTo(page);};
    }
    public AlbumSession Session { get => (AlbumSession)DataContext; set => DataContext = value; }
    public event Action<PageDocument>? PreviewRequested;
    public event Action? ReturnLiveRequested;
    public event Action? ExportRequested;
    public event Action? RemoveRequested;
    internal event Action? DeleteMarkedRequested;
    private enum ConfirmationKind { None, Hide, Delete }
    private ConfirmationKind _batchConfirmation;
    private void PageClick(object sender, RoutedEventArgs e)
    {
        if (!ReferenceEquals(sender,e.Source) || _swipeDirection!=0) return;
        if (sender is not Button { DataContext: PageDocument p }) return;
        if (ReferenceEquals(_actionsCard,sender)) { DismissPhotoActions(); return; }
        if (Session.IsMulti) Session.ToggleMark(p);
        else if (p.IsCurrent) ReturnLiveRequested?.Invoke();
        else PreviewRequested?.Invoke(p);
    }
    public void ScrollTo(PageDocument page) { if(IsVisible)Thumbnails.ScrollIntoView(page); }
    private void MultiClick(object sender, RoutedEventArgs e) => Session.ToggleMulti();
    private void AllClick(object sender, RoutedEventArgs e) => Session.ToggleAll();
    private void ExportClick(object sender, RoutedEventArgs e) => ExportRequested?.Invoke();
    private void RemoveClick(object sender, RoutedEventArgs e) => RequestBatchConfirmation(ConfirmationKind.Hide);
    private void DeleteMarkedClick(object sender, RoutedEventArgs e) => RequestBatchConfirmation(ConfirmationKind.Delete);

    private void RequestBatchConfirmation(ConfirmationKind kind)
    {
        if (!Session.IsMulti || !Session.CanAct) return;
        _batchConfirmation = kind;
        ConfirmBatchActionButton.Content = kind == ConfirmationKind.Delete ? "确认删除" : "确认隐藏";
        ConfirmBatchActionButton.ToolTip = kind == ConfirmationKind.Delete ? "将可删除的原照片移到回收站" : "保留原文件";
        BatchActions.Visibility = Visibility.Collapsed;
        BatchConfirmation.Visibility = Visibility.Visible;
    }

    internal void ResetBatchConfirmation()
    {
        if (_batchConfirmation == ConfirmationKind.None) return;
        _batchConfirmation = ConfirmationKind.None;
        BatchConfirmation.Visibility = Visibility.Collapsed;
        BatchActions.Visibility = Visibility.Visible;
    }

    private void CancelBatchActionClick(object sender, RoutedEventArgs e) => ResetBatchConfirmation();
    private void ConfirmBatchActionClick(object sender, RoutedEventArgs e)
    {
        var kind = _batchConfirmation;
        ResetBatchConfirmation();
        if (!Session.IsMulti || !Session.CanAct) return;
        if (kind == ConfirmationKind.Delete) DeleteMarkedRequested?.Invoke();
        if (kind == ConfirmationKind.Hide) RemoveRequested?.Invoke();
    }
}
