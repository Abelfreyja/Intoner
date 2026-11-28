using Microsoft.Extensions.Logging;
using System.Diagnostics.CodeAnalysis;
using System.Collections.Immutable;

namespace Intoner.Objects.Assets.Cache;

internal sealed class ObjectAssetCacheWriter : IDisposable
{
    private readonly ILogger<ObjectAssetCacheWriter> _logger;
    private readonly IObjectAssetCacheService _cacheService;
    private readonly Lock _stateLock;
    private readonly TryGetStateDelegate _tryGetState;
    private Task? _saveTask;
    private bool _saveQueued;
    private bool _disposed;

    public ObjectAssetCacheWriter(
        ILogger<ObjectAssetCacheWriter> logger,
        IObjectAssetCacheService cacheService,
        Lock stateLock,
        TryGetStateDelegate tryGetState)
    {
        _logger = logger;
        _cacheService = cacheService;
        _stateLock = stateLock;
        _tryGetState = tryGetState;
    }

    public void SaveImmediately(CatalogAssetState state, string successMessage)
    {
        ObjectAssetCacheSaveWork? saveWork = CaptureSaveWork(state);

        if (saveWork is null)
        {
            return;
        }

        if (Publish(saveWork, "failed to save rebuilt object asset cache immediately"))
        {
            _logger.LogInformation(successMessage);
        }
    }

    public void Schedule()
    {
        lock (_stateLock)
        {
            if (_disposed)
                return;

            _saveQueued = true;
            if (_saveTask is not { IsCompleted: false })
                _saveTask = Task.Run(SaveLoop);
        }
    }

    public void Dispose()
    {
        Task? saveTask;
        lock (_stateLock)
        {
            if (_disposed)
                return;

            _disposed = true;
            saveTask = _saveTask;
        }

        try
        {
            saveTask?.GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "failed to flush object asset cache");
        }

        ObjectAssetCacheSaveWork? saveWork;
        lock (_stateLock)
        {
            saveWork = TryCaptureSaveWorkLocked();
        }

        if (saveWork is not null)
        {
            Publish(saveWork, "failed to flush object asset cache");
        }
    }

    private void SaveLoop()
    {
        while (true)
        {
            ObjectAssetCacheSaveWork? saveWork;
            lock (_stateLock)
            {
                saveWork = _disposed ? null : TryCaptureSaveWorkLocked();
                if (saveWork is null)
                {
                    _saveTask = null;
                    return;
                }

                _saveQueued = false;
            }

            bool saved = Publish(saveWork, "failed to save object asset cache");
            lock (_stateLock)
            {
                if (!_saveQueued && (!saved || saveWork.State.DirtyCacheSections == ObjectAssetCacheSectionSet.None))
                {
                    _saveTask = null;
                    return;
                }
            }
        }
    }

    private ObjectAssetCacheSaveWork? TryCaptureSaveWorkLocked()
    {
        return _tryGetState(out CatalogAssetState? state) ? CaptureSaveWork(state) : null;
    }

    private static ObjectAssetCacheSaveWork? CaptureSaveWork(CatalogAssetState state)
    {
        if (state.DirtyCacheSections == ObjectAssetCacheSectionSet.None)
        {
            return null;
        }

        ObjectAssetCacheSnapshot snapshot = ObjectAssetCacheSnapshot.Capture(state, state.DirtyCacheSections);
        state.DirtyCacheSections = ObjectAssetCacheSectionSet.None;
        return new(state, snapshot);
    }

    private bool Publish(ObjectAssetCacheSaveWork work, string failureMessage)
    {
        ImmutableDictionary<ObjectAssetCacheSectionKind, string>? hashes = null;
        try
        {
            hashes = _cacheService.Save(work.Snapshot);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, failureMessage);
            return false;
        }
        finally
        {
            lock (_stateLock)
            {
                if (hashes is null)
                {
                    work.State.DirtyCacheSections |= work.Snapshot.Sections;
                }
                else
                {
                    work.State.CacheSectionHashes = hashes;
                }
            }
        }
    }

    private sealed record ObjectAssetCacheSaveWork(CatalogAssetState State, ObjectAssetCacheSnapshot Snapshot);

    public delegate bool TryGetStateDelegate([NotNullWhen(true)] out CatalogAssetState? state);
}
