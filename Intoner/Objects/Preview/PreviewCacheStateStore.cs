using Intoner.Objects.Preview.Assets;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Preview;

internal sealed class PreviewCacheStateStore(
    PreviewAssetService assets,
    PreviewCachePolicy.Mode thumbnailPolicy,
    TimeSpan detailGeometryAssetRetention) : IDisposable
{
    private static readonly TimeSpan CleanupInterval = TimeSpan.FromSeconds(1);
    private long _nextCleanupAtMs;
    private readonly Lock _lock = new();
    private readonly Dictionary<string, PreviewCacheState.Asset> _states = new(StringComparer.OrdinalIgnoreCase);

    private bool _disposed;

    public PreviewCacheState.Asset GetOrCreate(PreviewAsset asset)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_states.TryGetValue(asset.CacheKey, out PreviewCacheState.Asset? state))
            {
                lock (state.SyncRoot)
                {
                    state.PreviewAsset = asset;
                }

                return state;
            }

            state = new PreviewCacheState.Asset(asset);
            _states.Add(asset.CacheKey, state);
            return state;
        }
    }

    public bool TryGet(string assetKey, out PreviewCacheState.Asset? state)
    {
        lock (_lock)
        {
            return _states.TryGetValue(assetKey, out state);
        }
    }

    public Snapshot GetSnapshot()
    {
        int assetStateCount;
        int loadedAssetStateCount;
        int queuedLoadCount;
        int runningLoadCount;
        int thumbnailTextureCount;
        long thumbnailTextureBytes;
        long pendingThumbnailBytes;

        lock (_lock)
        {
            assetStateCount = _states.Count;
            loadedAssetStateCount = 0;
            queuedLoadCount = 0;
            runningLoadCount = 0;
            thumbnailTextureCount = 0;
            thumbnailTextureBytes = 0;
            pendingThumbnailBytes = 0;

            foreach (PreviewCacheState.Asset state in _states.Values)
            {
                lock (state.SyncRoot)
                {
                    if (state.HasLoadedGeometry)
                    {
                        loadedAssetStateCount++;
                    }

                    if (state.LoadQueued)
                    {
                        queuedLoadCount++;
                    }

                    if (state.LoadRunning)
                    {
                        runningLoadCount++;
                    }

                    PreviewCacheState.Render renderState = state.ThumbnailRenderState;
                    long retainedTextureBytes = renderState.TextureByteCount;
                    long pendingTextureBytes = renderState.PendingTexture?.ByteCount ?? 0;
                    if (retainedTextureBytes > 0)
                    {
                        thumbnailTextureCount++;
                        thumbnailTextureBytes += retainedTextureBytes;
                    }

                    pendingThumbnailBytes += pendingTextureBytes;
                }
            }
        }

        return new Snapshot(
            assetStateCount,
            loadedAssetStateCount,
            queuedLoadCount,
            runningLoadCount,
            thumbnailTextureCount,
            thumbnailTextureBytes,
            pendingThumbnailBytes);
    }

    public void TrimIfDue(long now)
    {
        long nextCleanupAtMs = Interlocked.Read(ref _nextCleanupAtMs);
        if (now < nextCleanupAtMs)
        {
            return;
        }

        long next = now + (long)CleanupInterval.TotalMilliseconds;
        if (Interlocked.CompareExchange(ref _nextCleanupAtMs, next, nextCleanupAtMs) != nextCleanupAtMs)
        {
            return;
        }

        assets.Trim(now);
        TrimRenderCaches(now);
    }

    public void TrimRenderCaches(long now)
    {
        lock (_lock)
        {
            List<RenderTrimCandidate>? retained = null;
            long totalBytes = 0;
            foreach ((string assetKey, PreviewCacheState.Asset state) in _states)
            {
                lock (state.SyncRoot)
                {
                    PreviewCacheState.Render render = state.ThumbnailRenderState;

                    if (state.GeometryEntry is { } entry && !assets.IsCurrentGeometry(entry))
                    {
                        state.GeometryEntry = null;
                        state.NextLoadRetryAtMs = 0;
                        state.Error = null;
                        render.PendingTexture = null;
                    }

                    TrimPendingTexture(render, now);

                    if (render.HasRetainedTexture())
                    {
                        if (PreviewCachePolicy.IsExpired(render.LastAccessAtMs, now, thumbnailPolicy.TextureRetention))
                        {
                            render.ReleaseRetainedTextures();
                        }
                        else
                        {
                            (retained ??= []).Add(new(state, render.LastAccessAtMs));
                            totalBytes += render.GetRetainedTextureByteCount();
                        }
                    }
                    else if (ShouldRemoveState(state, now))
                    {
                        render.DisposeResources();
                        state.GeometryEntry = null;
                        _states.Remove(assetKey);
                    }
                }
            }

            if (retained is not null && (retained.Count > thumbnailPolicy.MaxTextureCount || totalBytes > thumbnailPolicy.MaxTextureBytes))
            {
                TrimOverBudget(retained, totalBytes);
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            foreach (PreviewCacheState.Asset state in _states.Values)
            {
                lock (state.SyncRoot)
                {
                    state.ThumbnailRenderState.DisposeResources();
                    state.GeometryEntry = null;
                }
            }

            _states.Clear();
        }
    }

    private void TrimPendingTexture(PreviewCacheState.Render renderState, long now)
    {
        if (renderState.PendingTexture is null)
        {
            return;
        }

        if (!PreviewCachePolicy.IsExpired(renderState.LastAccessAtMs, now, thumbnailPolicy.PendingTextureRetention))
        {
            return;
        }

        renderState.PendingTexture = null;
    }

    private void TrimOverBudget(List<RenderTrimCandidate> retained, long totalBytes)
    {
        retained.Sort(static (left, right) => left.LastAccessAtMs.CompareTo(right.LastAccessAtMs));
        int remaining = retained.Count;
        foreach ((PreviewCacheState.Asset state, long lastAccessAtMs) in retained)
        {
            if (remaining <= thumbnailPolicy.MaxTextureCount && totalBytes <= thumbnailPolicy.MaxTextureBytes)
            {
                break;
            }

            lock (state.SyncRoot)
            {
                PreviewCacheState.Render render = state.ThumbnailRenderState;
                if (!render.HasRetainedTexture() || render.LastAccessAtMs != lastAccessAtMs)
                {
                    continue;
                }

                totalBytes -= render.GetRetainedTextureByteCount();
                remaining--;
                render.ReleaseRetainedTextures();
            }
        }
    }

    private bool ShouldRemoveState(PreviewCacheState.Asset state, long now)
    {
        if (state.LoadQueued || state.LoadRunning)
        {
            return false;
        }

        if (state.ThumbnailRenderState.HasActiveResources())
        {
            return false;
        }

        return PreviewCachePolicy.IsExpired(state.ThumbnailRenderState.LastAccessAtMs, now, thumbnailPolicy.AssetRetention)
            && PreviewCachePolicy.IsExpired(state.LastDetailAccessAtMs, now, detailGeometryAssetRetention);
    }

    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Snapshot(
        int AssetStateCount,
        int LoadedAssetStateCount,
        int QueuedLoadCount,
        int RunningLoadCount,
        int ThumbnailTextureCount,
        long ThumbnailTextureBytes,
        long PendingThumbnailBytes);

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct RenderTrimCandidate(PreviewCacheState.Asset State, long LastAccessAtMs);
}
