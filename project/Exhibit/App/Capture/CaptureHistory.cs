using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace Exhibit.App.Capture;

public static class CaptureHistory
{
	public static string[] RecentPaths(string folder, int limit, AlbumStartupScope scope = AlbumStartupScope.Recent, DateTime? localToday = null)
	{
		if ((scope == AlbumStartupScope.None || scope == AlbumStartupScope.CurrentLesson) ? true : false)
		{
			return Array.Empty<string>();
		}
		DateTime priority = localToday ?? DateTime.Today;
		DateTime date = priority.Date;
		if (limit <= 0 || !Directory.Exists(folder))
		{
			return Array.Empty<string>();
		}
		PriorityQueue<string, DateTime> priorityQueue = new PriorityQueue<string, DateTime>();
		foreach (string item in Directory.EnumerateFiles(folder, "*.png", SearchOption.AllDirectories))
		{
			if (!item.Contains(Path.DirectorySeparatorChar + ".processed" + Path.DirectorySeparatorChar) && (scope != AlbumStartupScope.Today || !(CaptureDate(item) != date)))
			{
				priorityQueue.Enqueue(item, File.GetLastWriteTimeUtc(item));
				if (priorityQueue.Count > limit)
				{
					priorityQueue.Dequeue();
				}
			}
		}
		List<string> list = new List<string>(priorityQueue.Count);
		string element;
		while (priorityQueue.TryDequeue(out element, out priority))
		{
			list.Add(element);
		}
		return list.ToArray();
	}

	private static DateTime CaptureDate(string path)
	{
		if (DateTime.TryParseExact(Path.GetFileName(Path.GetDirectoryName(path)), new string[2] { "yyyy.MM.dd", "yyyy-MM-dd" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out var result))
		{
			return result.Date;
		}
		string fileNameWithoutExtension = Path.GetFileNameWithoutExtension(path);
		if (fileNameWithoutExtension.Length >= 8 && DateTime.TryParseExact(fileNameWithoutExtension.Substring(0, 8), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out result))
		{
			return result.Date;
		}
		return File.GetCreationTime(path).Date;
	}
}
