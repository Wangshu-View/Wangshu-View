using System;
using System.IO;
using System.Text.Json;

namespace Exhibit.App.Preferences;

public sealed record PalmEraserPreference(bool Enabled = true, double TriggerThresholdDip = 90.0, double DefaultSizeDip = 120.0);

/// <summary>手掌橡皮设置：接触面积触发阈值与默认擦除尺寸，独立保存于 data/palm-eraser.json。</summary>
public static class PalmEraserSettings
{
	public const double MinimumThreshold = 30.0;

	public const double MaximumThreshold = 260.0;

	public const double MinimumSize = 40.0;

	public const double MaximumSize = 320.0;

	public const double DefaultThreshold = 90.0;

	public const double DefaultSize = 120.0;

	private static string? _testDirectory;

	public static PalmEraserPreference Current { get; private set; } = Load();

	public static event Action? Changed;

	private static string PathName => Path.Combine(_testDirectory ?? Path.Combine(AppContext.BaseDirectory, "data"), "palm-eraser.json");

	private static PalmEraserPreference Load()
	{
		try
		{
			PalmEraserPreference palmEraserPreference = JsonSerializer.Deserialize<PalmEraserPreference>(File.ReadAllText(PathName)) ?? new PalmEraserPreference();
			return Normalize(palmEraserPreference);
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is JsonException) ? true : false)
		{
			return new PalmEraserPreference();
		}
	}

	private static PalmEraserPreference Normalize(PalmEraserPreference value)
	{
		double threshold = double.IsFinite(value.TriggerThresholdDip) ? Math.Round(Math.Clamp(value.TriggerThresholdDip, 30.0, 260.0)) : 90.0;
		double size = double.IsFinite(value.DefaultSizeDip) ? Math.Round(Math.Clamp(value.DefaultSizeDip, 40.0, 320.0)) : 120.0;
		return value with
		{
			TriggerThresholdDip = threshold,
			DefaultSizeDip = size
		};
	}

	public static void Save(PalmEraserPreference value)
	{
		value = Normalize(value);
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
		Changed?.Invoke();
	}
}
