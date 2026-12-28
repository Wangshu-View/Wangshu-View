using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace Exhibit.App.Capture;

public static class FocusCalibrationStore
{
	private static string FilePath => Path.Combine(AppContext.BaseDirectory, "data", "focus-calibrations.json");

	public static FocusCalibrationProfile? Find(string deviceId, string modeId)
	{
		return Read(FilePath).LastOrDefault((FocusCalibrationProfile p) => p.DeviceId == deviceId && p.ModeId == modeId);
	}

	internal static FocusCalibrationProfile[] Read(string path)
	{
		try
		{
			return (JsonSerializer.Deserialize<FocusCalibrationProfile[]>(File.ReadAllText(path)) ?? Array.Empty<FocusCalibrationProfile>()).Where((FocusCalibrationProfile p) => p?.Valid ?? false).ToArray();
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is NotSupportedException) ? true : false)
		{
			return Array.Empty<FocusCalibrationProfile>();
		}
	}

	public static void Save(FocusCalibrationProfile profile)
	{
		Save(profile, FilePath);
	}

	internal static void Save(FocusCalibrationProfile profile, string path)
	{
		if (!profile.Valid)
		{
			throw new ArgumentException("请完成三次有效测量后保存。");
		}
		FocusCalibrationProfile[] value = (from p in Read(path)
			where p.DeviceId != profile.DeviceId || p.ModeId != profile.ModeId
			select p).Append(profile).ToArray();
		Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
		string text = path + ".tmp";
		try
		{
			File.WriteAllText(text, JsonSerializer.Serialize(value));
			File.Move(text, path, overwrite: true);
		}
		finally
		{
			if (File.Exists(text))
			{
				File.Delete(text);
			}
		}
	}
}
