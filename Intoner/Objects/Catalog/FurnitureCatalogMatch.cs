namespace Intoner.Objects.Catalog;

internal sealed record FurnitureCatalogMatch(string SharedGroupPath, ObjectCatalogFurnitureVariant Variant)
{
    public string DisplayName
        => Variant.Name;
}
