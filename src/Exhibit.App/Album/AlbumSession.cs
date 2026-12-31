using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Exhibit.App.Pages;
namespace Exhibit.App.Album;
/// <summary>Shared album state. Bulk mark operations emit one state notification;
/// counts are maintained incrementally rather than allocating selection snapshots.</summary>
public sealed class AlbumSession : INotifyPropertyChanged
{
    public ObservableCollection<PageDocument> Items { get; } = new();
    private readonly HashSet<PageDocument> _tracked = new(), _marked = new();
    private PageDocument? _current;
    private bool _multi, _busy;
    private int _batch;
    public bool IsMulti => _multi;
    public bool IsBusy { get => _busy; set { if(_busy==value)return;_busy=value;Notify(); } }
    public bool CanInteract => !_busy;
    public bool CanAct => !_busy && _marked.Count > 0;
    public string Summary => _multi ? SelectionLabel : $"{Items.Count} 张照片";
    public string CompactSummary => _multi ? $"已选 {_marked.Count} 项" : $"{Items.Count} 张照片";
    public string SelectAllLabel => Items.Count>0 && _marked.Count==Items.Count ? "清空" : "全选";
    public string SelectionLabel => $"已选 {_marked.Count} / {Items.Count} 项";
    public IReadOnlyList<PageDocument> Marked => Items.Where(p => p.IsMarked).ToArray();
    public event PropertyChangedEventHandler? PropertyChanged;
    public AlbumSession() => Items.CollectionChanged += CollectionChanged;
    private void CollectionChanged(object? sender,NotifyCollectionChangedEventArgs e)
    {
        void Detach(PageDocument p){p.PropertyChanged-=ItemChanged;_tracked.Remove(p);_marked.Remove(p);if(p==_current){p.IsCurrent=false;_current=null;}}
        if(e.Action==NotifyCollectionChangedAction.Reset)foreach(var p in _tracked.ToArray())Detach(p);
        if(e.OldItems is not null)foreach(PageDocument p in e.OldItems)Detach(p);
        if(e.NewItems is not null)foreach(PageDocument p in e.NewItems)if(_tracked.Add(p)){p.PropertyChanged+=ItemChanged;if(p.IsMarked)_marked.Add(p);}
        Notify();
    }
    private void ItemChanged(object? sender,PropertyChangedEventArgs e)
    {
        if(e.PropertyName!=nameof(PageDocument.IsMarked)||sender is not PageDocument page)return;
        if(page.IsMarked)_marked.Add(page);else _marked.Remove(page);Notify();
    }
    public void SetCurrent(PageDocument? page)
    {
        if(_current==page)return;
        if(_current is not null)_current.IsCurrent=false;
        _current=page;if(page is not null)page.IsCurrent=true;
    }
    private void Batch(Action change){_batch++;try{change();}finally{if(--_batch==0)Notify();}}
    public void ToggleMulti()
    { if(_busy)return;Batch(()=>{_multi=!_multi;foreach(var p in _marked.ToArray())p.IsMarked=false;}); }
    public void ToggleMark(PageDocument p){if(_multi&&!_busy&&_tracked.Contains(p))p.IsMarked=!p.IsMarked;}
    public void EndMulti()
    { if(!_multi&&_marked.Count==0)return;Batch(()=>{_multi=false;foreach(var p in _marked.ToArray())p.IsMarked=false;}); }
    public void ToggleAll()
    { if(!_multi||_busy)return;var mark=_marked.Count!=Items.Count;Batch(()=>{foreach(var p in Items)p.IsMarked=mark;}); }
    public IReadOnlyList<PageDocument> RemoveMarked()
    {
        if(_busy)return Array.Empty<PageDocument>();
        var removed=Marked;
        Batch(()=>{foreach(var p in removed){Items.Remove(p);p.IsMarked=false;p.IsCurrent=false;}});
        return removed;
    }
    private void Notify(){if(_batch==0)PropertyChanged?.Invoke(this,new(null));}
}
