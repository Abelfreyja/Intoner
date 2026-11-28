using Intoner.Objects.Catalog;
using Intoner.Objects.Models;

namespace Intoner.Objects.Runtime;

internal sealed class FurnitureMetadataResolver(IObjectCatalogService catalogService)
{
    public bool TryResolve(ObjectSnapshot snapshot, out HousingFurnitureMetadata metadata)
        => TryResolve(snapshot, out _, out metadata);

    public bool TryResolve(ObjectSnapshot snapshot, out FurnitureModel furnitureModel, out HousingFurnitureMetadata metadata)
    {
        furnitureModel = default!;
        metadata = default!;
        if (snapshot.Model is not FurnitureModel resolvedFurnitureModel
            || !catalogService.TryResolveFurnitureVariant(resolvedFurnitureModel, out ObjectCatalogFurnitureResult result))
        {
            return false;
        }

        furnitureModel = resolvedFurnitureModel;
        metadata = result.Variant.HousingMetadata;
        return true;
    }
}

