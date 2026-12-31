using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;
using Exhibit.Scanning.Experimental;
namespace Exhibit.App.Scanning;

public sealed record ScanVersion(string Output, string SourceHash, ScanOptions Options, int Orientation, double[][] Corners, DateTimeOffset Created, int OutputWidth=0, int OutputHeight=0, double[]? SourceToOutput=null, double[]? OutputToSource=null)
{
    public string Algorithm { get; init; } = "opencv-offline-v2-app1";
    public string? DetectionNote { get; init; }
    public PaperLightReport? PaperLight { get; init; }
    public string CornerSpace => "oriented pixel centers TL/TR/BR/BL";
}
public sealed class ScanJob(string source, string root, ScanOptions options, Guid? id=null)
{
    public Guid Id { get; } = id??Guid.NewGuid();
    public string Source { get; } = Path.GetFullPath(source);
    public string Root { get; } = Path.GetFullPath(root);
    public ScanOptions Options { get; } = options;
    public DateTimeOffset Enqueued { get; } = DateTimeOffset.UtcNow;
    public CancellationTokenSource Cancellation { get; } = new();
    public string State { get; internal set; } = "等待处理";
    public double ProcessingMs { get; internal set; }
    public double PeakProcessMiB { get; internal set; }
    public ScanVersion? Result { get; internal set; }
    public string? DetectionBackend { get; internal set; }
    public string? DetectionNote { get; internal set; }
    public PaperLightReport? PaperLight { get; internal set; }
    public int? WorkerProcessId { get; internal set; }
    public int? WorkerExitCode { get; internal set; }
    public string LastStage { get; internal set; } = "queued";
    public string? FailureDetail { get; internal set; }
    public string? RecoveryNote { get; internal set; }
    public double PeakWorkerMiB { get; internal set; }
}
public sealed class ScanQueue : IAsyncDisposable
{
    private readonly Channel<ScanJob> _queue = Channel.CreateBounded<ScanJob>(new BoundedChannelOptions(16) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Task _worker;
    private readonly DocResPaperLight? _paperLight;
    private readonly ScanProcessHost _host;
    public event Action<ScanJob>? Changed;
    public ScanQueue(DocResPaperLight? paperLight=null):this(new ScanProcessHost(),paperLight){ }
    internal ScanQueue(ScanProcessHost host,DocResPaperLight? paperLight=null) { _host=host;_paperLight=paperLight;_worker=Task.Run(RunAsync); }
    internal void ObserveWorkerStages(Action<ScanJob>? observer)=>_host.StageObserved=observer;
    public bool TrySubmit(ScanJob job) { if (!_queue.Writer.TryWrite(job)) return false; Notify(job); return true; }
    private void Notify(ScanJob job)
    {
        if(Changed is not { } changed)return;
        foreach(Action<ScanJob> handler in changed.GetInvocationList())
            try{handler(job);}catch(Exception error){ScanJournal.Event(job,"notification-error",error.ToString());}
    }
    public static string AssetKey(string path) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));
    public static string Manifest(string root, string source) => Path.Combine(root, ".processed", AssetKey(source), "versions.json");
    public static ScanVersion[] Versions(string root, string source)
    {
        try { return JsonSerializer.Deserialize<ScanVersion[]>(File.ReadAllText(Manifest(root, source))) ?? []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return []; }
    }
    private async Task RunAsync()
    {
        await foreach (var job in _queue.Reader.ReadAllAsync())
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token, job.Cancellation.Token);
            var watch = Stopwatch.StartNew(); var stages = new Dictionary<string,double>();
            using var process = System.Diagnostics.Process.GetCurrentProcess(); var cpu = process.TotalProcessorTime; long peak = process.PrivateMemorySize64;
            using var sampleStop = new CancellationTokenSource();
            var sampler = Task.Run(async () => { try { while (!sampleStop.IsCancellationRequested) { process.Refresh(); peak = Math.Max(peak, process.PrivateMemorySize64);_host.SampleMemory(job); await Task.Delay(100, sampleStop.Token); } } catch (OperationCanceledException) { }catch(Exception error){ScanJournal.Event(job,"sampler-error",error.Message);} });
            try
            {
                linked.Token.ThrowIfCancellationRequested();job.Options.Validate();job.State="处理中";ScanJournal.Event(job,"start");Notify(job);
                // Explicit engine injection is used only by offline fixture checks. Normal
                // UI queues never load OpenCV/ORT into the camera process.
                var result=_paperLight is null?await _host.RunAsync(job,stages,linked.Token):
                    ScanJobProcessor.Process(job,stages,linked.Token,stage=>{job.LastStage=stage;ScanJournal.Event(job,"stage");},paperLight:_paperLight);
                linked.Token.ThrowIfCancellationRequested();job.LastStage="publish";ScanJournal.Event(job,"stage");
                Publish(job,result,linked.Token);job.Result=result;job.State="处理完成";
            }
            catch (OperationCanceledException) { job.State = "已取消，原图保留"; }
            catch (Exception e) { job.FailureDetail??=e.ToString();job.State = "处理失败：" + e.Message; }
            finally
            {
                sampleStop.Cancel(); await sampler;
                RemovePending(job);
                job.ProcessingMs=watch.Elapsed.TotalMilliseconds;job.PeakProcessMiB=peak/1048576.0;
                ScanJournal.Event(job,"finished",new{job.State,job.WorkerExitCode,job.RecoveryNote,job.FailureDetail});
                try { var dir = Path.Combine(AppContext.BaseDirectory,"data","diagnostics"); Directory.CreateDirectory(dir); File.AppendAllText(Path.Combine(dir,"pipeline.jsonl"),JsonSerializer.Serialize(new { Utc=DateTimeOffset.UtcNow,job.Id, job.State, job.Options, QueueWaitMs = (DateTimeOffset.UtcNow-job.Enqueued).TotalMilliseconds-watch.Elapsed.TotalMilliseconds, TotalMs=watch.Elapsed.TotalMilliseconds, Algorithm=job.Result?.Algorithm??job.DetectionBackend, DetectionNote=job.Result?.DetectionNote??job.DetectionNote, PaperLight=job.PaperLight, Stages=stages, ProcessCpuMs=(process.TotalProcessorTime-cpu).TotalMilliseconds, SampledProcessPrivatePeakMiB=peak/1048576.0,job.PeakWorkerMiB,job.WorkerProcessId,job.WorkerExitCode,job.LastStage,job.RecoveryNote,job.FailureDetail, Output=job.Result is null ? (long?)null : new FileInfo(job.Result.Output).Length })+Environment.NewLine); } catch (Exception loggingError) when(loggingError is IOException or UnauthorizedAccessException or ArgumentException or JsonException) { }
                Notify(job);
            }
        }
    }
    internal static string OutputPath(ScanJob job)=>Path.Combine(Path.GetDirectoryName(Manifest(job.Root,job.Source))!,job.Id+".png");
    internal static void RemovePending(ScanJob job)
    {
        try{File.Delete(OutputPath(job)+".pending");}
        catch(Exception error)when(error is IOException or UnauthorizedAccessException){ScanJournal.Event(job,"cleanup-error",error.Message);}
    }
    private static void Publish(ScanJob job,ScanVersion result,CancellationToken ct)
    {
        var output=OutputPath(job);
        if(!Path.GetFullPath(result.Output).Equals(output,StringComparison.OrdinalIgnoreCase)||result.Options!=job.Options||result.SourceToOutput is not {Length:9}||result.OutputToSource is not {Length:9})
            throw new InvalidDataException("算法返回了无效结果，原图保留");
        var manifest=Manifest(job.Root,job.Source);var temporaryManifest=manifest+"."+job.Id+".tmp";
        try
        {
            ct.ThrowIfCancellationRequested();File.Move(output+".pending",output);
            var versions=Versions(job.Root,job.Source).Append(result).ToArray();
            File.WriteAllText(temporaryManifest,JsonSerializer.Serialize(versions));ct.ThrowIfCancellationRequested();
            File.Move(temporaryManifest,manifest,true);
        }
        catch{File.Delete(temporaryManifest);File.Delete(output);throw;}
    }
    public async ValueTask DisposeAsync(){_queue.Writer.TryComplete();_shutdown.Cancel();try{await _worker;}finally{await _host.DisposeAsync();_shutdown.Dispose();}}
}
