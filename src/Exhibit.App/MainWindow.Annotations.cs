using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Exhibit.App.Annotations;
using Exhibit.App.Canvas;
using Exhibit.App.Controls;
using Exhibit.App.Pages;
using Microsoft.Win32;

namespace Exhibit.App;

public partial class MainWindow
{
    private readonly AnnotationStore _annotationStore = new();
    private long _annotationRequest;
    private bool _syncInkWidth;
    private void InitializeAnnotations()
    {
        Surface.AnnotationStateChanged += RefreshAnnotationButtons;
        _annotationStore.Notice += message => Status.Text = message;
        Deactivated += (_, _) => Surface.CancelAnnotationInput();
        StateChanged += (_, _) => { if (WindowState == WindowState.Minimized) Surface.CancelAnnotationInput(); };
    }

    private async Task AttachAnnotationsAsync(PageDocument document)
    {
        var request = ++_annotationRequest;
        var processed = document.ShowProcessed;
        var page = processed ? document.ProcessedPage ?? document.Page : document.Page;
        var path = document.SourcePath is null ? null : document.DisplayPath;
        try
        {
            var ink = await _annotationStore.OpenAsync(document.ScanRoot, path, page);
            if (request == _annotationRequest && !_closingCamera && _photoMode && _activePage == document && document.ShowProcessed == processed && document.DisplayPath == path)
                Surface.SetAnnotationDocument(ink);
        }
        catch (Exception error) when (ImageError(error))
        { if(request==_annotationRequest)Status.Text = "批注暂未载入：" + error.Message; }
        RefreshAnnotationButtons();
    }

    private void RefreshAnnotationButtons()
    {
        if (PenButton is null) return;
        var ready = _photoMode && !_closingCamera && !Album.IsBusy && !Album.IsMulti && Surface.AnnotationDocument is not null;
        Surface.InkInputEnabled = ready;
        if (!ready && Surface.AnnotationDocument is not null) Surface.CancelAnnotationInput();
        PenButton.IsEnabled = EraserButton.IsEnabled = ready;
        InkUndoButton.IsEnabled = ready && Surface.AnnotationDocument?.CanUndo == true;
        InkRedoButton.IsEnabled = ready && Surface.AnnotationDocument?.CanRedo == true;
        MoveButton.IsActive = Surface.Tool == AnnotationTool.Move;
        PenButton.IsActive = Surface.Tool == AnnotationTool.Pen;
        EraserButton.IsActive = Surface.Tool == AnnotationTool.Eraser;
        foreach (var button in InkColors.Children.OfType<ToolButton>()) button.IsActive = string.Equals((string)button.Tag, Surface.InkSettings.Color.ToString()[3..].Insert(0,"#"), StringComparison.OrdinalIgnoreCase);
        foreach (var button in InkWidths.Children.OfType<ToolButton>()) button.IsActive = (string)button.Tag == Surface.InkSettings.Width.ToString(CultureInfo.InvariantCulture);
        InkWidthValue.Text = Surface.InkSettings.Width.ToString("0", CultureInfo.InvariantCulture) + "px";
        _syncInkWidth = true;
        try { InkWidthSlider.Value = Surface.InkSettings.Width; } finally { _syncInkWidth = false; }
    }

    private void SelectPen(object sender, RoutedEventArgs e)
    {
        Surface.SelectAnnotationTool(AnnotationTool.Pen, Surface.InkSettings with { Kind = BrushKind.Soft });
        AnnotationPopup.IsOpen = !AnnotationPopup.IsOpen;
        Status.Text = string.Empty;
    }

    private void SelectEraser(object sender, RoutedEventArgs e)
    { Surface.SelectAnnotationTool(AnnotationTool.Eraser); Status.Text = "局部橡皮 · 慢擦小，快擦大 · 连续擦除可一次撤销"; }

    private void ChooseInkBrush(object sender, RoutedEventArgs e)
    {
        var kind = (string)((ToolButton)sender).Tag == "Soft" ? BrushKind.Soft : BrushKind.Hard;
        Surface.SelectAnnotationTool(AnnotationTool.Pen, Surface.InkSettings with { Kind = kind });
        Status.Text = kind == BrushKind.Soft ? "软笔 · 无压触屏和鼠标根据速度模拟粗细；支持时使用设备压力" : "硬笔 · 稳定粗细，适合公式、圈题和下划线";
    }

    private void ChooseInkColor(object sender, RoutedEventArgs e) => Surface.SelectAnnotationTool(AnnotationTool.Pen,
        Surface.InkSettings with { Color = (Color)ColorConverter.ConvertFromString((string)((ToolButton)sender).Tag) });
    private void ChooseInkWidth(object sender, RoutedEventArgs e) => Surface.SelectAnnotationTool(AnnotationTool.Pen,
        Surface.InkSettings with { Width = double.Parse((string)((ToolButton)sender).Tag, CultureInfo.InvariantCulture) });
    private void InkWidthChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncInkWidth || !IsInitialized || PenButton is null) return;
        Surface.SelectAnnotationTool(AnnotationTool.Pen, Surface.InkSettings with { Width = Math.Round(e.NewValue) });
    }
    private void UndoInk(object sender, RoutedEventArgs e) { Surface.CancelAnnotationInput(); Surface.AnnotationDocument?.Undo(); }
    private void RedoInk(object sender, RoutedEventArgs e) { Surface.CancelAnnotationInput(); Surface.AnnotationDocument?.Redo(); }

    private async void ExportAnnotation(object sender, RoutedEventArgs e)
    {
        if (!_photoMode || _activePage is null || Album.IsBusy || Surface.AnnotationDocument is null) return;
        Surface.CancelAnnotationInput();
        var document = _activePage;
        var picker = new SaveFileDialog { Filter = "PNG 图片|*.png", FileName = Path.GetFileNameWithoutExtension(document.SourcePath ?? "示例讲义") + "-批注.png", Title = "另存带批注的图片" };
        if (picker.ShowDialog(this) != true) return;
        var full = Path.GetFullPath(picker.FileName);
        if (new[] { document.SourcePath, document.ProcessedPath }.Where(p => p is not null).Any(p => string.Equals(Path.GetFullPath(p!), full, StringComparison.OrdinalIgnoreCase)))
        { Status.Text = "请选择新文件名，保留原照片和处理图"; return; }
        var export = Surface.CreateAnnotationExport();
        Album.IsBusy = true; Status.Text = "正在另存批注图…";
        try
        {
            await Task.Run(() =>
            {
                var visual = new DrawingVisual(); using (var dc = visual.RenderOpen()) dc.DrawDrawing(export.Drawing);
                var bitmap = new RenderTargetBitmap((int)export.Size.Width, (int)export.Size.Height, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual);
                var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
                var temp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try { using (var file = File.Create(temp)) png.Save(file); File.Move(temp, full, true); }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            });
            Status.Text = "批注图已另存 · 原照片保留";
        }
        catch (Exception error) when (ImageError(error)) { Status.Text = "另存失败：" + error.Message; }
        finally { Album.IsBusy = false; }
    }
}
