using System;
using System.IO;
using System.Text.Json;

namespace Exhibit.App.Capture;

public static class AlbumStartupSettings
{
	private static string Config => Path.Combine(AppContext.BaseDirectory, "data", "album-startup.json");

	public static AlbumStartupScope Load()
	{
		try
		{
			bool flag = Enum.TryParse<AlbumStartupScope>(JsonSerializer.Deserialize<string>(File.ReadAllText(Config)), out var result);
			if (flag)
			{
				bool flag2 = (uint)result <= 2u;
				flag = flag2;
			}
			return flag ? result : AlbumStartupScope.Recent;
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is JsonException) ? true : false)
		{
			return AlbumStartupScope.Recent;
		}
	}

	public static void Save(AlbumStartupScope scope)
	{
		if ((uint)scope > 2u)
		{
			throw new ArgumentOutOfRangeException("scope");
		}
		Directory.CreateDirectory(Path.GetDirectoryName(Config));
		File.WriteAllText(Config + ".tmp", JsonSerializer.Serialize(scope.ToString()));
		File.Move(Config + ".tmp", Config, overwrite: true);
	}
}
