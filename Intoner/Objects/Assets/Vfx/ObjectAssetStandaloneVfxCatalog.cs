using Intoner.Objects.Assets.Cache;
using Intoner.Objects.Resources;

namespace Intoner.Objects.Assets;

internal sealed class ObjectAssetStandaloneVfxCatalog(IObjectAssetFiles gameData)
{
    private static readonly string[] ActorCreateTerms = ["actor create"];
    private static readonly string[] StaticCreateTerms = ["observed static"];
    private static readonly string[] SharedGroupAutoplayTerms = ["shared group autoplay", "shared group vfx", "shared group"];

    private readonly IObjectAssetFiles _gameData = gameData;

    private readonly IReadOnlyDictionary<string, IndexedPath>? _pendingDefinitions;
    private readonly HashSet<string>? _unreadablePaths;

    public ObjectAssetStandaloneVfxCatalog(IObjectAssetFiles files, IReadOnlyDictionary<string, IndexedPath> definitions,
        IReadOnlySet<string>? unreadablePaths) : this(files)
    {
        _pendingDefinitions = definitions;
        _unreadablePaths = unreadablePaths is null ? new(StringComparer.OrdinalIgnoreCase) : new(unreadablePaths, StringComparer.OrdinalIgnoreCase);
    }

    public static RuntimeVfxAsset[] BuildSnapshot(CatalogAssetState state, CancellationToken cancellationToken = default)
    {
        int count = 0;
        foreach (RuntimeVfxAssetState asset in state.VfxAssets.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (asset.Report?.IsSupportedStandalone == true)
            {
                ++count;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        RuntimeVfxAsset[] snapshot = new RuntimeVfxAsset[count];
        int index = 0;
        foreach (RuntimeVfxAssetState asset in state.VfxAssets.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (asset.Report is not { IsSupportedStandalone: true } report)
            {
                continue;
            }

            snapshot[index++] = new RuntimeVfxAsset(
                asset.Path,
                report.SearchTerms,
                report.Analysis.LoopFacts) { ActionNames = report.ActionNames };
        }

        return snapshot;
    }

    public VfxStandaloneReport? BuildReport(
        CatalogAssetState state,
        RuntimeVfxAssetState asset,
        VfxObservation observation = default,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string normalizedPath = asset.Path;
        _ = state.KnowledgeBase.TryGetPath(asset.ResolvedPath, out KnownAssetPath? knownPath);
        ResolvedVfxPath? resolvedPath = asset.StaticDefinition;
        VfxAnalysis? analysis = observation.Analysis ?? GetKnownAnalysis(asset, normalizedPath);

        if (analysis is null)
        {
            return null;
        }

        AssetPathContract pathContracts = knownPath?.Contracts ?? AssetPathContract.None;
        KnownVfxFamily familyHint = resolvedPath?.Family ?? knownPath?.VfxFamily ?? KnownVfxFamily.None;

        if (resolvedPath is null && familyHint == KnownVfxFamily.None)
        {
            familyHint = VfxPathClassifier.GetFamily(normalizedPath);
        }

        pathContracts |= asset.Report?.PathContracts ?? AssetPathContract.None;

        if (familyHint == KnownVfxFamily.None)
        {
            familyHint = asset.Report?.FamilyHint ?? KnownVfxFamily.None;
        }

        VfxTimelineReferenceInfo timelineReference = GetTimelineReferenceInfo(state, normalizedPath, out bool hasRuntimeTimelineReference);
        RuntimeVfxEvidence sourceEvidence = (asset.StaticObservedEvidence | asset.RuntimeEvidence | observation.Evidence
            | (resolvedPath?.Evidence ?? RuntimeVfxEvidence.None)).WithoutAnalysisFlags() | timelineReference.NormalizedEvidence;

        VfxStandalonePolicyResult policyResult = VfxStandalonePolicy.Evaluate(
            analysis,
            familyHint,
            sourceEvidence,
            pathContracts);
        RuntimeVfxEvidence combinedEvidence = sourceEvidence | policyResult.AnalysisEvidence;
        IReadOnlyList<string> searchTerms = VfxCatalogSearchTerms.Build(
            familyHint, analysis.LoopFacts, knownPath?.SearchTerms ?? []);

        cancellationToken.ThrowIfCancellationRequested();
        return new VfxStandaloneReport(
            normalizedPath,
            familyHint,
            pathContracts,
            sourceEvidence,
            combinedEvidence,
            timelineReference,
            analysis,
            searchTerms,
            policyResult.SupportClass,
            observation.SeenFromRuntime || asset.SeenFromRuntime || hasRuntimeTimelineReference)
        { ActionNames = resolvedPath?.ActionNames ?? [] };
    }

    private VfxAnalysis? GetKnownAnalysis(RuntimeVfxAssetState? asset, string path)
        => asset?.StaticDefinition?.Analysis ?? asset?.Analysis
            ?? (_pendingDefinitions is not null && _pendingDefinitions.TryGetValue(path, out IndexedPath indexed) ? indexed.Definition.Analysis : null);

    public Dictionary<string, VfxAnalysis>? ReadEffectAnalyses(CatalogAssetState state, IEnumerable<string> effects,
        CancellationToken cancellationToken, bool trackedOnly = false)
    {
        Dictionary<string, VfxAnalysis>? analyses = null;
        foreach (string effect in effects)
        {
            ObjectResolvedPath path = ObjectResolvedPath.FromGamePath(effect);
            if ((!trackedOnly || state.VfxAssets.ContainsKey(path.Path))
                && ReadMissingAnalysis(state, path, cancellationToken) is { } analysis)
            {
                (analyses ??= new(StringComparer.OrdinalIgnoreCase))[path.Path] = analysis;
            }
        }

        return analyses;
    }

    private VfxAnalysis? ReadMissingAnalysis(CatalogAssetState state, ObjectResolvedPath path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (path.Kind != ObjectResolvedPathKind.GamePath || !GameAssetPathRules.IsFileKind(path.Path, GameAssetFileKind.Avfx)
            || GetKnownAnalysis(state.VfxAssets.GetValueOrDefault(path.Path), path.Path) is not null
            || _unreadablePaths?.Contains(path.Path) == true)
        {
            return null;
        }

        if (VfxAssetAnalyzer.TryAnalyzeAvfx(_gameData, path, out VfxAnalysis analysis, cancellationToken))
        {
            return analysis;
        }

        _unreadablePaths?.Add(path.Path);
        return null;
    }

    internal readonly struct IndexedPath
    {
        public ObjectResolvedPath ResolvedPath { get; }
        public ResolvedVfxPath Definition { get; }

        private IndexedPath(ObjectResolvedPath path, ResolvedVfxPath asset)
        {
            ResolvedPath = path;
            Definition = string.Equals(asset.Path, path.Path, StringComparison.Ordinal) ? asset : asset with { Path = path.Path };
        }

        public static IndexedPath? Create(ResolvedVfxPath asset)
            => TryNormalizeAvfxPath(asset.Path, out ObjectResolvedPath path) ? new IndexedPath(path, asset) : null;
    }

    public static Dictionary<string, IndexedPath> IndexStaticPaths(
        IReadOnlyCollection<ResolvedVfxPath> definitions, CancellationToken cancellationToken)
    {
        Dictionary<string, IndexedPath> indexed = new(definitions.Count, StringComparer.OrdinalIgnoreCase);
        foreach (ResolvedVfxPath definition in definitions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IndexedPath.Create(definition) is { } entry)
            {
                indexed[entry.Definition.Path] = entry;
            }
        }

        return indexed;
    }

    public ObservationApplyResult ApplyStaticPath(CatalogAssetState state, IndexedPath indexed, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectResolvedPath path = indexed.ResolvedPath;
        ResolvedVfxPath asset = indexed.Definition;
        VfxTimelineReferenceInfo timeline = new(asset.Evidence, asset.TimelineContext);
        _ = state.KnowledgeBase.AddPath(path, asset.Sources, asset.Contracts, asset.SearchTerms, asset.Family);

        ObservationApplyResult reference = RecordTimelineReference(state, path.Path, timeline, runtimeObserved: false);
        VfxObservation effect = new(RuntimeVfxEvidence.None, Analysis: asset.Analysis ?? ReadMissingAnalysis(state, path, cancellationToken));
        return reference.Combine(Promote(state, path, effect, cancellationToken, asset).Change);
    }

    public ObservationApplyResult ObservePath(CatalogAssetState state, string path, RuntimeVfxEvidence evidence,
        CancellationToken cancellationToken = default, bool runtimeObserved = true)
    {
        ObjectResolvedPath resolved = ObjectResolvedPath.FromGamePath(path);
        VfxAnalysis? analysis = ReadMissingAnalysis(state, resolved, cancellationToken);
        lock (state.SyncRoot)
        {
            return ApplyEffect(state, resolved, new(evidence, runtimeObserved, analysis), cancellationToken);
        }
    }

    public ObservationApplyResult ApplyEffect(CatalogAssetState state, ObjectResolvedPath resolvedPath, VfxObservation observation,
        CancellationToken cancellationToken)
    {
        RuntimeVfxEvidence evidence = observation.Evidence;
        cancellationToken.ThrowIfCancellationRequested();

        if (resolvedPath.Kind != ObjectResolvedPathKind.GamePath || !GameAssetPathRules.IsFileKind(resolvedPath.Path, GameAssetFileKind.Avfx))
        {
            return ObservationApplyResult.None;
        }

        if (evidence == RuntimeVfxEvidence.LayoutAutoplay)
        {
            _ = state.KnowledgeBase.AddPath(resolvedPath, AssetPathSource.SharedGroup, AssetPathContract.ParsedFileReference, SharedGroupAutoplayTerms);
        }
        else
        {
            string[]? terms = evidence switch
            {
                RuntimeVfxEvidence.ResourceLoad => null,
                RuntimeVfxEvidence.ActorCreate  => ActorCreateTerms,
                RuntimeVfxEvidence.StaticCreate => StaticCreateTerms,
                _ => throw new ArgumentOutOfRangeException(nameof(observation), evidence, "unsupported VFX observation evidence"),
            };
            _ = state.KnowledgeBase.AddPath(resolvedPath, AssetPathSource.RuntimeObserved, AssetPathContract.RuntimeObservation, terms);
        }

        return Promote(state, resolvedPath, observation, cancellationToken).Change;
    }

    public ObservationApplyResult MergeTimelineReference(
        CatalogAssetState state,
        string path,
        VfxTimelineReferenceInfo referenceInfo,
        AssetPathSource source,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryNormalizeAvfxPath(path, out ObjectResolvedPath resolvedPath))
        {
            return ObservationApplyResult.None;
        }

        VfxAnalysis? analysis = state.VfxAssets.ContainsKey(resolvedPath.Path) ? ReadMissingAnalysis(state, resolvedPath, cancellationToken) : null;
        return ApplyTimelineReference(state, resolvedPath, referenceInfo, source, analysis, cancellationToken);
    }

