using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Exhibit.App.Scanning;
using Exhibit.Scanning.Experimental;

if(args.Length!=2)throw new ArgumentException("Usage: <workspace> <report-dir>");
var workspace=Path.GetFullPath(args[0]);var root=Path.GetFullPath(args[1]);Directory.CreateDirectory(root);
var passed=new List<string>();var measurements=new List<object>();
void Check(bool value,string message){if(!value)throw new Exception(message);passed.Add(message);Console.WriteLine("PASS: "+message);}
async Task Done(ScanJob job){var watch=Stopwatch.StartNew();while(job.State is "等待处理" or "处理中"){if(watch.Elapsed.TotalSeconds>60)throw new TimeoutException(job.State);await Task.Delay(15);}}
string Hash(string path){using var file=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(file));}
var source=Path.Combine(root,"paper.png");
var pixels=new byte[900*1200*3];
for(var y=0;y<1200;y++)for(var x=0;x<900;x++)
{
    var color=(byte)(x<80||x>=820||y<80||y>=1120?25:y%80<3&&x>130&&x<750?40:235);
    var offset=(y*900+x)*3;pixels[offset]=pixels[offset+1]=pixels[offset+2]=color;
}
var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(900,1200,96,96,PixelFormats.Bgr24,null,pixels,2700)));
using(var file=File.Create(source))encoder.Save(file);
var originalHash=Hash(source);var options=ScanOptions.For(ScanPreset.OriginalColor);
ScanJob Job(ScanOptions? snapshot=null)=>new(source,root,snapshot??options);
bool Alive(int? id){if(id is null)return false;try{using var p=Process.GetProcessById(id.Value);return !p.HasExited;}catch(ArgumentException){return false;}}

await using(var queue=new ScanQueue())
{
    foreach(var (name,relative) in new[]{("english","artifacts/sample-inputs-20261115/02.jpg"),("math","artifacts/sample-inputs-20261121/02.jpg")})
    {
        var input=Path.Combine(workspace,relative);var hash=Hash(input);var job=new ScanJob(input,root,options);
        queue.TrySubmit(job);await Done(job);
        Check(job.State=="处理完成"&&job.Result is not null,name+" original-color succeeds in real worker: "+job.State);
        Check(job.WorkerProcessId!=Environment.ProcessId&&job.WorkerProcessId>0,name+" native work belongs to child process");
        Check(Hash(input)==hash&&job.Result!.SourceToOutput is {Length:9},name+" source and geometry preserved");
        var golden=Path.Combine(workspace,name=="english"?"artifacts/challenging-review-20261121/previous-samples/02/RuntimeOriginalColor.png":"artifacts/challenging-review-20261121/after/02/RuntimeOriginalColor.png");
        BitmapSource Read(string path){using var inputFile=File.OpenRead(path);return BitmapFrame.Create(inputFile,BitmapCreateOptions.PreservePixelFormat,BitmapCacheOption.OnLoad);}
        var expected=Read(golden);var actual=Read(job.Result!.Output);
        Check(actual.PixelWidth==expected.PixelWidth&&actual.PixelHeight==expected.PixelHeight,name+" output dimensions match previous pipeline");
        var a=new byte[actual.PixelWidth*actual.PixelHeight*3];var b=new byte[a.Length];
        new FormatConvertedBitmap(actual,PixelFormats.Bgr24,null,0).CopyPixels(a,actual.PixelWidth*3,0);
        new FormatConvertedBitmap(expected,PixelFormats.Bgr24,null,0).CopyPixels(b,actual.PixelWidth*3,0);
        Check(a.SequenceEqual(b),name+" output pixels match previous pipeline exactly");
        measurements.Add(new{name,job.ProcessingMs,job.PeakProcessMiB,job.PeakWorkerMiB,job.WorkerProcessId});
    }
    var broken=Job(options with {Warmth=double.NaN});var later=Job();queue.TrySubmit(broken);queue.TrySubmit(later);
    await Done(later);Check(broken.State.StartsWith("处理失败")&&later.Result is not null,"bad parameters and diagnostics cannot stop later jobs");
}

