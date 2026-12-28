using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Exhibit.App.Capture;
using Exhibit.Scanning.Experimental;

namespace Exhibit.App.Scanning;

public static class ScanTuning
{
	private static readonly object Gate = new object();

	private static string Config => Path.Combine(AppContext.BaseDirectory, "data", "scan-tuning.json");

	public static ScanTuningState Load()
	{
		lock (Gate)
		{
			try
			{
				ScanTuningState scanTuningState = JsonSerializer.Deserialize<ScanTuningState>(File.ReadAllText(Config));
				if ((object)scanTuningState?.Options != null)
				{
					scanTuningState.Options.Validate();
					Dictionary<ScanPreset, ScanOptions> dictionary = new Dictionary<ScanPreset, ScanOptions>();
					foreach (KeyValuePair<ScanPreset, ScanOptions> item in scanTuningState.Profiles ?? new Dictionary<ScanPreset, ScanOptions>())
					{
						item.Value.Validate();
						if (item.Key != item.Value.Preset)
						{
							throw new ArgumentException("Preset mismatch");
						}
						dictionary[item.Key] = item.Value;
					}
					ScanOptions scanOptions = scanTuningState.Options;
					ScanPreset preset = scanOptions.Preset;
					if ((preset == ScanPreset.OriginalColor || preset == ScanPreset.Pencil) ? true : false)
					{
						scanOptions = ScanOptions.For(ScanPreset.Comfortable);
					}
					if (scanTuningState.SchemaVersion < 2 && scanOptions.Preset == ScanPreset.Clean && scanOptions.PaperBrightness == 244.0 && scanOptions.Warmth == 0.0 && scanOptions.InkStrength == 0.28 && scanOptions.BackgroundStrength == 0.95)
					{
						scanOptions = ScanOptions.For(ScanPreset.Clean) with
						{
							DocResPaperLight = scanOptions.DocResPaperLight
						};
					}
					dictionary[scanOptions.Preset] = scanOptions;
					return scanTuningState with
					{
						Options = scanOptions,
						AutoQueue = (scanTuningState.SchemaVersion < 1 || scanTuningState.AutoQueue),
						SchemaVersion = 2,
						Profiles = dictionary
					};
				}
			}
			catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is ArgumentException) ? true : false)
			{
			}
			return new ScanTuningState(ScanOptions.For((ScanPreferences.Load() != ScanPresetChoice.Clean) ? ScanPreset.Comfortable : ScanPreset.Clean), AutoQueue: true, 2);
		}
	}

	public static ScanOptions ForPreset(ScanTuningState state, ScanPreset preset)
	{
		ScanOptions scanOptions;
		if (state.Options.Preset != preset)
		{
			scanOptions = state.Profiles?.GetValueOrDefault(preset);
			if ((object)scanOptions == null)
			{
				return ScanOptions.For(preset);
			}
		}
		else
		{
			scanOptions = state.Options;
		}
		return scanOptions;
	}

	public static void Save(ScanTuningState value)
	{
		lock (Gate)
		{
			value.Options.Validate();
			Dictionary<ScanPreset, ScanOptions> dictionary = new Dictionary<ScanPreset, ScanOptions>(Load().Profiles ?? new Dictionary<ScanPreset, ScanOptions>());
			foreach (KeyValuePair<ScanPreset, ScanOptions> item in value.Profiles ?? new Dictionary<ScanPreset, ScanOptions>())
			{
				item.Value.Validate();
				if (item.Key != item.Value.Preset)
				{
					throw new ArgumentException("Preset mismatch");
				}
				dictionary[item.Key] = item.Value;
			}
			dictionary[value.Options.Preset] = value.Options;
			Directory.CreateDirectory(Path.GetDirectoryName(Config));
			File.WriteAllText(Config + ".tmp", JsonSerializer.Serialize(value with
			{
				SchemaVersion = 2,
				Profiles = dictionary
			}));
			File.Move(Config + ".tmp", Config, overwrite: true);
		}
	}
}
