using Intoner.Objects.Assets.Cache;
using Intoner.Objects.Resources;
using Intoner.Objects.Utils;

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
        List<ObservedBgModelState> observedOnly = [];
        foreach (ObservedBgModelState observed in state.BgModels.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!state.GameDataBgObjects.ContainsKey(observed.Path))
            {
                observedOnly.Add(observed);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        BgObjectAsset[] assets = new BgObjectAsset[state.GameDataBgObjects.Count + observedOnly.Count];
        int index = 0;
        foreach (BgObjectAsset asset in state.GameDataBgObjects.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            assets[index++] = state.BgModels.TryGetValue(asset.ModelPath, out ObservedBgModelState? observed)
                ? observed.ToAsset(asset)
                : asset;
        }

        foreach (ObservedBgModelState observed in observedOnly)
        {
            cancellationToken.ThrowIfCancellationRequested();
            assets[index++] = observed.ToAsset();
        }

        cancellationToken.ThrowIfCancellationRequested();
        Array.Sort(assets, static (left, right) =>
        {
            int sourceComparison = StringComparer.OrdinalIgnoreCase.Compare(left.Source, right.Source);
            return sourceComparison != 0
                ? sourceComparison
                : StringComparer.OrdinalIgnoreCase.Compare(left.ModelPath, right.ModelPath);
        });
        return assets;
    }
}
