using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Text.Json;

namespace Exhibit.App.Diagnostics;

internal static class CrashJournal
{
    private static readonly object Gate=new();
    public static void Initialize()
    {
        AppDomain.CurrentDomain.UnhandledException+=(_,e)=>Write("unhandled",e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException+=(_,e)=>Write("unobserved-task",e.Exception);
        Write("start",null);
    }
    public static void Write(string kind,Exception? error)
    {
        try
        {
            lock(Gate)
            {
                var folder=Path.Combine(AppContext.BaseDirectory,"data","diagnostics");Directory.CreateDirectory(folder);
                var path=Path.Combine(folder,"application.jsonl");
                if(File.Exists(path)&&new FileInfo(path).Length>1_000_000)File.Move(path,path+".previous",true);
                File.AppendAllText(path,JsonSerializer.Serialize(new{Utc=DateTimeOffset.UtcNow,Kind=kind,ProcessId=Environment.ProcessId,
                    Build=typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
                    Os=RuntimeInformation.OSDescription,Architecture=RuntimeInformation.ProcessArchitecture.ToString(),
                    Runtime=RuntimeInformation.FrameworkDescription,Environment.ProcessorCount,Avx=Avx.IsSupported,Avx2=Avx2.IsSupported,
                    Error=error?.ToString()})+Environment.NewLine);
            }
        }
        catch(Exception loggingError)when(loggingError is IOException or UnauthorizedAccessException or System.Security.SecurityException){ }
    }
}
