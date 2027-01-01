using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Exhibit.App.Annotations;
using Exhibit.App.Canvas;
using Exhibit.App.Imaging;
using Exhibit.App.Pages;
using Exhibit.Core;

namespace Exhibit.App.Compare;

/// <summary>
/// 多图对比工作区：2–9 张图片以网格并排显示，图片间以灰色分割线分隔。
/// 每个格子拥有独立 ZoomCanvas，可单独平移、缩放、批注、擦除、撤销重做与回中；
/// 底部批注工具栏作用于当前激活格子。
/// </summary>
public partial class CompareView : UserControl
{
	private sealed class Pane
	{
		public PageDocument Document = null!;

		public ZoomCanvas Canvas = null!;

		public Border Frame = null!;

		public TextBlock Badge = null!;

		public bool Ready;
	}

	private readonly List<Pane> _panes = new List<Pane>();

	private Pane? _active;

	internal AnnotationStore? Store { get; set; }

	public Func<BitmapSource, int>? RotationProvider { get; set; }

	public event Action? StateChanged;

	public event Action? ExitRequested;

	public int Count => _panes.Count;

	public int MaxCount => 9;

	public PageDocument? ActivePage => _active?.Document;

	public ZoomCanvas? ActiveCanvas => _active?.Canvas;

	internal AnnotationDocument? ActiveDocument => _active?.Canvas.AnnotationDocument;

	public IReadOnlyList<PageDocument> Pages => _panes.Select((Pane p) => p.Document).ToArray();

	internal ZoomCanvas? CanvasAt(int index)
	{
		return index >= 0 && index < _panes.Count ? _panes[index].Canvas : null;
	}

	internal AnnotationDocument? DocumentAt(int index)
	{
		return index >= 0 && index < _panes.Count ? _panes[index].Canvas.AnnotationDocument : null;
	}

	internal bool IsReady(int index)
	{
		return index >= 0 && index < _panes.Count && _panes[index].Ready;
	}

	/// <summary>窗格网格容器（对比模式 DX 覆盖层与浮层对齐用）。</summary>
	internal Panel PaneGridElement => PaneGrid;

	/// <summary>当前激活窗格序号，未选中为 -1。</summary>
	internal int ActiveIndex => _active == null ? -1 : _panes.IndexOf(_active);

	/// <summary>激活窗格变化通知（供 DX 浮层高亮框刷新）。</summary>
	internal event Action? ActivePaneChanged;

	/// <summary>窗格数量或组成变化通知（供 DX 浮层重建隔框/角标）。</summary>
	internal event Action? PanesChanged;

	/// <summary>第 index 个窗格 ZoomCanvas 相对 PaneGrid 的 DIP 矩形。</summary>
	internal Rect CanvasBoundsAt(int index)
	{
		if (index < 0 || index >= _panes.Count)
		{
			return Rect.Empty;
		}
		ZoomCanvas c = _panes[index].Canvas;
		if (c.ActualWidth <= 0.0 || c.ActualHeight <= 0.0)
		{
			return Rect.Empty;
		}
		Point o = c.TransformToVisual(PaneGrid).Transform(new Point(0.0, 0.0));
		return new Rect(o.X, o.Y, c.ActualWidth, c.ActualHeight);
	}

	/// <summary>第 index 个窗格外框（含 2px 激活描边）相对 PaneGrid 的 DIP 矩形。</summary>
	internal Rect PaneFrameBounds(int index)
	{
		if (index < 0 || index >= _panes.Count)
		{
			return Rect.Empty;
		}
		Border f = _panes[index].Frame;
		if (f.ActualWidth <= 0.0 || f.ActualHeight <= 0.0)
		{
			return Rect.Empty;
		}
		Point o = f.TransformToVisual(PaneGrid).Transform(new Point(0.0, 0.0));
		return new Rect(o.X, o.Y, f.ActualWidth, f.ActualHeight);
	}

	internal string PaneTitleAt(int index)
	{
		return index >= 0 && index < _panes.Count ? _panes[index].Document.Title : "";
	}

	/// <summary>按序号激活窗格（DX 输入命中窗格时调用，等价于点击其外框）。</summary>
	internal void SetActivePaneAt(int index)
	{
		if (index >= 0 && index < _panes.Count)
		{
			SetActivePane(_panes[index]);
		}
	}

	/// <summary>把对比模式 DX 覆盖层插入根网格（位于窗格网格之上、顶部标题条之下），并与 PaneGrid 对齐。</summary>
	internal void InstallDxOverlay(FrameworkElement host)
	{
		if (host.Parent != null)
		{
			return;
		}
		Grid root = (Grid)Content;
		host.HorizontalAlignment = HorizontalAlignment.Stretch;
		host.VerticalAlignment = VerticalAlignment.Stretch;
		host.Margin = PaneGrid.Margin;
		root.Children.Insert(1, host);
	}

