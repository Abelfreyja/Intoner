using Intoner.Objects.Catalog;
using Intoner.Objects.Models;
using Intoner.Objects.Runtime;
using Intoner.Services.Configuration;

namespace Intoner.Objects.UI;

/// <summary> prepares furniture rows only when the catalog, filters, housing area, or selected variant changes </summary>
internal sealed class FurnitureCatalogView
{
    private BrowseQuery _query;
    private IReadOnlyList<ObjectCatalogFurnitureResult>? _entries;
    private Selection _selection;
    private IReadOnlyList<ObjectCatalogFurnitureResult>? _selectedEntries;

    public IReadOnlyList<ObjectCatalogFurnitureResult> GetEntries(
        ObjectCatalogSection section,
        string filter,
        string category,
        ObjectHousingModeState housing,
        FurnitureModel selected)
    {
        BrowseQuery query = new(section, filter, category, housing.IsHousingMode ? housing.Area : null);
        if (_entries is null || _query != query)
        {
            IReadOnlyList<ObjectCatalogFurnitureResult> matches = section.FilterFurniture(filter, category);
            _entries = query.Area is { } area
                ? matches.Where(entry => HousingFurnitureAreaPolicy.AllowsArea(entry.Variant.HousingMetadata, area)).ToArray()
                : matches;
            _query = query;
            _selectedEntries = null;
        }

        if (!string.IsNullOrWhiteSpace(filter) || !string.IsNullOrWhiteSpace(category)
            || string.IsNullOrWhiteSpace(selected.SharedGroupPath))
        {
            return _entries;
        }

        Selection selection = new(selected.SharedGroupPath, selected.HousingRowId, selected.ItemRowId);
        if (_selectedEntries is null || _selection != selection)
        {
            _selectedEntries = ResolveSelectedVariant(_entries, query.Area, selection);
            _selection = selection;
        }

        return _selectedEntries;
    }

    private static IReadOnlyList<ObjectCatalogFurnitureResult> ResolveSelectedVariant(
        IReadOnlyList<ObjectCatalogFurnitureResult> entries,
        ObjectHousingArea? area,
        Selection selection)
    {
        for (int i = 0; i < entries.Count; ++i)
        {
            ObjectCatalogFurnitureResult entry = entries[i];

            if (!string.Equals(entry.Entry.PlacementPath, selection.Path, StringComparison.OrdinalIgnoreCase)
             || entry.Entry.FurnitureInfo is not { } info
             || !info.TryResolveVariant(selection.HousingRowId, selection.ItemRowId, out ObjectCatalogFurnitureVariant? selectedVariant))
            {
                continue;
            }

            if ((area is { } restrictedArea && !HousingFurnitureAreaPolicy.AllowsArea(selectedVariant.HousingMetadata, restrictedArea))
             || (entry.Variant.HousingRowId == selectedVariant.HousingRowId && entry.Variant.ItemRowId == selectedVariant.ItemRowId))
            {
                return entries;
            }

            ObjectCatalogFurnitureResult[] resolved = entries.ToArray();
            resolved[i] = new ObjectCatalogFurnitureResult(entry.Entry, selectedVariant);
            return resolved;
        }

        return entries;
    }

    private readonly record struct BrowseQuery(
        ObjectCatalogSection Section,
        string Filter,
        string Category,
        ObjectHousingArea? Area);

    private readonly record struct Selection(string Path, uint HousingRowId, uint ItemRowId);
}
