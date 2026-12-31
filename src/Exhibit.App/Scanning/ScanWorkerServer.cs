using System.Diagnostics;
using System.IO;
using System.Text.Json;
using OpenCvSharp;
using Exhibit.Scanning.Experimental;

namespace Exhibit.App.Scanning;

internal sealed record ScanWorkerRequest(Guid Id,string Source,string Root,ScanOptions Options,bool BypassModels);
internal sealed record ScanWorkerMessage(string Kind,Guid Id,string? Stage=null,ScanVersion? Version=null,string? Error=null,
    Dictionary<string,double>? Stages=null,double PrivateMiB=0,string? Backend=null,string? DetectionNote=null,string[]? NativeModules=null);

internal static class ScanWorkerServer
{
    internal const string Prefix="EXHIBIT_SCAN_V1:";
    public static async Task<int> RunAsync(int parentId)
    {
        using var lifetime=new CancellationTokenSource();
        using var parent=Process.GetProcessById(parentId);
        _=StopWhenParentExitsAsync(parent,lifetime.Token);
        try
        {
            using var input=new StreamReader(Console.OpenStandardInput());
            using var output=new StreamWriter(Console.OpenStandardOutput()){AutoFlush=true};
            using var process=Process.GetCurrentProcess();
            void Send(ScanWorkerMessage message)
            {
                process.Refresh();
                output.WriteLine(Prefix+JsonSerializer.Serialize(message with {PrivateMiB=process.PrivateMemorySize64/1048576.0}));
            }
            while(await input.ReadLineAsync() is { } line)
            {
                var request=JsonSerializer.Deserialize<ScanWorkerRequest>(line)??throw new InvalidDataException("Empty worker request");
                var job=new ScanJob(request.Source,request.Root,request.Options,request.Id);
                var stages=new Dictionary<string,double>();
                try
                {
                    Send(new("stage",job.Id,"native-init"));Cv2.SetNumThreads(1);
                    var result=ScanJobProcessor.Process(job,stages,default,stage=>Send(new("stage",job.Id,stage)),request.BypassModels);
                    var nativeNames=new[]{"OpenCvSharpExtern.dll","onnxruntime.dll","vcruntime140.dll","vcruntime140_1.dll","msvcp140.dll","MFPlat.dll"};
                    string[] modules=[];
                    try{modules=process.Modules.Cast<ProcessModule>().Where(m=>nativeNames.Contains(m.ModuleName,StringComparer.OrdinalIgnoreCase)).Select(m=>m.FileName).ToArray();}
                    catch(Exception diagnosticError)when(diagnosticError is System.ComponentModel.Win32Exception or InvalidOperationException){ }
                    Send(new("complete",job.Id,Version:result,Stages:stages,NativeModules:modules));
                }
                catch(Exception error)
                {
                    Send(new("failed",job.Id,Error:error.ToString(),Stages:stages,Backend:job.DetectionBackend,DetectionNote:job.DetectionNote));
                }
            }
            return 0;
        }
        finally{lifetime.Cancel();}
    }
    private static async Task StopWhenParentExitsAsync(Process parent,CancellationToken ct)
    {
        try{await parent.WaitForExitAsync(ct);Environment.Exit(0);}catch(OperationCanceledException){ }
    }
}