    public ObservationApplyResult ApplyTimelineReference(CatalogAssetState state, ObjectResolvedPath resolvedPath, VfxTimelineReferenceInfo referenceInfo,
        AssetPathSource source, VfxAnalysis? analysis, CancellationToken cancellationToken)
    {
        if (!GameAssetPathRules.IsFileKind(resolvedPath.Path, GameAssetFileKind.Avfx))
        {
            return ObservationApplyResult.None;
        }

        bool runtimeObserved = source is AssetPathSource.Persisted or AssetPathSource.RuntimeObserved;
        AssetPathContract contract = source == AssetPathSource.Persisted ? AssetPathContract.PersistedCache : AssetPathContract.ParsedFileReference;
        _ = state.KnowledgeBase.AddPath(resolvedPath, source, contract,
            source == AssetPathSource.SqpackCollision ? [ObjectAssetCaptureSources.SqpackCollision] : null);

        ObservationApplyResult result = RecordTimelineReference(state, resolvedPath.Path, referenceInfo, runtimeObserved);
        return state.VfxAssets.TryGetValue(resolvedPath.Path, out RuntimeVfxAssetState? tracked)
            ? result.Combine(UpdateAsset(state, tracked, new(RuntimeVfxEvidence.None, Analysis: analysis), cancellationToken))
            : result;
    }

