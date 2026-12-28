using System;
using System.Threading;
using System.Threading.Tasks;

namespace Exhibit.App.Imaging;

public sealed class LatestImageRequest
{
	private readonly SemaphoreSlim _gate = new SemaphoreSlim(1, 1);

	private readonly object _sync = new object();

	private CancellationTokenSource? _current;

	public void Cancel()
	{
		lock (_sync)
		{
			_current?.Cancel();
		}
	}

	public async Task<T> RunAsync<T>(Func<CancellationToken, T> load)
	{
		CancellationTokenSource request = new CancellationTokenSource();
		lock (_sync)
		{
			_current?.Cancel();
			_current = request;
		}
		try
		{
			await _gate.WaitAsync(request.Token).ConfigureAwait(continueOnCapturedContext: false);
			try
			{
				return await Task.Run(() =>
				{
					request.Token.ThrowIfCancellationRequested();
					T result = load(request.Token);
					request.Token.ThrowIfCancellationRequested();
					return result;
				}, request.Token).ConfigureAwait(continueOnCapturedContext: false);
			}
			finally
			{
				_gate.Release();
			}
		}
		finally
		{
			lock (_sync)
			{
				if (_current == request)
				{
					_current = null;
				}
				request.Dispose();
			}
		}
	}
}
