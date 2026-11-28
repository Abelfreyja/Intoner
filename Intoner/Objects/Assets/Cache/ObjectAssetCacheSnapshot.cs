using Dalamud.Game;
using Intoner.Objects.Utils;
using System.Collections.Immutable;

namespace Intoner.Objects.Assets.Cache;

internal sealed record ObjectAssetCacheSnapshot(string? GameVersion, string? SqpackIndexFingerprint, ClientLanguage Language)
{
    public static ObjectAssetCacheSnapshot Empty { get; } = new(null, null, default);

    public ObjectAssetCacheSectionSet Sections { get; init; }
    public ObjectAssetCacheSectionSet AwaitingNativePaths { get; init; }
    public ImmutableDictionary<ObjectAssetCacheSectionKind, string> SectionHashes { get; init; }
        = ImmutableDictionary<ObjectAssetCacheSectionKind, string>.Empty;
    public IReadOnlyList<string> StaticCollisionPaths { get; init; } = [];
    public IReadOnlyList<BgObjectAsset> StaticGameDataBgObjects { get; init; } = [];
    public IReadOnlyList<ResolvedVfxPath> StaticResolvedVfxEntries { get; init; } = [];
    public IReadOnlyList<ObjectAssetCacheBgModel> BgModels { get; init; } = [];
    public IReadOnlyList<ObjectAssetCacheRuntimeVfx> RuntimeVfxAssets { get; init; } = [];
    public IReadOnlyList<ObjectAssetCacheTimelineReferencedVfxEntry> TimelineReferencedVfxEntries { get; init; } = [];

    public ObjectAssetCacheSnapshot MergeObservations(ObjectAssetCacheSnapshot published)
        => this with
        {
            StaticResolvedVfxEntries = RecoverAnalyses(published.StaticResolvedVfxEntries),
            BgModels = Merge(BgModels, published.BgModels, static row => row.Path,
                static (local, saved) => local with
                {
                    Sources = SearchTermUtility.MergeTerms(local.Sources, saved.Sources),
                    TerritoryIds = local.TerritoryIds.Union(saved.TerritoryIds).Order().ToArray(),
                    TerritoryNames = SearchTermUtility.MergeTerms(local.TerritoryNames, saved.TerritoryNames),
                    SearchTerms = SearchTermUtility.MergeTerms(local.SearchTerms, saved.SearchTerms),
                }),
            RuntimeVfxAssets = Merge(RuntimeVfxAssets, published.RuntimeVfxAssets, static row => row.Path,
                static (local, saved) => local with { Evidence = local.Evidence | saved.Evidence, Analysis = local.Analysis ?? saved.Analysis }),
            TimelineReferencedVfxEntries = Merge(TimelineReferencedVfxEntries, published.TimelineReferencedVfxEntries, static row => row.Path,
                static (local, saved) => local with { Evidence = local.Evidence | saved.Evidence, Context = local.Context | saved.Context }),
        };

    private IReadOnlyList<ResolvedVfxPath> RecoverAnalyses(IReadOnlyList<ResolvedVfxPath> published)
    {
        if (published.Count == 0)
            return StaticResolvedVfxEntries;

        Dictionary<string, int> missing = new(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < StaticResolvedVfxEntries.Count; ++i)
        {
            if (StaticResolvedVfxEntries[i].Analysis is null)
                missing.Add(StaticResolvedVfxEntries[i].Path, i);
        }

        ResolvedVfxPath[]? recovered = null;
        foreach (ResolvedVfxPath saved in published)
        {
            if (saved.Analysis is { } analysis && missing.TryGetValue(saved.Path, out int i))
            {
                recovered ??= StaticResolvedVfxEntries.ToArray();
                recovered[i] = recovered[i] with { Analysis = analysis };
            }
        }

        return recovered ?? StaticResolvedVfxEntries;
    }

    private static IReadOnlyList<T> Merge<T>(IReadOnlyList<T> local, IReadOnlyList<T> published, Func<T, string> path, Func<T, T, T> combine)
    {
        if (published.Count == 0)
            return local;
        if (local.Count == 0)
            return published;

        Dictionary<string, T> rows = local.ToDictionary(path, StringComparer.OrdinalIgnoreCase);
        foreach (T saved in published)
        {
            string key = path(saved);
            rows[key] = rows.TryGetValue(key, out T? current) ? combine(current, saved) : saved;
        }
        return rows.Values.ToArray();
    }

    public static ObjectAssetCacheSnapshot Capture(CatalogAssetState state, ObjectAssetCacheSectionSet sections)
        => new(
            string.IsNullOrWhiteSpace(state.GameVersion) ? null : state.GameVersion,
            string.IsNullOrWhiteSpace(state.SqpackIndexFingerprint) ? null : state.SqpackIndexFingerprint,
            state.Language)
        {
            Sections = sections,
            AwaitingNativePaths = sections & state.AwaitingNativePaths,
            SectionHashes = state.CacheSectionHashes,
            StaticCollisionPaths = sections.Contains(ObjectAssetCacheSectionKind.StaticCollisionPaths)
                ? state.StaticCollisionPaths.ToArray()
                : [],
            StaticGameDataBgObjects = sections.Contains(ObjectAssetCacheSectionKind.StaticBgObjects)
                ? state.GameDataBgObjects.Values.ToArray()
                : [],
            StaticResolvedVfxEntries = sections.Contains(ObjectAssetCacheSectionKind.StaticResolvedVfx)
                ? state.VfxAssets.Values.Select(static asset => asset.StaticDefinition).OfType<ResolvedVfxPath>().ToArray()
                : [],
            BgModels = sections.Contains(ObjectAssetCacheSectionKind.BgModels)
                ? state.BgModels.Values
                    .Where(static asset => asset.IsRuntimeObserved)
                    .Select(static asset => asset.ToCacheModel())
                    .ToArray()
                : [],
            RuntimeVfxAssets = sections.Contains(ObjectAssetCacheSectionKind.RuntimeVfx)
                ? state.VfxAssets.Values
                    .Where(static asset => asset.SeenFromRuntime)
                    .Select(static asset => new ObjectAssetCacheRuntimeVfx(asset.Path, asset.RuntimeEvidence, asset.Analysis))
                    .ToArray()
                : [],
            TimelineReferencedVfxEntries = sections.Contains(ObjectAssetCacheSectionKind.TimelineReferencedVfx)
                ? state.RuntimeTimelineReferencedVfx
                    .Where(static pair => pair.Value.HasEvidence)
                    .Select(static pair => new ObjectAssetCacheTimelineReferencedVfxEntry(pair.Key, pair.Value.NormalizedEvidence, pair.Value.Context))
                    .ToArray()
                : [],
        };
}