	internal int GridRows => PaneGrid.RowDefinitions.Count;

	internal int GridColumns => PaneGrid.ColumnDefinitions.Count;

	internal int GridChildren => PaneGrid.Children.Count;

	internal Brush DividerBrush => PaneGrid.Background;

	public CompareView()
	{
		InitializeComponent();
	}

	public bool Contains(PageDocument page)
	{
		return _panes.Any((Pane p) => object.ReferenceEquals(p.Document, page));
	}

	public async Task<bool> AddPageAsync(PageDocument document)
	{
		if (_panes.Count >= 9 || Contains(document))
		{
			return false;
		}
		Pane pane = new Pane();
		pane.Document = document;
		pane.Canvas = new ZoomCanvas
		{
			InkInputEnabled = true
		};
		pane.Badge = new TextBlock
		{
			Text = (_panes.Count + 1).ToString(),
			Foreground = Brushes.White,
			FontSize = 11.0,
			FontWeight = FontWeights.SemiBold
		};
		pane.Frame = new Border
		{
			Background = (Brush)FindResource("CanvasBackground"),
			BorderBrush = Brushes.Transparent,
			BorderThickness = new Thickness(2.0),
			Margin = new Thickness(1.0),
			ClipToBounds = true,
			Child = BuildPaneContent(pane, document)
		};
		Pane captured = pane;
		pane.Frame.PreviewMouseDown += delegate
		{
			SetActivePane(captured);
		};
		pane.Frame.PreviewTouchDown += delegate
		{
			SetActivePane(captured);
		};
		pane.Canvas.AnnotationStateChanged += delegate
		{
			if (_active == captured)
			{
				StateChanged?.Invoke();
			}
		};
		_panes.Add(pane);
		RebuildLayout();
		if (_active == null)
		{
			SetActivePane(pane, notify: false);
		}
		await LoadPaneAsync(pane);
		return true;
	}

	private FrameworkElement BuildPaneContent(Pane pane, PageDocument document)
	{
		Grid grid = new Grid();
		grid.Children.Add(pane.Canvas);
		Border badgeBorder = new Border
		{
			Background = new SolidColorBrush(Color.FromArgb(176, 22, 29, 40)),
			CornerRadius = new CornerRadius(10.0),
			Padding = new Thickness(8.0, 3.0, 8.0, 3.0),
			HorizontalAlignment = HorizontalAlignment.Left,
			VerticalAlignment = VerticalAlignment.Top,
			Margin = new Thickness(8.0),
			IsHitTestVisible = false,
			Child = pane.Badge
		};
		grid.Children.Add(badgeBorder);
		TextBlock title = new TextBlock
		{
			Text = document.Title,
			Foreground = Brushes.White,
			FontSize = 11.0,
			TextTrimming = TextTrimming.CharacterEllipsis,
			MaxWidth = 180.0
		};
		Border titleBorder = new Border
		{
			Background = new SolidColorBrush(Color.FromArgb(150, 22, 29, 40)),
			CornerRadius = new CornerRadius(9.0),
			Padding = new Thickness(8.0, 3.0, 8.0, 3.0),
			HorizontalAlignment = HorizontalAlignment.Left,
			VerticalAlignment = VerticalAlignment.Bottom,
			Margin = new Thickness(8.0),
			IsHitTestVisible = false,
			Child = title
		};
		grid.Children.Add(titleBorder);
		return grid;
	}

