using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Ink;

namespace Exhibit.App.Annotations;

internal sealed class AnnotationDocument
{
	private sealed record IndexedStroke(int Index, CachedInkStroke Stroke);

	private sealed record InkEdit(IndexedStroke[] Removed, IndexedStroke[] Added)
	{
		public long Bytes => 128 + Removed.Sum((IndexedStroke s) => s.Stroke.EstimatedBytes) + Added.Sum((IndexedStroke s) => s.Stroke.EstimatedBytes);
	}

	public const int MaxPoints = 250000;

	public const int MaxStrokes = 20000;

	private const long HistoryBudget = 16777216L;

	private const int HistoryLimit = 128;

	private readonly LinkedList<InkEdit> _undo = new LinkedList<InkEdit>();

	private readonly Stack<InkEdit> _redo = new Stack<InkEdit>();

	private readonly Dictionary<(int, int), HashSet<CachedInkStroke>> _index = new Dictionary<(int, int), HashSet<CachedInkStroke>>();

	private readonly HashSet<CachedInkStroke> _broadStrokes = new HashSet<CachedInkStroke>();

	private CachedInkStroke[]? _eraseBefore;

	private long _historyBytes;

	public StrokeCollection Strokes { get; } = new StrokeCollection();

	public bool CanUndo => _undo.Count > 0;

	public bool CanRedo => _redo.Count > 0;

	public bool HasStrokes => ((Collection<Stroke>)(object)Strokes).Count > 0;

	public bool IsErasing => _eraseBefore != null;

	public long Revision { get; private set; }

	public long HistoryBytes => _historyBytes;

	public int PointCount { get; private set; }

	public event Action? Changed;

	public event Action<string>? Notice;

	public bool TrimOldestHistory()
	{
		LinkedListNode<InkEdit> first = _undo.First;
		if (first == null)
		{
			return false;
		}
		_historyBytes -= first.Value.Bytes;
		_undo.RemoveFirst();
		return true;
	}

	public void Load(IEnumerable<CachedInkStroke> strokes)
	{
		foreach (CachedInkStroke stroke in strokes)
		{
			AddAt(((Collection<Stroke>)(object)Strokes).Count, stroke);
		}
	}

	public void Add(CachedInkStroke stroke)
	{
		if (PointCount + stroke.Record.Nodes.Length > 250000 || ((Collection<Stroke>)(object)Strokes).Count >= 20000)
		{
			Notice?.Invoke("本页批注已达到容量上限，请换页或先另存批注图");
			return;
		}
		int count = ((Collection<Stroke>)(object)Strokes).Count;
		AddAt(count, stroke);
		Commit(new InkEdit(Array.Empty<IndexedStroke>(), new IndexedStroke[1]
		{
			new IndexedStroke(count, stroke)
		}));
	}

	public void BeginErase()
	{
		if (_eraseBefore == null)
		{
			_eraseBefore = ((IEnumerable)Strokes).Cast<CachedInkStroke>().ToArray();
		}
	}

	public void Erase(Point from, Point to, double radius)
	{
		if (_eraseBefore == null)
		{
			throw new InvalidOperationException("No eraser transaction.");
		}
		Rect bounds = new Rect(from, to);
		bounds.Inflate(radius, radius);
		HashSet<CachedInkStroke> hashSet = new HashSet<CachedInkStroke>();
		hashSet.UnionWith(_broadStrokes);
		foreach (var item in Cells(bounds))
		{
			if (_index.TryGetValue(item, out HashSet<CachedInkStroke> value))
			{
				hashSet.UnionWith(value);
			}
		}
		foreach (CachedInkStroke item2 in hashSet)
		{
			if (!bounds.IntersectsWith(item2.InkBounds))
			{
				continue;
			}
			CachedInkStroke[] array = InkEraser.Cut(item2, from, to, radius);
			if (array == null)
			{
				continue;
			}
			if (PointCount - item2.Record.Nodes.Length + array.Sum((CachedInkStroke s) => s.Record.Nodes.Length) > 250000 || ((Collection<Stroke>)(object)Strokes).Count - 1 + array.Length > 20000)
			{
				Notice?.Invoke("本页批注已达到容量上限，请先另存批注图");
				continue;
			}
			int num = Strokes.IndexOf((Stroke)(object)item2);
			if (num >= 0)
			{
				Remove(item2);
				CachedInkStroke[] array2 = array;
				foreach (CachedInkStroke stroke in array2)
				{
					AddAt(num++, stroke);
				}
			}
		}
	}

