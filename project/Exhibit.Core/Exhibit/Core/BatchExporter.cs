using System;
using System.Collections.Generic;
using System.IO;

namespace Exhibit.Core;

public static class BatchExporter
{
	public static BatchExportResult Export(IReadOnlyList<BatchExportItem> items, string folder)
	{
		if (!Directory.Exists(folder))
		{
			throw new DirectoryNotFoundException(folder);
		}
		int num = 0;
		List<string> list = new List<string>();
		foreach (BatchExportItem item in items)
		{
			string text = null;
			try
			{
				string text2 = ((item.SourcePath == null) ? (Path.GetFileNameWithoutExtension(item.Name) + ".png") : Path.GetFileName(item.SourcePath));
				char[] invalidFileNameChars = Path.GetInvalidFileNameChars();
				foreach (char oldChar in invalidFileNameChars)
				{
					text2 = text2.Replace(oldChar, '_');
				}
				if (string.IsNullOrWhiteSpace(text2))
				{
					text2 = "image.png";
				}
				string fileNameWithoutExtension = Path.GetFileNameWithoutExtension(text2);
				string extension = Path.GetExtension(text2);
				string text3 = Path.Combine(folder, text2);
				int num2 = 2;
				while (File.Exists(text3) || Directory.Exists(text3))
				{
					text3 = Path.Combine(folder, $"{fileNameWithoutExtension} ({num2}){extension}");
					num2++;
				}
				using Stream stream = ((item.SourcePath == null) ? ((Stream)new MemoryStream(item.PngData ?? throw new InvalidDataException("No image data"))) : ((Stream)File.OpenRead(item.SourcePath)));
				using (FileStream destination = new FileStream(text3, FileMode.CreateNew, FileAccess.Write, FileShare.None))
				{
					text = text3;
					stream.CopyTo(destination);
				}
				num++;
			}
			catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException) ? true : false)
			{
				if (text != null)
				{
					try
					{
						File.Delete(text);
					}
					catch (IOException)
					{
					}
					catch (UnauthorizedAccessException)
					{
					}
				}
				list.Add(item.Name);
			}
		}
		return new BatchExportResult(num, list);
	}
}
