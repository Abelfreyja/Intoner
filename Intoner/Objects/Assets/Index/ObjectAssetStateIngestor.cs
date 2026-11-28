using Intoner.Objects.Assets.Cache;
using Intoner.Objects.Resources;
using Intoner.Objects.Utils;
using Intoner.Services.Loading;
using Microsoft.Extensions.Logging;

namespace Intoner.Objects.Assets;

internal sealed class ObjectAssetStateIngestor(
    ILogger<ObjectAssetStateIngestor> logger,
    IObjectAssetFiles gameData,
    IObjectAssetSharedGroupCache sharedGroupCache)
{
    private readonly ILogger<ObjectAssetStateIngestor> _logger = logger;
    private readonly IObjectAssetSharedGroupCache _sharedGroupCache = sharedGroupCache;
    private readonly ObjectAssetStandaloneVfxCatalog _runtimeVfx = new(gameData);
    private readonly TmbVfxReferenceReader _timelineReader = new(gameData);

    public static ObjectAssetCacheSectionSet LoadCachedRuntimeState(
        CatalogAssetState state, ObjectAssetCacheSnapshot snapshot, ObjectAssetStandaloneVfxCatalog vfx, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (ObjectAssetCacheBgModel bgModel in snapshot.BgModels)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (ObservedBgModelState.FromCache(bgModel) is { } asset)
            {
                state.BgModels[asset.Path] = asset;
            }
        }

        foreach (ObjectAssetCacheTimelineReferencedVfxEntry timelineReferencedVfx in snapshot.TimelineReferencedVfxEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _ = vfx.MergeTimelineReference(
                state,
                timelineReferencedVfx.Path,
                new VfxTimelineReferenceInfo(timelineReferencedVfx.Evidence, timelineReferencedVfx.Context),
                AssetPathSource.Persisted,
                cancellationToken);
        }

        bool refreshedAnalysis = false;
        foreach (ObjectAssetCacheRuntimeVfx vfxAsset in snapshot.RuntimeVfxAssets)
        {
            refreshedAnalysis |= vfx.RestoreCachedAsset(state, vfxAsset, cancellationToken);
        }

        return refreshedAnalysis ? ObjectAssetCacheSectionSet.RuntimeVfx : ObjectAssetCacheSectionSet.None;
    }

    public ObjectAssetCacheSectionSet ApplyStaticDiscovery(
        CatalogAssetState state,
        StaticAssetDiscoverySnapshot snapshot,
        LoadProgress progress,
        ObjectAssetCacheSnapshot? runtimeCache = null)
    {
        var definitions = ObjectAssetStandaloneVfxCatalog.IndexStaticPaths(
            snapshot.StaticResolvedVfxPaths, progress.CancellationToken);
        foreach (RuntimeVfxAssetState asset in state.VfxAssets.Values)
        {
            asset.StaticDefinition = null;
        }

        ObjectAssetStandaloneVfxCatalog vfx = new(gameData, definitions, snapshot.UnreadableVfxPaths);
        CancellationToken cancellationToken = progress.CancellationToken;
        ObjectAssetCacheSectionSet refreshed = ObjectAssetCacheSectionSet.None;
        if (runtimeCache is not null)
        {
            refreshed = LoadCachedRuntimeState(state, runtimeCache, vfx, cancellationToken);
            state.DirtyCacheSections = ObjectAssetCacheSectionSet.None;
            state.CacheRevision = 0;
            progress = progress.Slice(0.04d, 1d);
        }

        state.GameVersion = snapshot.GameVersion;
        state.StaticVfxCacheable = snapshot.CacheableSections.HasAny(ObjectAssetCacheSectionSet.StaticResolvedVfx);
        state.AwaitingNativePaths = snapshot.AwaitingNativePaths;
        state.StaticCollisionPaths.Clear();
        state.StaticTimelineReferencedVfx.Clear();
        bool hadGameDataBgObjects = state.GameDataBgObjects.Count > 0;
        state.GameDataBgObjects.Clear();
        state.GameDataBgObjects.EnsureCapacity(snapshot.StaticGameDataBgObjects.Count);
        state.VfxAssets.EnsureCapacity(definitions.Count);
        int analyzedVfxCount = 0;
        int promotedStandaloneVfxCount = 0;
        int completedAssetCount = 0;
        int totalAssetCount = snapshot.StaticCollisionPaths.Count
            + snapshot.StaticGameDataBgObjects.Count
            + definitions.Count;

        progress.ReportItems(completedAssetCount, totalAssetCount);

        foreach (string collisionPath in snapshot.StaticCollisionPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _ = state.StaticCollisionPaths.Add(collisionPath);
            _ = ObserveResource(state, vfx, collisionPath, AssetPathSource.SqpackCollision, ObjectTerritoryMetadata.Empty, cancellationToken);
            progress.ReportItems(++completedAssetCount, totalAssetCount);
        }

        foreach (BgObjectAsset gameDataBgObjectAsset in snapshot.StaticGameDataBgObjects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            state.GameDataBgObjects[gameDataBgObjectAsset.ModelPath] = gameDataBgObjectAsset;
            progress.ReportItems(++completedAssetCount, totalAssetCount);
        }

        if (hadGameDataBgObjects || snapshot.StaticGameDataBgObjects.Count > 0)
        {
            state.InvalidateBgObjects();
            state.MarkCacheSectionsDirty(ObjectAssetCacheSectionSet.StaticBgObjects);
        }

        foreach (var indexed in definitions.Values)
        {
            ObservationApplyResult result = vfx.ApplyStaticPath(state, indexed, cancellationToken);

            if (indexed.Definition.Analysis is not null)
            {
                analyzedVfxCount++;
            }

            if (result == ObservationApplyResult.ProjectionChanged)
            {
                promotedStandaloneVfxCount++;
            }

            progress.ReportItems(++completedAssetCount, totalAssetCount);
        }

        _logger.LogInformation(
            "applied static asset discovery with {SeededCollisionPathCount} collision seed paths, {ResolvedVfxCount} resolved vfx paths, {AnalyzedVfxCount} analyzed vfx paths, and {PromotedStandaloneVfxCount} promoted standalone vfx assets",
            snapshot.StaticCollisionPaths.Count,
            definitions.Count,
            analyzedVfxCount,
            promotedStandaloneVfxCount);

        return refreshed | (state.DirtyCacheSections & (ObjectAssetCacheSectionSet.RuntimeOverlay | ObjectAssetCacheSectionSet.StaticResolvedVfx));
    }

    public ObservationApplyResult ApplyObservation(CatalogAssetState state, ObjectAssetObservation observation,
        in ObjectTerritoryMetadata territory, CancellationToken cancellationToken)
        => observation.Kind switch
        {
            ObjectAssetObservationKind.ResourceLoad => ObserveResource(state, _runtimeVfx, observation.Path, AssetPathSource.RuntimeObserved, territory, cancellationToken),
            ObjectAssetObservationKind.StaticVfxCreate => _runtimeVfx.ObservePath(state, observation.Path, RuntimeVfxEvidence.StaticCreate, cancellationToken),
            ObjectAssetObservationKind.ActorVfxCreate => _runtimeVfx.ObservePath(state, observation.Path, RuntimeVfxEvidence.ActorCreate, cancellationToken),
            _ => ObservationApplyResult.None,
        };

    private ObservationApplyResult ObserveResource(CatalogAssetState state, ObjectAssetStandaloneVfxCatalog vfx, string gamePath, AssetPathSource source,
        in ObjectTerritoryMetadata territory, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectResolvedPath path = ObjectResolvedPath.FromGamePath(gamePath);
        bool observed = source == AssetPathSource.RuntimeObserved;
        switch (ObjectAssetPathRules.ClassifyKnownAssetPathNormalized(path.Path))
        {
            case AssetPathKind.SharedGroup:
                return ObserveSharedGroup(state, vfx, path, source, territory, cancellationToken);
            case AssetPathKind.Timeline:
                return ObserveTimeline(state, vfx, path, source, cancellationToken);
            case AssetPathKind.Model:
                lock (state.SyncRoot)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return ObjectAssetBgModelCatalog.ObservePath(state, path.Path,
                        observed ? ObjectAssetCaptureSources.ObservedResource : ObjectAssetCaptureSources.SqpackCollision, territory);
                }
            case AssetPathKind.Vfx when observed:
                return vfx.ObservePath(state, path.Path, RuntimeVfxEvidence.ResourceLoad, cancellationToken);
            case AssetPathKind.Vfx:
            case AssetPathKind.Eid when !observed:
                _ = state.KnowledgeBase.AddPath(path, source, AssetPathContract.SqpackNamedLeak, [ObjectAssetCaptureSources.SqpackCollision]);
                break;
        }

        return ObservationApplyResult.None;
    }

    private ObservationApplyResult ObserveSharedGroup(CatalogAssetState state, ObjectAssetStandaloneVfxCatalog vfx, ObjectResolvedPath groupPath, AssetPathSource origin,
        in ObjectTerritoryMetadata territoryMetadata, CancellationToken cancellationToken)
    {
        SharedGroupAssetInfo? group = _sharedGroupCache.GetOrAnalyze(groupPath.Path, cancellationToken);
        var analyses = group is { Exists: true } ? vfx.ReadEffectAnalyses(state, group.AutoplayVfxPaths, cancellationToken) : null;
        using var scope = state.SyncRoot.EnterScope();
        cancellationToken.ThrowIfCancellationRequested();
        bool runtimeObserved = origin == AssetPathSource.RuntimeObserved;
        string source = runtimeObserved ? ObjectAssetCaptureSources.ObservedSharedGroup : ObjectAssetCaptureSources.SqpackSharedGroup;
        _ = state.KnowledgeBase.AddPath(groupPath, origin,
            runtimeObserved ? AssetPathContract.RuntimeObservation : AssetPathContract.SqpackNamedLeak,
            runtimeObserved ? [source] : [source, ObjectAssetCaptureSources.SqpackCollision]);

        if (group is not { Exists: true })
        {
            return ObservationApplyResult.None;
        }

        ObservationApplyResult result = ObservationApplyResult.None;
        foreach (string modelPath in group.BgObjectModelPaths)
        {
            result = result.Combine(ObjectAssetBgModelCatalog.ObservePath(state, modelPath, source, territoryMetadata));
        }

        foreach (string vfxPath in group.AutoplayVfxPaths)
        {
            ObjectResolvedPath path = ObjectResolvedPath.FromGamePath(vfxPath);
            VfxObservation effect = new(RuntimeVfxEvidence.LayoutAutoplay, runtimeObserved, analyses?.GetValueOrDefault(path.Path));
            result = result.Combine(vfx.ApplyEffect(state, path, effect, cancellationToken));
        }

        foreach (string vfxPath in group.ReferencedVfxPaths)
        {
            result = result.Combine(vfx.ObserveSharedGroupReference(state, vfxPath, cancellationToken));
        }

        return result;
    }

    private ObservationApplyResult ObserveTimeline(CatalogAssetState state, ObjectAssetStandaloneVfxCatalog vfx, ObjectResolvedPath timelinePath, AssetPathSource source,
        CancellationToken cancellationToken)
    {
        AssetPathSource processed = state.ProcessedTimelinePaths.GetValueOrDefault(timelinePath.Path);
        if ((processed & source) == source)
        {
            return ObservationApplyResult.None;
        }

        TmbVfxReferenceCollection collection = state.TimelineReferences.Get(_timelineReader, timelinePath.Path, cancellationToken);
        var analyses = vfx.ReadEffectAnalyses(state, collection.References.Select(static r => r.Path), cancellationToken, trackedOnly: true);
        using var scope = state.SyncRoot.EnterScope();
        cancellationToken.ThrowIfCancellationRequested();
        bool observed = source == AssetPathSource.RuntimeObserved;
        _ = state.KnowledgeBase.AddPath(timelinePath, source, observed ? AssetPathContract.RuntimeObservation : AssetPathContract.SqpackNamedLeak,
            observed ? ["timeline"] : [ObjectAssetCaptureSources.SqpackCollision, "timeline"]);
        ObservationApplyResult result = ObservationApplyResult.None;
        foreach (TmbVfxReference reference in collection.References)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ObjectResolvedPath path = ObjectResolvedPath.FromGamePath(reference.Path);
            result = result.Combine(vfx.ApplyTimelineReference(state, path,
                new(reference.Evidence, reference.ContextFlags), source, analyses?.GetValueOrDefault(path.Path), cancellationToken));
        }

        if (collection.IsComplete)
        {
            state.ProcessedTimelinePaths[timelinePath.Path] = processed | source;
        }

        return result;
    }
}
