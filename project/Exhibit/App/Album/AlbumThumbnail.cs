using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Exhibit.App.Imaging;
using Exhibit.App.Pages;
using Exhibit.App.Preferences;

namespace Exhibit.App.Album;

public sealed class AlbumThumbnail : Grid
{
    private readonly ImageBrush _image = new() { Stretch = Stretch.UniformToFill, AlignmentY = AlignmentY.Top };
    private PageDocument? _page;
    private CancellationTokenSource? _request;
    private bool _sharp;

    public AlbumThumbnail()
    {
        Background = _image;
        Loaded += (_, _) => { PresentationSettings.Changed += SettingsChanged; RefreshPage(); };
        Unloaded += (_, _) => { PresentationSettings.Changed -= SettingsChanged; SetPage(null); };
        IsVisibleChanged += (_, _) => RefreshPage();
        DataContextChanged += (_, _) => RefreshPage();
    }

    private void RefreshPage()
    {
        var page = DataContext as PageDocument;
        SetPage(IsLoaded && IsVisible ? page : null);
        if (_page is null) _image.ImageSource = page?.Thumbnail;
    }

    private void SetPage(PageDocument? page)
    {
        if (ReferenceEquals(_page, page)) return;
        if (_page is not null) _page.PropertyChanged -= PageChanged;
        _page = page;
        _image.ImageSource = page?.Thumbnail;
        if (page is not null) page.PropertyChanged += PageChanged;
        Reload();
    }

    private void PageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PageDocument.ProcessedPath)) Reload();
    }

    private void SettingsChanged()
    {
        if (_sharp != PresentationSettings.Current.SharpAlbumThumbnails) Reload();
    }

    private async void Reload()
    {
        _request?.Cancel();
        _sharp = PresentationSettings.Current.SharpAlbumThumbnails;
        if (_page is not { } page) return;
        var path = page.ProcessedPath ?? (_sharp ? page.SourcePath : null);
        if (path is null) { _image.ImageSource = page.Thumbnail; return; }
        using var request = new CancellationTokenSource();
        _request = request;
        try
        {
            var image = await AlbumImageCache.LoadAsync(path, _sharp ? 480 : 192, request.Token);
            if (!request.IsCancellationRequested) _image.ImageSource = image;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (AlbumImageCache.IsImageError(error))
        { if (!request.IsCancellationRequested) _image.ImageSource = page.Thumbnail; }
        finally { if (ReferenceEquals(_request, request)) _request = null; }
    }
}

// Accessed on the UI dispatcher. Only the bounded, frozen results cross from the worker.
internal static class AlbumImageCache
{
    private const int Capacity = 24;
    private static readonly SemaphoreSlim Gate = new(2);
    private static readonly LinkedList<((string Path, int Edge) Key, BitmapSource Image)> Images = new();

    internal static bool IsImageError(Exception error) => error is IOException or UnauthorizedAccessException or
        NotSupportedException or ArgumentException or FormatException or InvalidOperationException or System.Runtime.InteropServices.COMException;

    internal static async Task<BitmapSource> LoadAsync(string path, int edge, CancellationToken token)
    {
        var key = (path, edge);
        var cached = Find(key);
        if (cached is not null) return cached;
        await Gate.WaitAsync(token);
        try
        {
            cached = Find(key);
            if (cached is not null) return cached;
            var image = await Task.Run(() => ImageLoader.LoadThumbnail(path, edge).Thumbnail, token);
            token.ThrowIfCancellationRequested();
            Images.AddFirst((key, image));
            if (Images.Count > Capacity) Images.RemoveLast();
            return image;
        }
        finally { Gate.Release(); }
    }

    private static BitmapSource? Find((string Path, int Edge) key)
    {
        for (var entry = Images.First; entry is not null; entry = entry.Next)
        {
            if (entry.Value.Key != key) continue;
            Images.Remove(entry);
            Images.AddFirst(entry);
            return entry.Value.Image;
        }
        return null;
    }
}
