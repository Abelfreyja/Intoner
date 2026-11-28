using Intoner.Objects.Models;
using Intoner.Objects.Utils;
using Intoner.Services.Configuration;
using System.Diagnostics.CodeAnalysis;

namespace Intoner.Objects.Catalog;

internal sealed class FurnitureCatalogResolver(IObjectCatalogService catalogService)
{
    private readonly Dictionary<ObjectHousingArea, FurnitureLookup> _lookups = [];
    private readonly Lock _lookupLock = new();

    public bool TryFind(
        uint itemId,
        string name,
        ObjectHousingArea area,
        [NotNullWhen(true)] out FurnitureCatalogMatch? match)
    {
        if (itemId != 0)
        {
            return GetLookup(area).ByItemId.TryGetValue(itemId, out match);
        }

        string normalizedName = TextUtility.TrimOrEmpty(name);
        match = null;
        return normalizedName.Length != 0 && GetLookup(area).ByName.TryGetValue(normalizedName, out match);
    }

    public bool TryResolve(
        ObjectSnapshot snapshot,
        ObjectHousingArea area,
        [NotNullWhen(true)] out FurnitureModel? furnitureModel,
        [NotNullWhen(true)] out FurnitureCatalogMatch? match)
    {
        furnitureModel = null;
        match = null;
        if (snapshot.Model is not FurnitureModel model
            || !catalogService.TryResolveFurnitureVariant(model, out ObjectCatalogFurnitureResult result)
            || result.Variant.HousingMetadata.Area != area)
        {
            return false;
        }

        furnitureModel = model;
        match = new FurnitureCatalogMatch(result.Entry.PlacementPath, result.Variant);
        return true;
    }

    private FurnitureLookup GetLookup(ObjectHousingArea area)
    {
        lock (_lookupLock)
        {
            if (_lookups.TryGetValue(area, out FurnitureLookup? lookup))
            {
                return lookup;
            }

            lookup = BuildLookup(area);
            _lookups[area] = lookup;
            return lookup;
        }
    }

    private FurnitureLookup BuildLookup(ObjectHousingArea area)
    {
        Dictionary<uint, FurnitureCatalogMatch> byItemId = [];
        Dictionary<string, FurnitureCatalogMatch> byName = new(StringComparer.OrdinalIgnoreCase);
        foreach (ObjectCatalogEntry entry in catalogService.GetCatalog().Furniture.Entries)
        {
            if (entry.FurnitureInfo is not { } furnitureInfo)
            {
                continue;
            }

            foreach (ObjectCatalogFurnitureVariant variant in furnitureInfo.Variants)
            {
                if (variant.HousingMetadata.Area != area)
                {
                    continue;
                }

                FurnitureCatalogMatch match = new(entry.PlacementPath, variant);
                if (variant.ItemRowId != 0)
                {
                    byItemId.TryAdd(variant.ItemRowId, match);
                }

                string normalizedName = TextUtility.TrimOrEmpty(variant.Name);

                if (normalizedName.Length != 0)
                {
                    byName.TryAdd(normalizedName, match);
                }
            }
        }

        return new FurnitureLookup(byItemId, byName);
    }

    private sealed record FurnitureLookup(
        IReadOnlyDictionary<uint, FurnitureCatalogMatch> ByItemId,
        IReadOnlyDictionary<string, FurnitureCatalogMatch> ByName);
}
