using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using Exhibit.App.Imaging;

namespace Exhibit.App.Album;

internal static class AlbumImageCache
{
	private const int Capacity = 24;

	private static readonly SemaphoreSlim Gate = new SemaphoreSlim(2);

	private static readonly LinkedList<((string Path, int Edge) Key, BitmapSource Image)> Images = new LinkedList<((string, int), BitmapSource)>();

	internal static bool IsImageError(Exception error)
	{
		if (error is IOException || error is UnauthorizedAccessException || error is NotSupportedException || error is ArgumentException || error is FormatException || error is InvalidOperationException || error is COMException)
		{
			return true;
		}
		return false;
	}

	internal static async Task<BitmapSource> LoadAsync(string path, int edge, CancellationToken token)
	{
		(string path, int edge) key = (path: path, edge: edge);
		BitmapSource val = Find(key);
		if (val != null)
		{
			return val;
		}
		await Gate.WaitAsync(token);
		try
		{
			val = Find(key);
			if (val != null)
			{
				return val;
			}
			BitmapSource val2 = await Task.Run(() => ImageLoader.LoadThumbnail(path, edge).Thumbnail, token);
			token.ThrowIfCancellationRequested();
			Images.AddFirst((key, val2));
			if (Images.Count > 24)
			{
				Images.RemoveLast();
			}
			return val2;
		}
		finally
		{
			Gate.Release();
		}
	}

	private static BitmapSource? Find((string Path, int Edge) key)
	{
		for (LinkedListNode<((string, int), BitmapSource)> linkedListNode = Images.First; linkedListNode != null; linkedListNode = linkedListNode.Next)
		{
			(string, int) item = linkedListNode.Value.Item1;
			(string, int) tuple = key;
			if (!(item.Item1 != tuple.Item1) && item.Item2 == tuple.Item2)
			{
				Images.Remove(linkedListNode);
				Images.AddFirst(linkedListNode);
				return linkedListNode.Value.Item2;
			}
		}
		return null;
	}
}
