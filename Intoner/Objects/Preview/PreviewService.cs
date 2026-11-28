using Dalamud.Plugin.Services;
using Intoner.Logging;
using Intoner.Objects.Assets;
using Intoner.Objects.Preview.Assets;
using Intoner.Objects.Preview.Rendering;
using Microsoft.Extensions.Logging;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Preview;

internal sealed class PreviewService : IDisposable, IAsyncDisposable
{
    private const int LoadWorkerCount = 1;
    private const int RenderWorkerCount = 2;

    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct PreviewDebugSnapshot(
        int AssetStateCount,
        int LoadedAssetStateCount,
        int QueuedLoadCount,
        int RunningLoadCount,
        int SharedGeometryCount,
        long SharedGeometryBytes,
        int SharedGeometryRenderCount,
        int ThumbnailTextureCount,
        long ThumbnailTextureBytes,
        long PendingThumbnailBytes,
        int DecodedTextureCount,
        long DecodedTextureBytes,
        int LoadQueueDepth,
        int ThumbnailRenderQueueDepth);

    private readonly ILogger<PreviewService>  _logger;
    private readonly PreviewAssetService      _assetService;
    private readonly PreviewCacheStateStore   _stateStore;
    private readonly ThumbnailTextureUploader _textureUploader;
    private readonly PreviewWorkScheduler     _scheduler;

    private readonly Lock _lifecycleLock = new();
    private Task? _disposalTask;
    private volatile bool _disposed;

    public PreviewService(
        ILogger<PreviewService> logger,
        PreviewAssetService assetService,
        ITextureProvider textureProvider)
    {
        _logger          = logger;
        _assetService    = assetService;
        _stateStore      = new PreviewCacheStateStore(
            _assetService,
            PreviewCachePolicy.ThumbnailMode,
            PreviewCachePolicy.DetailAssetRetention);
        _textureUploader = new ThumbnailTextureUploader(_logger, textureProvider, _assetService);
        _scheduler       = new PreviewWorkScheduler(
            LoadWorkerCount,
            RenderWorkerCount,
            ProcessLoadWork,
            ProcessRenderWork);
    }

    public PreviewRender.Result GetPreview(PreviewAsset? asset, PreviewRender.Request request)
    {
        if (request.Mode == PreviewRender.Mode.Detail)
        {
            return GetPreviewGeometry(asset, out _);
        }

        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!TryValidateAsset(asset, out string? error))
        {
            return new PreviewRender.Result(null, false, error);
        }

        var normalizedRequest = NormalizeRequest(request);
        var now = Environment.TickCount64;
        var state = _stateStore.GetOrCreate(asset);
        PreviewRender.Result result;
        PreviewAssetState.GeometryEntry? geometryEntry = null;

        lock (state.SyncRoot)
        {
            PreviewCacheState.Render renderState = state.ThumbnailRenderState;
            renderState.LastAccessAtMs = now;
            geometryEntry = state.GeometryEntry;

            if (!state.HasLoadedGeometry && state.Error is not null)
            {
                renderState.ReleaseRetainedTextures();
            }

            _textureUploader.ApplyPendingTexture(state, normalizedRequest, now);
            EnsureThumbnailWork(state, normalizedRequest, now);

            var isLoading = state.LoadQueued
                || state.LoadRunning
                || renderState.RenderQueued
                || renderState.ActiveRequest.HasValue
                || renderState.PendingTexture is not null;

            result = new PreviewRender.Result(
                renderState.Texture,
                isLoading,
                renderState.Error ?? state.Error);
        }

        geometryEntry?.RecordAccess(thumbnailAtMs: now);

