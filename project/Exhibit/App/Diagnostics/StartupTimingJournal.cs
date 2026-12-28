using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Exhibit.App.Diagnostics;

internal static class StartupTimingJournal
{
	internal const string FileName = "startup-timing.txt";

	private static readonly object Gate = new object();

	private static readonly HashSet<string> Recorded = new HashSet<string>();

	private static readonly StringBuilder Pending = new StringBuilder();

	private static Task _writes = Task.CompletedTask;

	private static long _managedEntry;

	private static double _beforeManagedEntry;

	private static bool _windowReady;

	private static bool _cameraReady;

	private static bool _published;

	internal static bool Enabled => _managedEntry != 0;

	internal static long ManagedEntry => _managedEntry;

	internal static void Begin()
	{
		_managedEntry = Stopwatch.GetTimestamp();
		DateTimeOffset now = DateTimeOffset.Now;
		string value = $"{now:yyyy-MM-dd HH:mm:ss.fff} / PID {Environment.ProcessId}";
		try
		{
			using Process process = Process.GetCurrentProcess();
			_beforeManagedEntry = Math.Max(0.0, (now.UtcDateTime - process.StartTime.ToUniversalTime()).TotalMilliseconds);
		}
		catch (Exception ex) when ((ex is InvalidOperationException || ex is Win32Exception) ? true : false)
		{
			_beforeManagedEntry = 0.0;
		}
		Enqueue($"{Environment.NewLine}=== {value} ==={Environment.NewLine}");
		RecordDuration("进程启动到程序入口", _beforeManagedEntry, _managedEntry, "系统时间估算");
	}

	internal static void Record(string stage, long startedAt, string? detail = null, long? finishedAt = null)
	{
		if (Enabled)
		{
			long num = finishedAt ?? Stopwatch.GetTimestamp();
			RecordDuration(stage, Stopwatch.GetElapsedTime(startedAt, num).TotalMilliseconds, num, detail);
		}
	}

	internal static bool RecordOnce(string key, string stage, long startedAt, string? detail = null)
	{
		if (!Enabled)
		{
			return false;
		}
		lock (Gate)
		{
			if (!Recorded.Add(key))
			{
				return false;
			}
		}
		Record(stage, startedAt, detail);
		return true;
	}

	internal static void RecordDuration(string stage, double? durationMs, long finishedAt, string? detail = null)
	{
		if (Enabled)
		{
			double value = _beforeManagedEntry + Stopwatch.GetElapsedTime(_managedEntry, finishedAt).TotalMilliseconds;
			string text;
			if (durationMs.HasValue)
			{
				double valueOrDefault = durationMs.GetValueOrDefault();
				text = Milliseconds(valueOrDefault);
			}
			else
			{
				text = "—";
			}
			string value2 = text;
			string value3 = (string.IsNullOrWhiteSpace(detail) ? "" : ("  " + detail.Replace('\r', ' ').Replace('\n', ' ')));
			Enqueue($"PID {Environment.ProcessId}  {stage,-18}  耗时 {value2,-9}  启动后 {Milliseconds(value)}{value3}{Environment.NewLine}");
		}
	}

	private static string Milliseconds(double value)
	{
		return Math.Max(0.0, value).ToString("0.0", CultureInfo.InvariantCulture) + " ms";
	}

	private static void Enqueue(string line)
	{
		lock (Gate)
		{
			Pending.Append(line);
			if (_published)
			{
				ScheduleWrite();
			}
		}
	}

	internal static void WindowReady()
	{
		FinishInitialPhase(window: true);
	}

	internal static void CameraReady()
	{
		FinishInitialPhase(window: false);
	}

	private static void FinishInitialPhase(bool window)
	{
		if (!Enabled)
		{
			return;
		}
		lock (Gate)
		{
			if (window)
			{
				_windowReady = true;
			}
			else
			{
				_cameraReady = true;
			}
			if (_windowReady && _cameraReady && !_published)
			{
				_published = true;
				ScheduleWrite();
			}
		}
	}

	private static void ScheduleWrite()
	{
		if (Pending.Length != 0)
		{
			string batch = Pending.ToString();
			Pending.Clear();
			_writes = _writes.ContinueWith((Task _) =>
			{
				Append(batch);
			}, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
		}
	}

	private static void Append(string line)
	{
		try
		{
			string text = Path.Combine(AppContext.BaseDirectory, "data", "diagnostics");
			Directory.CreateDirectory(text);
			string text2 = Path.Combine(text, "startup-timing.txt");
			if (File.Exists(text2) && new FileInfo(text2).Length > 1000000)
			{
				File.Move(text2, text2 + ".previous", overwrite: true);
			}
			File.AppendAllText(text2, line, Encoding.UTF8);
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException) ? true : false)
		{
		}
	}

	internal static void Flush()
	{
		Task writes;
		lock (Gate)
		{
			_published = true;
			ScheduleWrite();
			writes = _writes;
		}
		try
		{
			writes.Wait(TimeSpan.FromSeconds(2L));
		}
		catch (AggregateException)
		{
		}
	}
}
