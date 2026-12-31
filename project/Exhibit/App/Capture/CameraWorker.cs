using System.Windows.Threading;

namespace Exhibit.App.Capture;

/// <summary>Own the WinRT camera and event subscriptions on one STA dispatcher.
/// Driver calls and COM teardown never execute on the window's input thread.</summary>
internal sealed class CameraWorker : IAsyncDisposable
{
    private readonly TaskCompletionSource<Dispatcher> _ready=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _exited=new(TaskCreationOptions.RunContinuationsAsynchronously);
    public CameraWorker()
    {
        var thread=new Thread(()=>
        {
            try
            {
                var dispatcher=Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                _ready.SetResult(dispatcher);Dispatcher.Run();
            }
            catch(Exception error){_ready.TrySetException(error);}
            finally{_exited.TrySetResult();}
        }) {IsBackground=true,Name="Exhibit Camera"};
        thread.SetApartmentState(ApartmentState.STA);thread.Start();
    }
    public async Task RunAsync(Func<Task> action)
    { var dispatcher=await _ready.Task.ConfigureAwait(false);await dispatcher.InvokeAsync(action).Task.Unwrap().ConfigureAwait(false); }
    public async Task<T> RunAsync<T>(Func<Task<T>> action)
    { var dispatcher=await _ready.Task.ConfigureAwait(false);return await dispatcher.InvokeAsync(action).Task.Unwrap().ConfigureAwait(false); }
    public async ValueTask DisposeAsync()
    { var dispatcher=await _ready.Task.ConfigureAwait(false);dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);await _exited.Task.ConfigureAwait(false); }
}