	private async Task LoadPaneAsync(Pane pane)
	{
		try
		{
			PageDocument document = pane.Document;
			string? path = document.DisplayPath;
			bool processed = document.ShowProcessed && document.ProcessedPath != null;
			CanvasPage page = processed ? (document.ProcessedPage ?? document.Page) : document.Page;
			BitmapSource? bitmap = null;
			if (document.SourcePath != null && path != null)
			{
				bitmap = await Task.Run(() => ImageLoader.Load(path));
			}
			if (!_panes.Contains(pane))
			{
				return;
			}
			if (bitmap != null && processed)
			{
				if (document.ProcessedPage == null || document.ProcessedPage.PixelWidth != bitmap.PixelWidth || document.ProcessedPage.PixelHeight != bitmap.PixelHeight)
				{
					document.ProcessedPage = new CanvasPage(bitmap.PixelWidth, bitmap.PixelHeight);
				}
				page = document.ProcessedPage;
			}
			pane.Canvas.ShowPage(page, bitmap);
			if (bitmap != null && RotationProvider != null)
			{
				pane.Canvas.SetImageRotation(RotationProvider(bitmap));
			}
			pane.Canvas.Fit();
			AnnotationStore store = Store ?? new AnnotationStore();
			// 批注跟着照片走：原图与处理图尺寸一致时共享同一份批注文档；尺寸不同（裁剪/校正）退回按显示版本分开
			string inkSource = document.SourcePath;
			if (processed && document.ProcessedPage != null && document.Page != null &&
				(document.ProcessedPage.Width != document.Page.Width || document.ProcessedPage.Height != document.Page.Height ||
				 document.ProcessedPage.PixelWidth != document.Page.PixelWidth || document.ProcessedPage.PixelHeight != document.Page.PixelHeight))
			{
				inkSource = document.SourcePath == null ? null : document.DisplayPath;
			}
			AnnotationDocument ink = await store.OpenAsync(document.ScanRoot, inkSource, page);
			if (!_panes.Contains(pane))
			{
				return;
			}
			pane.Canvas.SetAnnotationDocument(ink);
			pane.Ready = true;
			if (_active == pane)
			{
				StateChanged?.Invoke();
			}
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException || ex is ArgumentException || ex is InvalidOperationException)
		{
			pane.Badge.Text = "!";
		}
	}

	private void RebuildLayout()
	{
		PaneGrid.RowDefinitions.Clear();
		PaneGrid.ColumnDefinitions.Clear();
		PaneGrid.Children.Clear();
		int count = _panes.Count;
		int rows = ((count <= 3) ? 1 : ((count <= 6) ? 2 : 3));
		int columns = ((count <= 3) ? Math.Max(1, count) : ((count <= 4) ? 2 : 3));
		for (int r = 0; r < rows; r++)
		{
			PaneGrid.RowDefinitions.Add(new RowDefinition
			{
				Height = new GridLength(1.0, GridUnitType.Star)
			});
		}
		for (int c = 0; c < columns; c++)
		{
			PaneGrid.ColumnDefinitions.Add(new ColumnDefinition
			{
				Width = new GridLength(1.0, GridUnitType.Star)
			});
		}
		for (int i = 0; i < rows * columns; i++)
		{
			int row = i / columns;
			int column = i % columns;
			if (i < count)
			{
				Border frame = _panes[i].Frame;
				Grid.SetRow(frame, row);
				Grid.SetColumn(frame, column);
				PaneGrid.Children.Add(frame);
			}
			else
			{
				Border filler = new Border
				{
					Background = (Brush)FindResource("CanvasBackground"),
					Margin = new Thickness(1.0)
				};
				Grid.SetRow(filler, row);
				Grid.SetColumn(filler, column);
				PaneGrid.Children.Add(filler);
			}
		}
		HeaderText.Text = $"对比 · {count} / 9 张";
		PanesChanged?.Invoke();
	}

	private void SetActivePane(Pane pane, bool notify = true)
	{
		if (_active == pane)
		{
			return;
		}
		if (_active != null)
		{
			_active.Frame.BorderBrush = Brushes.Transparent;
		}
		_active = pane;
		pane.Frame.BorderBrush = (Brush)FindResource("AccentViolet");
		ActivePaneChanged?.Invoke();
		if (notify)
		{
			StateChanged?.Invoke();
		}
	}

	public void SelectPane(PageDocument document)
	{
		Pane? pane = _panes.FirstOrDefault((Pane p) => object.ReferenceEquals(p.Document, document));
		if (pane != null)
		{
			SetActivePane(pane);
		}
	}

	internal void ApplyTool(AnnotationTool tool, BrushSettings settings)
	{
		foreach (Pane pane in _panes)
		{
			pane.Canvas.SelectAnnotationTool(tool, settings);
		}
	}

	public void SetInputEnabled(bool enabled)
	{
		foreach (Pane pane in _panes)
		{
			pane.Canvas.InkInputEnabled = enabled;
		}
	}

	public void Clear()
	{
		foreach (Pane pane in _panes)
		{
			pane.Canvas.CancelAnnotationInput();
			pane.Canvas.SetAnnotationDocument(null);
		}
		_panes.Clear();
		_active = null;
		PaneGrid.Children.Clear();
		PaneGrid.RowDefinitions.Clear();
		PaneGrid.ColumnDefinitions.Clear();
		HeaderText.Text = "对比";
	}

	private void ExitClick(object sender, RoutedEventArgs e)
	{
		ExitRequested?.Invoke();
	}

	internal void RequestExit()
	{
		ExitRequested?.Invoke();
	}
}
