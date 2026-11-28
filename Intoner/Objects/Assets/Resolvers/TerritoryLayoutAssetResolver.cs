using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using Intoner.Objects.Models;
using Intoner.Objects.Resources;
using Intoner.Objects.Utils;
using System.Runtime.CompilerServices;

namespace Intoner.Objects.Assets;

internal sealed class TerritoryLayoutAssetResolver
{
    internal sealed class AssetInfo(
        IReadOnlyList<string> bgObjectModelPaths,
        IReadOnlyList<ResolvedVfxPath> resolvedVfxPaths,
        AssetReferenceSources sources,
        bool bgObjectsComplete = true,
        bool vfxComplete = true) : LayoutAssetInfo(bgObjectModelPaths, sources, bgObjectsComplete, vfxComplete)
    {
        public IReadOnlyList<ResolvedVfxPath> ResolvedVfxPaths { get; } = resolvedVfxPaths;
    }

    private readonly IObjectAssetFiles _gameData;
    private readonly IObjectAssetSharedGroupCache _sharedGroupCache;
    private readonly Dictionary<string, AssetInfo> _layouts = new(StringComparer.OrdinalIgnoreCase);
    private readonly VfxTimelineReferenceCache _timelineReferenceCache = new();
    private readonly TmbVfxReferenceReader _timelineReader;
    private readonly LayoutDiscoveryMode _mode;
    private readonly Dictionary<string, AssetDependencyPaths> _environments = new(StringComparer.OrdinalIgnoreCase);

    public TerritoryLayoutAssetResolver(IObjectAssetFiles gameData, IObjectAssetSharedGroupCache sharedGroupCache,
        TmbVfxReferenceReader? timelineReader = null, LayoutDiscoveryMode mode = LayoutDiscoveryMode.ModelsAndVfx)
    {
        _gameData = gameData;
        _sharedGroupCache = sharedGroupCache;
        _timelineReader = timelineReader ?? new(gameData);
        _mode = mode;
    }

    public static AssetInfo AnalyzeLayout(IObjectAssetFiles gameData, string territoryLayoutPath, CancellationToken cancellationToken = default)
        => new TerritoryLayoutAssetResolver(gameData, ObjectAssetSharedGroupCache.ForDiscovery(gameData))
            .AnalyzeLayout(territoryLayoutPath, cancellationToken);

    public AssetInfo AnalyzeLayout(string territoryLayoutPath, CancellationToken cancellationToken = default)
        => AnalyzeLayout(territoryLayoutPath, cancellationToken, allowPartial: false);

    private AssetInfo AnalyzeLayout(string territoryLayoutPath, CancellationToken cancellationToken, bool allowPartial)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string normalizedPath = ObjectResolvedPath.FromGamePath(territoryLayoutPath).Path;

        if (!ObjectAssetPathRules.IsCatalogLayoutPath(normalizedPath))
        {
            return new AssetInfo([], [], AssetReferenceSources.Empty, bgObjectsComplete: false, vfxComplete: false);
        }

        if (_layouts.TryGetValue(normalizedPath, out AssetInfo? cached))
        {
            return cached;
        }

        using ObjectAssetFileData file = _gameData.ReadFile(normalizedPath, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        AssetInfo assets = file.Data is null
            ? new AssetInfo([], [], AssetReferenceSources.Empty, bgObjectsComplete: file.IsComplete, vfxComplete: file.IsComplete)
            : new TerritoryLayoutAssetCollector(this, cancellationToken).Collect(normalizedPath, file, allowPartial);

        if (assets.IsComplete)
        {
            _layouts.Add(normalizedPath, assets);
        }

        return assets;
    }

    private sealed class TerritoryLayoutAssetCollector(TerritoryLayoutAssetResolver resolver, CancellationToken cancellationToken)
    {
        private readonly IObjectAssetFiles _gameData = resolver._gameData;
        private readonly CancellationToken _cancellationToken = cancellationToken;
        private readonly List<string> _bgObjectModelPaths = [];
        private readonly BgColliderDefinitionSet _colliderDefinitions = new();
        private readonly AssetReferenceSources.Builder _sources = new();
        private readonly IObjectAssetSharedGroupCache _sharedGroupCache = resolver._sharedGroupCache;
        private readonly HashSet<string> _seenSharedGroups = new(StringComparer.OrdinalIgnoreCase);
        private readonly ResolvedVfxPaths _resolvedVfxPaths = new(resolver._gameData);
        private readonly HashSet<string> _seenBgObjectModels = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _seenLayerGroups = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _seenEnvironments = new(StringComparer.OrdinalIgnoreCase);
        private bool _bgObjectsComplete;
        private bool _vfxComplete;

