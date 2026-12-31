using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;

namespace Exhibit.App.Diagnostics;

/// <summary>Local, bounded diagnostics. A background sampler keeps reporting UI
/// heartbeat age even when the dispatcher stalls; it never queues extra UI work.</summary>
internal sealed class PerformanceJournal : IDisposable
{
    private readonly DispatcherTimer _heartbeat;
    private readonly CancellationTokenSource _stop=new();
    private readonly Func<object> _state;
    private string _snapshot="{}";
    private long _lastHeartbeat=Stopwatch.GetTimestamp();
    private long _maxHeartbeatTicks;
    public PerformanceJournal(Dispatcher dispatcher,Func<object> state)
    {
        _state=state;
        _heartbeat=new DispatcherTimer(DispatcherPriority.Input,dispatcher){Interval=TimeSpan.FromMilliseconds(250)};
        _heartbeat.Tick+=Beat;_heartbeat.Start();
        _=Task.Run(SampleAsync);
    }
    private void Beat(object? sender,EventArgs e)
    {
        var now=Stopwatch.GetTimestamp();var old=Interlocked.Exchange(ref _lastHeartbeat,now);
        var gap=now-old;long maximum;
        do{maximum=Interlocked.Read(ref _maxHeartbeatTicks);if(gap<=maximum)break;}
        while(Interlocked.CompareExchange(ref _maxHeartbeatTicks,gap,maximum)!=maximum);
        Volatile.Write(ref _snapshot,JsonSerializer.Serialize(_state()));
    }
    private async Task SampleAsync()
    {
        using var process=Process.GetCurrentProcess();
        var last=Stopwatch.GetTimestamp();var cpu=process.TotalProcessorTime;
        var folder=Path.Combine(AppContext.BaseDirectory,"data","diagnostics");
        var path=Path.Combine(folder,"performance.jsonl");
        try
        {
            while(true)
            {
                await Task.Delay(5000,_stop.Token);process.Refresh();
                var now=Stopwatch.GetTimestamp();var nextCpu=process.TotalProcessorTime;
                using var state=JsonDocument.Parse(Volatile.Read(ref _snapshot));
                var row=JsonSerializer.Serialize(new {Utc=DateTimeOffset.UtcNow,ProcessId=Environment.ProcessId,
                    Build=typeof(App).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute),false).Cast<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion,
                    Runtime=System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
                    CpuPercentAllCores=(nextCpu-cpu).TotalSeconds/Stopwatch.GetElapsedTime(last,now).TotalSeconds/Environment.ProcessorCount*100,
                    PrivateMiB=process.PrivateMemorySize64/1048576.0,WorkingSetMiB=process.WorkingSet64/1048576.0,
                    ManagedMiB=GC.GetTotalMemory(false)/1048576.0,Gen2Collections=GC.CollectionCount(2),ThreadPoolThreads=ThreadPool.ThreadCount,
                    UiHeartbeatAgeMs=Math.Max(0,Stopwatch.GetElapsedTime(Interlocked.Read(ref _lastHeartbeat),now).TotalMilliseconds),
                    MaxUiHeartbeatIntervalMs=Interlocked.Exchange(ref _maxHeartbeatTicks,0)*1000.0/Stopwatch.Frequency,State=state.RootElement});
                cpu=nextCpu;last=now;
                try
                {
                    Directory.CreateDirectory(folder);
                    if(File.Exists(path)&&new FileInfo(path).Length>2_000_000)File.Move(path,path+".previous",true);
                    await File.AppendAllTextAsync(path,row+Environment.NewLine,_stop.Token);
                }
                catch(Exception error)when(error is IOException or UnauthorizedAccessException) { }
            }
        }
        catch(OperationCanceledException) { }
    }
    public void Dispose(){_heartbeat.Stop();_heartbeat.Tick-=Beat;_stop.Cancel();}
}
