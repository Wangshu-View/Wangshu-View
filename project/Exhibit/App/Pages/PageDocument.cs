using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using Exhibit.App.Capture;
using Exhibit.Core;

namespace Exhibit.App.Pages;

public sealed class PageDocument : INotifyPropertyChanged
{
	private string? _processedPath;

	private string _scanState = "";

	private bool _marked;

	private bool _current;

	public string Title { get; }

	public string? SourcePath { get; }

	public CanvasPage Page { get; }

	public ImageSource Thumbnail { get; }

	public string ScanRoot { get; } = CaptureStore.Folder;

	public string? ProcessedPath
	{
		get
		{
			return _processedPath;
		}
		set
		{
			if (!(_processedPath == value))
			{
				_processedPath = value;
				Changed("ProcessedPath");
			}
		}
	}

	public bool ShowProcessed { get; set; }

	public CanvasPage? ProcessedPage { get; set; }

	public string DisplayPath
	{
		get
		{
			if (!ShowProcessed || ProcessedPath == null)
			{
				return SourcePath;
			}
			return ProcessedPath;
		}
	}

	public string ScanState
	{
		get
		{
			return _scanState;
		}
		set
		{
			if (!(_scanState == value))
			{
				_scanState = value;
				Changed("ScanState");
				Changed("IsScanPending");
				Changed("IsScanProcessing");
			}
		}
	}

	public bool IsScanPending
	{
		get
		{
			string scanState = ScanState;
			if (scanState == "等待处理" || scanState == "处理中")
			{
				return true;
			}
			return false;
		}
	}

	public bool IsScanProcessing => ScanState == "处理中";

	public bool IsMarked
	{
		get
		{
			return _marked;
		}
		set
		{
			if (_marked != value)
			{
				_marked = value;
				Changed("IsMarked");
			}
		}
	}

	public bool IsCurrent
	{
		get
		{
			return _current;
		}
		internal set
		{
			if (_current != value)
			{
				_current = value;
				Changed("IsCurrent");
			}
		}
	}

	public event PropertyChangedEventHandler? PropertyChanged;

	public PageDocument(string title, string? sourcePath, CanvasPage page, ImageSource thumbnail, string? scanRoot = null)
	{
		Title = title;
		SourcePath = sourcePath;
		Page = page;
		Thumbnail = thumbnail;
		if (scanRoot != null)
		{
			ScanRoot = scanRoot;
		}
	}

	private void Changed([CallerMemberName] string? name = null)
	{
		PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
	}
}
