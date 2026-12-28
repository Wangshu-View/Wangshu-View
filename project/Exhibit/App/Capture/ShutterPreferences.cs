using System;
using System.IO;
using System.Text.Json;

namespace Exhibit.App.Capture;

public static class ShutterPreferences
{
	public static readonly int[] Delays = new int[4] { 3, 5, 7, 10 };

	private static string Config => Path.Combine(AppContext.BaseDirectory, "data", "shutter-preferences.json");

	public static int LoadDelay()
	{
		try
		{
			int num = JsonSerializer.Deserialize<int>(File.ReadAllText(Config));
			return MemoryExtensions.Contains(Delays, num) ? num : 5;
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is JsonException) ? true : false)
		{
			return 5;
		}
	}

	public static void SaveDelay(int seconds)
	{
		if (!MemoryExtensions.Contains(Delays, seconds))
		{
			throw new ArgumentOutOfRangeException("seconds");
		}
		Directory.CreateDirectory(Path.GetDirectoryName(Config));
		File.WriteAllText(Config + ".tmp", JsonSerializer.Serialize(seconds));
		File.Move(Config + ".tmp", Config, overwrite: true);
	}
}
