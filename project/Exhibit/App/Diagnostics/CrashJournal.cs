using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Security;
using System.Text.Json;
using System.Threading.Tasks;

namespace Exhibit.App.Diagnostics;

internal static class CrashJournal
{
	private static readonly object Gate = new object();

	public static void Initialize()
	{
		AppLog.Initialize();
		AppDomain.CurrentDomain.UnhandledException += (object _, UnhandledExceptionEventArgs e) =>
		{
			Write("unhandled", e.ExceptionObject as Exception);
		};
		TaskScheduler.UnobservedTaskException += (object? _, UnobservedTaskExceptionEventArgs e) =>
		{
			Write("unobserved-task", e.Exception);
		};
		Write("start", null);
	}

	public static void Write(string kind, Exception? error)
	{
		if (error != null) { AppLog.Error("crash", kind + ": " + error.Message); }
		try
		{
			lock (Gate)
			{
				string text = Path.Combine(AppContext.BaseDirectory, "data", "diagnostics");
				Directory.CreateDirectory(text);
				string text2 = Path.Combine(text, "application.jsonl");
				if (File.Exists(text2) && new FileInfo(text2).Length > 1000000)
				{
					File.Move(text2, text2 + ".previous", overwrite: true);
				}
				File.AppendAllText(text2, JsonSerializer.Serialize(new
				{
					Utc = DateTimeOffset.UtcNow,
					Kind = kind,
					ProcessId = Environment.ProcessId,
					Build = typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
					Os = RuntimeInformation.OSDescription,
					Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
					Runtime = RuntimeInformation.FrameworkDescription,
					ProcessorCount = Environment.ProcessorCount,
					Avx = Avx.IsSupported,
					Avx2 = Avx2.IsSupported,
					Error = error?.ToString()
				}) + Environment.NewLine);
			}
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException) ? true : false)
		{
		}
	}
}