        _stateStore.TrimIfDue(now);
        return result;
    }

    public PreviewRender.Result GetPreviewGeometry(
        PreviewAsset? asset,
        out PreviewAssetState.GeometryEntry? geometryEntry)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        geometryEntry = null;
        if (!TryValidateAsset(asset, out string? error))
        {
            return new PreviewRender.Result(null, false, error);
        }

        var now = Environment.TickCount64;
        var state = _stateStore.GetOrCreate(asset);

        PreviewRender.Result result;
        lock (state.SyncRoot)
        {
            state.LastDetailAccessAtMs = now;

            PreviewAssetState.GeometryEntry? entry = state.GeometryEntry;
            bool superseded = entry is not null && !_assetService.IsCurrentGeometry(entry);

            if (!superseded && entry is { Models.Error: null })
            {
                geometryEntry = entry;
            }

            QueueLoad(state, now);

            result = new PreviewRender.Result(
                null,
                state.LoadQueued || state.LoadRunning,
                superseded ? null : state.Error);
        }

        geometryEntry?.RecordAccess(detailAtMs: now);

        _stateStore.TrimIfDue(now);
        return result;
    }

    private static bool TryValidateAsset([NotNullWhen(true)] PreviewAsset? asset, out string? error)
    {
        if (asset is null || !asset.IsValid)
        {
            error = "Select an asset to preview.";
            return false;
        }

        error = asset.HasModels ? null : "Preview unavailable for this asset.";
        return error is null;
    }

    public PreviewRender.Result AcquirePreviewGeometry(
        PreviewAsset? asset,
        out PreviewAssetState.GeometryEntry.Lease lease)
    {
        PreviewRender.Result result = GetPreviewGeometry(asset, out PreviewAssetState.GeometryEntry? geometryEntry);
        if (geometryEntry is null)
        {
            lease = default;
            return result;
        }

        lease = _assetService.AcquireGeometry(geometryEntry, PreviewRender.Mode.Detail, Environment.TickCount64);
        string? error = geometryEntry.Models.Error;

        if (!_assetService.IsCurrentGeometry(geometryEntry))
        {
            lease.Dispose();
            return new PreviewRender.Result(null, true, null);
        }

        if (error is not null)
        {
            lease.Dispose();
            return result with { Error = error };
        }

        return new PreviewRender.Result(null, false, null);
    }

    public PreviewDebugSnapshot GetDebugSnapshot()
    {
        PreviewAssetState.DebugSnapshot assetSnapshot = _assetService.GetDebugSnapshot();
        var stateSnapshot = _stateStore.GetSnapshot();

        return new PreviewDebugSnapshot(
            stateSnapshot.AssetStateCount,
            stateSnapshot.LoadedAssetStateCount,
            stateSnapshot.QueuedLoadCount,
            stateSnapshot.RunningLoadCount,
            assetSnapshot.SharedGeometryCount,
            assetSnapshot.SharedGeometryBytes,
            assetSnapshot.SharedGeometryUseCount,
            stateSnapshot.ThumbnailTextureCount,
            stateSnapshot.ThumbnailTextureBytes,
            stateSnapshot.PendingThumbnailBytes,
            assetSnapshot.DecodedTextureCount,
            assetSnapshot.DecodedTextureBytes,
            _scheduler.LoadQueueDepth,
            _scheduler.RenderQueueDepth);
    }

    public void Dispose()
        => DisposeAsync().AsTask().GetAwaiter().GetResult();

    public ValueTask DisposeAsync()
    {
        lock (_lifecycleLock)
        {
            _disposed = true;
            return new ValueTask(_disposalTask ??= DisposeCoreAsync());
        }
    }

    private async Task DisposeCoreAsync()
    {
        try
        {
            await _scheduler.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            _stateStore.Dispose();
        }
    }

    private static PreviewRender.Request NormalizeRequest(PreviewRender.Request request)
    {
        return new PreviewRender.Request(
            Math.Clamp(request.Width, PreviewCachePolicy.ThumbnailMode.MinDimension, PreviewCachePolicy.ThumbnailMode.MaxWidth),
            Math.Clamp(request.Height, PreviewCachePolicy.ThumbnailMode.MinDimension, PreviewCachePolicy.ThumbnailMode.MaxHeight),
            request.YawHundredths,
            request.PitchHundredths,
            request.ZoomHundredths,
            request.BackgroundStyle,
            request.Mode);
    }

    private void EnsureThumbnailWork(
        PreviewCacheState.Asset assetState,
        PreviewRender.Request request,
        long now)
    {
        PreviewCacheState.Render renderState = assetState.ThumbnailRenderState;

        if (renderState.Requested != request)
        {
            renderState.ClearFailure();
        }

        renderState.Requested = request;

        QueueLoad(assetState, now);

        if (!assetState.HasLoadedGeometry)
        {
            return;
        }

        if (renderState.ActiveRequest is { } active)
        {
            if (active != request)
            {
                renderState.RenderCancellation?.Cancel();
            }

            return;
        }

        QueueRender(assetState, now);
    }

    private void QueueLoad(PreviewCacheState.Asset assetState, long now)
    {
        if (assetState.LoadQueued || assetState.LoadRunning || assetState.NextLoadRetryAtMs > now
         || (assetState.GeometryEntry is { } entry && !_assetService.NeedsAssetRetry(entry, now)))
        {
            return;
        }

        assetState.LoadQueued = true;
        _scheduler.EnqueueLoad(assetState.PreviewAsset.CacheKey);
    }

    private void QueueRender(PreviewCacheState.Asset state, long now)
    {
        PreviewCacheState.Render renderState = state.ThumbnailRenderState;
        if (renderState.RenderQueued || PreviewCachePolicy.GetRequestedRender(state, now) is null)
        {
            return;
        }

        renderState.RenderQueued = true;
        _scheduler.EnqueueRender(state.PreviewAsset.CacheKey);
    }

    private void ProcessLoadWork(string assetKey)
    {
        if (!_stateStore.TryGet(assetKey, out PreviewCacheState.Asset? state) || state is null)
        {
            return;
        }

        lock (state.SyncRoot)
        {
            if (state.LoadRunning || !state.LoadQueued)
            {
                return;
            }

            state.LoadQueued = false;
            if (!PreviewCachePolicy.HasRecentLoadInterest(state, Environment.TickCount64))
            {
                return;
            }

            state.LoadRunning = true;
            state.ThumbnailRenderState.RenderCancellation?.Cancel();
        }

        LoadGeometry(state);
    }

    private void ProcessRenderWork(string assetKey)
    {
        if (!_stateStore.TryGet(assetKey, out PreviewCacheState.Asset? state) || state is null)
        {
            return;
        }

        PreviewAssetState.GeometryEntry? geometryEntry = null;
        PreviewRender.Request request;
        CancellationTokenSource cancellation;
        lock (state.SyncRoot)
        {
            PreviewCacheState.Render renderState = state.ThumbnailRenderState;
            renderState.RenderQueued = false;
            long now = Environment.TickCount64;
            if (PreviewCachePolicy.GetRequestedRender(state, now) is not { } requested)
            {
                return;
            }

            geometryEntry = state.GeometryEntry;
            if (geometryEntry is null || !_assetService.IsCurrentGeometry(geometryEntry))
            {
                QueueLoad(state, now);
                return;
            }

            cancellation = new CancellationTokenSource();
            renderState.RenderCancellation?.Dispose();
            renderState.RenderCancellation = cancellation;
            renderState.ActiveRequest = requested;
            request = requested;
        }

        using CancellationTokenSource linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            _scheduler.CancellationToken,
            cancellation.Token);
        RenderThumbnailPreview(state, geometryEntry, request, linkedCancellation.Token);
    }

    private void LoadGeometry(PreviewCacheState.Asset state)
    {
        CancellationToken cancellationToken = _scheduler.CancellationToken;
        string? error = null;
        PreviewAssetState.GeometryEntry? geometryEntry = null;

        try
        {
            _assetService.TryGetOrBuildGeometry(state.PreviewAsset, out geometryEntry, out error, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // shutdown clears the running state below
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write(_logger, LogLevel.Warning, ex,
                "Failed to load preview geometry for {Source} {Path}",
                state.PreviewAsset.AssetKey.Source,
                state.PreviewAsset.DisplayPath);
            error = "Failed to load preview geometry.";
            geometryEntry = null;
        }

        long now = Environment.TickCount64;
        bool loadSucceeded = geometryEntry is not null;
        lock (state.SyncRoot)
        {
            state.LoadRunning = false;

            if (_disposed || cancellationToken.IsCancellationRequested)
            {
                return;
            }

            if (geometryEntry is not null && !_assetService.IsCurrentGeometry(geometryEntry))
            {
                state.NextLoadRetryAtMs = 0;
                return;
            }

            if (!loadSucceeded && state.GeometryEntry is { Models.Error: null } retainedGeometry
             && _assetService.IsCurrentGeometry(retainedGeometry))
            {
                geometryEntry = retainedGeometry;
            }

            PreviewCacheState.Render renderState = state.ThumbnailRenderState;
            renderState.PendingTexture = null;
            renderState.NextAssetRetryAtMs = now;
            renderState.RenderCancellation?.Cancel();

            if (!ReferenceEquals(state.GeometryEntry, geometryEntry))
            {
                renderState.ClearFailure();
            }

            state.GeometryEntry = geometryEntry;
            state.Error = error;
            if (loadSucceeded)
            {
                state.LoadFailureCount = 0;
                state.NextLoadRetryAtMs = 0;
            }
            else
            {
                state.LoadFailureCount++;
                state.NextLoadRetryAtMs = now + PreviewCachePolicy.GetLoadRetryDelayMilliseconds(state.LoadFailureCount);
            }

            geometryEntry?.RecordAccess(renderState.LastAccessAtMs, state.LastDetailAccessAtMs);

            QueueRender(state, now);
        }
    }

    private void RenderThumbnailPreview(
        PreviewCacheState.Asset state,
        PreviewAssetState.GeometryEntry geometryEntry,
        PreviewRender.Request request,
        CancellationToken cancellationToken)
    {
        PreviewCacheState.PendingThumbnailTexture? pendingTexture = null;
        string? error = null;
        var wasCanceled = false;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var lease = _assetService.AcquireGeometry(geometryEntry, PreviewRender.Mode.Thumbnail, Environment.TickCount64);
            ModelPreviewGeometryReader.PreviewGeometry geometry = _assetService.CaptureRenderGeometry(
                geometryEntry, out long nextAssetRetryAtMs, cancellationToken);
            byte[] pixels = ThumbnailRenderer.Render(
                geometry,
                state.PreviewAsset.UntexturedDiffuseColor,
                request.ToCameraState(),
                request.Width,
                request.Height,
                cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            pendingTexture = new PreviewCacheState.PendingThumbnailTexture(
                request,
                pixels,
                state.PreviewAsset.CreateTextureName("Objects.Preview.Thumbnail"),
                nextAssetRetryAtMs);
        }
        catch (OperationCanceledException)
        {
            wasCanceled = true;
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write(_logger, LogLevel.Warning, ex,
                "Failed to render thumbnail preview for {Source} {Path}",
                state.PreviewAsset.AssetKey.Source,
                state.PreviewAsset.DisplayPath);
            error = "Failed to render preview.";
        }

        var now = Environment.TickCount64;
        lock (state.SyncRoot)
        {
            PreviewCacheState.Render renderState = state.ThumbnailRenderState;
            renderState.ActiveRequest = null;
            renderState.RenderCancellation?.Dispose();
            renderState.RenderCancellation = null;

            if (_disposed)
            {
                return;
            }

            if (ReferenceEquals(state.GeometryEntry, geometryEntry) && !_assetService.IsCurrentGeometry(geometryEntry))
            {
                QueueLoad(state, now);
                return;
            }

            if (!wasCanceled && !cancellationToken.IsCancellationRequested && state.HasLoadedGeometry
             && ReferenceEquals(state.GeometryEntry, geometryEntry)
             && renderState.Requested == request)
            {
                if (pendingTexture is not null
                 && !PreviewCachePolicy.IsThumbnailWorkExpired(renderState.LastAccessAtMs, now))
                {
                    renderState.PendingTexture = pendingTexture;
                    renderState.Error = null;
                }
                else
                {
                    PreviewCachePolicy.RecordRenderFailure(renderState, request, now, error ?? "Failed to render preview.");
                }
            }

            QueueRender(state, now);
        }
    }
}
