using Intoner.Objects.Assets;
using Intoner.Objects.Models;
using Intoner.Objects.Resources;
using Intoner.Services.Loading;
using Intoner.Utils;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;

namespace Intoner.Objects.Catalog;

/// <summary>
/// Provides cached object catalog data and preview model resolution.
/// </summary>
internal interface IObjectCatalogService : ILoadOperation
{
    /// <summary>
    /// Gets the cached object catalog if it is already ready.
    /// </summary>
    /// <param name="catalog">The ready catalog when available.</param>
    /// <returns>true when the catalog is already ready.</returns>
    bool TryGetCatalog([NotNullWhen(true)] out ObjectCatalogData? catalog);

    /// <summary>
    /// Gets the cached object catalog, blocking until it is ready if needed.
    /// </summary>
    /// <returns>The current object catalog.</returns>
    ObjectCatalogData GetCatalog();

    /// <summary>
    /// Resolves preview models for the given catalog entry path.
    /// </summary>
    /// <param name="kind">The catalog kind to resolve.</param>
    /// <param name="path">The source asset path from the catalog entry.</param>
    /// <returns>The previewable models for that entry.</returns>
    IReadOnlyList<PreviewModelInfo> ResolvePreviewModels(ObjectCatalogKind kind, string path);

    /// <summary>
    /// Resolves a catalog entry by kind and placement path.
    /// </summary>
    /// <param name="kind">the catalog kind to resolve.</param>
    /// <param name="path">the placement path from the catalog entry.</param>
    /// <param name="entry">the resolved entry when available.</param>
    /// <returns>true when the entry exists in the ready catalog.</returns>
    bool TryResolveEntry(
        ObjectCatalogKind kind,
        string path,
        [NotNullWhen(true)] out ObjectCatalogEntry? entry);

    /// <summary>
    /// Resolves the exact furniture catalog variant for a sgb path and row identity.
    /// </summary>
    /// <param name="model">the furniture to resolve by sgb path and row IDs.</param>
    /// <param name="result">the matching catalog entry and variant when found.</param>
    /// <returns>true when the path and supplied row identity resolve to the same variant.</returns>
    bool TryResolveFurnitureVariant(FurnitureModel model, out ObjectCatalogFurnitureResult result);
}

internal sealed class ObjectCatalogService : IObjectCatalogService, IDisposable
{
    private readonly ILogger<ObjectCatalogService> _logger;
    private readonly BackgroundLoad<ObjectCatalogData> _load;
    private readonly LoadGroup _loading;
    private readonly Lock _updateLock = new();
    private readonly IObjectAssetIndex _assetIndex;
    private readonly ObjectCatalogBuilder _builder;
    private readonly DisposalState _disposeState = new();

    private Task? _projectionUpdateTask;
    private readonly CancellationTokenSource _projectionUpdateCancellation = new();
    private bool _projectionUpdateRequested;
    private long _appliedBgObjectSectionVersion = -1;
    private long _appliedStandaloneVfxSectionVersion = -1;
    private readonly Dictionary<string, ObjectCatalogEntry> _pendingFurniturePreviews = new(StringComparer.OrdinalIgnoreCase);
    private long _nextFurniturePreviewRetryAtMs;

    public ObjectCatalogService(
        ILogger<ObjectCatalogService> logger,
        ObjectCatalogBuilder builder,
        IObjectAssetIndex assetIndex)
    {
        _logger = logger;
        _assetIndex = assetIndex;
        _builder = builder;
        _load = new BackgroundLoad<ObjectCatalogData>(
            logger,
            BuildCatalog,
            new BackgroundLoadMessages(
                "building object catalog",
                "object catalog ready",
                "object catalog load failed",
                "failed to build object catalog in background"));
        _loading = new LoadGroup(
            (_assetIndex, 1450d),
            (_load, 1600d));
        _assetIndex.AssetsChanged += ScheduleProjectionUpdate;
    }

    public LoadStatus Status
        => _loading.Status;

    public void EnsureLoaded()
        => _loading.EnsureLoaded();

    public bool TryGetCatalog([NotNullWhen(true)] out ObjectCatalogData? catalog)
    {
        if (!_load.TryGet(out catalog))
        {
            return false;
        }

        ScheduleFurniturePreviewRetry();
        return true;
    }

    public ObjectCatalogData GetCatalog()
    {
        EnsureLoaded();
        ObjectCatalogData catalog = _load.Get(CancellationToken.None);
        ScheduleFurniturePreviewRetry();
        return catalog;
    }