        public AssetInfo Collect(string territoryLayoutPath, ObjectAssetFileData file, bool allowPartial)
        {
            _bgObjectsComplete = _vfxComplete = file.IsComplete;
            try
            {
                CollectSections(territoryLayoutPath, file.Data.GetValueOrDefault().Span,
                    territoryLayoutPath.EndsWith(".lvb", StringComparison.OrdinalIgnoreCase) ? LayoutFileReader.SceneSection : LayoutFileReader.LayerGroupSection);
            }
            catch (Exception ex) when (allowPartial && ObjectAssetFileUtility.IsReadFailure(ex))
            {
                _bgObjectsComplete = false;
                _vfxComplete = false;
            }

            _cancellationToken.ThrowIfCancellationRequested();
            return new AssetInfo(
                _bgObjectModelPaths,
                _resolvedVfxPaths.BuildSnapshot(),
                _sources.Build(),
                _bgObjectsComplete,
                _vfxComplete) { ColliderDefinitions = _colliderDefinitions.Build() };
        }

        private void CollectSections(string sourcePath, ReadOnlySpan<byte> fileData, uint sectionMagic)
        {
            LayoutFileReader file = new(fileData, sourcePath);
            bool found = file.VisitSections((reader, magic) =>
            {
                if (magic == LayoutFileReader.SceneSection)
                {
                    FileSceneHeader sceneHeader = reader.Read<FileSceneHeader>(0);
                    reader.VisitSceneInstances(CollectInstance, _cancellationToken);
                    CollectReferencedLayerGroups(reader, sceneHeader);
                    if (resolver._mode == LayoutDiscoveryMode.ModelsOnly)
                    {
                        return;
                    }

                    try
                    {
                        CollectEnvironments(reader, sceneHeader);
                    }
                    catch (Exception ex) when (ObjectAssetFileUtility.IsReadFailure(ex))
                    {
                        _cancellationToken.ThrowIfCancellationRequested();
                        _vfxComplete = false;
                    }

                    try
                    {
                        CollectSceneTimelines(reader, sceneHeader);
                    }
                    catch (Exception ex) when (ObjectAssetFileUtility.IsReadFailure(ex))
                    {
                        _cancellationToken.ThrowIfCancellationRequested();
                        _vfxComplete = false;
                    }
                }
                else
                {
                    reader.VisitLayerGroup(0, CollectInstance, _cancellationToken);
                }
            }, _cancellationToken, sectionMagic);

            _bgObjectsComplete &= found;
            _vfxComplete &= found;
        }

        private void CollectEnvironments(LayoutFileReader reader, in FileSceneHeader scene)
        {
            if (scene.OffsetGeneral == 0)
            {
                return;
            }

            int generalOffset = reader.RelativeOffset(0, scene.OffsetGeneral, Unsafe.SizeOf<FileSceneGeneral>());
            FileSceneGeneral general = reader.Read<FileSceneGeneral>(generalOffset);
            int entries = reader.ArrayOffset<FileSceneEnvSpace>(generalOffset, general.OffsetEnvSpaces, general.NumEnvSpaces);
            for (int index = 0; index < general.NumEnvSpaces; ++index)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                int offset = entries + index * Unsafe.SizeOf<FileSceneEnvSpace>();
                FileSceneEnvSpace environment = reader.Read<FileSceneEnvSpace>(offset);

                if (environment.Slot >= 8)
                {
                    continue;
                }

                try
                {
                    CollectEnvironment(reader, offset, environment.OffsetPathEnvb);
                }
                catch (Exception ex) when (ObjectAssetFileUtility.IsReadFailure(ex))
                {
                    _cancellationToken.ThrowIfCancellationRequested();
                    _vfxComplete = false;
                }
            }
        }

