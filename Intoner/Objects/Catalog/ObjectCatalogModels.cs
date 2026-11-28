using Intoner.Objects.Assets;
using Intoner.Objects.Models;
using Intoner.Objects.Utils;
using Intoner.Services.Configuration;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Catalog;

internal enum ObjectCatalogKind
{
    BgObject = 0,
    Furniture = 1,
    Vfx = 2,
}

internal readonly record struct ObjectCatalogFilterCount(string Label, int Count);

internal readonly record struct ObjectCatalogFurnitureResult(
    ObjectCatalogEntry Entry,
    ObjectCatalogFurnitureVariant Variant);

internal sealed record ObjectCatalogFurnitureVariant(
    uint HousingRowId,
    uint ItemRowId,
    string Name,
    uint IconId,
    byte DyeCount,
    HousingFurnitureMetadata HousingMetadata,
    string Category,
    bool DestroyOnRemoval)
{
    internal bool MatchesCategory(string category)
        => category.Length == 0 || string.Equals(category, Category, StringComparison.OrdinalIgnoreCase);
}

internal sealed class ObjectCatalogFurnitureInfo
{
    private readonly ObjectCatalogFurnitureVariant[] _variants;
    private readonly VariantSearchFields[] _searchFields;
    private readonly string _modelKeyText;

    public ObjectCatalogFurnitureInfo(
        ushort modelKey,
        ObjectCatalogFurnitureVariant primaryVariant,
        IEnumerable<ObjectCatalogFurnitureVariant>? variants = null)
    {
        ModelKey = modelKey;
        _modelKeyText = modelKey.ToString(CultureInfo.InvariantCulture);
        _variants = variants is null
            ? [primaryVariant]
            : variants.Prepend(primaryVariant).DistinctBy(static variant => variant.HousingRowId).ToArray();
        _searchFields = Array.ConvertAll(_variants, static variant => new VariantSearchFields(variant));
    }

    public ushort ModelKey { get; }

    public ObjectCatalogFurnitureVariant PrimaryVariant => _variants[0];

    public ObjectCatalogFurnitureVariant? GetDefaultVariant(string category)
    {
        for (int i = 0; i < _variants.Length; ++i)
        {
            if (_variants[i].MatchesCategory(category))
            {
                return _variants[i];
            }
        }

        return null;
    }

    public IReadOnlyList<ObjectCatalogFurnitureVariant> Variants
        => _variants;

    public bool TryResolveVariant(
        uint housingRowId,
        uint itemRowId,
        [NotNullWhen(true)] out ObjectCatalogFurnitureVariant? variant)
    {
        variant = null;

        if (housingRowId == 0 && itemRowId == 0)
        {
            return false;
        }

        foreach (ObjectCatalogFurnitureVariant candidate in _variants)
        {
            if ((housingRowId != 0 && candidate.HousingRowId != housingRowId)
             || (itemRowId != 0 && candidate.ItemRowId != itemRowId))
            {
                continue;
            }

            variant = candidate;
            return true;
        }

        return false;
    }

    public void AddSearchTerms(HashSet<string> terms)
    {
        _ = SearchTermUtility.AddTerm(terms, _modelKeyText);
        for (int index = 0; index < _variants.Length; ++index)
        {
            _ = SearchTermUtility.AddTerms(terms, _searchFields[index].Terms);
            _ = SearchTermUtility.AddTerm(terms, _variants[index].Category);
        }
    }

    internal string GetVariantSearchName(int index)
        => _searchFields[index].Name;

    internal ObjectCatalogSearchRank? MatchVariant(int index, ObjectCatalogSearchQuery query)
    {
        ref readonly VariantSearchFields fields = ref _searchFields[index];
        ObjectCatalogSearchRank rank = query.GetNameRank(fields.Name);

        if (rank is ObjectCatalogSearchRank.ExactName or ObjectCatalogSearchRank.WholeName or ObjectCatalogSearchRank.Name)
        {
            return rank;
        }

        bool filterOnly = true;
        foreach (ObjectCatalogSearchQuery.Token token in query.Tokens)
        {
            if (token.MatchesAny(fields.Terms) || string.Equals(token.Text, _modelKeyText, StringComparison.Ordinal))
            {
                filterOnly = false;
            }
            else if (!token.Matches(fields.Category))
            {
                return null;
            }
        }

        return filterOnly ? ObjectCatalogSearchRank.FilterOnly : rank;
    }

