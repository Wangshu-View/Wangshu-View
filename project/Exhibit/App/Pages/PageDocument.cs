using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using Exhibit.Core;
namespace Exhibit.App.Pages;
public sealed class PageDocument : INotifyPropertyChanged
{
    public string Title { get; }
    public string? SourcePath { get; }
    public CanvasPage Page { get; }
    public ImageSource Thumbnail { get; }
    public string ScanRoot { get; } = Exhibit.App.Capture.CaptureStore.Folder;
    private string? _processedPath;
    public string? ProcessedPath
    {
        get => _processedPath;
        set { if (_processedPath == value) return; _processedPath = value; Changed(); }
    }
    public bool ShowProcessed { get; set; }
    public CanvasPage? ProcessedPage { get; set; }
    public string DisplayPath => ShowProcessed && ProcessedPath is not null ? ProcessedPath : SourcePath!;
    private string _scanState = "";
    public string ScanState { get => _scanState; set { if(_scanState==value)return; _scanState=value; Changed(); Changed(nameof(IsScanPending)); Changed(nameof(IsScanProcessing)); } }
    public bool IsScanPending => ScanState is "等待处理" or "处理中";
    public bool IsScanProcessing => ScanState == "处理中";
    private bool _marked, _current;
    public bool IsMarked { get => _marked; set { if (_marked == value) return; _marked = value; Changed(); } }
    public bool IsCurrent { get => _current; internal set { if (_current == value) return; _current = value; Changed(); } }
    public PageDocument(string title, string? sourcePath, CanvasPage page, ImageSource thumbnail, string? scanRoot = null)
    { Title = title; SourcePath = sourcePath; Page = page; Thumbnail = thumbnail; if(scanRoot is not null) ScanRoot=scanRoot; }
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}
