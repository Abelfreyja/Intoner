namespace Intoner.Utils;

internal sealed class DisposalState
{
    private readonly Lock _lock = new();
    private int _disposeRequested;
    private bool _released;

    public bool IsDisposing
        => Volatile.Read(ref _disposeRequested) != 0;

    public bool TryBeginDispose()
        => Interlocked.Exchange(ref _disposeRequested, 1) == 0;

    public void DisposeOnce(Action release)
    {
        lock (_lock)
        {
            if (_released)
                return;

            TryBeginDispose();
            _released = true;
            try
            {
                release();
            }
            catch
            {
                _released = false;
                throw;
            }
        }
    }
}

