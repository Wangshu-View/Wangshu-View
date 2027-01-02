using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Exhibit.App.Diagnostics;

/// <summary>日志等级（数值越大越严重；低于当前等级的不写入）。</summary>
public enum AppLogLevel
{
	Debug = 0,
	Info = 1,
	Warn = 2,
	Error = 3
}

/// <summary>
/// 统一文本日志：data/logs/wangshu-yyyyMMdd.log，按天分文件、单文件超 4MB 轮转 .1，保留最近 14 天。
/// 等级由“设置 → 诊断”控制（data/log-level.txt，默认 Info）；导出诊断包时一并带上最近日志。
/// </summary>
internal static class AppLog
{
	private static readonly object Gate = new object();

	private static readonly string LogDir = Path.Combine(AppContext.BaseDirectory, "data", "logs");

	private static readonly string LevelFile = Path.Combine(AppContext.BaseDirectory, "data", "log-level.txt");

	private static int _minLevel = -1;

	private static bool _initialized;

	public static string Directory => LogDir;

	public static AppLogLevel Level
	{
		get
		{
			EnsureLevel();
			return (AppLogLevel)_minLevel;
		}
		set
		{
			int next = Math.Clamp((int)value, 0, 3);
			lock (Gate)
			{
				_minLevel = next;
			}
			try
			{
				System.IO.Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "data"));
				File.WriteAllText(LevelFile, ((AppLogLevel)next).ToString());
			}
			catch (Exception)
			{
			}
			Info("settings", "log-level=" + (AppLogLevel)next);
		}
	}

	private static void EnsureLevel()
	{
		if (_minLevel >= 0)
		{
			return;
		}
		lock (Gate)
		{
			if (_minLevel >= 0)
			{
				return;
			}
			_minLevel = (int)AppLogLevel.Info;
			try
			{
				if (File.Exists(LevelFile) && Enum.TryParse<AppLogLevel>(File.ReadAllText(LevelFile).Trim(), ignoreCase: true, out AppLogLevel parsed))
				{
					_minLevel = (int)parsed;
				}
			}
			catch (Exception)
			{
			}
		}
	}

	public static void Initialize()
	{
		if (_initialized)
		{
			return;
		}
		_initialized = true;
		EnsureLevel();
		try
		{
			System.IO.Directory.CreateDirectory(LogDir);
			AppDomain.CurrentDomain.UnhandledException += (object _, UnhandledExceptionEventArgs e) =>
			{
				Error("crash", "unhandled: " + (e.ExceptionObject as Exception)?.ToString());
			};
			TaskScheduler.UnobservedTaskException += (object? _, UnobservedTaskExceptionEventArgs e) =>
			{
				Error("crash", "unobserved-task: " + e.Exception);
			};
			Prune();
			Info("app", $"startup build={typeof(App).Assembly.GetName().Version} os={Environment.OSVersion.VersionString} x64={Environment.Is64BitProcess} cpu={Environment.ProcessorCount} log={Level}");
		}
		catch (Exception)
		{
		}
	}

	public static void Debug(string area, string message)
	{
		if ((int)AppLogLevel.Debug >= (int)Level)
		{
			Write("DEBUG", area, message);
		}
	}

	public static void Info(string area, string message)
	{
		if ((int)AppLogLevel.Info >= (int)Level)
		{
			Write("INFO", area, message);
		}
	}

	public static void Warn(string area, string message)
	{
		if ((int)AppLogLevel.Warn >= (int)Level)
		{
			Write("WARN", area, message);
		}
	}

	public static void Error(string area, string message)
	{
		Write("ERROR", area, message);
	}

	public static void Error(string area, string message, Exception ex)
	{
		Write("ERROR", area, message + " :: " + ex);
	}

	private static void Write(string level, string area, string message)
	{
		try
		{
			lock (Gate)
			{
				System.IO.Directory.CreateDirectory(LogDir);
				string path = Path.Combine(LogDir, $"wangshu-{DateTime.Now:yyyyMMdd}.log");
				FileInfo fi = new FileInfo(path);
				if (fi.Exists && fi.Length > 4 * 1024 * 1024)
				{
					string old = path + ".1";
					File.Move(path, old, overwrite: true);
				}
				string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{level}] [{area}] {message}{Environment.NewLine}";
				File.AppendAllText(path, line, Encoding.UTF8);
			}
		}
		catch (Exception)
		{
		}
	}

	private static void Prune()
	{
		try
		{
			DateTime cutoff = DateTime.Today.AddDays(-14);
			foreach (string file in System.IO.Directory.EnumerateFiles(LogDir, "wangshu-*.log*"))
			{
				if (File.GetLastWriteTime(file) < cutoff)
				{
					File.Delete(file);
				}
			}
		}
		catch (Exception)
		{
		}
	}

	public static string[] RecentFiles(int max = 3)
	{
		try
		{
			return System.IO.Directory.EnumerateFiles(LogDir, "wangshu-*.log*")
				.OrderByDescending(File.GetLastWriteTimeUtc)
				.Take(max)
				.ToArray();
		}
		catch (Exception)
		{
			return Array.Empty<string>();
		}
	}
}
