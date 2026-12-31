namespace Exhibit.App.Imaging;

/// <summary>One running decode and only the latest waiter. WIC cannot be interrupted
/// mid-decode: keep the gate until it returns, then discard cancelled results.</summary>
public sealed class LatestImageRequest
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _sync = new();
    private CancellationTokenSource? _current;
    public void Cancel() { lock (_sync) _current?.Cancel(); }
    public async Task<T> RunAsync<T>(Func<CancellationToken, T> load)
    {
        var request = new CancellationTokenSource();
        lock (_sync) { _current?.Cancel(); _current = request; }
        try
        {
            await _gate.WaitAsync(request.Token).ConfigureAwait(false);
            try
            {
                return await Task.Run(() =>
                {
                    request.Token.ThrowIfCancellationRequested();
                    var result = load(request.Token);
                    request.Token.ThrowIfCancellationRequested();
                    return result;
                }, request.Token).ConfigureAwait(false);
            }
            finally { _gate.Release(); }
        }
        finally
        {
            lock (_sync) { if (ReferenceEquals(_current, request)) _current = null; request.Dispose(); }
        }
    }
}