	public void EndErase(bool commit)
	{
		CachedInkStroke[] eraseBefore = _eraseBefore;
		if (eraseBefore == null)
		{
			return;
		}
		_eraseBefore = null;
		HashSet<CachedInkStroke> beforeSet = eraseBefore.ToHashSet();
		CachedInkStroke[] source = ((IEnumerable)Strokes).Cast<CachedInkStroke>().ToArray();
		HashSet<CachedInkStroke> afterSet = source.ToHashSet();
		IndexedStroke[] array = (from s in eraseBefore.Select((CachedInkStroke s, int i) => new IndexedStroke(i, s))
			where !afterSet.Contains(s.Stroke)
			select s).ToArray();
		IndexedStroke[] array2 = (from s in source.Select((CachedInkStroke s, int i) => new IndexedStroke(i, s))
			where !beforeSet.Contains(s.Stroke)
			select s).ToArray();
		if (array.Length != 0 || array2.Length != 0)
		{
			InkEdit edit = new InkEdit(array, array2);
			if (commit)
			{
				Commit(edit);
			}
			else
			{
				Apply(edit, undo: true);
			}
		}
	}

	/// <summary>清空当前页全部笔迹，整体作为一次可撤销的编辑写入历史。</summary>
	public bool ClearAll()
	{
		if (_eraseBefore != null || ((Collection<Stroke>)(object)Strokes).Count == 0)
		{
			return false;
		}
		IndexedStroke[] array = ((IEnumerable)Strokes).Cast<CachedInkStroke>().Select((CachedInkStroke s, int index) => new IndexedStroke(index, s)).ToArray();
		foreach (IndexedStroke item in array)
		{
			Remove(item.Stroke);
		}
		Commit(new InkEdit(array, Array.Empty<IndexedStroke>()));
		return true;
	}

	public void Undo()
	{
		LinkedListNode<InkEdit> last = _undo.Last;
		if (last != null && !IsErasing)
		{
			_undo.RemoveLast();
			Apply(last.Value, undo: true);
			_redo.Push(last.Value);
			Notify();
		}
	}

	public void Redo()
	{
		if (!IsErasing && _redo.TryPop(out InkEdit result))
		{
			Apply(result, undo: false);
			_undo.AddLast(result);
			Notify();
		}
	}

	private void Commit(InkEdit edit)
	{
		foreach (InkEdit item in _redo)
		{
			_historyBytes -= item.Bytes;
		}
		_redo.Clear();
		_undo.AddLast(edit);
		_historyBytes += edit.Bytes;
		while (_historyBytes > 16777216 || _undo.Count > 128)
		{
			LinkedListNode<InkEdit> first = _undo.First;
			if (first == null)
			{
				break;
			}
			_historyBytes -= first.Value.Bytes;
			_undo.RemoveFirst();
		}
		Notify();
	}

	private void Notify()
	{
		Revision++;
		Changed?.Invoke();
	}

	private void Apply(InkEdit edit, bool undo)
	{
		IndexedStroke[] array = (undo ? edit.Added : edit.Removed);
		IndexedStroke[] array2 = (undo ? edit.Removed : edit.Added);
		IndexedStroke[] array3 = array;
		foreach (IndexedStroke indexedStroke in array3)
		{
			Remove(indexedStroke.Stroke);
		}
		array3 = array2;
		foreach (IndexedStroke indexedStroke2 in array3)
		{
			AddAt(Math.Min(indexedStroke2.Index, ((Collection<Stroke>)(object)Strokes).Count), indexedStroke2.Stroke);
		}
	}

	private void AddAt(int index, CachedInkStroke stroke)
	{
		((Collection<Stroke>)(object)Strokes).Insert(index, (Stroke)(object)stroke);
		PointCount += stroke.Record.Nodes.Length;
		if (IsBroad(stroke.InkBounds))
		{
			_broadStrokes.Add(stroke);
			return;
		}
		foreach (var item in Cells(stroke.InkBounds))
		{
			if (!_index.TryGetValue(item, out HashSet<CachedInkStroke> value))
			{
				value = (_index[item] = new HashSet<CachedInkStroke>());
			}
			value.Add(stroke);
		}
	}

	private void Remove(CachedInkStroke stroke)
	{
		((Collection<Stroke>)(object)Strokes).Remove((Stroke)(object)stroke);
		PointCount -= stroke.Record.Nodes.Length;
		if (_broadStrokes.Remove(stroke))
		{
			return;
		}
		foreach (var item in Cells(stroke.InkBounds))
		{
			if (_index.TryGetValue(item, out HashSet<CachedInkStroke> value))
			{
				value.Remove(stroke);
				if (value.Count == 0)
				{
					_index.Remove(item);
				}
			}
		}
	}

	private static IEnumerable<(int, int)> Cells(Rect bounds)
	{
		if (bounds.IsEmpty)
		{
			yield break;
		}
		for (int x = (int)Math.Floor(bounds.Left / 256.0); (double)x <= Math.Floor(bounds.Right / 256.0); x++)
		{
			for (int y = (int)Math.Floor(bounds.Top / 256.0); (double)y <= Math.Floor(bounds.Bottom / 256.0); y++)
			{
				yield return (x, y);
			}
		}
	}

	private static bool IsBroad(Rect bounds)
	{
		return (Math.Floor(bounds.Right / 256.0) - Math.Floor(bounds.Left / 256.0) + 1.0) * (Math.Floor(bounds.Bottom / 256.0) - Math.Floor(bounds.Top / 256.0) + 1.0) > 128.0;
	}

	public AnnotationDocument()
	{
	}
}
