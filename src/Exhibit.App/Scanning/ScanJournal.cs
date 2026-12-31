using System.IO;
using System.Text.Json;

namespace Exhibit.App.Scanning;

internal static class ScanJournal
{
    private static readonly object Gate=new();
    public static void Event(ScanJob job,string kind,object? detail=null)
    {
        try
        {
            lock(Gate)
            {
                var folder=Path.Combine(AppContext.BaseDirectory,"data","diagnostics");Directory.CreateDirectory(folder);
                var path=Path.Combine(folder,"pipeline-events.jsonl");
                if(File.Exists(path)&&new FileInfo(path).Length>2_000_000)File.Move(path,path+".previous",true);
                // Close on each stage so a subsequent worker crash cannot lose the last stage.
                File.AppendAllText(path,JsonSerializer.Serialize(new{Utc=DateTimeOffset.UtcNow,job.Id,Source=Path.GetFileName(job.Source),Kind=kind,
                    ProcessId=Environment.ProcessId,job.WorkerProcessId,job.LastStage,job.Options,Detail=detail},
                    new JsonSerializerOptions{NumberHandling=System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals})+Environment.NewLine);
            }
        }
        catch(Exception error)when(error is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or JsonException){ }
    }
}
