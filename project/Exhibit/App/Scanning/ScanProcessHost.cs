using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Exhibit.App.Scanning;

internal sealed class ScanWorkerExitedException(int code,string stage,string detail)
    :IOException($"算法进程意外退出（0x{unchecked((uint)code):X8}，{stage}），原图保留。{detail}")
{
    public int Code {get;}=code;
    public string Stage {get;}=stage;
}

/// <summary>One serialized worker; no image buffers cross the pipe. Cancellation and
/// idle expiry destroy the whole native process, reclaiming its model allocations.</summary>
internal sealed class ScanProcessHost : IAsyncDisposable
{
    private readonly SemaphoreSlim _gate=new(1,1);
    private readonly Timer _idle;
    private Process? _process;
    private Task<string>? _stderrTask;
    private bool _bypassModels;
    private bool _disposed;
    private int _completed;
    internal int? ProcessId=>_process is {HasExited:false}?_process.Id:null;
    internal TimeSpan JobTimeout {get;set;}=TimeSpan.FromMinutes(2);
    internal Action<ScanJob>? StageObserved {get;set;}
    public ScanProcessHost(){_idle=new Timer(_=>EvictIdle(),null,Timeout.Infinite,Timeout.Infinite);}
    private void EvictIdle()
    {
        if(!_gate.Wait(0))return;
        try{if(!_disposed)Stop();}finally{_gate.Release();}
    }
    private void Start()
    {
        if(_process is {HasExited:false})return;
        Stop();
        var assembly=typeof(ScanQueue).Assembly.Location;
        var host=Environment.ProcessPath??throw new IOException("Cannot locate process host");
        var start=new ProcessStartInfo{UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardInput=true,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=AppContext.BaseDirectory};
        if(Path.GetFileNameWithoutExtension(host).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
        {start.FileName=host;start.ArgumentList.Add(assembly);}
        else start.FileName=Path.ChangeExtension(assembly,".exe");
        start.ArgumentList.Add("--scan-worker");start.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        _completed=0;
        _process=Process.Start(start)??throw new IOException("无法启动算法进程");
        _process.StandardInput.AutoFlush=true;
        _stderrTask=DrainStderrAsync(_process.StandardError);
    }
    private static async Task<string> DrainStderrAsync(StreamReader reader)
    {
        var buffer=new char[1024];var tail="";
        try{int count;while((count=await reader.ReadAsync(buffer))>0){var value=tail+new string(buffer,0,count);tail=value.Length>8192?value[^8192..]:value;}}
        catch(Exception error)when(error is IOException or ObjectDisposedException){ }
        return tail;
    }
    public async Task<ScanVersion> RunAsync(ScanJob job,Dictionary<string,double> stages,CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed,this);_idle.Change(Timeout.Infinite,Timeout.Infinite);
            for(var attempt=0;attempt<2;attempt++)
            {
                try
                {
                    var result=await ExchangeAsync(job,stages,ct);
                    // Bound native allocator retention during long classroom sessions.
                    if(++_completed>=16||job.PeakWorkerMiB>850)Stop();
                    return result;
                }
                catch(ScanWorkerExitedException error)when(attempt==0&&!_bypassModels&&
                    (error.Stage.StartsWith("detect",StringComparison.Ordinal)||error.Stage=="enhance-docres"))
                {
                    ct.ThrowIfCancellationRequested();_bypassModels=true;job.RecoveryNote="模型进程异常，本次启动已改用传统检测";
                    ScanJournal.Event(job,"retry-without-models",new{ExitCode=error.Code,Stage=error.Stage});
                    ScanQueue.RemovePending(job);Stop();
                }
            }
            throw new IOException("算法进程恢复失败，原图保留");
        }
        finally
        {
            if(!_disposed)_idle.Change(TimeSpan.FromSeconds(20),Timeout.InfiniteTimeSpan);
            _gate.Release();
        }
    }
    private async Task<ScanVersion> ExchangeAsync(ScanJob job,Dictionary<string,double> stages,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();Start();var process=_process!;job.WorkerProcessId=process.Id;job.LastStage="worker-start";
        if(_bypassModels)job.RecoveryNote="模型进程异常，本次启动已改用传统检测";
        ScanJournal.Event(job,"worker-start",new{BypassModels=_bypassModels});
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);timeout.CancelAfter(JobTimeout);
        try
        {
            await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new ScanWorkerRequest(job.Id,job.Source,job.Root,job.Options,_bypassModels)).AsMemory(),timeout.Token);
            while(true)
            {
                var line=await process.StandardOutput.ReadLineAsync(timeout.Token);
                if(line is null)throw await ExitedAsync(process,job);
                if(!line.StartsWith(ScanWorkerServer.Prefix,StringComparison.Ordinal))continue;
                var message=JsonSerializer.Deserialize<ScanWorkerMessage>(line[ScanWorkerServer.Prefix.Length..])??throw new InvalidDataException("Empty worker response");
                if(message.Id!=job.Id)throw new InvalidDataException("Wrong worker response ID");
                job.PeakWorkerMiB=Math.Max(job.PeakWorkerMiB,message.PrivateMiB);
                if(message.Stages is not null)foreach(var stage in message.Stages)stages[stage.Key]=stage.Value;
                if(message.Kind=="stage")
                {
                    job.LastStage=message.Stage??"unknown";ScanJournal.Event(job,"stage");StageObserved?.Invoke(job);continue;
                }
                if(message.Kind=="failed")
                {
                    job.DetectionBackend=message.Backend;job.DetectionNote=message.DetectionNote;job.FailureDetail=message.Error;
                    throw new InvalidOperationException(message.Error?.Split('\n')[0]??"处理失败，原图保留");
                }
                if(message.Kind=="complete"&&message.Version is { } result)
                {
                    ScanJournal.Event(job,"native-modules",message.NativeModules);
                    job.DetectionBackend=result.Algorithm;job.DetectionNote=result.DetectionNote;job.PaperLight=result.PaperLight;
                    return result;
                }
                throw new InvalidDataException("Unknown worker response");
            }
        }
        catch(OperationCanceledException)
        {
            Stop();ct.ThrowIfCancellationRequested();throw new TimeoutException("算法处理超时，原图保留，可重试");
        }
        catch(ScanWorkerExitedException){throw;}
        catch(IOException) when(process.HasExited)
        {throw await ExitedAsync(process,job);}
        catch{Stop();throw;}
    }
    private async Task<ScanWorkerExitedException> ExitedAsync(Process process,ScanJob job)
    {
        await process.WaitForExitAsync();var stderr=_stderrTask is null?"":await _stderrTask;
        job.WorkerExitCode=process.ExitCode;job.FailureDetail=stderr;
        ScanJournal.Event(job,"worker-exit",new{ExitCode=process.ExitCode,Hex=$"0x{unchecked((uint)process.ExitCode):X8}",Stderr=stderr});
        return new(process.ExitCode,job.LastStage,stderr);
    }
    internal void SampleMemory(ScanJob job)
    {
        var process=_process;if(process is null)return;
        try{if(process.Id==job.WorkerProcessId&&!process.HasExited){process.Refresh();job.PeakWorkerMiB=Math.Max(job.PeakWorkerMiB,process.PrivateMemorySize64/1048576.0);}}
        catch(Exception error)when(error is InvalidOperationException or System.ComponentModel.Win32Exception){ }
    }
    private void Stop()
    {
        if(_process is not { } process)return;
        try{if(!process.HasExited)process.Kill(entireProcessTree:true);process.WaitForExit(3000);}
        catch(Exception error)when(error is InvalidOperationException or System.ComponentModel.Win32Exception){ }
        process.Dispose();_process=null;
    }
    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync();try{_disposed=true;_idle.Dispose();Stop();if(_stderrTask is not null)await _stderrTask;}finally{_gate.Release();}
    }
}