    public ObservationApplyResult ObserveSharedGroupReference(CatalogAssetState state, string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryNormalizeAvfxPath(path, out ObjectResolvedPath resolvedPath)
         || !state.KnowledgeBase.AddPath(resolvedPath, AssetPathSource.SharedGroup, AssetPathContract.ParsedFileReference,
                ["shared group vfx", "shared group"]))
        {
            return ObservationApplyResult.None;
        }

        return state.VfxAssets.TryGetValue(resolvedPath.Path, out RuntimeVfxAssetState? asset) && asset.Analysis is { } analysis
            ? ObservationApplyResult.MetadataChanged.Combine(UpdateAsset(state, asset, new(RuntimeVfxEvidence.None, Analysis: analysis), cancellationToken))
            : ObservationApplyResult.MetadataChanged;
    }

    public bool RestoreCachedAsset(CatalogAssetState state, ObjectAssetCacheRuntimeVfx cached, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryNormalizeAvfxPath(cached.Path, out ObjectResolvedPath path))
        {
            return false;
        }

        _ = state.KnowledgeBase.AddPath(path, AssetPathSource.Persisted, AssetPathContract.PersistedCache, null);
        RuntimeVfxEvidence evidence = cached.Evidence & (RuntimeVfxEvidence.ResourceLoad | RuntimeVfxEvidence.StaticCreate
            | RuntimeVfxEvidence.ActorCreate | RuntimeVfxEvidence.LayoutAutoplay);
        RuntimeVfxAssetState asset = Promote(state, path, new(evidence, true, cached.Analysis ?? ReadMissingAnalysis(state, path, cancellationToken)), cancellationToken).Asset;
        return cached.Analysis is null && asset.Analysis is not null;
    }

    private (RuntimeVfxAssetState Asset, ObservationApplyResult Change) Promote(CatalogAssetState state, ObjectResolvedPath path,
        VfxObservation observation, CancellationToken cancellationToken, ResolvedVfxPath? definition = null)
    {
        bool tracked = state.VfxAssets.TryGetValue(path.Path, out RuntimeVfxAssetState? asset);
        asset ??= new(path);
        asset.StaticDefinition = definition ?? asset.StaticDefinition;
        ObservationApplyResult change = UpdateAsset(state, asset, observation, cancellationToken);

        if (!tracked)
        {
            state.VfxAssets.Add(path.Path, asset);
            change = ObservationApplyResult.MetadataChanged.Combine(change);
        }

        return (asset, change);
    }

    private ObservationApplyResult UpdateAsset(CatalogAssetState state, RuntimeVfxAssetState asset, VfxObservation observation,
        CancellationToken cancellationToken)
    {
        RuntimeVfxEvidence previousEvidence = asset.Evidence;
        RuntimeVfxEvidence previousRuntimeEvidence = asset.RuntimeEvidence;
        bool previousSeenFromRuntime = asset.SeenFromRuntime;
        VfxAnalysis? previousAnalysis = asset.Analysis;
        VfxStandaloneReport? previousReport = asset.Report;
        VfxStandaloneReport? report = BuildReport(state, asset, observation, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        RuntimeVfxEvidence evidence = observation.Evidence.WithoutAnalysisFlags();

        if (observation.SeenFromRuntime)
        {
            asset.RuntimeEvidence |= evidence;
        }
        else
        {
            asset.StaticObservedEvidence |= evidence;
        }

        asset.SeenFromRuntime |= report?.SeenFromRuntime
            ?? (observation.SeenFromRuntime || state.RuntimeTimelineReferencedVfx.ContainsKey(asset.Path));
        asset.Analysis = report?.Analysis ?? asset.Analysis;
        asset.Report = report;

        bool analysisChanged = !Equals(asset.Analysis, previousAnalysis);
        bool runtimeChanged = asset.SeenFromRuntime
            && (!previousSeenFromRuntime || asset.RuntimeEvidence != previousRuntimeEvidence || analysisChanged);
        ObjectAssetCacheSectionSet dirtySections = runtimeChanged ? ObjectAssetCacheSectionSet.RuntimeVfx : ObjectAssetCacheSectionSet.None;

        if (asset.StaticDefinition is { Analysis: null } definition && asset.Analysis is { } recoveredAnalysis)
        {
            asset.StaticDefinition = definition with { Analysis = recoveredAnalysis };

            if (state.StaticVfxCacheable)
            {
                dirtySections |= ObjectAssetCacheSectionSet.StaticResolvedVfx;
            }
        }

        state.MarkCacheSectionsDirty(dirtySections);

        if (asset.Evidence == previousEvidence
         && !analysisChanged
         && !runtimeChanged
         && VfxStandaloneReport.HasSameClassification(previousReport, asset.Report))
        {
            return ObservationApplyResult.None;
        }

        bool projectionChanged = !VfxStandaloneReport.HasSameProjection(previousReport, asset.Report);

        if (projectionChanged)
        {
            state.InvalidateStandaloneVfx();
        }

        return projectionChanged
            ? ObservationApplyResult.ProjectionChanged
            : ObservationApplyResult.MetadataChanged;
    }

    private static bool TryNormalizeAvfxPath(string path, out ObjectResolvedPath resolvedPath)
    {
        resolvedPath = ObjectResolvedPath.FromGamePath(path);
        return GameAssetPathRules.IsFileKind(resolvedPath.Path, GameAssetFileKind.Avfx);
    }

    private static VfxTimelineReferenceInfo GetTimelineReferenceInfo(CatalogAssetState state, string path, out bool hasRuntimeReference)
    {
        VfxTimelineReferenceInfo referenceInfo = VfxTimelineReferenceInfo.None;
        if (state.StaticTimelineReferencedVfx.TryGetValue(path, out VfxTimelineReferenceInfo staticReference))
        {
            referenceInfo = referenceInfo.Merge(staticReference);
        }

        hasRuntimeReference = state.RuntimeTimelineReferencedVfx.TryGetValue(path, out VfxTimelineReferenceInfo runtimeReference);
        return hasRuntimeReference ? referenceInfo.Merge(runtimeReference) : referenceInfo;
    }

    private static ObservationApplyResult RecordTimelineReference(CatalogAssetState state, string path,
        VfxTimelineReferenceInfo reference, bool runtimeObserved)
    {
        if (!reference.HasEvidence)
        {
            return ObservationApplyResult.None;
        }

        Dictionary<string, VfxTimelineReferenceInfo> references = runtimeObserved ? state.RuntimeTimelineReferencedVfx : state.StaticTimelineReferencedVfx;
        _ = references.TryGetValue(path, out VfxTimelineReferenceInfo previous);
        VfxTimelineReferenceInfo combined = previous.Merge(reference);

        if (combined == previous)
        {
            return ObservationApplyResult.None;
        }

        references[path] = combined;

        if (runtimeObserved)
        {
            state.MarkCacheSectionsDirty(ObjectAssetCacheSectionSet.TimelineReferencedVfx);
        }

        return ObservationApplyResult.MetadataChanged;
    }
}
