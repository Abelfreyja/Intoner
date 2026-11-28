using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using Intoner.Objects.Models;
using Intoner.Objects.Resources;
using Intoner.Objects.Utils;
using System.Numerics;

namespace Intoner.Objects.Assets;

internal sealed class SharedGroupAssetResolver(IObjectAssetFiles gameData, LayoutDiscoveryMode mode)
{
    private enum ReadPurpose
    {
        Discovery,
        Preview,
        Dependencies,
    }

    private readonly IObjectAssetFiles _gameData = gameData;
    private readonly LayoutDiscoveryMode _mode = mode;
    private readonly ReadPurpose _purpose = ReadPurpose.Discovery;
    private readonly Dictionary<string, SharedGroupFile> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _existingPaths = new(StringComparer.OrdinalIgnoreCase);

    public SharedGroupAssetResolver(IObjectAssetFiles gameData) : this(gameData, LayoutDiscoveryMode.ModelsAndVfx)
        => _purpose = ReadPurpose.Preview;

    public IReadOnlyCollection<string> LoadedPaths => _files.Keys;

    public SharedGroupAssetInfo AnalyzeSharedGroup(string sharedGroupPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string normalizedPath = ObjectResolvedPath.FromGamePath(sharedGroupPath).Path;

        if (!ObjectAssetPathRules.IsCatalogSharedGroupPath(normalizedPath))
        {
            return new SharedGroupAssetInfo([], [], [], [], [], AssetReferenceSources.Empty,
                bgObjectsComplete: false, vfxComplete: false, exists: false);
        }

        return AnalyzeNormalizedSharedGroup(normalizedPath, cancellationToken);
    }

    public SharedGroupAssetInfo AnalyzeNormalizedSharedGroup(string normalizedPath, CancellationToken cancellationToken)
    {
        bool exists = FileExists(normalizedPath);
        cancellationToken.ThrowIfCancellationRequested();
        return exists
            ? new SharedGroupAssetCollector(this, cancellationToken).CollectGame(normalizedPath)
            : SharedGroupAssetInfo.Missing;
    }

    public static AssetDependencyPaths AnalyzeSharedGroupDependencies(
        IObjectAssetFiles gameData,
        string requestedSharedGroupPath,
        ObjectResolvedPath effectivePath,
        CancellationToken cancellationToken = default)
        => AnalyzeSharedGroupDependencies(gameData, requestedSharedGroupPath, effectivePath, includeWallpaperModel: false, cancellationToken).Dependencies;

    public static (AssetDependencyPaths Dependencies, string WallpaperModelPath) AnalyzeSharedGroupDependencies(
        IObjectAssetFiles gameData,
        string requestedSharedGroupPath,
        ObjectResolvedPath effectivePath,
        bool includeWallpaperModel,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string normalizedRequestedPath = ObjectResolvedPath.FromGamePath(requestedSharedGroupPath).Path;

        if (!GameAssetPathRules.IsFileKind(normalizedRequestedPath, GameAssetFileKind.Sgb))
        {
            return (AssetDependencyPaths.Empty, string.Empty);
        }

        if (effectivePath.Kind == ObjectResolvedPathKind.GamePath && !gameData.FileExists(effectivePath.Path))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return (AssetDependencyPaths.Empty, string.Empty);
        }