    public IReadOnlyList<PreviewModelInfo> ResolvePreviewModels(ObjectCatalogKind kind, string path)
    {
        string normalizedPath = ObjectResolvedPath.FromGamePath(path).Path;

        if (!CatalogPreviewAssetFactory.IsSupportedPath(kind, normalizedPath))
        {
            return [];
        }

        if (kind == ObjectCatalogKind.BgObject)
        {
            return TryGetCatalog(out ObjectCatalogData? catalog)
                && catalog.TryResolveEntry(kind, normalizedPath, out ObjectCatalogEntry? entry)
                    ? entry.PreviewModels
                    : ObjectCatalogEntry.CreateBgObjectPreviewModels(normalizedPath);
        }

        return GetCatalog().ResolvePreviewModels(kind, normalizedPath);
    }

    public bool TryResolveEntry(
        ObjectCatalogKind kind,
        string path,
        [NotNullWhen(true)] out ObjectCatalogEntry? entry)
    {
        string normalizedPath = ObjectResolvedPath.FromGamePath(path).Path;
        if (normalizedPath.Length == 0)
        {
            entry = null;
            return false;
        }

        return GetCatalog().TryResolveEntry(kind, normalizedPath, out entry);
    }

    public bool TryResolveFurnitureVariant(FurnitureModel model, out ObjectCatalogFurnitureResult result)
    {
        if (TryResolveEntry(ObjectCatalogKind.Furniture, model.SharedGroupPath, out ObjectCatalogEntry? entry)
            && entry.FurnitureInfo is { } info
            && info.TryResolveVariant(model.HousingRowId, model.ItemRowId, out ObjectCatalogFurnitureVariant? variant))
        {
            result = new(entry, variant);
            return true;
        }

        result = default;
        return false;
    }

    public void Dispose()
    {
        if (!_disposeState.TryBeginDispose())
        {
            return;
        }

        _assetIndex.AssetsChanged -= ScheduleProjectionUpdate;
        Task? projectionUpdateTask;
        lock (_updateLock)
        {
            _projectionUpdateRequested = false;
            projectionUpdateTask = _projectionUpdateTask;
            _projectionUpdateTask = null;
            _pendingFurniturePreviews.Clear();
            Volatile.Write(ref _nextFurniturePreviewRetryAtMs, 0);
        }

        _projectionUpdateCancellation.Cancel();
        _load.Dispose();
        WaitForProjectionUpdate(projectionUpdateTask);
        _projectionUpdateCancellation.Dispose();
    }

    private ObjectCatalogData BuildCatalog(LoadProgress progress)
    {
        CancellationToken cancellationToken = progress.CancellationToken;
        long startedAt = Stopwatch.GetTimestamp();

        cancellationToken.ThrowIfCancellationRequested();
        ObjectAssetCatalogSnapshot assets = _assetIndex.GetCatalogSnapshot(cancellationToken);
        TimeSpan assetWaitTime = Stopwatch.GetElapsedTime(startedAt);
        ObjectCatalogData catalog = _builder.Build(assets, progress);
        TimeSpan totalTime = Stopwatch.GetElapsedTime(startedAt);
        lock (_updateLock)
        {
            _appliedBgObjectSectionVersion = assets.BgObjectVersion;
            _appliedStandaloneVfxSectionVersion = assets.StandaloneVfxVersion;
            InitializeFurniturePreviewRetries(catalog);
        }

        _logger.LogInformation(
            "built object catalog with {TotalCount} entries, {FurnitureCount} furniture entries, {BgObjectCount} bgobject entries, and {VfxCount} vfx entries in {ElapsedMilliseconds:F0} ms after waiting {AssetWaitMilliseconds:F0} ms for assets",
            catalog.EntryCount,
            catalog.Furniture.Count,
            catalog.BgObjects.Count,
            catalog.Vfx.Count,
            totalTime.TotalMilliseconds,
            assetWaitTime.TotalMilliseconds);

        return catalog;
    }

    private void InitializeFurniturePreviewRetries(ObjectCatalogData catalog)
    {
        if (IsDisposing)
        {
            return;
        }

        foreach (ObjectCatalogEntry entry in catalog.Furniture.Entries)
        {
            if (!entry.PreviewModelDiscoveryComplete)
            {
                _pendingFurniturePreviews.Add(entry.PlacementPath, entry);
            }
        }

        Volatile.Write(ref _nextFurniturePreviewRetryAtMs, _pendingFurniturePreviews.Count == 0
            ? 0 : Environment.TickCount64 + (long)ObjectAssetFileUtility.AssetReadRetryDelay.TotalMilliseconds);
    }

