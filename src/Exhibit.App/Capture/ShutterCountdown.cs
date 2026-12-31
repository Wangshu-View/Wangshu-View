using System.Diagnostics;
namespace Exhibit.App.Capture;
internal static class ShutterCountdown
{
    // Use a monotonic deadline rather than counting timer ticks. UI delays must
    // never accumulate extra seconds or leave a queued capture after cancellation.
    internal static async Task<bool> RunAsync(TimeSpan duration,Action<int> tick,Func<bool> allowed,Func<Task> capture,CancellationToken token)
    {
        var clock=Stopwatch.StartNew();var last=-1;
        while(duration>clock.Elapsed)
        {
            token.ThrowIfCancellationRequested();
            var remaining=(duration-clock.Elapsed).TotalSeconds;
            if(remaining<=0)break;
            var seconds=(int)Math.Ceiling(remaining);
            if(seconds!=last){last=seconds;tick(seconds);}
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(.001,remaining-(seconds-1))),token);
        }
        token.ThrowIfCancellationRequested();
        if(!allowed())return false;
        await capture();return true;
    }
    internal static async Task RepeatAsync(TimeSpan interval,Action<int> tick,Func<bool> allowed,Func<Task<bool>> capture,CancellationToken token)
    {
        // The next interval starts only after the previous original is saved.
        // Never overlap native capture/save operations or wait for image processing.
        while(true)
        {
            var saved=false;
            var fired=await RunAsync(interval,tick,allowed,async()=>saved=await capture(),token);
            if(!fired||!saved)return;
        }
    }
}