    private readonly struct VariantSearchFields(ObjectCatalogFurnitureVariant variant)
    {
        public string[] Terms { get; } =
        [
            SearchTermUtility.NormalizeWords(variant.Name),
            variant.HousingRowId.ToString(CultureInfo.InvariantCulture),
            variant.ItemRowId.ToString(CultureInfo.InvariantCulture),
            variant.HousingMetadata.Area.ToString().ToLowerInvariant(),
            variant.HousingMetadata.Surface.ToString().ToLowerInvariant(),
        ];

        public string Name => Terms[0];
        public string Category { get; } = SearchTermUtility.NormalizeWords(variant.Category);
    }
}

internal enum HousingPlacementSurface
{
    Floor,
    Tabletop,
    Wall,
}

[StructLayout(LayoutKind.Auto)]
internal readonly record struct HousingPileFootprint(ushort Width, ushort Depth, ushort Height, byte AllowedOverlapTierMask)
{
    public bool HasArea
        => Width != 0 && Depth != 0;

    public bool AllowsOverlapWith(byte aquariumTier)
        => aquariumTier is >= 1 and <= 5
        && (AllowedOverlapTierMask & (1 << (aquariumTier - 1))) != 0;
}

internal sealed record HousingFurnitureMetadata(
    ObjectHousingArea Area,
    byte HousingItemCategory,
    byte UsageType,
    byte PlaceLimitType,
    byte AquariumTier,
    uint PlacementRowId,
    HousingPileFootprint? PileFootprint)
{
    private const byte TabletopCategory = 0x0e;
    private const byte WallMountedCategory = 0x0f;

    public bool IsIndoor
        => Area == ObjectHousingArea.Indoor;

    internal string CatalogSource => ObjectAssetCaptureSources.ForFurniture(Area);

    public bool IsOutdoor
        => Area == ObjectHousingArea.Outdoor;

    public bool IsTabletop
        => HousingItemCategory == TabletopCategory;

    public bool IsWallMounted
        => HousingItemCategory == WallMountedCategory;

    public bool RequiresAquariumFootprintValidation
        => AquariumTier != 0;

    public bool HasAquariumFootprint
        => PileFootprint is { HasArea: true };

    public HousingPlacementSurface Surface
        => IsWallMounted
            ? HousingPlacementSurface.Wall
            : IsTabletop
                ? HousingPlacementSurface.Tabletop
                : HousingPlacementSurface.Floor;
}

internal sealed record ObjectCatalogBgObjectInfo(ObjectTerritoryUsage Territories)
{
    public string SourcePath { get; init; } = string.Empty;
    public IReadOnlyList<string> ItemNames { get; init; } = [];
    public IReadOnlyList<BgColliderDefinition> ColliderDefinitions { get; init; } = [];
    public bool ColliderDefinitionsComplete { get; init; }
    public BgColliderDefinition? SingleColliderDefinition
        => ColliderDefinitions.Count == 1 ? ColliderDefinitions[0] : null;
    public BgColliderDefinition? DefaultColliderDefinition
        => ColliderDefinitionsComplete ? SingleColliderDefinition : null;

    public void AddSearchTerms(HashSet<string> terms)
    {
        ObjectCatalogSearchFields.AddFileName(terms, SourcePath);
        Territories.AddSearchTerms(terms);
    }
}

internal sealed record ObjectCatalogVfxInfo(VfxLoopFacts LoopFacts)
{
    public IReadOnlyList<string> ActionNames { get; init; } = [];
    public string Category { get; init; } = string.Empty;

    public bool CanUseReplayLoop
        => !LoopFacts.IsPermanent;

    public bool IsPermanentLoop
        => LoopFacts.IsPermanent;
}
