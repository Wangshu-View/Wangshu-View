using System;
using System.IO;
using System.Security;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Exhibit.App.Scanning;

internal static class ScanJournal
{
	private static readonly object Gate = new object();

	public static void Event(ScanJob job, string kind, object? detail = null)
	{
		try
		{
			lock (Gate)
			{
				string text = Path.Combine(AppContext.BaseDirectory, "data", "diagnostics");
				Directory.CreateDirectory(text);
				string text2 = Path.Combine(text, "pipeline-events.jsonl");
				if (File.Exists(text2) && new FileInfo(text2).Length > 2000000)
				{
					File.Move(text2, text2 + ".previous", overwrite: true);
				}
				File.AppendAllText(text2, JsonSerializer.Serialize(new
				{
					Utc = DateTimeOffset.UtcNow,
					Id = job.Id,
					Source = Path.GetFileName(job.Source),
					Kind = kind,
					ProcessId = Environment.ProcessId,
					WorkerProcessId = job.WorkerProcessId,
					LastStage = job.LastStage,
					Options = job.Options,
					Detail = detail
				}, new JsonSerializerOptions
				{
					NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
				}) + Environment.NewLine);
			}
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is SecurityException || ex is ArgumentException || ex is JsonException) ? true : false)
		{
		}
	}
}