    private void ScheduleFurniturePreviewRetry()
    {
        long retryAtMs = Volatile.Read(ref _nextFurniturePreviewRetryAtMs);
        if (retryAtMs > 0 && Environment.TickCount64 >= retryAtMs)
        {
            ScheduleProjectionUpdate();
        }
    }

    private void ScheduleProjectionUpdate()
    {
        if (IsDisposing || _load.Status.Phase is not (LoadPhase.Running or LoadPhase.Ready))
        {
            return;
        }

        lock (_updateLock)
        {
            if (IsDisposing)
            {
                return;
            }

            _projectionUpdateRequested = true;
            if (_projectionUpdateTask is { IsCompleted: false })
            {
                return;
            }

            _projectionUpdateTask = Task.Run(ProcessProjectionUpdates, _projectionUpdateCancellation.Token);
        }
    }

    private void ProcessProjectionUpdates()
    {
        CancellationToken cancellationToken = _projectionUpdateCancellation.Token;
        while (true)
        {
            lock (_updateLock)
            {
                if (IsDisposing || !_projectionUpdateRequested)
                {
                    _projectionUpdateTask = null;
                    return;
                }

                _projectionUpdateRequested = false;
            }

            try
            {
                ApplyProjectionUpdate(_load.Get(cancellationToken), cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (ObjectDisposedException) when (IsDisposing)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "failed to update object catalog projection");
            }
        }
    }

    private void ApplyProjectionUpdate(ObjectCatalogData catalog, CancellationToken cancellationToken)
    {
        if (IsDisposing)
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();

        IReadOnlyList<ObjectCatalogEntry>? bgObjectEntries = null;
        IReadOnlyList<ObjectCatalogEntry>? vfxEntries = null;
        ObjectAssetCatalogSnapshot assets = _assetIndex.GetCatalogSnapshot(cancellationToken);

        if (assets.BgObjectVersion != _appliedBgObjectSectionVersion)
        {
            bgObjectEntries = _builder.BuildBgObjectEntries(assets.BgObjects, LoadProgress.Unreported(cancellationToken));
        }

        if (assets.StandaloneVfxVersion != _appliedStandaloneVfxSectionVersion)
        {
            vfxEntries = ObjectCatalogBuilder.BuildVfxEntries(assets.StandaloneVfx, LoadProgress.Unreported(cancellationToken));
        }

        Dictionary<string, ObjectCatalogEntry>? furnitureUpdates = CollectDueFurniturePreviewUpdates(cancellationToken);
        if (bgObjectEntries is null && vfxEntries is null && furnitureUpdates is null)
        {
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (IsDisposing)
        {
            return;
        }

        catalog.ReplaceSections(
            bgObjectEntries: bgObjectEntries,
            furniturePreviewUpdates: furnitureUpdates,
            vfxEntries: vfxEntries,
            cancellationToken: cancellationToken);

        lock (_updateLock)
        {
            if (IsDisposing)
            {
                return;
            }

            if (furnitureUpdates is not null)
            {
                foreach (string path in furnitureUpdates.Keys)
                {
                    _pendingFurniturePreviews.Remove(path);
                }

                if (_pendingFurniturePreviews.Count == 0)
                {
                    Volatile.Write(ref _nextFurniturePreviewRetryAtMs, 0);
                }
            }

            if (bgObjectEntries is not null)
            {
                _appliedBgObjectSectionVersion = assets.BgObjectVersion;
            }

            if (vfxEntries is not null)
            {
                _appliedStandaloneVfxSectionVersion = assets.StandaloneVfxVersion;
            }
        }
    }

    private Dictionary<string, ObjectCatalogEntry>? CollectDueFurniturePreviewUpdates(CancellationToken cancellationToken)
    {
        ObjectCatalogEntry[] pending;
        long now = Environment.TickCount64;
        lock (_updateLock)
        {
            if (IsDisposing || _nextFurniturePreviewRetryAtMs == 0 || now < _nextFurniturePreviewRetryAtMs)
            {
                return null;
            }

            pending = _pendingFurniturePreviews.Values.ToArray();
            Volatile.Write(ref _nextFurniturePreviewRetryAtMs,
                now + (long)ObjectAssetFileUtility.AssetReadRetryDelay.TotalMilliseconds);
        }

        return _builder.BuildFurniturePreviewUpdates(pending, cancellationToken);
    }

    private bool IsDisposing
        => _disposeState.IsDisposing;

    private void WaitForProjectionUpdate(Task? projectionUpdateTask)
    {
        try
        {
            projectionUpdateTask?.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            // cancellation is expected during disposal
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "failed to stop object catalog projection update");
        }
    }
}
