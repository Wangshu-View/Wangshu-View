using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Exhibit.App.Capture;

public static class CameraPreferences
{
	private static readonly SemaphoreSlim SaveGate = new SemaphoreSlim(1, 1);

	private static string FilePath => Path.Combine(AppContext.BaseDirectory, "data", "camera-preferences.json");

	public static CameraPreference? Load()
	{
		try
		{
			return File.Exists(FilePath) ? JsonSerializer.Deserialize<CameraPreference>(File.ReadAllText(FilePath)) : null;
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is JsonException) ? true : false)
		{
			return null;
		}
	}

	public static async Task SaveAsync(CameraPreference preference)
	{
		await SaveGate.WaitAsync();
		try
		{
			Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
			string temp = FilePath + ".tmp";
			await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(preference));
			File.Move(temp, FilePath, overwrite: true);
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) ? true : false)
		{
		}
		finally
		{
			SaveGate.Release();
		}
	}
}
