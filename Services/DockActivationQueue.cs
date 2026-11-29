namespace GameLocker.Services;

/// <summary>Only the newest dock window action may run after the current action yields.</summary>
internal sealed class DockActivationQueue
{
    private readonly object _gate = new();
    private readonly SemaphoreSlim _serial = new(1);
    private CancellationTokenSource? _current;

    internal void Cancel()
    {
        lock (_gate) _current?.Cancel();
    }

    internal Task RunAsync(Func<CancellationToken, Task> action)
    {
        CancellationTokenSource request;
        lock (_gate)
        {
            _current?.Cancel();
            _current = request = new();
        }

        return Task.Run(async () =>
        {
            var token = request.Token;
            try
            {
                await _serial.WaitAsync(token);
                try
                {
                    token.ThrowIfCancellationRequested();
                    await action(token);
                }
                finally { _serial.Release(); }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            finally
            {
                lock (_gate)
                {
                    if (ReferenceEquals(_current, request)) _current = null;
                    request.Dispose();
                }
            }
        });
    }
}
