using System;
using System.IO;
using System.Text.Json;

namespace Exhibit.App.Capture;

public static class StorageSettings
{
	private static readonly string Config = Path.Combine(AppContext.BaseDirectory, "data", "storage.json");

	private static string? _folder;

	public static string Folder => _folder ?? (_folder = Load());

	private static string Load()
	{
		try
		{
			string text = JsonSerializer.Deserialize<string>(File.ReadAllText(Config));
			if (!string.IsNullOrWhiteSpace(text) && Path.IsPathFullyQualified(text))
			{
				return text;
			}
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is JsonException) ? true : false)
		{
		}
		return Path.Combine(AppContext.BaseDirectory, "data", "captures");
	}

	public static void SetFolder(string folder)
	{
		folder = Path.GetFullPath(folder);
		Directory.CreateDirectory(folder);
		using (new FileStream(Path.Combine(folder, ".exhibit-write-" + Guid.NewGuid().ToString("N")), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose))
		{
		}
		Directory.CreateDirectory(Path.GetDirectoryName(Config));
		File.WriteAllText(Config + ".tmp", JsonSerializer.Serialize(folder));
		File.Move(Config + ".tmp", Config, overwrite: true);
		_folder = folder;
	}
}
