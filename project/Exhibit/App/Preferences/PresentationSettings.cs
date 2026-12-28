using System;
using System.IO;
using System.Text.Json;

namespace Exhibit.App.Preferences;

public static class PresentationSettings
{
	internal const int DefaultMainInterfacePercent = 110;

	internal const int MinimumMainInterfacePercent = 100;

	internal const int MaximumMainInterfacePercent = 150;

	internal const int MainInterfacePercentStep = 5;

	private static string? _testDirectory;

	private static string PathName => Path.Combine(_testDirectory ?? Path.Combine(AppContext.BaseDirectory, "data"), "presentation.json");

	public static PresentationPreference Current { get; private set; } = Load();

	public static event Action? Changed;

	internal static void UseTransientStore(string directory)
	{
		_testDirectory = directory;
		Current = Load();
		ThemeManager.Apply(Current.Theme);
		Changed?.Invoke();
	}

	private static PresentationPreference Load()
	{
		try
		{
			PresentationPreference presentationPreference = JsonSerializer.Deserialize<PresentationPreference>(File.ReadAllText(PathName)) ?? new PresentationPreference();
			return presentationPreference with
			{
				MainInterfacePercent = NormalizeMainInterfacePercent(presentationPreference.MainInterfacePercent)
			};
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is JsonException) ? true : false)
		{
			return new PresentationPreference();
		}
	}

	public static void Save(PresentationPreference value)
	{
		value = value with
		{
			ShutterVolume = value.EffectiveShutterVolume,
			PageVolume = value.EffectivePageVolume,
			Volume = (double.IsFinite(value.Volume) ? Math.Clamp(value.Volume, 0.0, 1.0) : 0.35),
			MainInterfacePercent = NormalizeMainInterfacePercent(value.MainInterfacePercent)
		};
		Directory.CreateDirectory(Path.GetDirectoryName(PathName));
		File.WriteAllText(PathName + ".tmp", JsonSerializer.Serialize(value));
		File.Move(PathName + ".tmp", PathName, overwrite: true);
		Current = value;
		ThemeManager.Apply(value.Theme);
		Changed?.Invoke();
	}

	private static int NormalizeMainInterfacePercent(int percent)
	{
		if ((percent < 100 || percent > 150) ? true : false)
		{
			return 110;
		}
		int num = (percent - 100 + 2) / 5;
		return 100 + num * 5;
	}
}
