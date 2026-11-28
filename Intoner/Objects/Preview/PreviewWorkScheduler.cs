using System.Collections.Concurrent;

namespace Intoner.Objects.Preview;

internal sealed class PreviewWorkScheduler : IAsyncDisposable
{
    private readonly ConcurrentQueue<string> _loadQueue = new();
    private readonly ConcurrentQueue<string> _thumbnailRenderQueue = new();
    private readonly SemaphoreSlim           _loadSignal = new(0);
    private readonly SemaphoreSlim           _renderSignal = new(0);
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Lock                    _lifecycleLock = new();
    private readonly Task[]                  _workers;
    private Task? _disposalTask;

    public PreviewWorkScheduler(
        int loadWorkerCount,
        int renderWorkerCount,
        Action<string> processLoad,
        Action<string> processRender)
    {
        CancellationToken = _cancellation.Token;
        _workers = new Task[loadWorkerCount + renderWorkerCount];

        for (int index = 0; index < _workers.Length; ++index)
        {
            bool load = index < loadWorkerCount;
            ConcurrentQueue<string> queue = load ? _loadQueue : _thumbnailRenderQueue;
            SemaphoreSlim signal = load ? _loadSignal : _renderSignal;
            Action<string> process = load ? processLoad : processRender;
            _workers[index] = Task.Factory.StartNew(
                () => RunWorker(queue, signal, process),
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
        }
    }

    public int LoadQueueDepth
        => _loadQueue.Count;

    public int RenderQueueDepth
        => _thumbnailRenderQueue.Count;

    public bool IsCancellationRequested
        => CancellationToken.IsCancellationRequested;

    public CancellationToken CancellationToken { get; }

    public void EnqueueLoad(string assetKey)
        => Enqueue(_loadQueue, _loadSignal, assetKey);

    public void EnqueueRender(string assetKey)
        => Enqueue(_thumbnailRenderQueue, _renderSignal, assetKey);

    public ValueTask DisposeAsync()
    {
        lock (_lifecycleLock)
        {
            return new ValueTask(_disposalTask ??= DisposeWorkersAsync());
        }
    }

    private void Enqueue(ConcurrentQueue<string> queue, SemaphoreSlim signal, string assetKey)
    {
        lock (_lifecycleLock)
        {
            if (_disposalTask is not null)
            {
                return;
            }

            queue.Enqueue(assetKey);
            signal.Release();
        }
    }

    private void RunWorker(ConcurrentQueue<string> queue, SemaphoreSlim signal, Action<string> process)
    {
        try
        {
            while (true)
            {
                signal.Wait(CancellationToken);
                CancellationToken.ThrowIfCancellationRequested();

                if (queue.TryDequeue(out string? assetKey))
                {
                    process(assetKey);
                }
            }
        }
        catch (OperationCanceledException) when (IsCancellationRequested)
        {
            // ignored during shutdown
        }
    }

    private async Task DisposeWorkersAsync()
    {
        Task cancellation = _cancellation.CancelAsync();

        try
        {
            await Task.WhenAll([.. _workers, cancellation]).ConfigureAwait(false);
        }
        finally
        {
            _loadQueue.Clear();
            _thumbnailRenderQueue.Clear();
            _loadSignal.Dispose();
            _renderSignal.Dispose();
            _cancellation.Dispose();
        }
    }
}
