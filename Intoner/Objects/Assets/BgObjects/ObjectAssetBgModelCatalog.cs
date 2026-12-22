using Intoner.Objects.Assets.Cache;
using Intoner.Objects.Resources;
using Intoner.Objects.Utils;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Assets;

internal static class ObjectAssetBgModelCatalog
{
    public static ObservationApplyResult ObservePath(
        CatalogAssetState state,
        string path,
        string catalogSource,
        in ObjectTerritoryMetadata territoryMetadata)
    {
        string normalizedPath = ObjectResolvedPath.FromGamePath(path).Path;

        if (!ObjectAssetPathRules.IsCatalogModelPath(normalizedPath))
        {
            return ObservationApplyResult.None;
        }

        bool changed = false;

        if (!state.BgModels.TryGetValue(normalizedPath, out ObservedBgModelState? asset))
        {
            asset = new ObservedBgModelState(normalizedPath);
            state.BgModels[normalizedPath] = asset;
            changed = true;
        }

        changed |= asset.Observe(catalogSource, territoryMetadata);

        if (!changed)
        {
            return ObservationApplyResult.None;
        }

        state.InvalidateBgObjects();

        if (asset.IsRuntimeObserved)
        {
            state.MarkCacheSectionsDirty(ObjectAssetCacheSectionSet.BgModels);
        }

        return ObservationApplyResult.ProjectionChanged;
    }

    public static BgObjectAsset[] BuildSnapshot(CatalogAssetState state, CancellationToken cancellationToken)
    {
        Dictionary<string, List<BgObjectAsset>> bySource = new(StringComparer.OrdinalIgnoreCase);
        foreach (BgObjectAsset asset in state.GameDataBgObjects.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Add(state.BgModels.TryGetValue(asset.ModelPath, out ObservedBgModelState? observed) ? observed.ToAsset(asset) : asset);
        }

        foreach (ObservedBgModelState observed in state.BgModels.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!state.GameDataBgObjects.ContainsKey(observed.Path))
            {
                Add(observed.ToAsset());
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        BgObjectAsset[] assets = new BgObjectAsset[bySource.Values.Sum(static group => group.Count)];
        int index = 0;
        foreach (var (_, group) in bySource.OrderBy(static pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            group.CopyTo(assets, index);
            BgObjectAsset.SortByModelPath(assets.AsSpan(index, group.Count), cancellationToken);
            index += group.Count;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return assets;

        void Add(BgObjectAsset asset)
        {
            ref List<BgObjectAsset>? group = ref CollectionsMarshal.GetValueRefOrAddDefault(bySource, asset.Source, out _);
            (group ??= []).Add(asset);
        }
    }
}
