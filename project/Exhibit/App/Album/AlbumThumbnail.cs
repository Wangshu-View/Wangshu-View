using System;
using System.ComponentModel;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Exhibit.App.Pages;
using Exhibit.App.Preferences;

namespace Exhibit.App.Album;

public sealed class AlbumThumbnail : Grid
{
	private readonly ImageBrush _image = new ImageBrush
	{
		Stretch = (Stretch)3,
		AlignmentY = (AlignmentY)0
	};

	private PageDocument? _page;

	private CancellationTokenSource? _request;

	private bool _sharp;

	public AlbumThumbnail()
	{
		Background = (Brush)(object)_image;
		Loaded += (object _, RoutedEventArgs _) =>
		{
			PresentationSettings.Changed += SettingsChanged;
			RefreshPage();
		};
		Unloaded += (object _, RoutedEventArgs _) =>
		{
			PresentationSettings.Changed -= SettingsChanged;
			SetPage(null);
		};
		IsVisibleChanged += (object _, DependencyPropertyChangedEventArgs _) =>
		{
			RefreshPage();
		};
		DataContextChanged += (object _, DependencyPropertyChangedEventArgs _) =>
		{
			RefreshPage();
		};
	}

	private void RefreshPage()
	{
		PageDocument pageDocument = DataContext as PageDocument;
		SetPage((IsLoaded && IsVisible) ? pageDocument : null);
		if (_page == null)
		{
			_image.ImageSource = pageDocument?.Thumbnail;
		}
	}

	private void SetPage(PageDocument? page)
	{
		if (_page != page)
		{
			if (_page != null)
			{
				_page.PropertyChanged -= PageChanged;
			}
			_page = page;
			_image.ImageSource = page?.Thumbnail;
			if (page != null)
			{
				page.PropertyChanged += PageChanged;
			}
			Reload();
		}
	}

	private void PageChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (e.PropertyName == "ProcessedPath")
		{
			Reload();
		}
	}

	private void SettingsChanged()
	{
		if (_sharp != PresentationSettings.Current.SharpAlbumThumbnails)
		{
			Reload();
		}
	}

	private async void Reload()
	{
		_request?.Cancel();
		_sharp = PresentationSettings.Current.SharpAlbumThumbnails;
		PageDocument page = _page;
		if (page == null)
		{
			return;
		}
		string text = page.ProcessedPath ?? (_sharp ? page.SourcePath : null);
		if (text == null)
		{
			_image.ImageSource = page.Thumbnail;
			return;
		}
		using CancellationTokenSource request = new CancellationTokenSource();
		_request = request;
		try
		{
			BitmapSource imageSource = await AlbumImageCache.LoadAsync(text, _sharp ? 480 : 192, request.Token);
			if (!request.IsCancellationRequested)
			{
				_image.ImageSource = (ImageSource)(object)imageSource;
			}
		}
		catch (OperationCanceledException)
		{
		}
		catch (Exception error) when (AlbumImageCache.IsImageError(error))
		{
			if (!request.IsCancellationRequested)
			{
				_image.ImageSource = page.Thumbnail;
			}
		}
		finally
		{
			if (_request == request)
			{
				_request = null;
			}
		}
	}
}
