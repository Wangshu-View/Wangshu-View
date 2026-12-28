using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Exhibit.App.Capture;

internal sealed class CameraWorker : IAsyncDisposable
{
	private readonly TaskCompletionSource<Dispatcher> _ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);

	private readonly TaskCompletionSource _exited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

	public CameraWorker()
	{
		Thread thread = new Thread(() =>
		{
			try
			{
				Dispatcher currentDispatcher = Dispatcher.CurrentDispatcher;
				SynchronizationContext.SetSynchronizationContext((SynchronizationContext?)new DispatcherSynchronizationContext(currentDispatcher));
				_ready.SetResult(currentDispatcher);
				Dispatcher.Run();
			}
			catch (Exception exception)
			{
				_ready.TrySetException(exception);
			}
			finally
			{
				_exited.TrySetResult();
			}
		});
		thread.IsBackground = true;
		thread.Name = "Exhibit Camera";
		thread.SetApartmentState(ApartmentState.STA);
		thread.Start();
	}

	public async Task RunAsync(Func<Task> action)
	{
		await (await _ready.Task.ConfigureAwait(continueOnCapturedContext: false)).InvokeAsync<Task>(action).Task.Unwrap().ConfigureAwait(continueOnCapturedContext: false);
	}

	public async Task<T> RunAsync<T>(Func<Task<T>> action)
	{
		return await (await _ready.Task.ConfigureAwait(continueOnCapturedContext: false)).InvokeAsync<Task<T>>(action).Task.Unwrap().ConfigureAwait(continueOnCapturedContext: false);
	}

	public async ValueTask DisposeAsync()
	{
		(await _ready.Task.ConfigureAwait(continueOnCapturedContext: false)).BeginInvokeShutdown((DispatcherPriority)4);
		await _exited.Task.ConfigureAwait(continueOnCapturedContext: false);
	}
}
