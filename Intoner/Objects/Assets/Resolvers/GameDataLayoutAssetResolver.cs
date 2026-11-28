using Intoner.Objects.Utils;
using Intoner.Services.Configuration;
using Intoner.Services.Loading;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Microsoft.Extensions.Logging;
using GatheringType = FFXIVClientStructs.FFXIV.Client.Game.Event.GatheringType;

namespace Intoner.Objects.Assets;

internal enum LayoutDiscoveryMode
{
    ModelsAndVfx,
    ModelsOnly,
    VfxOnly,
}

/// <summary> resolves layout assets with caches scoped to one discovery operation </summary>
internal interface IGameDataLayoutAssetResolver
{
    /// <summary> scans shared layout sources for the requested assets </summary>
    LayoutAssetDiscoveryResult Resolve(SqpackIndexSnapshot index, LoadProgress progress = default,
        AssetDependencyPaths? nativePaths = null, LayoutDiscoveryMode mode = LayoutDiscoveryMode.ModelsAndVfx, TmbVfxReferenceReader? timelineReader = null);
}

/// <summary> unique catalog models and admitted VFX paths from one layout discovery operation </summary>
internal readonly record struct LayoutAssetDiscoveryResult(
    IReadOnlyList<BgObjectAsset> BgObjects,
    ResolvedVfxPaths? VfxPaths,
    bool BgObjectsComplete,
    bool VfxComplete,
    bool NativePathsComplete);

internal sealed class GameDataLayoutAssetResolver : IGameDataLayoutAssetResolver
{
    private readonly ILogger<GameDataLayoutAssetResolver> _logger;
    private readonly IObjectAssetGameData _gameData;

    public GameDataLayoutAssetResolver(ILogger<GameDataLayoutAssetResolver> logger, IObjectAssetGameData gameData)
    {
        _logger   = logger;
        _gameData = gameData;
    }

    public LayoutAssetDiscoveryResult Resolve(SqpackIndexSnapshot index, LoadProgress progress = default,
        AssetDependencyPaths? nativePaths = null, LayoutDiscoveryMode mode = LayoutDiscoveryMode.ModelsAndVfx, TmbVfxReferenceReader? timelineReader = null)
    {
        CancellationToken cancellationToken = progress.CancellationToken;
        cancellationToken.ThrowIfCancellationRequested();
        LayoutAssetDiscoveryResult result = new Collector(_gameData, cancellationToken, _logger, mode,
            timelineReader ?? new(_gameData, cacheParsedFiles: true), index).Collect(nativePaths, progress);
        cancellationToken.ThrowIfCancellationRequested();
        _logger.LogInformation(
            "resolved {BgObjectCount} bgobject models and {VfxCount} vfx paths from shared game data layout sources",
            result.BgObjects.Count,
            result.VfxPaths?.Count ?? 0);
        return result;
    }

    private sealed class Collector
    {
        private const string HousingExteriorSource = "housing exterior";
        private const string HousingInteriorSource = "housing interior";
        private const string TerritoryZoneSharedGroupSource = "territory zone shared group";

        private readonly IObjectAssetGameData _gameData;
        private readonly CancellationToken _cancellationToken;
        private readonly AssetSheetReader _sheets;
        private readonly ILogger _logger;
        private readonly SqpackIndexSnapshot _index;
        private readonly LayoutModelDiscovery? _models;
        private readonly ResolvedVfxPaths? _resolvedVfxPaths;
        private readonly ObjectAssetSharedGroupCache _sharedGroupCache;
        private readonly TerritoryLayoutAssetResolver _layoutResolver;
        private readonly HashSet<string> _knownLayouts = new(StringComparer.OrdinalIgnoreCase);
        private readonly ExcelSheet<Item>? _items;
        private bool _sourcesComplete = true;
        private bool _vfxComplete = true;

