using Intoner.Objects.Resources;
using System.Collections.Immutable;

namespace Intoner.Objects.Assets;

internal readonly record struct AssetDependencyPaths(IReadOnlyList<string> Paths, bool IsComplete = true)
{
    public string? WallpaperModelPath { get; init; }
    public static AssetDependencyPaths Empty { get; } = new([]);
    public static AssetDependencyPaths Incomplete { get; } = new([], false);

    public IEnumerable<string> NormalizedPaths(CancellationToken cancellationToken)
    {
        foreach (string path in Paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ObjectResourcePathUtility.TryNormalizeSupportedGamePath(path, out string normalized))
                yield return normalized;
        }
    }

    public AssetDependencyPaths WithReadStatus(bool complete)
        => complete ? this : this with { IsComplete = false };
}

internal readonly record struct AssetFeatures(bool? Sound, MaterialEmissionSupport Emission, bool IsComplete);

internal sealed class ObjectAssetDependencyResolver(IObjectAssetFiles gameData)
{
    private readonly IObjectAssetFiles _gameData = gameData;

    public AssetFeatures InspectFeatures(string rootPath, ObjectCollectionResolveData? collection, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string root = ObjectResolvedPath.FromGamePath(rootPath).Path;
        GameAssetFileKind rootKind = GameAssetPathRules.ClassifyNormalizedFilePath(root);
        HashSet<string> visited = new(StringComparer.OrdinalIgnoreCase) { root };
        Queue<(string Path, GameAssetFileKind Kind)> pending = new();
        pending.Enqueue((root, rootKind));
        HashSet<ObjectResolvedPath>? resolvedMaterials = null;
        bool? sound = false;
        bool materialsComplete = true;
        MaterialEmissionSupport emission = MaterialEmissionSupport.None;
        while (pending.TryDequeue(out var next))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (path, kind) = next;
            bool needSound = sound != true;

            if (kind == GameAssetFileKind.Avfx && !needSound)
                continue;

            ObjectResolvedPath resolved = collection is not null && collection.TryResolvePath(path, out ObjectResolvedPath replacement)
                ? replacement : ObjectResolvedPath.FromGamePath(path);

            if (kind == GameAssetFileKind.Mtrl)
            {
                if (collection is { Redirects.Count: > 0 } && !(resolvedMaterials ??= []).Add(resolved))
                    continue;

                var (support, complete) = MaterialFile.ReadEmission(_gameData, resolved, cancellationToken);
                materialsComplete &= complete;
                if (support > emission)
                    emission = support;

                continue;
            }

            AssetDependencyPaths dependencies = kind switch
            {
                GameAssetFileKind.Mdl => ObjectMaterialPathUtility.ReadStaticMaterialPaths(_gameData, resolved, cancellationToken),
                _ => ReadDependencies(path, resolved, cancellationToken),
            };

            if (!dependencies.IsComplete)
            {
                if (kind != GameAssetFileKind.Mdl && needSound)
                    sound = null;

                if (kind != GameAssetFileKind.Avfx)
                    materialsComplete = false;
            }

            if (dependencies.Paths.Count == 0)
                continue;

            var paths = kind == GameAssetFileKind.Mdl ? dependencies.Paths : dependencies.NormalizedPaths(cancellationToken);
            foreach (string dependency in paths)
            {
                GameAssetFileKind child = GameAssetPathRules.ClassifyNormalizedFilePath(dependency);

                if (child == GameAssetFileKind.Scd)
                    sound = true;
                else if (ShouldInspect(kind, child) && visited.Add(dependency))
                    pending.Enqueue((dependency, child));
            }
        }

        return new(sound, emission, sound.HasValue && materialsComplete);
    }

    private static bool ShouldInspect(GameAssetFileKind parent, GameAssetFileKind child)
        => parent switch
        {
            GameAssetFileKind.Sgb => child is GameAssetFileKind.Sgb or GameAssetFileKind.Mdl or GameAssetFileKind.Avfx,
            GameAssetFileKind.Avfx => child == GameAssetFileKind.Avfx,
            GameAssetFileKind.Mdl => child == GameAssetFileKind.Mtrl,
            _ => false,
        };

    public AssetDependencyPaths GetCollectionPathDependencies(
        string requestedPath,
        ObjectResolvedPath effectivePath,
        CancellationToken cancellationToken = default,
        IReadOnlySet<ushort>? materialVariants = null)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!ObjectResourcePathUtility.TryNormalizeSupportedGamePath(requestedPath, out string normalizedRequestedPath))
        {
            return AssetDependencyPaths.Empty;
        }

        var collected = ReadDependencies(normalizedRequestedPath, effectivePath, cancellationToken, materialVariants);
        cancellationToken.ThrowIfCancellationRequested();
        if (collected.Paths.Count == 0)
            return collected.IsComplete ? AssetDependencyPaths.Empty : AssetDependencyPaths.Incomplete;

        var paths = collected.NormalizedPaths(cancellationToken).ToHashSet(StringComparer.OrdinalIgnoreCase);
        cancellationToken.ThrowIfCancellationRequested();
        return collected with { Paths = paths.Order(StringComparer.OrdinalIgnoreCase).ToImmutableArray() };
    }

    private AssetDependencyPaths ReadDependencies(string normalizedRequestedPath, ObjectResolvedPath effectivePath,
        CancellationToken cancellationToken, IReadOnlySet<ushort>? materialVariants = null)
    {
        try
        {
            return GameAssetPathRules.ClassifyNormalizedFilePath(normalizedRequestedPath) switch
            {
                GameAssetFileKind.Mdl => CollectModelDependencies(normalizedRequestedPath, effectivePath, cancellationToken, materialVariants),
                GameAssetFileKind.Sgb => SharedGroupAssetResolver.AnalyzeSharedGroupDependencies(_gameData, effectivePath, cancellationToken),
                GameAssetFileKind.Avfx => VfxAssetAnalyzer.CollectAvfxDependencyPaths(_gameData, effectivePath, cancellationToken),
                GameAssetFileKind.Mtrl => ObjectMaterialPathUtility.CollectMaterialDependencyPaths(_gameData, effectivePath, cancellationToken),
                _ => AssetDependencyPaths.Empty,
            };
        }
        catch (Exception ex) when (ObjectAssetFileUtility.IsReadFailure(ex))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return AssetDependencyPaths.Incomplete;
        }
    }

    private AssetDependencyPaths CollectModelDependencies(string requestedPath, ObjectResolvedPath effectivePath, CancellationToken cancellationToken, IReadOnlySet<ushort>? materialVariants)
    {
        string modelPath = effectivePath.Kind == ObjectResolvedPathKind.GamePath ? effectivePath.Path : requestedPath;
        AssetDependencyPaths materials = ObjectMaterialPathUtility.ReadModelMaterialPaths(_gameData, modelPath, effectivePath, cancellationToken, materialVariants);
        return new([..materials.Paths, ..ObjectAssetPathRules.CollectBgModelAnimationResourcePaths(modelPath)], materials.IsComplete);
    }
}