        private void CollectEnvironment(LayoutFileReader reader, int origin, int pathOffset)
        {
            string path = reader.ReadGamePath(origin, pathOffset);

            if (path.Length == 0 || _seenEnvironments.Contains(path))
            {
                return;
            }

            if (!path.EndsWith(".envb", StringComparison.OrdinalIgnoreCase))
            {
                throw reader.Invalid("invalid environment path");
            }

            if (!resolver._environments.TryGetValue(path, out AssetDependencyPaths references))
            {
                using ObjectAssetFileData file = _gameData.ReadFile(path, _cancellationToken);
                references = new(file.Data is { } data
                    ? EnvironmentVfxReferenceReader.Collect(data.Span, path, _cancellationToken) : [], file.IsComplete);
                _cancellationToken.ThrowIfCancellationRequested();

                if (references.IsComplete)
                {
                    resolver._environments.Add(path, references);
                }
            }

            _vfxComplete &= references.IsComplete;

            if (references.IsComplete)
            {
                _seenEnvironments.Add(path);
            }

            foreach (string vfxPath in references.Paths)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                _ = _resolvedVfxPaths.TryMerge(vfxPath, AssetPathSource.GameData, AssetPathContract.ParsedFileReference, ["environment", path]);
            }
        }

        private void CollectReferencedLayerGroups(LayoutFileReader reader, in FileSceneHeader sceneHeader)
        {
            int arrayOffset = reader.ArrayOffset<int>(
                0, sceneHeader.OffsetLayerGroupResources, sceneHeader.NumLayerGroupResources);
            for (int i = 0; i < sceneHeader.NumLayerGroupResources; i++)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                int pathOffset = reader.Read<int>(arrayOffset + (long)i * sizeof(int));
                CollectReferencedLayerGroup(reader, arrayOffset, pathOffset);
            }
        }

        private void CollectReferencedLayerGroup(LayoutFileReader reader, int arrayOffset, int pathOffset)
        {
            try
            {
                string layoutGroupPath = ObjectResolvedPath.FromGamePath(
                    reader.ReadString(reader.RelativeOffset(arrayOffset, pathOffset, 1))).Path;

                if (!layoutGroupPath.EndsWith(".lgb", StringComparison.OrdinalIgnoreCase) || _seenLayerGroups.Contains(layoutGroupPath))
                {
                    return;
                }

                AssetInfo assets = resolver.AnalyzeLayout(layoutGroupPath, _cancellationToken, allowPartial: true);
                _bgObjectsComplete &= assets.BgObjectsComplete;
                _vfxComplete &= assets.VfxComplete;

                if (assets.IsComplete)
                {
                    _seenLayerGroups.Add(layoutGroupPath);
                }

                MergeLayoutModels(assets);

                foreach (ResolvedVfxPath vfx in assets.ResolvedVfxPaths)
                {
                    _resolvedVfxPaths.MergeKnown(vfx);
                }
            }
            catch (Exception ex) when (ObjectAssetFileUtility.IsReadFailure(ex))
            {
                _cancellationToken.ThrowIfCancellationRequested();
                _bgObjectsComplete = false;
                _vfxComplete = false;
            }
        }

        private void CollectInstance(LayoutFileReader reader, int instanceOffset, FileLayerGroupInstance instance)
        {
            try
            {
                switch (instance.Type)
                {
                    case InstanceType.BgPart when resolver._mode != LayoutDiscoveryMode.VfxOnly:
                        CollectBgPart(reader, instanceOffset);
                        break;
                    case InstanceType.EnvSpace when resolver._mode != LayoutDiscoveryMode.ModelsOnly:
                        var environment = reader.Read<FileLayerGroupInstanceEnvSpace>(instanceOffset);
                        CollectEnvironment(reader, instanceOffset, environment.OffsetPathEnvb);
                        break;
                    case InstanceType.Vfx when resolver._mode != LayoutDiscoveryMode.ModelsOnly:
                        CollectVfx(reader, instanceOffset);
                        break;
                    case InstanceType.SharedGroup:
                    case InstanceType.HelperObject:
                        CollectSharedGroup(reader, instanceOffset);
                        break;
                }
            }
            catch (Exception ex) when (ObjectAssetFileUtility.IsReadFailure(ex))
            {
                _cancellationToken.ThrowIfCancellationRequested();
                _bgObjectsComplete &= instance.Type is InstanceType.Vfx or InstanceType.EnvSpace;
                _vfxComplete &= instance.Type == InstanceType.BgPart;
            }
        }

        private void CollectBgPart(LayoutFileReader reader, int instanceOffset)
        {
            FileLayerGroupInstanceBgPart bgPart = reader.Read<FileLayerGroupInstanceBgPart>(instanceOffset);
            string modelPath = reader.ReadGamePath(instanceOffset, bgPart.OffsetPathMdl);

            if (!ObjectAssetPathRules.IsCatalogModelPath(modelPath)
             || (!_seenBgObjectModels.Contains(modelPath) && !_gameData.FileExists(modelPath)))
            {
                return;
            }

            _sources.Add(modelPath, reader.FilePath);
            try
            {
                _colliderDefinitions.Read(reader, instanceOffset, bgPart, modelPath);
            }
            catch (InvalidDataException)
            {
                _bgObjectsComplete = false;
            }

            if (_seenBgObjectModels.Add(modelPath))
            {
                _bgObjectModelPaths.Add(modelPath);
            }
        }

        private void CollectVfx(LayoutFileReader reader, int instanceOffset)
        {
            FileLayerGroupInstanceVfx vfx = reader.Read<FileLayerGroupInstanceVfx>(instanceOffset);
            _ = _resolvedVfxPaths.TryMerge(reader.ReadOptionalString(instanceOffset, vfx.OffsetPath), AssetPathSource.GameData,
                AssetPathContract.ParsedFileReference, SearchTermUtility.BuildStableTerms("layout vfx", reader.FilePath,
                    reader.ReadOptionalString(instanceOffset, vfx.Base.OffsetName)), evidence: RuntimeVfxEvidence.LayoutInstance);
        }

        private void CollectSharedGroup(LayoutFileReader reader, int instanceOffset)
        {
            FileLayerGroupInstanceSharedGroup sharedGroup = reader.Read<FileLayerGroupInstanceSharedGroup>(instanceOffset);
            string sharedGroupPath = reader.ReadGamePath(instanceOffset, sharedGroup.OffsetPath);

            if (!ObjectAssetPathRules.IsCatalogSharedGroupPath(sharedGroupPath) || _seenSharedGroups.Contains(sharedGroupPath))
            {
                return;
            }

            if (_sharedGroupCache.GetOrAnalyze(sharedGroupPath, _cancellationToken) is not { } sharedGroupAssets)
            {
                _bgObjectsComplete = false;
                _vfxComplete = false;
                return;
            }

            _bgObjectsComplete &= sharedGroupAssets.BgObjectsComplete;
            _vfxComplete &= sharedGroupAssets.VfxComplete;

            if (sharedGroupAssets.IsComplete)
            {
                _seenSharedGroups.Add(sharedGroupPath);
            }

            MergeLayoutModels(sharedGroupAssets, reader.FilePath);
            if (sharedGroupAssets.ReferencedVfxPaths.Count > 0)
            {
                _resolvedVfxPaths.MergeSharedGroupPaths(sharedGroupAssets, [reader.FilePath]);
            }
        }

        private void MergeLayoutModels(LayoutAssetInfo assets, string? parentPath = null)
        {
            foreach (string modelPath in assets.BgObjectModelPaths)
            {
                _cancellationToken.ThrowIfCancellationRequested();

                if (parentPath is not null)
                {
                    _sources.Add(modelPath, parentPath);
                }

                _sources.Add(modelPath, assets.Sources[modelPath]);

                if (_seenBgObjectModels.Add(modelPath))
                {
                    _bgObjectModelPaths.Add(modelPath);
                }
            }

            foreach (IReadOnlyList<BgColliderDefinition> definitions in assets.ColliderDefinitions.Values)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                _colliderDefinitions.AddRange(definitions);
            }
        }

        private void CollectSceneTimelines(LayoutFileReader reader, in FileSceneHeader sceneHeader)
        {
            if (sceneHeader.OffsetTimelines == 0)
            {
                return;
            }

            int listOffset = reader.RelativeOffset(0, sceneHeader.OffsetTimelines, Unsafe.SizeOf<FileSceneTimelineList>());
            FileSceneTimelineList timelines = reader.Read<FileSceneTimelineList>(listOffset);
            int arrayOffset = reader.ArrayOffset<FileSceneTimeline>(listOffset, timelines.OffsetEntries, timelines.NumEntries);
            for (int i = 0; i < timelines.NumEntries; i++)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                int timelineOffset = arrayOffset + i * Unsafe.SizeOf<FileSceneTimeline>();
                FileSceneTimeline timeline = reader.Read<FileSceneTimeline>(timelineOffset);
                try
                {
                    CollectSceneTimeline(reader, timelineOffset, timeline);
                }
                catch (Exception ex) when (ObjectAssetFileUtility.IsReadFailure(ex))
                {
                    _cancellationToken.ThrowIfCancellationRequested();
                    _vfxComplete = false;
                }
            }
        }

        private void CollectSceneTimeline(LayoutFileReader reader, int timelineOffset, in FileSceneTimeline timeline)
        {
            if (GameDataAssetPathUtility.TryBuildActionTimelinePath(
                    reader.ReadOptionalString(timelineOffset, timeline.OffsetActionTimelineKey), out string actionTimelinePath))
            {
                TmbVfxReferenceCollection references = resolver._timelineReferenceCache
                    .Get(resolver._timelineReader, actionTimelinePath, _cancellationToken);
                MergeTimelineReferences(references, SearchTermUtility.BuildStableTerms("layout timeline", reader.FilePath, actionTimelinePath));
            }

            if (timeline.OffsetTmlb == 0)
            {
                return;
            }

            ReadOnlySpan<byte> tmlbData = reader.ReadEmbeddedTimeline(timelineOffset, timeline.OffsetTmlb);

            if (!resolver._timelineReader.TryCollectReferences(tmlbData, out TmbVfxReferenceCollection collection, _cancellationToken))
            {
                _vfxComplete = false;
                return;
            }

            MergeTimelineReferences(collection, SearchTermUtility.BuildStableTerms("layout timeline", reader.FilePath, "embedded tmlb"));
        }

        private void MergeTimelineReferences(TmbVfxReferenceCollection collection, IReadOnlyList<string> searchTerms)
            => _vfxComplete &= _resolvedVfxPaths.MergeTimelinePaths(collection,
                new(RuntimeVfxEvidence.LayoutTimeline, searchTerms), _cancellationToken);
    }
}