        public Collector(IObjectAssetGameData gameData, CancellationToken cancellationToken, ILogger logger, LayoutDiscoveryMode mode,
            TmbVfxReferenceReader timelineReader, SqpackIndexSnapshot index)
        {
            _sheets = new(cancellationToken);
            _gameData = gameData;
            _cancellationToken = cancellationToken;
            _logger = logger;
            _index = index;
            _models = mode == LayoutDiscoveryMode.VfxOnly ? null : new(gameData, cancellationToken, logger);
            _resolvedVfxPaths = mode == LayoutDiscoveryMode.ModelsOnly ? null : new(gameData, index);
            _items = _resolvedVfxPaths is null ? null : gameData.GetCurrentLanguageExcelSheet<Item>();
            _sharedGroupCache = ObjectAssetSharedGroupCache.ForDiscovery(gameData, mode);
            _layoutResolver = new TerritoryLayoutAssetResolver(gameData, _sharedGroupCache, timelineReader, mode);
        }

        public LayoutAssetDiscoveryResult Collect(AssetDependencyPaths? nativePaths, LoadProgress progress)
        {
            ExcelSheet<TerritoryType>? territories = _gameData.GetCurrentLanguageExcelSheet<TerritoryType>();
            ExcelSheet<PlaceName>? placeNames = _gameData.GetCurrentLanguageExcelSheet<PlaceName>();
            _sourcesComplete &= placeNames is not null;
            _sheets.Visit(_gameData.GetExcelSheet<ExportedSG>(), row => TryCollectSharedGroupAssets(new(
                row.RowId, ObjectAssetCaptureSources.ExportedSharedGroup, row.SgbPath.ToString())));
            _sheets.Visit(_gameData.GetExcelSheet<HousingExterior>(), row =>
            {
                foreach (string path in GameDataAssetPathUtility.EnumerateHousingExteriorSourcePaths(row))
                {
                    TryCollectGameDataAssetPath(new(row.RowId, HousingExteriorSource, path));
                }
            });
            CollectHousingInteriorAssets(_gameData.GetExcelSheet<HousingInterior>());
            _sheets.Visit(_gameData.GetExcelSheet<HousingFurniture>(), row => TryCollectHousingFurnitureAsset(
                row.RowId, row.ModelKey, row.Item.RowId, ObjectHousingArea.Indoor));
            _sheets.Visit(_gameData.GetExcelSheet<HousingYardObject>(), row => TryCollectHousingFurnitureAsset(
                row.RowId, row.ModelKey, row.Item.RowId, ObjectHousingArea.Outdoor));
            HousingItemLayouts housingItems = new(_gameData, _sheets, layout => CollectSharedGroups(layout.RowId, layout.Source, layout.Paths));
            housingItems.VisitFish();
            _sheets.Visit(_gameData.GetExcelSheet<AquariumWater>(), row =>
            {
                // water selection accepts freshwater and saltwater rows
                if (row.RowId is not (1 or 2))
                {
                    return;
                }

                CollectSharedGroups(row.RowId, "aquarium water",
                    GameDataAssetPathUtility.EnumerateAquariumSharedGroupPaths(row.Unknown0, AquariumAssetKind.Water));
            });
            housingItems.VisitTrimmingsAndCrops();
            _sheets.Visit(_gameData.GetExcelSheet<GatheringPoint>(), row =>
            {
                if (row.GatheringPointBase.ValueNullable is not { } pointBase)
                {
                    _sourcesComplete = false;
                    return;
                }

                if (pointBase.GatheringType.RowId == (uint)GatheringType.Spearfishing2)
                {
                    TryCollectSharedGroupAssets(new(row.RowId, "gathering point",
                        GameDataAssetPathUtility.BuildSpearfishingSharedGroupPath(row.Unknown0, row.Type)));
                }
            });
            housingItems.VisitFlowers();
            _sheets.Visit(_gameData.GetExcelSheet<CompanyCraftSequence>(), CollectWorkshopAssets);
            CollectTerritoryZoneSharedGroupAssets(territories, placeNames);
            progress.Report(0.08d);
            CollectTerritoryLayoutAssets(territories, placeNames, progress.Slice(0.08d, 0.44d));
            CollectCutscenePaths(_gameData.GetExcelSheet<Cutscene>()?.Select(static row =>
                (row.RowId, GameDataAssetPathUtility.BuildCutscenePath(row.Path.ExtractText()))), progress.Slice(0.44d, 0.76d));

            AssetDependencyPaths references = nativePaths ?? NativeAssetPathReader.TryRead(_gameData, _logger, _cancellationToken);
            CollectNativeAssets(references.Paths);
            progress.Report(0.80d);
            CollectIndexedAssets(_index, progress.Slice(0.80d, 0.98d));
            progress.Report(0.98d);

            _cancellationToken.ThrowIfCancellationRequested();
            bool sourcesComplete = _sourcesComplete && _sheets.IsComplete;
            bool modelsComplete = sourcesComplete && _models is { IsComplete: true };
            if (_resolvedVfxPaths is not null && sourcesComplete && _vfxComplete)
            {
                _sheets.Visit(_gameData.GetCurrentLanguageExcelSheet<CompleteJournal>(), _resolvedVfxPaths.SourceNames.RecordJournal);
                _vfxComplete &= _sheets.IsComplete;
            }

            return new LayoutAssetDiscoveryResult(
                _models?.BuildSnapshot(modelsComplete) ?? [],
                _resolvedVfxPaths,
                modelsComplete,
                _resolvedVfxPaths is not null && sourcesComplete && _vfxComplete,
                references.IsComplete);
        }