        SharedGroupFile? file = ReadSharedGroupFile(gameData, LayoutDiscoveryMode.ModelsAndVfx, ReadPurpose.Dependencies, effectivePath,
            cancellationToken, includeWallpaperModel, out string wallpaperModelPath);
        cancellationToken.ThrowIfCancellationRequested();
        return file is null ? (AssetDependencyPaths.Incomplete, string.Empty)
            : (new AssetDependencyPaths(file.Dependencies, file.IsComplete), wallpaperModelPath);
    }

    private bool FileExists(string path)
    {
        if (_existingPaths.Contains(path))
        {
            return true;
        }

        bool exists = _gameData.FileExists(path);

        if (exists)
        {
            _existingPaths.Add(path);
        }

        return exists;
    }

    private SharedGroupFile? GetSharedGroupFile(string path, CancellationToken cancellationToken)
    {
        if (_files.TryGetValue(path, out SharedGroupFile? file))
        {
            return file;
        }

        file = ReadSharedGroupFile(_gameData, _mode, _purpose, ObjectResolvedPath.FromGamePath(path),
            cancellationToken, includeWallpaperModel: false, out _);

        if (file is { IsComplete: true })
        {
            _files.Add(path, file);
        }

        return file;
    }

    private static SharedGroupFile? ReadSharedGroupFile(IObjectAssetFiles gameData, LayoutDiscoveryMode mode, ReadPurpose purpose,
        ObjectResolvedPath effectivePath, CancellationToken cancellationToken, bool includeWallpaperModel, out string wallpaperModelPath)
    {
        cancellationToken.ThrowIfCancellationRequested();
        wallpaperModelPath = string.Empty;
        try
        {
            using ObjectAssetFileData file = ObjectAssetFileUtility.ReadResolvedFile(gameData, effectivePath, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            if (file.Data is not { } bytes)
            {
                return null;
            }

            LayoutFileReader reader = new(bytes.Span, effectivePath.Path);

            if (reader.Read<FileHeader>(0).Magic != LayoutFileReader.SharedGroupMagic)
            {
                return null;
            }

            bool collectDependencies = purpose == ReadPurpose.Dependencies;
            bool collectPreview = purpose == ReadPurpose.Preview;
            HashSet<string>? dependencies = collectDependencies ? new(StringComparer.OrdinalIgnoreCase) : null;
            List<SharedGroupInstance>? instances = null;
            BgColliderDefinitionSet? colliders = null;
            List<Matrix4x4>? previewTransforms = null;
            bool bgObjectsComplete = file.IsComplete;
            bool vfxComplete = file.IsComplete;
            HousingMaterialUtility.WallpaperSlots wallpaper = default;
            byte dependencyWallpaperId = includeWallpaperModel ? HousingMaterialUtility.GetWallpaperInstanceId(reader, cancellationToken) : (byte)0;
            string dependencyWallpaperPath = string.Empty;
            LayoutInstanceVisitor collectInstance = CollectInstance;
            bool hasScene = reader.VisitSections((scene, _) =>
            {
                scene.VisitSceneInstances(collectInstance, cancellationToken);

                if (collectPreview)
                {
                    wallpaper.VisitScene(scene);
                }
            }, cancellationToken, LayoutFileReader.SceneSection);
            wallpaperModelPath = dependencyWallpaperPath;
            return new(instances is null ? [] : instances, previewTransforms, colliders?.ToArray() ?? [], dependencies?.ToArray() ?? [],
                wallpaper.InstanceId, hasScene && bgObjectsComplete, hasScene && vfxComplete);

            void CollectInstance(LayoutFileReader scene, int offset, FileLayerGroupInstance instance)
            {
                int pathOffset;
                FileLayerGroupInstanceBgPart bg = default;
                GameAssetFileKind kind;
                bool autoPlay = false;
                string path;
                try
                {
                    switch (instance.Type)
                    {
                        case InstanceType.BgPart when mode != LayoutDiscoveryMode.VfxOnly:
                            bg = scene.Read<FileLayerGroupInstanceBgPart>(offset);
                            pathOffset = bg.OffsetPathMdl;
                            kind = GameAssetFileKind.Mdl;
                            break;
                        case InstanceType.SharedGroup or InstanceType.HelperObject:
                            pathOffset = scene.Read<FileLayerGroupInstanceSharedGroup>(offset).OffsetPath;
                            kind = GameAssetFileKind.Sgb;
                            break;
                        case InstanceType.Vfx when mode != LayoutDiscoveryMode.ModelsOnly:
                            FileLayerGroupInstanceVfx vfx = scene.Read<FileLayerGroupInstanceVfx>(offset);
                            pathOffset = vfx.OffsetPath;
                            kind = GameAssetFileKind.Avfx;
                            autoPlay = vfx.IsAutoPlay != 0;
                            break;
                        case InstanceType.Sound when collectDependencies:
                            pathOffset = scene.Read<FileLayerGroupInstanceSound>(offset).OffsetPath;
                            kind = GameAssetFileKind.Scd;
                            break;
                        case InstanceType.Light when collectDependencies:
                            pathOffset = scene.Read<FileLayerGroupInstanceLight>(offset).OffsetTexturePath;
                            kind = GameAssetFileKind.Tex;
                            break;
                        default:
                            return;
                    }
                    path = scene.ReadGamePath(offset, pathOffset);
                }
                catch (InvalidDataException)
                {
                    bgObjectsComplete &= instance.Type == InstanceType.Vfx;
                    vfxComplete &= instance.Type == InstanceType.BgPart;
                    return;
                }

                if (instance.Type == InstanceType.BgPart)
                {
                    CollectCollider(scene, offset, bg, path);
                }

                if (path.Length == 0 || !GameAssetPathRules.IsFileKind(path, kind))
                {
                    return;
                }

                dependencies?.Add(path);

                if (!collectDependencies)
                {
                    (instances ??= []).Add(new(path, kind, instance.Key, autoPlay));
                }
                else if (dependencyWallpaperId != 0 && instance.Key == dependencyWallpaperId && kind == GameAssetFileKind.Mdl
                    && dependencyWallpaperPath.Length == 0)
                {
                    dependencyWallpaperPath = path;
                }

                if (collectPreview)
                {
                    (previewTransforms ??= []).Add(kind is GameAssetFileKind.Mdl or GameAssetFileKind.Sgb
                        ? BuildPreviewTransform(instance.Transform) : Matrix4x4.Identity);
                }
            }

            void CollectCollider(LayoutFileReader scene, int offset, in FileLayerGroupInstanceBgPart bg, string modelPath)
            {
                try
                {
                    if (!collectDependencies && ObjectAssetPathRules.IsCatalogModelPath(modelPath))
                    {
                        (colliders ??= new()).Read(scene, offset, bg, modelPath);
                    }
                    else if (bg.ColliderType == FileLayerGroupInstanceBgPart.Collider.Mesh)
                    {
                        string pcb = scene.ReadGamePath(offset, bg.OffsetPathPcb);

                        if (GameAssetPathRules.IsFileKind(pcb, GameAssetFileKind.Pcb))
                        {
                            dependencies?.Add(pcb);
                        }
                        else
                        {
                            bgObjectsComplete = false;
                        }
                    }
                }
                catch (InvalidDataException)
                {
                    bgObjectsComplete = false;
                }
            }
        }
        catch (Exception ex) when (ObjectAssetFileUtility.IsReadFailure(ex)
                               || ex is ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    private sealed record SharedGroupFile(
        IReadOnlyList<SharedGroupInstance> Instances,
        List<Matrix4x4>? PreviewTransforms,
        IReadOnlyList<BgColliderDefinition> ColliderDefinitions,
        IReadOnlyList<string> Dependencies,
        byte WallpaperInstanceId,
        bool BgObjectsComplete,
        bool VfxComplete)
    {
        public bool IsComplete => BgObjectsComplete && VfxComplete;
    }

    private readonly record struct SharedGroupInstance(string Path, GameAssetFileKind Kind, uint Id, bool AutoPlay);

    private sealed class SharedGroupAssetCollector(
        SharedGroupAssetResolver resolver,
        CancellationToken cancellationToken = default)
    {
        private readonly SharedGroupAssetResolver _resolver = resolver;
        private readonly CancellationToken _cancellationToken = cancellationToken;
        private readonly BgColliderDefinitionSet _colliderDefinitions = new();
        private List<PreviewModelInfo>? _previewModels;
        private List<string>? _bgObjectModelPaths;
        private List<string>? _nestedSharedGroupPaths;
        private List<string>? _autoplayVfxPaths;
        private List<string>? _referencedVfxPaths;
        private HashSet<string>? _seenNestedSharedGroupPaths;
        private HashSet<string>? _seenAutoplayVfxPaths;
        private readonly HashSet<string> _recursionStack = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, SharedGroupFile?> _loadedSharedGroups = new(StringComparer.OrdinalIgnoreCase);
        private readonly AssetReferenceSources.Builder _sources = new();
        private bool _bgObjectsComplete = true;
        private bool _vfxComplete = true;

        public SharedGroupAssetInfo CollectGame(string sharedGroupPath)
        {
            CollectGameSharedGroupAssets(sharedGroupPath, Matrix4x4.Identity);
            _cancellationToken.ThrowIfCancellationRequested();
            return new SharedGroupAssetInfo(
                _previewModels is null ? [] : _previewModels,
                _bgObjectModelPaths is null ? [] : _bgObjectModelPaths,
                _nestedSharedGroupPaths is null ? [] : _nestedSharedGroupPaths,
                _autoplayVfxPaths is null ? [] : _autoplayVfxPaths,
                _referencedVfxPaths is null ? [] : _referencedVfxPaths,
                _sources.Build(),
                _bgObjectsComplete,
                _vfxComplete) { ColliderDefinitions = _colliderDefinitions.Build() };
        }

        private void CollectGameSharedGroupAssets(string sharedGroupPath, Matrix4x4 parentTransform)
        {
            if (!_recursionStack.Add(sharedGroupPath))
            {
                return;
            }

            try
            {
                if (!_loadedSharedGroups.TryGetValue(sharedGroupPath, out SharedGroupFile? file))
                {
                    file = _resolver.GetSharedGroupFile(sharedGroupPath, _cancellationToken);
                    _bgObjectsComplete &= file is { BgObjectsComplete: true };
                    _vfxComplete &= file is { VfxComplete: true };

                    if (file is not null)
                    {
                        _colliderDefinitions.AddRange(file.ColliderDefinitions);
                    }

                    _loadedSharedGroups.Add(sharedGroupPath, file);
                }

                CollectLoadedSharedGroupAssets(file, parentTransform);
            }
            finally
            {
                _recursionStack.Remove(sharedGroupPath);
            }
        }

        private void CollectLoadedSharedGroupAssets(SharedGroupFile? file, Matrix4x4 parentTransform)
        {
            _cancellationToken.ThrowIfCancellationRequested();

            if (file is null)
            {
                return;
            }

            byte wallpaperInstanceId = _recursionStack.Count == 1 ? file.WallpaperInstanceId : (byte)0;
            for (int i = 0; i < file.Instances.Count; ++i)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                SharedGroupInstance instance = file.Instances[i];
                switch (instance.Kind)
                {
                    case GameAssetFileKind.Mdl:
                        CollectBgObject(instance.Path, WorldTransform(i), wallpaperInstanceId != 0 && instance.Id == wallpaperInstanceId);
                        break;
                    case GameAssetFileKind.Sgb:
                        CollectNestedSharedGroup(instance.Path, WorldTransform(i));
                        break;
                    case GameAssetFileKind.Avfx:
                        CollectVfx(instance.Path, instance.AutoPlay);
                        break;
                }
            }

            Matrix4x4 WorldTransform(int index)
                => file.PreviewTransforms is { } transforms ? transforms[index] * parentTransform : default;
        }

        private void CollectBgObject(string modelPath, Matrix4x4 worldTransform, bool wallpaperSurface)
        {
            if (!ObjectAssetPathRules.IsCatalogModelPath(modelPath) || !_resolver.FileExists(modelPath))
            {
                return;
            }

            if (_resolver._purpose == ReadPurpose.Preview)
            {
                (_previewModels ??= []).Add(new PreviewModelInfo(modelPath, worldTransform, wallpaperSurface ? (ushort)0 : null));
            }

            if (ObjectAssetPathRules.IsBgObjectModelPath(modelPath) && _sources.Add(modelPath, _recursionStack))
            {
                (_bgObjectModelPaths ??= []).Add(modelPath);
            }
        }

        private void CollectNestedSharedGroup(string sharedGroupPath, Matrix4x4 worldTransform)
        {
            if (!ObjectAssetPathRules.IsCatalogSharedGroupPath(sharedGroupPath) || !_resolver.FileExists(sharedGroupPath))
            {
                return;
            }

            if ((_seenNestedSharedGroupPaths ??= new(StringComparer.OrdinalIgnoreCase)).Add(sharedGroupPath))
            {
                (_nestedSharedGroupPaths ??= []).Add(sharedGroupPath);
            }

            CollectGameSharedGroupAssets(sharedGroupPath, worldTransform);
        }

        private void CollectVfx(string vfxPath, bool autoPlay)
        {
            if (!_resolver.FileExists(vfxPath))
            {
                return;
            }

            if (_sources.Add(vfxPath, _recursionStack))
            {
                (_referencedVfxPaths ??= []).Add(vfxPath);
            }

            if (autoPlay && (_seenAutoplayVfxPaths ??= new(StringComparer.OrdinalIgnoreCase)).Add(vfxPath))
            {
                (_autoplayVfxPaths ??= []).Add(vfxPath);
            }
        }
    }

    private static Matrix4x4 BuildPreviewTransform(FileLayerGroupTransform transform)
    {
        Vector3 translation = transform.Translation;
        Vector3 rotation = transform.Rotation;
        Vector3 scale = transform.Scale;
        rotation = NumericsUtility.IsFinite(rotation) ? rotation : Vector3.Zero;

        scale = new Vector3(
            NormalizeScaleComponent(scale.X),
            NormalizeScaleComponent(scale.Y),
            NormalizeScaleComponent(scale.Z));

        return Matrix4x4.CreateScale(scale)
             * Matrix4x4.CreateRotationX(rotation.X)
             * Matrix4x4.CreateRotationY(rotation.Y)
             * Matrix4x4.CreateRotationZ(rotation.Z)
             * Matrix4x4.CreateTranslation(translation);
    }

    private static float NormalizeScaleComponent(float value)
        => !float.IsFinite(value) || NumericsUtility.IsNearlyZero(value, 0.0001f)
            ? 1f
            : value;
}
