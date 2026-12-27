using Intoner.Logging;
using Intoner.Objects.Assets;
using Intoner.Objects.Models;
using Intoner.Services.Configuration;
using Intoner.Services.Loading;
using Lumina.Excel.Sheets;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Catalog;

internal sealed class ObjectCatalogBuilder
{
    private static readonly IComparer<ObjectCatalogEntry> NameSourcePathComparer = Comparer<ObjectCatalogEntry>.Create(static (left, right) =>
    {
        var nameComparison = StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name);
        if (nameComparison != 0)
        {
            return nameComparison;
        }

        var sourceComparison = StringComparer.OrdinalIgnoreCase.Compare(left.Source, right.Source);
        if (sourceComparison != 0)
        {
            return sourceComparison;
        }

        return StringComparer.OrdinalIgnoreCase.Compare(left.PlacementPath, right.PlacementPath);
    });

    private readonly IObjectAssetSheets _gameData;
    private readonly IObjectAssetSharedGroupCache _sharedGroups;
    private readonly ILogger<ObjectCatalogBuilder> _logger;
    private HousingItemNames? _housingItemNames;

    public ObjectCatalogBuilder(
        ILogger<ObjectCatalogBuilder> logger,
        IObjectAssetSheets gameData,
        IObjectAssetSharedGroupCache sharedGroups)
    {
        _logger = logger;
        _gameData = gameData;
        _sharedGroups = sharedGroups;
    }

    public ObjectCatalogData Build(ObjectAssetCatalogSnapshot assets, LoadProgress progress)
    {
        LoadProgressPlan progressPlan = progress.CreatePlan();
        LoadProgress bgObjectProgress = progressPlan.Next(38d);
        LoadProgress furnitureProgress = progressPlan.Next(6d);
        LoadProgress vfxProgress = progressPlan.Next(7d);
        LoadProgress indexProgress = progressPlan.Next(4d);
        LoadProgress searchProgress = progressPlan.Next(45d);
        long startedAt = Stopwatch.GetTimestamp();
        long phaseStartedAt = startedAt;
        IReadOnlyList<ObjectCatalogEntry> bgObjectEntries = BuildBgObjectEntries(assets.BgObjects, bgObjectProgress);
        TimeSpan bgObjectTime = Stopwatch.GetElapsedTime(phaseStartedAt);

        phaseStartedAt = Stopwatch.GetTimestamp();
        IReadOnlyList<ObjectCatalogEntry> furnitureEntries = BuildFurnitureEntries(furnitureProgress);
        TimeSpan furnitureTime = Stopwatch.GetElapsedTime(phaseStartedAt);

        phaseStartedAt = Stopwatch.GetTimestamp();
        IReadOnlyList<ObjectCatalogEntry> vfxEntries = BuildVfxEntries(assets.StandaloneVfx, vfxProgress);
        TimeSpan vfxTime = Stopwatch.GetElapsedTime(phaseStartedAt);

        phaseStartedAt = Stopwatch.GetTimestamp();
        ObjectCatalogData catalog = new(bgObjectEntries, furnitureEntries, vfxEntries);
        indexProgress.Report(1d);
        TimeSpan indexTime = Stopwatch.GetElapsedTime(phaseStartedAt);

        phaseStartedAt = Stopwatch.GetTimestamp();
        catalog.PrepareSearchIndexes(searchProgress);
        TimeSpan searchTime = Stopwatch.GetElapsedTime(phaseStartedAt);
        TimeSpan totalTime = Stopwatch.GetElapsedTime(startedAt);

        _logger.LogInformation(
            "built object catalog data in {ElapsedMilliseconds:F0} ms (bgobjects {BgObjectMilliseconds:F0} ms, furniture {FurnitureMilliseconds:F0} ms, vfx {VfxMilliseconds:F0} ms, indexes {IndexMilliseconds:F0} ms, search {SearchMilliseconds:F0} ms)",
            totalTime.TotalMilliseconds,
            bgObjectTime.TotalMilliseconds,
            furnitureTime.TotalMilliseconds,
            vfxTime.TotalMilliseconds,
            indexTime.TotalMilliseconds,
            searchTime.TotalMilliseconds);
        return catalog;
    }

    public IReadOnlyList<ObjectCatalogEntry> BuildBgObjectEntries(IReadOnlyList<BgObjectAsset> assets, LoadProgress progress)
    {
        CancellationToken cancellationToken = progress.CancellationToken;
        cancellationToken.ThrowIfCancellationRequested();
        if (assets.Count == 0)
        {
            progress.Report(1d);
            return [];
        }

        HousingItemNames? itemNames = _housingItemNames;
        if (itemNames is null)
        {
            itemNames = new HousingItemNames(_gameData, cancellationToken);
            if (itemNames.IsComplete)
            {
                _housingItemNames = itemNames;
            }
        }

        ObjectCatalogEntry[] entries = new ObjectCatalogEntry[assets.Count];
        progress.ReportItems(0, entries.Length);
        for (int i = 0; i < entries.Length; ++i)
        {
            cancellationToken.ThrowIfCancellationRequested();
            BgObjectAsset asset = assets[i];
            entries[i] = new ObjectCatalogEntry(
                ObjectCatalogKind.BgObject,
                asset.Source,
                asset.RowId,
                ObjectCatalogLabelUtility.BuildPathLabel(asset.ModelPath, asset.Source),
                asset.ModelPath)
            {
                BgObjectInfo = new ObjectCatalogBgObjectInfo(new(asset.TerritoryIds, asset.TerritoryNames))
                {
                    SourcePath = asset.SourcePath,
                    ItemNames = itemNames.Resolve(asset),
                    ColliderDefinitions = GetColliders(asset.ColliderDefinitions),
                    ColliderDefinitionsComplete = asset.ColliderDefinitionsComplete,
                },
                AdditionalSearchTerms = asset.SearchTerms,
            };
            progress.ReportItems(i + 1, entries.Length);
        }

        Array.Sort(entries, NameSourcePathComparer);
        return entries;
    }

    private static IReadOnlyList<BgColliderDefinition> GetColliders(IReadOnlyList<BgColliderDefinition> definitions)
        => definitions.Count switch
        {
            0 => [],
            1 => BgColliderDefinitionUtility.SupportsCameraCollision(definitions[0]) ? definitions : [],
            _ => definitions.Where(BgColliderDefinitionUtility.SupportsCameraCollision).ToArray(),
        };

    public IReadOnlyList<ObjectCatalogEntry> BuildFurnitureEntries(LoadProgress progress)
        => BuildFurnitureEntries(ReadFurnitureVariants(progress.CancellationToken), progress);

    private IEnumerable<(ushort ModelKey, ObjectCatalogFurnitureVariant Variant)> ReadFurnitureVariants(CancellationToken cancellationToken)
    {
        var housingFurniture = _gameData.GetExcelSheet<HousingFurniture>() ?? throw new InvalidDataException("Could not read HousingFurniture");
        var housingYardObjects = _gameData.GetExcelSheet<HousingYardObject>() ?? throw new InvalidDataException("Could not read HousingYardObject");
        Dictionary<uint, HousingPileFootprint> pileFootprints = BuildPileFootprints(_gameData.GetExcelSheet<HousingPileLimit>() ?? throw new InvalidDataException("Could not read HousingPileLimit"));

        foreach (HousingFurniture row in housingFurniture)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (row.RowId == 0 || row.ModelKey == 0)
            {
                continue;
            }

            HousingFurnitureMetadata metadata = new(ObjectHousingArea.Indoor, row.HousingItemCategory, row.UsageType,
                row.PlaceLimitType, row.AquariumTier, row.Placement.RowId, TryResolvePileFootprint(row.AquariumTier, pileFootprints));
            yield return (row.ModelKey, CreateVariant(row.RowId, row.Item.ValueNullable, row.DestroyOnRemoval, metadata));
        }

        foreach (HousingYardObject row in housingYardObjects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (row.RowId == 0 || row.ModelKey == 0)
            {
                continue;
            }

            HousingFurnitureMetadata metadata = new(ObjectHousingArea.Outdoor, row.HousingItemCategory, row.UsageType,
                row.PlaceLimitType, 0, row.Placement.RowId, null);
            yield return (row.ModelKey, CreateVariant(row.RowId, row.Item.ValueNullable, row.DestroyOnRemoval, metadata));
        }

        static ObjectCatalogFurnitureVariant CreateVariant(uint housingRowId, Item? item, bool destroyOnRemoval, HousingFurnitureMetadata metadata)
        {
            string name = ObjectCatalogLabelUtility.NormalizeLabel(item?.Name.ExtractText());
            return new(housingRowId, item?.RowId ?? 0, name.Length > 0 ? name : metadata.CatalogSource,
                item?.Icon ?? 0, item?.DyeCount ?? 0, metadata, item is { } value ? GetItemCategoryLabel(value) : string.Empty,
                destroyOnRemoval);
        }
    }

    public static IReadOnlyList<ObjectCatalogEntry> BuildVfxEntries(IReadOnlyList<RuntimeVfxAsset> standaloneVfxAssets, LoadProgress progress)
    {
        CancellationToken cancellationToken = progress.CancellationToken;
        ObjectCatalogEntry[] entries = new ObjectCatalogEntry[standaloneVfxAssets.Count];
        progress.ReportItems(0, entries.Length);
        for (int index = 0; index < entries.Length; ++index)
        {
            RuntimeVfxAsset vfxAsset = standaloneVfxAssets[index];
            cancellationToken.ThrowIfCancellationRequested();
            entries[index] = new ObjectCatalogEntry(
                ObjectCatalogKind.Vfx,
                source: string.Empty,
                rowId: 0,
                ObjectCatalogLabelUtility.BuildPathLabel(vfxAsset.Path),
                vfxAsset.Path)
            {
                VfxInfo = new ObjectCatalogVfxInfo(vfxAsset.LoopFacts)
                {
                    Category = VfxPathClassifier.GetCategory(vfxAsset.Path),
                    ActionNames = vfxAsset.ActionNames,
                },
                AdditionalSearchTerms = vfxAsset.SearchTerms,
            };
            progress.ReportItems(index + 1, entries.Length);
        }

        Array.Sort(entries, NameSourcePathComparer);
        return entries;
    }

    private static Dictionary<uint, HousingPileFootprint> BuildPileFootprints(IEnumerable<HousingPileLimit> rows)
    {
        Dictionary<uint, HousingPileFootprint> pileFootprints = [];
        foreach (HousingPileLimit row in rows)
        {
            pileFootprints[row.RowId] = new HousingPileFootprint(
                row.Unknown0,
                row.Unknown1,
                row.Unknown2,
                BuildPileCompatibilityMask(row));
        }

        return pileFootprints;
    }

    private static byte BuildPileCompatibilityMask(HousingPileLimit row)
        => (byte)((row.Unknown3 ? 1 : 0) | (row.Unknown4 ? 2 : 0) | (row.Unknown5 ? 4 : 0)
                | (row.Unknown6 ? 8 : 0) | (row.Unknown7 ? 16 : 0));

    private static HousingPileFootprint? TryResolvePileFootprint(
        byte aquariumTier,
        IReadOnlyDictionary<uint, HousingPileFootprint> pileFootprints)
        => aquariumTier != 0 && pileFootprints.TryGetValue(aquariumTier, out HousingPileFootprint footprint)
            ? footprint
            : null;

    internal ObjectCatalogEntry[] BuildFurnitureEntries(IEnumerable<(ushort ModelKey, ObjectCatalogFurnitureVariant Variant)> variants, LoadProgress progress)
    {
        progress.Report(0d);
        Dictionary<(ushort ModelKey, ObjectHousingArea Area),
            (ObjectCatalogFurnitureVariant Primary, List<ObjectCatalogFurnitureVariant>? Alternates)> groups = [];
        foreach ((ushort modelKey, ObjectCatalogFurnitureVariant variant) in variants)
        {
            ref (ObjectCatalogFurnitureVariant Primary, List<ObjectCatalogFurnitureVariant>? Alternates) group =
                ref CollectionsMarshal.GetValueRefOrAddDefault(groups, (modelKey, variant.HousingMetadata.Area), out bool found);

            if (found)
            {
                (group.Alternates ??= []).Add(variant);
            }
            else
            {
                group = (variant, null);
            }
        }

        List<ObjectCatalogEntry> entries = new(groups.Count);
        int processed = 0;
        progress.ReportItems(0, groups.Count);
        foreach (var ((modelKey, area), (primary, alternates)) in groups)
        {
            progress.CancellationToken.ThrowIfCancellationRequested();
            string path = GameDataAssetPathUtility.BuildHousingSharedGroupPath(area, modelKey);

            if (_sharedGroups.GetOrAnalyze(path, progress.CancellationToken) is { Exists: true } assets)
            {
                entries.Add(new ObjectCatalogEntry(
                    ObjectCatalogKind.Furniture,
                    primary.HousingMetadata.CatalogSource,
                    primary.HousingRowId,
                    primary.Name,
                    path)
                {
                    FurnitureInfo = new ObjectCatalogFurnitureInfo(modelKey, primary, alternates),
                    PreviewModels = assets.PreviewModels,
                    PreviewModelDiscoveryComplete = assets.IsComplete,
                });
            }

            progress.ReportItems(++processed, groups.Count);
        }

        entries.Sort(NameSourcePathComparer);
        return entries.ToArray();
    }

    public Dictionary<string, ObjectCatalogEntry>? BuildFurniturePreviewUpdates(
        ReadOnlySpan<ObjectCatalogEntry> pending, CancellationToken cancellationToken)
    {
        Dictionary<string, ObjectCatalogEntry>? updates = null;
        foreach (ObjectCatalogEntry entry in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (_sharedGroups.GetOrAnalyze(entry.PlacementPath, cancellationToken) is not { Exists: true, IsComplete: true } group)
                {
                    continue;
                }

                cancellationToken.ThrowIfCancellationRequested();
                updates ??= new Dictionary<string, ObjectCatalogEntry>(StringComparer.OrdinalIgnoreCase);
                updates.Add(entry.PlacementPath, entry.WithCompletedFurniturePreview(group));
            }
            catch (Exception ex) when (ObjectAssetFileUtility.IsReadFailure(ex))
            {
                cancellationToken.ThrowIfCancellationRequested();
                DiagnosticLog.Write(_logger, LogLevel.Warning, ex, "failed to refresh furniture preview models for {Path}", entry.PlacementPath);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return updates;
    }

    private static string GetItemCategoryLabel(Item item)
    {
        string label = ObjectCatalogLabelUtility.NormalizeFurnitureCategoryLabel(item.ItemSearchCategory.ValueNullable?.Name.ExtractText());
        return label.Length != 0 ? label
            : ObjectCatalogLabelUtility.NormalizeFurnitureCategoryLabel(item.ItemUICategory.ValueNullable?.Name.ExtractText());
    }
}
