using System;
using System.IO;
using System.Text.Json;

namespace Exhibit.App.Capture;

public static class ScanPreferences
{
	private static string Config => Path.Combine(AppContext.BaseDirectory, "data", "scan-preferences.json");

	public static ScanPresetChoice Load()
	{
		try
		{
			ScanPresetChoice scanPresetChoice = JsonSerializer.Deserialize<ScanPresetChoice>(File.ReadAllText(Config));
			return (!Enum.IsDefined(scanPresetChoice)) ? ScanPresetChoice.Comfortable : scanPresetChoice;
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is JsonException) ? true : false)
		{
			return ScanPresetChoice.Comfortable;
		}
	}

	public static void Save(ScanPresetChoice value)
	{
		if (!Enum.IsDefined(value))
		{
			throw new ArgumentOutOfRangeException("value");
		}
		Directory.CreateDirectory(Path.GetDirectoryName(Config));
		File.WriteAllText(Config + ".tmp", JsonSerializer.Serialize(value));
		File.Move(Config + ".tmp", Config, overwrite: true);
	}
}
