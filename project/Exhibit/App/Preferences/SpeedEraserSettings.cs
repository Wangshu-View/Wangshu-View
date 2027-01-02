using System;
using System.IO;
using System.Text.Json;

namespace Exhibit.App.Preferences;

public sealed record SpeedEraserPreference(bool Enabled = true);

/// <summary>速度橡皮开关：开启时快擦放大、慢擦变小；关闭时固定 48 DIP 直径。保存于 data/speed-eraser.json。</summary>
public static class SpeedEraserSettings
{
	private static string? _testDirectory;

	public static SpeedEraserPreference Current { get; private set; } = Load();

	public static event Action? Changed;

	private static string PathName => Path.Combine(_testDirectory ?? Path.Combine(AppContext.BaseDirectory, "data"), "speed-eraser.json");

	private static SpeedEraserPreference Load()
	{
		try
		{
			return JsonSerializer.Deserialize<SpeedEraserPreference>(File.ReadAllText(PathName)) ?? new SpeedEraserPreference();
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is JsonException) ? true : false)
		{
			return new SpeedEraserPreference();
		}
	}

	public static void Save(SpeedEraserPreference value)
	{
		Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);
		File.WriteAllText(PathName + ".tmp", JsonSerializer.Serialize(value));
		File.Move(PathName + ".tmp", PathName, overwrite: true);
		Current = value;
		Changed?.Invoke();
	}

	internal static void UseTransientStore(string directory)
	{
		_testDirectory = directory;
		Current = Load();
	}
}
