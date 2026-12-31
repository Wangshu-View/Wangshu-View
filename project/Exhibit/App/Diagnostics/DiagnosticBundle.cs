using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Security.Cryptography;
using System.Text.Json;

namespace Exhibit.App.Diagnostics;

internal static class DiagnosticBundle
{
    public static string Create(string? destination=null)
    {
        var root=AppContext.BaseDirectory;
        var path=Path.GetFullPath(destination??Path.Combine(root,$"展台诊断-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.zip"));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        using var archive=new ZipArchive(file,ZipArchiveMode.Create);
        void Json(string name,object data)
        {
            using var output=archive.CreateEntry(name).Open();JsonSerializer.Serialize(output,data,new JsonSerializerOptions{WriteIndented=true});
        }
        Json("environment.json",new{Utc=DateTimeOffset.UtcNow,Os=RuntimeInformation.OSDescription,Architecture=RuntimeInformation.ProcessArchitecture.ToString(),
            Runtime=RuntimeInformation.FrameworkDescription,Environment.ProcessorCount,Cpu=Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER"),
            Avx=Avx.IsSupported,Avx2=Avx2.IsSupported,AvailableMemory=GC.GetGCMemoryInfo().TotalAvailableMemoryBytes,Build=typeof(App).Assembly.GetName().Version?.ToString()});
        var names=new[]{"Exhibit.dll","Exhibit.Scanning.dll","Exhibit.runtimeconfig.json","OpenCvSharpExtern.dll","onnxruntime.dll","vcruntime140.dll","vcruntime140_1.dll","msvcp140.dll",
            "Models/lcnet100_h_e_bifpn_256_fp32.onnx","Models/docres-128-fp32.onnx"};
        Json("files.json",names.Select(name=>
        {
            var source=Path.Combine(root,name);
            if(!File.Exists(source))return new{Name=name,Bytes=(long?)null,SHA256=(string?)null};
            using var input=File.OpenRead(source);return new{Name=name,Bytes=(long?)input.Length,SHA256=(string?)Convert.ToHexString(SHA256.HashData(input))};
        }).ToArray());
        var data=Path.Combine(root,"data");
        var allowed=new[]{"camera-preferences.json","scan-tuning.json","scan-preferences.json","presentation.json","storage.json","album-startup.json"};
        var candidates=allowed.Select(name=>Path.Combine(data,name)).Concat(new[]{"application.jsonl","pipeline.jsonl","pipeline-events.jsonl","performance.jsonl","camera.jsonl",StartupTimingJournal.FileName}
            .SelectMany(name=>new[]{Path.Combine(data,"diagnostics",name),Path.Combine(data,"diagnostics",name+".previous")}));
        foreach(var source in candidates.Where(File.Exists))
        {
            using var input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            if(input.Length>4_000_000)input.Seek(-4_000_000,SeekOrigin.End);
            using var output=archive.CreateEntry("data/"+Path.GetRelativePath(data,source).Replace('\\','/')).Open();input.CopyTo(output);
        }
        return path;
    }
}
