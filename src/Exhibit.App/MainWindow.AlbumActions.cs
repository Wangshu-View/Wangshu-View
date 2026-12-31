using System.IO;
using System.Windows;
using Exhibit.App.Pages;
using Microsoft.VisualBasic.FileIO;
using Microsoft.Win32;

namespace Exhibit.App;

public partial class MainWindow
{
    private void HideMarked()
    {
        if (!Album.CanAct) return;
        var hidden = Album.RemoveMarked();
        FinishAlbumRemoval(hidden);
        Status.Text = $"已隐藏 {hidden.Count} 张照片";
    }

    private void HidePhoto(PageDocument page)
    {
        if (Album.IsBusy || !Pages.Remove(page)) return;
        FinishAlbumRemoval([page]);
        Status.Text = "已在本次相册隐藏照片";
    }

    private void FinishAlbumRemoval(IReadOnlyList<PageDocument> removed)
    {
        if (_activePage is not null && removed.Contains(_activePage))
            ReturnLive(this, new RoutedEventArgs());
        else if (_requestedPage is not null && removed.Contains(_requestedPage))
        {
            ++_loadVersion;
            _imageRequests.Cancel();
            _requestedPage = null;
        }
        if (Pages.Count == 0) Album.EndMulti();
    }

    private async Task SaveAlbumPhotoAsync(PageDocument page)
    {
        if (Album.IsBusy || !Pages.Contains(page)) return;
        var path = page.ProcessedPath ?? page.SourcePath;
        var extension = path is null ? ".png" : Path.GetExtension(path);
        if (string.IsNullOrEmpty(extension)) extension = ".png";
        var picker = new SaveFileDialog
        {
            Title = "另存为",
            FileName = Path.GetFileNameWithoutExtension(page.Title),
            Filter = $"照片 (*{extension})|*{extension}",
            DefaultExt = extension,
            AddExtension = true
        };
        if (picker.ShowDialog(this) != true) return;
        Album.IsBusy = true;
        try
        {
            var target = Path.GetFullPath(picker.FileName);
            if (new[] { page.SourcePath, page.ProcessedPath }.Any(p => p is not null &&
                string.Equals(Path.GetFullPath(p), target, StringComparison.OrdinalIgnoreCase)))
            {
                Status.Text = "请选择别的文件名，避免覆盖相册中的照片";
                return;
            }
            if (path is null)
                await File.WriteAllBytesAsync(target, RenderOriginalDemo(page));
            else
                await Task.Run(() => File.Copy(path, target, true));
            Status.Text = "照片已另存";
        }
        catch (Exception error) when (ImageError(error)) { Status.Text = "另存失败：" + error.Message; }
        finally { Album.IsBusy = false; }
    }

    private async Task DeleteAlbumPhotosAsync(IReadOnlyList<PageDocument> selection)
    {
        if (Album.IsBusy || selection.Count == 0) return;
        var photos = selection.Where(p => p.SourcePath is not null && !p.IsScanPending && Pages.Contains(p)).ToArray();
        if (photos.Length == 0)
        {
            Status.Text = "选中的照片没有可删除的文件，或正在处理";
            return;
        }
        Album.IsBusy = true;
        try
        {
            var deleted = new List<PageDocument>();
            string? failure = null;
            await Task.Run(() =>
            {
                foreach (var photo in photos)
                {
                    try { RecycleAlbumFile(photo.SourcePath!); deleted.Add(photo); }
                    catch (OperationCanceledException) { failure = "已取消"; break; }
                    catch (Exception error) when (ImageError(error) || error is System.ComponentModel.Win32Exception)
                    { failure ??= error.Message; }
                }
            });
            foreach (var photo in deleted) Pages.Remove(photo);
            FinishAlbumRemoval(deleted);
            Status.Text = $"已将 {deleted.Count} 张原照片移到回收站";
            if (failure is not null) Status.Text += "。部分项目保留：" + failure;
        }
        finally { Album.IsBusy = false; }
    }

    private static void RecycleAlbumFile(string source)
        => FileSystem.DeleteFile(source, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException);
}
