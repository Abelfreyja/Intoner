using Dalamud.Interface;
using Microsoft.Extensions.Logging;
using SharpDX;

namespace Intoner.Services.Gpu;

public sealed class GpuProcessingService : IDisposable
{
    private const int MaxConcurrentGpuOperations = 2;

    private readonly GpuProcessingDevice _device;
    private readonly SemaphoreSlim _globalOperationSemaphore = new(MaxConcurrentGpuOperations, MaxConcurrentGpuOperations);
    private readonly SemaphoreSlim _textureOperationSemaphore = new(1, 1);
    private readonly SemaphoreSlim _modelOperationSemaphore = new(1, 1);
    private readonly SemaphoreSlim _genericOperationSemaphore = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly CancellationToken _shutdownToken;
    private int _disposeState;

    public GpuProcessingService(ILogger<GpuProcessingService> logger, IUiBuilder uiBuilder)
    {
        _shutdownToken = _shutdown.Token;
        _device = new GpuProcessingDevice(logger, uiBuilder);
    }

    public bool IsDisposed
        => Volatile.Read(ref _disposeState) != 0;

    public bool TryGetDevice(out nint d3d11Device)
    {
        d3d11Device = nint.Zero;
        if (IsDisposed)
        {
            return false;
        }

        return _device.TryGetDevice(out d3d11Device);
    }

    public bool TryCreateOperationDeviceClone(out nint d3d11Device)
    {
        d3d11Device = nint.Zero;
        if (IsDisposed)
        {
            return false;
        }

        return _device.TryCreateOperationDeviceClone(out d3d11Device);
    }

    internal bool TryCreateCompatibleDeviceClone(out nint d3d11Device)
    {
        d3d11Device = nint.Zero;
        return !IsDisposed
               && _device.TryCreateCompatibleDeviceClone(out d3d11Device);
    }

    public IDisposable EnterOperationScope(CancellationToken token)
        => EnterOperationScope(token, GpuJobOptions.None);

    public IDisposable EnterOperationScope(CancellationToken token, GpuJobOptions options)
    {
        return EnterOperationScopeAsync(token, options).GetAwaiter().GetResult();
    }

    public bool TryEnterOperationScope(CancellationToken token, GpuJobOptions options, out IDisposable? scope)
    {
        scope = null;
        if (token.IsCancellationRequested || IsDisposed)
        {
            return false;
        }

        SemaphoreSlim lane = ResolveLaneSemaphore(options);

        if (!lane.Wait(0, CancellationToken.None))
            return false;

        if (!_globalOperationSemaphore.Wait(0, CancellationToken.None))
        {
            lane.Release();
            return false;
        }

        var acquired = new GpuOperationScope(_globalOperationSemaphore, lane);

        if (token.IsCancellationRequested || IsDisposed)
        {
            acquired.Dispose();
            return false;
        }

        scope = acquired;
        return true;
    }

    public async Task<IDisposable> EnterOperationScopeAsync(CancellationToken token, GpuJobOptions options)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        using var linked = token.CanBeCanceled ? CancellationTokenSource.CreateLinkedTokenSource(token, _shutdownToken) : null;
        CancellationToken waitToken = linked?.Token ?? _shutdownToken;
        var laneSemaphore = ResolveLaneSemaphore(options);
        var laneHeld = false;
        var globalHeld = false;
        try
        {
            await laneSemaphore.WaitAsync(waitToken).ConfigureAwait(false);
            laneHeld = true;

            await _globalOperationSemaphore.WaitAsync(waitToken).ConfigureAwait(false);
            globalHeld = true;

            ObjectDisposedException.ThrowIf(IsDisposed, this);

            return new GpuOperationScope(_globalOperationSemaphore, laneSemaphore);
        }
        catch (Exception ex)
        {
            if (globalHeld)
            {
                _globalOperationSemaphore.Release();
            }

            if (laneHeld)
            {
                laneSemaphore.Release();
            }

            if (ex is OperationCanceledException)
            {
                token.ThrowIfCancellationRequested();
                ObjectDisposedException.ThrowIf(IsDisposed, this);
            }

            throw;
        }
    }

    public Task RunWithOperationAsync(Func<Task> action, CancellationToken token)
        => RunWithOperationAsync(action, token, GpuJobOptions.None);

    public async Task RunWithOperationAsync(Func<Task> action, CancellationToken token, GpuJobOptions options)
    {
        using IDisposable scope = await EnterOperationScopeAsync(token, options).ConfigureAwait(false);
        await action().ConfigureAwait(false);
    }

    public void NotifyOperationFailure(Exception exception)
    {
        if (IsDisposed)
        {
            return;
        }

        if (!IsRecoverableGpuFailure(exception))
        {
            return;
        }

        _device.MarkDeviceLost(exception);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposeState, 1) != 0)
        {
            return;
        }

        _shutdown.Cancel();
        _shutdown.Dispose();
        _device.Dispose();
    }

    private sealed class GpuOperationScope(SemaphoreSlim global, SemaphoreSlim lane) : IDisposable
    {
        private SemaphoreSlim? _lane = lane;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _lane, null) is { } held)
            {
                global.Release();
                held.Release();
            }
        }
    }

    private SemaphoreSlim ResolveLaneSemaphore(GpuJobOptions options)
        => (options & (GpuJobOptions.TextureProcessing | GpuJobOptions.ModelProcessing)) switch
        {
            GpuJobOptions.TextureProcessing => _textureOperationSemaphore,
            GpuJobOptions.ModelProcessing => _modelOperationSemaphore,
            _ => _genericOperationSemaphore,
        };

    private static bool IsRecoverableGpuFailure(Exception exception)
    {
        var root = exception is AggregateException aggregate
            ? aggregate.GetBaseException()
            : exception;

        if (root is SharpDXException dx)
        {
            var hr = unchecked((uint)dx.ResultCode.Code);
            return hr is 0x887A0005u // DXGI_ERROR_DEVICE_REMOVED
                or 0x887A0006u // DXGI_ERROR_DEVICE_HUNG
                or 0x887A0007u // DXGI_ERROR_DEVICE_RESET
                or 0x887A0020u; // DXGI_ERROR_DRIVER_INTERNAL_ERROR
        }

        if (root is AccessViolationException)
        {
            return true;
        }

        return root.Message.Contains("device removed", StringComparison.OrdinalIgnoreCase)
            || root.Message.Contains("device reset", StringComparison.OrdinalIgnoreCase)
            || root.Message.Contains("DXGI_ERROR_DEVICE", StringComparison.OrdinalIgnoreCase);
    }
}
