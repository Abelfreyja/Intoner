using Intoner.Objects.Assets.Cache;
using Intoner.Objects.Resources;
using Intoner.Objects.Utils;

namespace Intoner.Objects.Assets;

internal sealed class ObservedBgModelState(string path)
{
    private static readonly string[] PreferredPrimarySources =
    [
        ObjectAssetCaptureSources.ObservedSharedGroup,
        ObjectAssetCaptureSources.SqpackSharedGroup,
        ObjectAssetCaptureSources.SqpackCollision,
    ];

    private IReadOnlyList<string>? _searchTerms;
    private readonly HashSet<string> _sources = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _additionalSearchTerms = new(StringComparer.OrdinalIgnoreCase);
    private ObjectTerritoryUsage.Builder _territories = new();

    public string Path { get; } = path;

    public bool IsRuntimeObserved
        => _sources.Contains(ObjectAssetCaptureSources.ObservedResource)
        || _sources.Contains(ObjectAssetCaptureSources.ObservedSharedGroup);

    public bool Observe(string source, in ObjectTerritoryMetadata territory)
    {
        bool changed = _sources.Add(source);
        changed |= _territories.Add(territory);
        changed |= SearchTermUtility.AddTerms(_additionalSearchTerms, territory.SearchTerms);

        if (changed)
        {
            _searchTerms = null;
        }

        return changed;
    }

    public static ObservedBgModelState? FromCache(ObjectAssetCacheBgModel bgModel)
    {
        string path = ObjectResolvedPath.FromGamePath(bgModel.Path).Path;
        if (!ObjectAssetPathRules.IsCatalogModelPath(path))
        {
            return null;
        }

        ObservedBgModelState asset = new(path);
        asset._sources.UnionWith(bgModel.Sources.Where(static source => !string.IsNullOrWhiteSpace(source)));
        if (asset._sources.Count == 0)
        {
            asset._sources.Add(ObjectAssetCaptureSources.ObservedResource);
        }

        asset._territories.UnionWith(new(bgModel.TerritoryIds, bgModel.TerritoryNames));
        SearchTermUtility.AddTerms(asset._additionalSearchTerms, bgModel.SearchTerms);
        return asset;
    }

    public ObjectAssetCacheBgModel ToCacheModel()
    {
        ObjectTerritoryUsage territories = _territories.Build();
        return new(Path, DistinctStringSet.ToSortedArray(_sources), territories.Ids, territories.Names,
            DistinctStringSet.ToSortedArray(_additionalSearchTerms));
    }

    public BgObjectAsset ToAsset(BgObjectAsset? authored = null)
    {
        ObjectTerritoryUsage observed = _territories.Build();
        IReadOnlyList<string> terms = BuildSearchTerms(observed);

        if (authored is null)
        {
            string source = PreferredPrimarySources.FirstOrDefault(_sources.Contains) ?? ObjectAssetCaptureSources.ObservedResource;
            return new(Path, source, 0, Path, observed.Ids, observed.Names, terms);
        }

        ObjectTerritoryUsage.Builder territories = new();
        territories.UnionWith(new(authored.TerritoryIds, authored.TerritoryNames));
        territories.UnionWith(observed);
        ObjectTerritoryUsage combined = territories.Build();
        return authored with
        {
            TerritoryIds = combined.Ids,
            TerritoryNames = combined.Names,
            SearchTerms = SearchTermUtility.MergeTerms(authored.SearchTerms, terms),
        };
    }

    private IReadOnlyList<string> BuildSearchTerms(ObjectTerritoryUsage territories)
    {
        if (_searchTerms is not null)
        {
            return _searchTerms;
        }

        using var lease = SearchTermUtility.RentSet(out HashSet<string> searchTerms);
        _ = SearchTermUtility.AddTerm(searchTerms, Path);
        foreach (string source in _sources)
        {
            _ = SearchTermUtility.AddTerm(searchTerms, ObjectAssetCaptureSources.GetBgObjectSearchTerm(source));
        }

        _ = SearchTermUtility.AddTerms(searchTerms, _additionalSearchTerms);
        _ = SearchTermUtility.AddPathSegments(searchTerms, Path);
        territories.AddSearchTerms(searchTerms);

        return _searchTerms = DistinctStringSet.ToSortedArray(searchTerms);
    }
}
