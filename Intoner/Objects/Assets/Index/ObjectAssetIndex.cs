using Dalamud.Plugin.Services;
using Intoner.Objects.Assets.Cache;
using Intoner.Objects.Utils;
using Intoner.Scene;
using Intoner.Services.Configuration;
using Intoner.Services.Loading;
using Microsoft.Extensions.Logging;
using System.Diagnostics;

namespace Intoner.Objects.Assets;

/// <summary> catalog assets captured with their section versions </summary>
internal readonly record struct ObjectAssetCatalogSnapshot(
    IReadOnlyList<BgObjectAsset> BgObjects,
    long BgObjectVersion,
    IReadOnlyList<RuntimeVfxAsset> StandaloneVfx,
    long StandaloneVfxVersion);

/// <summary> provides runtime discovered asset data used to populate object catalog entries </summary>
internal interface IObjectAssetIndex : ILoadOperation
{
    /// <summary> raised when the asset index changes and catalog projections should rebuild </summary>
    event System.Action? AssetsChanged;

    /// <summary> captures bgobject and standalone vfx assets with their current section versions </summary>
    /// <param name="cancellationToken">cancels asset loading and snapshot capture</param>
    /// <returns>the assets and their versions captured together</returns>
    ObjectAssetCatalogSnapshot GetCatalogSnapshot(CancellationToken cancellationToken = default);
}

internal sealed class ObjectAssetIndex : IObjectAssetIndex, IDisposable
{
    private const double WarmCacheLoadMilliseconds = 450d;
    private const double NativePathCheckMilliseconds = 100d;
    private const double IngestionMilliseconds = 1000d;
    private const double RebuiltCacheSaveMilliseconds = 1200d;

    private readonly ILogger<ObjectAssetIndex> _logger;
    private readonly IObjectAssetCacheService _cacheService;
    private readonly ISceneLocationService _locations;
    private readonly IObjectAssetCacheInvalidationService _cacheInvalidationService;
    private readonly ObjectAssetCacheWriter _cacheWriter;
    private readonly ObjectAssetStateIngestor _stateIngestor;
    private readonly Lock _stateLock = new();
    private readonly BackgroundLoad<CatalogAssetState> _load;
    private readonly ObjectAssetObserver? _observer;
    private readonly CancellationTokenSource? _observationCancellation;
    private readonly CancellationToken _observationToken;
    private readonly ObjectAssetStaticDiscovery _staticDiscovery;
    private readonly bool _runtimeCaptureEnabled;

    private int _disposeRequested;
    private double _startupMilliseconds = WarmCacheLoadMilliseconds + NativePathCheckMilliseconds + IngestionMilliseconds
        + RebuiltCacheSaveMilliseconds + ObjectAssetStaticDiscovery.EstimateMilliseconds(ObjectAssetCacheSectionSet.AllStatic);

    public ObjectAssetIndex(
        ILogger<ObjectAssetIndex> logger,
        ILoggerFactory loggerFactory,
        IObjectAssetCacheService cacheService,
        IObjectAssetCacheInvalidationService cacheInvalidationService,
        ObjectAssetStateIngestor stateIngestor,
        IIntonerConfigurationService configurationService,
        ObjectAssetStaticDiscovery staticDiscovery,
        IGameInteropProvider gameInteropProvider,
        ISigScanner sigScanner,
        ISceneLocationService locations)
    {
        _logger = logger;
        _locations = locations;
        _cacheService = cacheService;
        _cacheInvalidationService = cacheInvalidationService;
        _stateIngestor = stateIngestor;
        _staticDiscovery = staticDiscovery;
        _runtimeCaptureEnabled = configurationService.Current.AssetCapture.EnableRuntimeCapture;
        _load = new BackgroundLoad<CatalogAssetState>(
            logger,
            BuildInitialState,
            new BackgroundLoadMessages(
                "loading object assets",
                "object assets ready",
                "object asset load failed",
                "failed to load object assets"));
        _cacheWriter = new ObjectAssetCacheWriter(
            loggerFactory.CreateLogger<ObjectAssetCacheWriter>(),
            cacheService,
            _stateLock,
            _load.TryGet);
        try
        {
            if (_runtimeCaptureEnabled)
            {
                _observationCancellation = new CancellationTokenSource();
                _observationToken = _observationCancellation.Token;
                _observer = new ObjectAssetObserver(
                    loggerFactory.CreateLogger<ObjectAssetObserver>(),
                    gameInteropProvider,
                    sigScanner,
                    locations,
                    HandleObservationBatch);
            }

            _logger.LogInformation(
                "object asset runtime capture is {State}",
                _runtimeCaptureEnabled ? "enabled" : "disabled");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public LoadStatus Status
        => _load.Status with { EstimatedMilliseconds = Volatile.Read(ref _startupMilliseconds) };

    public event System.Action? AssetsChanged;

    public void EnsureLoaded()
        => _load.EnsureLoaded();

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposeRequested, 1) != 0)
        {
            return;
        }