await using(var host=new ScanProcessHost())
await using(var queue=new ScanQueue(host))
{
    var killed=false;
    host.StageObserved=job=>{if(!killed&&job.LastStage=="detect-model-inference"){killed=true;using var child=Process.GetProcessById(job.WorkerProcessId!.Value);child.Kill(true);}};
    var first=Job();queue.TrySubmit(first);await Done(first);
    Check(killed&&first.Result?.Algorithm.Contains("worker-recovery")==true,"killed model worker retries once with traditional detector");
    Check(first.WorkerExitCode is not null&&first.RecoveryNote is not null,"native termination retains exit code and fallback reason");
    var next=Job();queue.TrySubmit(next);await Done(next);
    Check(next.Result?.Algorithm.Contains("worker-recovery")==true,"remaining queue avoids crashing model for this session");
}

await using(var host=new ScanProcessHost())
await using(var queue=new ScanQueue(host))
{
    var killed=false;host.StageObserved=job=>{if(!killed&&job.LastStage=="native-init"){killed=true;using var child=Process.GetProcessById(job.WorkerProcessId!.Value);child.Kill(true);}};
    var count=ScanQueue.Versions(root,source).Length;var first=Job();var next=Job();queue.TrySubmit(first);queue.TrySubmit(next);await Done(next);
    Check(first.State.StartsWith("处理失败")&&first.Result is null&&next.Result is not null,"unrecoverable worker termination fails one job and next succeeds");
    Check(ScanQueue.Versions(root,source).Length==count+1&&!File.Exists(ScanQueue.OutputPath(first)),"crashed worker publishes no half version");
}

await using(var host=new ScanProcessHost())
await using(var queue=new ScanQueue(host))
{
    var count=ScanQueue.Versions(root,source).Length;var cancelled=false;int? oldPid=null;
    host.StageObserved=job=>{if(!cancelled&&job.LastStage=="enhance-docres"){cancelled=true;oldPid=job.WorkerProcessId;job.Cancellation.Cancel();}};
    var first=Job(ScanOptions.For(ScanPreset.Clean) with {DocResPaperLight=true});var next=Job();queue.TrySubmit(first);queue.TrySubmit(next);await Done(next);
    Check(cancelled&&first.State.StartsWith("已取消")&&!Alive(oldPid),"cancelling active enhancement terminates native worker");
    Check(next.Result is not null&&next.WorkerProcessId!=oldPid&&ScanQueue.Versions(root,source).Length==count+1,"cancel preserves old versions and restarts for next original-color job");
    host.JobTimeout=TimeSpan.FromMilliseconds(5);var timeout=Job();queue.TrySubmit(timeout);await Done(timeout);
    Check(timeout.State.Contains("超时")&&!Alive(timeout.WorkerProcessId),"timeout terminates worker and leaves original intact");
    host.JobTimeout=TimeSpan.FromSeconds(30);var recovered=Job();queue.TrySubmit(recovered);await Done(recovered);
    Check(recovered.Result is not null,"queue works again after timeout");
}

int? stoppedPid;
await using(var host=new ScanProcessHost())
{
    await using(var queue=new ScanQueue(host))
    {
        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.StageObserved=job=>{if(job.LastStage=="detect-model-inference")started.TrySetResult();};
        var pending=Job();queue.TrySubmit(pending);await started.Task.WaitAsync(TimeSpan.FromSeconds(30));stoppedPid=pending.WorkerProcessId;
    }
    Check(!Alive(stoppedPid),"application shutdown leaves no algorithm worker behind");
}
Check(Hash(source)==originalHash,"all crash/cancel/timeout tests leave source hash unchanged");
Check(!Directory.EnumerateFiles(root,"*.pending",SearchOption.AllDirectories).Any(),"no pending output survives cleanup");
using(var current=Process.GetCurrentProcess())
    Check(!current.Modules.Cast<ProcessModule>().Any(m=>m.ModuleName.Contains("OpenCvSharpExtern",StringComparison.OrdinalIgnoreCase)||m.ModuleName.Equals("onnxruntime.dll",StringComparison.OrdinalIgnoreCase)),"UI-side test process never loads native OpenCV or ONNX Runtime");
File.WriteAllText(Path.Combine(root,"result.json"),JsonSerializer.Serialize(new{Passed=passed,Measurements=measurements},new JsonSerializerOptions{WriteIndented=true}));
