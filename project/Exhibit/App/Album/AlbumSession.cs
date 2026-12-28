using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using Exhibit.App.Pages;

namespace Exhibit.App.Album;

public sealed class AlbumSession : INotifyPropertyChanged
{
	private readonly HashSet<PageDocument> _tracked = new HashSet<PageDocument>();

	private readonly HashSet<PageDocument> _marked = new HashSet<PageDocument>();

	private PageDocument? _current;

	private bool _multi;

	private bool _busy;

	private int _batch;

	public ObservableCollection<PageDocument> Items { get; } = new ObservableCollection<PageDocument>();

	public bool IsMulti => _multi;

	public bool IsBusy
	{
		get
		{
			return _busy;
		}
		set
		{
			if (_busy != value)
			{
				_busy = value;
				Notify();
			}
		}
	}

	public bool CanInteract => !_busy;

	public bool CanAct
	{
		get
		{
			if (!_busy)
			{
				return _marked.Count > 0;
			}
			return false;
		}
	}

	public string Summary
	{
		get
		{
			if (!_multi)
			{
				return $"{Items.Count} 张照片";
			}
			return SelectionLabel;
		}
	}

	public string CompactSummary
	{
		get
		{
			if (_multi)
			{
				return $"已选 {_marked.Count} 项";
			}
			return $"{Items.Count} 张照片";
		}
	}

	public string SelectAllLabel
	{
		get
		{
			if (Items.Count <= 0 || _marked.Count != Items.Count)
			{
				return "全选";
			}
			return "清空";
		}
	}

	public string SelectionLabel => $"已选 {_marked.Count} / {Items.Count} 项";

	public IReadOnlyList<PageDocument> Marked => Items.Where((PageDocument p) => p.IsMarked).ToArray();

	public event PropertyChangedEventHandler? PropertyChanged;

	public AlbumSession()
	{
		Items.CollectionChanged += CollectionChanged;
	}

	private void CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
	{
		if (e.Action == NotifyCollectionChangedAction.Reset)
		{
			PageDocument[] array = _tracked.ToArray();
			foreach (PageDocument p in array)
			{
				Detach(p);
			}
		}
		if (e.OldItems != null)
		{
			foreach (PageDocument oldItem in e.OldItems)
			{
				Detach(oldItem);
			}
		}
		if (e.NewItems != null)
		{
			foreach (PageDocument newItem in e.NewItems)
			{
				if (_tracked.Add(newItem))
				{
					newItem.PropertyChanged += ItemChanged;
					if (newItem.IsMarked)
					{
						_marked.Add(newItem);
					}
				}
			}
		}
		Notify();
		void Detach(PageDocument pageDocument2)
		{
			pageDocument2.PropertyChanged -= ItemChanged;
			_tracked.Remove(pageDocument2);
			_marked.Remove(pageDocument2);
			if (pageDocument2 == _current)
			{
				pageDocument2.IsCurrent = false;
				_current = null;
			}
		}
	}

	private void ItemChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (!(e.PropertyName != "IsMarked") && sender is PageDocument pageDocument)
		{
			if (pageDocument.IsMarked)
			{
				_marked.Add(pageDocument);
			}
			else
			{
				_marked.Remove(pageDocument);
			}
			Notify();
		}
	}

	public void SetCurrent(PageDocument? page)
	{
		if (_current != page)
		{
			if (_current != null)
			{
				_current.IsCurrent = false;
			}
			_current = page;
			if (page != null)
			{
				page.IsCurrent = true;
			}
		}
	}

	private void Batch(Action change)
	{
		_batch++;
		try
		{
			change();
		}
		finally
		{
			if (--_batch == 0)
			{
				Notify();
			}
		}
	}

	public void ToggleMulti()
	{
		if (_busy)
		{
			return;
		}
		Batch(() =>
		{
			_multi = !_multi;
			PageDocument[] array = _marked.ToArray();
			for (int i = 0; i < array.Length; i++)
			{
				array[i].IsMarked = false;
			}
		});
	}

	public void ToggleMark(PageDocument p)
	{
		if (_multi && !_busy && _tracked.Contains(p))
		{
			p.IsMarked = !p.IsMarked;
		}
	}

	public void EndMulti()
	{
		if (!_multi && _marked.Count == 0)
		{
			return;
		}
		Batch(() =>
		{
			_multi = false;
			PageDocument[] array = _marked.ToArray();
			for (int i = 0; i < array.Length; i++)
			{
				array[i].IsMarked = false;
			}
		});
	}

	public void ToggleAll()
	{
		if (!_multi || _busy)
		{
			return;
		}
		bool mark = _marked.Count != Items.Count;
		Batch(() =>
		{
			foreach (PageDocument item in Items)
			{
				item.IsMarked = mark;
			}
		});
	}

	public IReadOnlyList<PageDocument> RemoveMarked()
	{
		if (_busy)
		{
			return Array.Empty<PageDocument>();
		}
		IReadOnlyList<PageDocument> removed = Marked;
		Batch(() =>
		{
			foreach (PageDocument item in removed)
			{
				Items.Remove(item);
				item.IsMarked = false;
				item.IsCurrent = false;
			}
		});
		return removed;
	}

	private void Notify()
	{
		if (_batch == 0)
		{
			PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
		}
	}
}