        private void CollectNativeAssets(IReadOnlyList<string> paths)
        {
            foreach (string path in paths)
            {
                _cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    if (ObjectAssetPathRules.IsCatalogLayoutPath(path))
                    {
                        TryCollectLayoutAssets(new(0, ObjectAssetCaptureSources.NativeScene, path));
                    }
                    else if (GameAssetPathRules.IsFileKind(path, GameAssetFileKind.Avfx))
                    {
                        _ = _resolvedVfxPaths?.TryMerge(path, AssetPathSource.NativeFamilyResolver, AssetPathContract.ParsedFileReference,
                            VfxPathClassifier.GetNativeSearchTerms(path), allowIndexedPath: false);
                    }
                    else if (ObjectAssetPathRules.IsCatalogModelPath(path))
                    {
                        _models?.AddModelFile(path, ObjectAssetCaptureSources.NativeAsset);
                    }
                    else
                    {
                        TryCollectGameDataAssetPath(new(0, ObjectAssetCaptureSources.NativeAsset, path));
                    }
                }
                catch (Exception ex) when (ObjectAssetFileUtility.IsReadFailure(ex))
                {
                    _cancellationToken.ThrowIfCancellationRequested();
                    _sourcesComplete = false;
                    _logger.LogWarning(ex, "failed to read native asset {Path}", path);
                }
            }
        }

        private void CollectIndexedAssets(SqpackIndexSnapshot index, LoadProgress progress)
        {
            if (!index.HasEntries)
            {
                _sourcesComplete &= index.IsAvailable;
                return;
            }

            foreach (string path in IndexedFolderPathResolver.FindTerritoryLayouts(index, _knownLayouts, _cancellationToken)
                .Where(path => !_knownLayouts.Contains(path)))
            {
                TryCollectLayoutAssets(new(0, ObjectAssetCaptureSources.TerritoryLayout, path));
            }

            progress.Report(0.15d);
            IReadOnlySet<string> sharedGroups = _sharedGroupCache.GetLoadedPaths();
            foreach (string path in IndexedFolderPathResolver.FindNumberedVariants(index, sharedGroups, _cancellationToken)
                .Where(path => !sharedGroups.Contains(path)))
            {
                TryCollectSharedGroupAssets(new(0, ObjectAssetCaptureSources.SharedGroup, path));
            }

            progress.Report(0.30d);
            (IEnumerable<string> inferredPaths, bool complete) =
                IndexedFolderPathResolver.FindSharedGroups(index, _gameData, _sharedGroupCache.GetLoadedPaths(), _logger, _cancellationToken);
            _sourcesComplete &= complete;
            foreach (string path in inferredPaths)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                TryCollectSharedGroupAssets(new(0, ObjectAssetCaptureSources.SharedGroup, path));
            }

