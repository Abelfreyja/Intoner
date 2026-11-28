using Dalamud.Plugin.Services;
using Intoner.Objects.Assets;
using Microsoft.Extensions.Logging;

namespace Intoner.Objects.Preview.Assets;

internal sealed class PreviewAssetService : IDisposable
{
    private readonly PreviewTextureCache     _textureCache;
    private readonly PreviewMaterialResolver _materialResolver;
    private readonly PreviewGeometryBuilder  _geometryBuilder;
    private readonly PreviewGeometryCache    _geometryCache;

    private bool _disposed;

    public PreviewAssetService(
        ILogger<PreviewAssetService> logger,
        IDataManager gameData)
    {
        _textureCache     = new PreviewTextureCache(logger, gameData);
        _materialResolver = new PreviewMaterialResolver(logger, gameData, _textureCache);
        _geometryBuilder  = new PreviewGeometryBuilder(gameData, _materialResolver);
        _geometryCache    = new PreviewGeometryCache(_materialResolver);
    }

    public bool TryGetOrBuildGeometry(
        PreviewAsset asset,
        out PreviewAssetState.GeometryEntry? entry,
        out string? error,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();

        if (asset.Models.Count == 0)
        {
            entry = null;
            error = "Preview unavailable for this asset.";
            return false;
        }

        error = null;
        long now = Environment.TickCount64;
        string cacheKey = asset.ModelSignature;

        _geometryCache.TryGet(cacheKey, out entry);
        PreviewAssetState.ModelState? models = entry?.Models;
        long retryAtMs = now + (long)ObjectAssetFileUtility.AssetReadRetryDelay.TotalMilliseconds;
        long previousRetryAtMs = 0;
        bool scheduledRetry = models is not null && models.TryScheduleRetry(now, retryAtMs, out previousRetryAtMs);

        if (entry is null || scheduledRetry)
        {
            try
            {
                PreviewGeometryBuilder.Result result = _geometryBuilder.BuildMergedGeometry(asset.Models, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                error = result.Error;

                if (result.Built is { } built)
                {
                    entry = _geometryCache.GetOrCreate(cacheKey, built, cancellationToken);
                }
                else if (result.IsInvalid && entry is not null)
                {
                    entry = _geometryCache.Invalidate(entry, result.Error!, cancellationToken);
                }
            }
            catch (Exception ex) when (entry is not null && ObjectAssetFileUtility.IsReadFailure(ex))
            {
                cancellationToken.ThrowIfCancellationRequested();
                error = null;
            }
            finally
            {
                if (scheduledRetry && cancellationToken.IsCancellationRequested)
                {
                    models!.RestoreRetryDeadline(retryAtMs, previousRetryAtMs);
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (entry is null)
        {
            return false;
        }

        if (NeedsAssetRetry(entry, now))
        {
            entry = _geometryCache.RefreshResources(entry, now, cancellationToken);
        }

        lock (entry.SyncRoot)
        {
            cancellationToken.ThrowIfCancellationRequested();
            error = entry.Models.Error;
        }

        if (error is not null)
        {
            entry = null;
            return false;
        }

        return true;
    }

    public bool IsCurrentGeometry(PreviewAssetState.GeometryEntry entry)
        => _geometryCache.TryGet(entry.CacheKey, out var current) && ReferenceEquals(current, entry);

    public bool NeedsAssetRetry(PreviewAssetState.GeometryEntry entry, long now)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!IsCurrentGeometry(entry))
        {
            return true;
        }

        lock (entry.SyncRoot)
        {
            long retryAtMs = GetNextAssetRetryAtMs(entry);
            return retryAtMs > 0 && now >= retryAtMs;
        }
    }

    private static long GetNextAssetRetryAtMs(PreviewAssetState.GeometryEntry entry)
    {
        long retryAtMs = entry.Models.IsIncomplete ? entry.Models.NextRetryAtMs : 0;

        if (entry.NextMaterialRetryAtMs > 0 && (retryAtMs == 0 || entry.NextMaterialRetryAtMs < retryAtMs))
        {
            retryAtMs = entry.NextMaterialRetryAtMs;
        }

        if (entry.NextTextureRetryAtMs > 0 && (retryAtMs == 0 || entry.NextTextureRetryAtMs < retryAtMs))
        {
            retryAtMs = entry.NextTextureRetryAtMs;
        }

        return retryAtMs;
    }

    public PreviewAssetState.GeometryEntry.Lease AcquireGeometry(PreviewAssetState.GeometryEntry entry, PreviewRender.Mode mode, long now)
        => _geometryCache.Acquire(entry, mode, now);

    public ModelPreviewGeometryReader.PreviewGeometry CaptureRenderGeometry(
        PreviewAssetState.GeometryEntry entry,
        out long nextAssetRetryAtMs,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (entry.SyncRoot)
        {
            ModelPreviewGeometryReader.PreviewGeometry snapshot = entry.Geometry.CreateRenderSnapshot(cancellationToken);
            nextAssetRetryAtMs = GetNextAssetRetryAtMs(entry);

            return snapshot;
        }
    }

    public PreviewAssetState.DebugSnapshot GetDebugSnapshot()
    {
        PreviewGeometryCache.Snapshot geometrySnapshot = _geometryCache.GetSnapshot();
        PreviewTextureCache.Snapshot textureSnapshot = _textureCache.GetSnapshot();
        return new PreviewAssetState.DebugSnapshot(
            geometrySnapshot.Count,
            geometrySnapshot.ByteCount,
            geometrySnapshot.ActiveUseCount,
            textureSnapshot.Count,
            textureSnapshot.ByteCount);
    }

    public void Trim(long now)
    {
        _geometryCache.Trim(now);
        _textureCache.Trim(now);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _geometryCache.Dispose();
        _textureCache.Dispose();
        _materialResolver.Dispose();
    }
}