        _observationCancellation?.Cancel();
        try
        {
            _observer?.Dispose();
        }
        finally
        {
            try
            {
                _cacheWriter.Dispose();
            }
            finally
            {
                try
                {
                    _load.Dispose();
                }
                finally
                {
                    _observationCancellation?.Dispose();
                }
            }
        }
    }

    public ObjectAssetCatalogSnapshot GetCatalogSnapshot(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        CatalogAssetState state = _load.Get(cancellationToken);

        lock (_stateLock)
        {
            return state.GetCatalogSnapshot(cancellationToken);
        }
    }

    private CatalogAssetState BuildInitialState(LoadProgress progress)
    {
        CancellationToken cancellationToken = progress.CancellationToken;
        long startedAt = Stopwatch.GetTimestamp();
        ObjectAssetCacheSectionSet requestedSections = _runtimeCaptureEnabled
            ? ObjectAssetCacheSectionSet.All
            : ObjectAssetCacheSectionSet.AllStatic;
        ObjectAssetCacheLoadRequest cacheRequest = _cacheInvalidationService.CreateLoadRequest(requestedSections);
        CatalogAssetState state = new(_stateLock)
        {
            Language = cacheRequest.Language,
        };
        string currentGameVersion = cacheRequest.GameVersion ?? string.Empty;
        string currentSqpackIndexFingerprint = cacheRequest.SqpackIndexFingerprint ?? string.Empty;
        ObjectAssetCacheSnapshot cached = _cacheService.Load(cacheRequest);
        state.CacheSectionHashes = cached.SectionHashes;
        TimeSpan cacheLoadTime = Stopwatch.GetElapsedTime(startedAt);
        cancellationToken.ThrowIfCancellationRequested();

        ObjectAssetCacheSectionSet loadedStaticSections = cached.Sections & ObjectAssetCacheSectionSet.AllStatic;
        ObjectAssetStaticDiscovery.PreparedDiscovery discovery = _staticDiscovery.Prepare(cached, cancellationToken);
        double cacheMilliseconds = cached.Sections == ObjectAssetCacheSectionSet.None ? 100d : WarmCacheLoadMilliseconds;

        if (cached.AwaitingNativePaths != ObjectAssetCacheSectionSet.None)
        {
            cacheMilliseconds += NativePathCheckMilliseconds;
        }

        double discoveryMilliseconds = discovery.EstimatedMilliseconds;
        double saveMilliseconds = discoveryMilliseconds > 0d ? RebuiltCacheSaveMilliseconds : 20d;
        double startupMilliseconds = cacheMilliseconds + discoveryMilliseconds + IngestionMilliseconds + saveMilliseconds;

        Volatile.Write(ref _startupMilliseconds, startupMilliseconds);
        LoadProgressPlan progressPlan = progress.CreatePlan(startupMilliseconds);
        progressPlan.Next(cacheMilliseconds).Report(1d);
        LoadProgress discoveryProgress = discoveryMilliseconds > 0d
            ? progressPlan.Next(discoveryMilliseconds)
            : LoadProgress.Unreported(cancellationToken);
        LoadProgress ingestionProgress = progressPlan.Next(IngestionMilliseconds);
        LoadProgress saveProgress = progressPlan.Next(saveMilliseconds);
        StaticAssetDiscoverySnapshot staticDiscoverySnapshot = _staticDiscovery.Discover(currentGameVersion, discovery, discoveryProgress);
        TimeSpan discoveryTime = Stopwatch.GetElapsedTime(startedAt) - cacheLoadTime;
        ObjectAssetCacheSectionSet ingestionDirtySections = _stateIngestor.ApplyStaticDiscovery(
            state, staticDiscoverySnapshot, ingestionProgress,
            _runtimeCaptureEnabled && cached.Sections.HasAny(ObjectAssetCacheSectionSet.RuntimeOverlay) ? cached : null);
        TimeSpan ingestionTime = Stopwatch.GetElapsedTime(startedAt) - cacheLoadTime - discoveryTime;
        state.SqpackIndexFingerprint = currentSqpackIndexFingerprint;
        ObjectAssetCacheSectionSet recoveredSections = cached.AwaitingNativePaths & ~state.AwaitingNativePaths;
        ObjectAssetCacheSectionSet rebuiltStaticSections = staticDiscoverySnapshot.CacheableSections & (~loadedStaticSections | recoveredSections);
        ObjectAssetCacheSectionSet startupDirtySections = rebuiltStaticSections | ingestionDirtySections;
        state.DirtyCacheSections = startupDirtySections;
        state.CacheRevision = startupDirtySections == ObjectAssetCacheSectionSet.None ? 0 : 1;

        if (startupDirtySections != ObjectAssetCacheSectionSet.None)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _cacheWriter.SaveImmediately(
                state,
                loadedStaticSections != ObjectAssetCacheSectionSet.AllStatic
                    ? "saved object asset cache after rebuilding static discovery"
                    : "saved object asset cache after updating asset metadata");
        }

        saveProgress.Report(1d);

        _logger.LogInformation(
            "loaded object asset state with {KnownPathCount} known paths, {BgModelCount} observed bg models, and {VfxCount} standalone vfx assets in {ElapsedMilliseconds:F0} ms (cache {CacheMilliseconds:F0} ms, discovery {DiscoveryMilliseconds:F0} ms, ingestion {IngestionMilliseconds:F0} ms)",
            state.KnowledgeBase.Count,
            state.BgModels.Count,
            state.VfxAssets.Values.Count(static asset => asset.Report?.IsSupportedStandalone == true),
            Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds,
            cacheLoadTime.TotalMilliseconds,
            discoveryTime.TotalMilliseconds,
            ingestionTime.TotalMilliseconds);

        return state;
    }

    private void HandleObservationBatch(IReadOnlyList<ObjectAssetObservation> observations)
    {
        if (observations.Count == 0 || Volatile.Read(ref _disposeRequested) != 0)
        {
            return;
        }

        CatalogAssetState state;
        try
        {
            state = _load.Get(_observationToken);
        }
        catch (ObjectDisposedException) when (Volatile.Read(ref _disposeRequested) != 0)
        {
            return;
        }

        Dictionary<uint, ObjectTerritoryMetadata>? territories = null;
        long cacheRevision = state.CacheRevision;
        long bgVersion = state.BgObjectSectionVersion;
        long vfxVersion = state.StandaloneVfxSectionVersion;
        bool observedChange = false;

        foreach (ObjectAssetObservation observation in observations)
        {
            _observationToken.ThrowIfCancellationRequested();
            ObjectTerritoryMetadata territory = ObjectTerritoryMetadata.Empty;
            uint id = observation.TerritoryId;
            if (id != 0 && !(territories ??= []).TryGetValue(id, out territory))
            {
                try
                {
                    territory = _locations.GetTerritoryMetadata(id);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "failed to read asset observation territory {TerritoryId}", id);
                    territory = ObjectTerritoryMetadata.FromId(id);
                }

                territories.Add(id, territory);
            }

            try
            {
                observedChange |= _stateIngestor.ApplyObservation(state, observation, territory, _observationToken) != ObservationApplyResult.None;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !_observationToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "failed to observe object asset {Path}", observation.Path);
            }
        }

        if (Volatile.Read(ref _disposeRequested) != 0)
        {
            return;
        }

        if (observedChange || state.CacheRevision != cacheRevision)
        {
            _cacheWriter.Schedule();
        }

        if (state.BgObjectSectionVersion != bgVersion || state.StandaloneVfxSectionVersion != vfxVersion)
        {
            RaiseAssetsChanged();
        }
    }

    private void RaiseAssetsChanged()
    {
        try
        {
            AssetsChanged?.Invoke();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "object asset change handler failed");
        }
    }
}