            progress.Report(0.55d);
            _models?.CollectIndexed(index);
        }

        private void CollectWorkshopAssets(CompanyCraftSequence row)
        {
            if (row.Category == 0)
            {
                return;
            }

            for (int index = 0; index < row.CompanyCraftPart.Count; ++index)
            {
                RowRef<CompanyCraftPart> reference = row.CompanyCraftPart[index];

                if (reference.RowId == 0)
                {
                    continue;
                }

                if (reference.ValueNullable is not { } part)
                {
                    _sourcesComplete = false;
                    continue;
                }

                CollectSharedGroups(row.RowId, "company workshop",
                    GameDataAssetPathUtility.EnumerateWorkshopSharedGroupPaths(row.Category, index, part.Unknown1));
            }
        }

        private void CollectSharedGroups(uint rowId, string source, IEnumerable<string> paths)
        {
            foreach (string path in paths)
            {
                TryCollectSharedGroupAssets(new(rowId, source, path));
            }
        }

        private void CollectHousingInteriorAssets(ExcelSheet<HousingInterior>? rows)
            => _sheets.Visit(rows, row =>
            {
                if (!GameDataAssetPathUtility.TryBuildHousingInteriorSourcePath(row, out string sourcePath))
                {
                    return;
                }

                TryCollectGameDataAssetPath(new(
                    row.RowId,
                    HousingInteriorSource,
                    sourcePath));
            });

        private void TryCollectHousingFurnitureAsset(uint rowId, ushort modelKey, uint itemId, ObjectHousingArea area)
        {
            if (rowId == 0 || modelKey == 0)
            {
                return;
            }

            string path = GameDataAssetPathUtility.BuildHousingSharedGroupPath(area, modelKey);
            TryCollectSharedGroupAssets(new(rowId, ObjectAssetCaptureSources.ForFurniture(area), path), itemId);
        }

        private void CollectTerritoryZoneSharedGroupAssets(
            ExcelSheet<TerritoryType>? territories,
            ExcelSheet<PlaceName>? placeNames)
            => _sheets.Visit(territories, territory =>
            {
                var zoneSharedGroups = territory.ZoneSharedGroup.ValueNullable;

                if (zoneSharedGroups is null)
                {
                    return;
                }

                ObjectTerritoryMetadata territoryMetadata = ObjectTerritoryMetadata.FromTerritory(territory, placeNames);
                foreach (ZoneSharedGroup zoneSharedGroup in zoneSharedGroups)
                {
                    TryCollectSharedGroupAssets(new(
                        territory.RowId,
                        TerritoryZoneSharedGroupSource,
                        zoneSharedGroup.LGBSharedGroup.ToString(),
                        territoryMetadata));
                }
            });

        private void CollectTerritoryLayoutAssets(
            ExcelSheet<TerritoryType>? territories,
            ExcelSheet<PlaceName>? placeNames,
            LoadProgress progress)
            => _sheets.Visit(territories, territory => TryCollectLayoutAssets(new(
                territory.RowId,
                ObjectAssetCaptureSources.TerritoryLayout,
                GameDataAssetPathUtility.BuildTerritoryLayoutPath(territory.Bg.ExtractText()),
                ObjectTerritoryMetadata.FromTerritory(territory, placeNames))), progress);

        private void CollectCutscenePaths(IEnumerable<(uint RowId, string Path)>? rows, LoadProgress progress)
        {
            CutsceneAssetDiscovery discovery = new(_gameData, _logger);
            if (!discovery.Visit(rows, progress, CollectCutsceneReferences))
            {
                _sourcesComplete = false;
            }
        }

        private void CollectCutsceneReferences(LayoutAssetSource cutscene, IReadOnlyList<string> references)
        {
            foreach (string reference in references)
            {
                _cancellationToken.ThrowIfCancellationRequested();

                if (ObjectAssetPathRules.IsCatalogLayoutPath(reference))
                {
                    TryCollectLayoutAssets(cutscene.ForCutsceneReference(reference));
                }
                else if (ObjectAssetPathRules.IsCatalogSharedGroupPath(reference))
                {
                    TryCollectSharedGroupAssets(cutscene.ForCutsceneReference(reference));
                }
                else if (GameAssetPathRules.IsFileKind(reference, GameAssetFileKind.Avfx))
                {
                    _ = _resolvedVfxPaths?.TryMerge(reference, AssetPathSource.GameData, AssetPathContract.ParsedFileReference,
                        cutscene.VfxSearchTerms, allowIndexedPath: false);
                }
                else
                {
                    _models?.AddCutsceneReference(reference, cutscene);
                }
            }
        }

        private void TryCollectGameDataAssetPath(LayoutAssetSource source)
        {
            if (ObjectAssetPathRules.IsCatalogSharedGroupPath(source.Path))
            {
                TryCollectSharedGroupAssets(source);
                return;
            }

            _models?.AddFileReference(source);
        }

        private void TryCollectSharedGroupAssets(LayoutAssetSource source, uint furnishingId = 0)
        {
            if (!ObjectAssetPathRules.IsCatalogSharedGroupPath(source.Path))
            {
                return;
            }

            if (_sharedGroupCache.GetOrAnalyze(source.Path, _cancellationToken) is not { } sharedGroupAssets)
            {
                _sourcesComplete = false;
                return;
            }

            _vfxComplete &= sharedGroupAssets.VfxComplete;

            if (!sharedGroupAssets.Exists)
            {
                return;
            }

            _models?.AddLayout(sharedGroupAssets, source);

            if (_resolvedVfxPaths is null || sharedGroupAssets.ReferencedVfxPaths.Count == 0)
            {
                return;
            }

            IReadOnlyList<string> terms = source.VfxSearchTerms;
            if (furnishingId != 0)
            {
                _vfxComplete &= _items is not null;
                if (_items is not null && _items.TryGetRow(furnishingId, out Item item))
                {
                    terms = [..terms, item.Name.ExtractText()];
                }
            }

            _resolvedVfxPaths.MergeSharedGroupPaths(sharedGroupAssets, terms);
        }

        private void TryCollectLayoutAssets(LayoutAssetSource source)
        {
            if (string.IsNullOrWhiteSpace(source.Path))
            {
                return;
            }

            TerritoryLayoutAssetResolver.AssetInfo territoryLayoutAssets;
            try
            {
                territoryLayoutAssets = _layoutResolver.AnalyzeLayout(source.Path, _cancellationToken);
            }
            catch (Exception ex) when (ObjectAssetFileUtility.IsReadFailure(ex))
            {
                _cancellationToken.ThrowIfCancellationRequested();
                _sourcesComplete = false;
                _logger.LogWarning(ex, "failed to read territory layout {Path}", source.Path);
                return;
            }

            _vfxComplete &= territoryLayoutAssets.VfxComplete;
            _models?.AddLayout(territoryLayoutAssets, source);

            if (territoryLayoutAssets.BgObjectsComplete && source.Path.EndsWith(".lvb", StringComparison.OrdinalIgnoreCase))
            {
                _knownLayouts.Add(source.Path);
            }

            if (_resolvedVfxPaths is null || territoryLayoutAssets.ResolvedVfxPaths.Count == 0)
            {
                return;
            }

            IReadOnlyList<string> vfxSearchTerms = source.VfxSearchTerms;
            foreach (ResolvedVfxPath resolvedVfxPath in territoryLayoutAssets.ResolvedVfxPaths)
            {
                _resolvedVfxPaths.MergeKnown(resolvedVfxPath, vfxSearchTerms);
            }
        }
    }
}
