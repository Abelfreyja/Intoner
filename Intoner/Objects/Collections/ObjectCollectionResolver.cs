using Intoner.Objects.Assets;
using Intoner.Objects.Catalog;
using Intoner.Objects.Models;
using Intoner.Objects.Resources;
using System.Collections.Immutable;

namespace Intoner.Objects.Collections;

internal sealed record ObjectCollectionResolveResult
{
    public bool IsComplete { get; init; } = true;
    public ObjectCollectionResolveState ResolveState { get; init; } = ObjectCollectionResolveState.Inactive;
    public string StatusText { get; init; } = string.Empty;
    public bool KeepLastGoodSnapshot { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
    public IReadOnlyList<ObjectPathRedirection> Redirects { get; init; } = [];
    public IReadOnlyList<CollectionResourceView> ResourceViews { get; init; } = [];

    public static ObjectCollectionResolveResult Failed(string message, IReadOnlyList<string>? warnings = null)
        => new()
        {
            IsComplete = false,
            ResolveState = ObjectCollectionResolveState.ResolveFailed,
            StatusText = message,
            KeepLastGoodSnapshot = true,
            Warnings = [.. warnings ?? [], message],
        };
}

/// <summary> resolves authored object collections into runtime resource snapshots </summary>
internal interface IObjectCollectionResolver
{
    /// <summary> resolves one authored object collection into runtime redirect rules </summary>
    /// <param name="collection">the authored collection to resolve</param>
    /// <param name="usageSnapshots">the current object snapshots using that collection</param>
    /// <param name="cancellationToken">the cancellation token for the operation</param>
    /// <returns>the resolve result for that collection</returns>
    Task<ObjectCollectionResolveResult> ResolveAsync(
        ObjectCollection collection,
        IReadOnlyList<ObjectSnapshot> usageSnapshots,
        CancellationToken cancellationToken);
}

internal sealed class ObjectCollectionResolver : IObjectCollectionResolver
{
    private readonly record struct DependencySource(
        GameAssetFileKind FileKind,
        ObjectResolvedPathKind PathKind,
        string Path,
        string ModelPath)
    {
        public DependencySource(GameAssetFileKind fileKind, string requestedPath, ObjectResolvedPath effectivePath)
            : this(fileKind, effectivePath.Kind, effectivePath.Path.ToLowerInvariant(),
                fileKind == GameAssetFileKind.Mdl && effectivePath.IsLocalFile ? requestedPath.ToLowerInvariant() : string.Empty)
        { }
    }

    private readonly IObjectModDataSource _modDataSource;
    private readonly ObjectAssetDependencyResolver _dependencyResolver;
    private readonly FurnitureMaterialService _materials;

    public ObjectCollectionResolver(IObjectModDataSource modDataSource, ObjectAssetDependencyResolver dependencyResolver, FurnitureMaterialService materials)
    {
        _modDataSource = modDataSource;
        _dependencyResolver = dependencyResolver;
        _materials = materials;
    }

    public async Task<ObjectCollectionResolveResult> ResolveAsync(
        ObjectCollection collection,
        IReadOnlyList<ObjectSnapshot> usageSnapshots,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (usageSnapshots.Count == 0)
        {
            return new ObjectCollectionResolveResult
            {
                ResolveState = ObjectCollectionResolveState.Inactive,
                StatusText = "collection has no active object usage",
            };
        }

        Dictionary<string, ObjectPathRedirection> redirectsByPath = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, IReadOnlyList<string>> dependenciesByPath = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> rootPaths = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, HashSet<ushort>> variantsByRoot = new(StringComparer.OrdinalIgnoreCase);
        foreach (ObjectData model in usageSnapshots.Select(static snapshot => snapshot.Model))
        {
            cancellationToken.ThrowIfCancellationRequested();

            ObjectResourceRoots roots = ObjectResourceRoots.FromModel(model);
            AddRoot(roots.Primary);
            AddRoot(roots.Collision);

            if (model is not FurnitureModel furniture)
            {
                continue;
            }

            if (!_materials.TryResolve(furniture, out FurnitureMaterialOption? material))
            {
                string message = $"unknown wallpaper item {furniture.MaterialItem!.ItemId} for {furniture.SharedGroupPath}";
                return ObjectCollectionResolveResult.Failed(message);
            }

            if (material is not null)
            {
                AddMaterialVariant(variantsByRoot, furniture.SharedGroupPath, material.Variant);
            }
        }

        if (rootPaths.Count == 0)
        {
            return new ObjectCollectionResolveResult
            {
                ResolveState = ObjectCollectionResolveState.Inactive,
                StatusText = "collection has no object resource paths in active usage",
            };
        }

        ObjectModResolveResult modResult = await _modDataSource.PrepareCollectionAsync(collection, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        if (modResult.ResolveState != ObjectCollectionResolveState.Ready)
        {
            return new ObjectCollectionResolveResult
            {
                IsComplete = modResult.IsComplete,
                ResolveState = modResult.ResolveState,
                StatusText = modResult.StatusText,
                Warnings = modResult.Warnings,
                KeepLastGoodSnapshot = modResult.KeepLastGoodSnapshot,
                ResourceViews = modResult.IsComplete && modResult.ResolveState == ObjectCollectionResolveState.Inactive
                    ? BuildResourceViews(rootPaths, redirectsByPath, dependenciesByPath, cancellationToken) : [],
            };
        }

        Dictionary<DependencySource, (AssetDependencyPaths Dependencies, string WallpaperModelPath)> dependenciesBySource = [];
        Dictionary<string, HashSet<ushort>> variantsByModel = new(StringComparer.OrdinalIgnoreCase);
        foreach ((string path, HashSet<ushort> variants) in variantsByRoot)
        {
            ObjectResolvedPath effectivePath = ResolvePath(path);
            DependencySource source = new(GameAssetFileKind.Sgb, path, effectivePath);

            if (!dependenciesBySource.TryGetValue(source, out (AssetDependencyPaths Dependencies, string WallpaperModelPath) sharedGroup))
            {
                sharedGroup = _dependencyResolver.GetWallpaperDependencies(path, effectivePath, cancellationToken);
                dependenciesBySource.Add(source, sharedGroup);
            }

            modResult.Redirects.ThrowIfChanged(cancellationToken);

            if (!sharedGroup.Dependencies.IsComplete)
            {
                return ObjectCollectionResolveResult.Failed($"could not read dependencies for {path}", modResult.Warnings);
            }

            if (sharedGroup.WallpaperModelPath.Length == 0)
            {
                string message = $"could not resolve the wallpaper surface for {path}";
                return ObjectCollectionResolveResult.Failed(message, modResult.Warnings);
            }

            dependenciesByPath.Add(path, sharedGroup.Dependencies.Paths);
            foreach (ushort variant in variants)
            {
                AddMaterialVariant(variantsByModel, sharedGroup.WallpaperModelPath, variant);
            }
        }

        HashSet<string> reachablePaths = new(rootPaths, StringComparer.OrdinalIgnoreCase);
        Queue<string> pendingPaths = new(rootPaths);
        while (pendingPaths.Count > 0)
        {
            string requestedPath = pendingPaths.Dequeue();

            if (dependenciesByPath.TryGetValue(requestedPath, out IReadOnlyList<string>? paths))
            {
                modResult.Redirects.ThrowIfChanged(cancellationToken);
            }
            else
            {
                ObjectResolvedPath effectivePath = ResolvePath(requestedPath);
                DependencySource source = new(GameAssetPathRules.ClassifyNormalizedFilePath(requestedPath), requestedPath, effectivePath);

                variantsByModel.TryGetValue(requestedPath, out HashSet<ushort>? materialVariants);
                AssetDependencyPaths dependencies;

                if (materialVariants is not null)
                {
                    dependencies = _dependencyResolver.GetCollectionPathDependencies(requestedPath, effectivePath, cancellationToken, materialVariants);
                }
                else if (dependenciesBySource.TryGetValue(source, out (AssetDependencyPaths Dependencies, string WallpaperModelPath) cached))
                {
                    dependencies = cached.Dependencies;
                }
                else
                {
                    dependencies = _dependencyResolver.GetCollectionPathDependencies(requestedPath, effectivePath, cancellationToken);
                    dependenciesBySource.Add(source, (dependencies, string.Empty));
                }

                if (!dependencies.IsComplete)
                {
                    return ObjectCollectionResolveResult.Failed($"could not read dependencies for {requestedPath}", modResult.Warnings);
                }

                paths = dependencies.Paths;
                dependenciesByPath.Add(requestedPath, paths);
            }

            EnqueueDependencies(paths, reachablePaths, pendingPaths, cancellationToken);
        }

        IReadOnlyList<CollectionResourceView> resourceViews = BuildResourceViews(rootPaths, redirectsByPath, dependenciesByPath, cancellationToken);
        modResult.Redirects.ThrowIfChanged(cancellationToken);

        ImmutableArray<ObjectPathRedirection>.Builder redirectBuilder = ImmutableArray.CreateBuilder<ObjectPathRedirection>(redirectsByPath.Count);
        foreach (ObjectPathRedirection redirect in redirectsByPath.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            redirectBuilder.Add(redirect);
        }

        modResult.Redirects.ThrowIfChanged(cancellationToken);
        return new ObjectCollectionResolveResult
        {
            IsComplete = modResult.IsComplete,
            ResolveState = redirectBuilder.Count == 0
                ? ObjectCollectionResolveState.Inactive
                : ObjectCollectionResolveState.Ready,
            StatusText = redirectBuilder.Count == 0
                ? "assigned Penumbra mods expose no redirects used by the active objects in this collection"
                : $"resolved {redirectBuilder.Count} redirected object resource paths used by {usageSnapshots.Count} objects",
            Warnings = modResult.Warnings,
            Redirects = redirectBuilder.MoveToImmutable(),
            ResourceViews = resourceViews,
        };

        void AddRoot(string path)
        {
            if (ObjectResourcePathUtility.TryNormalizeSupportedGamePath(path, out string normalized))
            {
                rootPaths.Add(normalized);
            }
        }

        ObjectResolvedPath ResolvePath(string requestedPath)
        {
            if (!modResult.Redirects.TryResolvePath(requestedPath, out ObjectResolvedPath resolvedPath, cancellationToken))
            {
                return ObjectResolvedPath.FromGamePath(requestedPath);
            }

            if (ObjectPathRedirectionUtility.TryCreate(requestedPath, resolvedPath, out ObjectPathRedirection redirect))
            {
                redirectsByPath[requestedPath] = redirect;
            }

            return resolvedPath;
        }
    }

    private static void AddMaterialVariant(Dictionary<string, HashSet<ushort>> variants, string path, ushort variant)
    {
        string normalized = ObjectResolvedPath.FromGamePath(path).Path;
        if (normalized.Length == 0)
        {
            return;
        }

        if (!variants.TryGetValue(normalized, out HashSet<ushort>? values))
        {
            values = [];
            variants.Add(normalized, values);
        }

        values.Add(variant);
    }

    private static void EnqueueDependencies(IReadOnlyList<string> paths, HashSet<string> visited, Queue<string> pending,
        CancellationToken cancellationToken)
    {
        foreach (string path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (visited.Add(path))
            {
                pending.Enqueue(path);
            }
        }
    }

    private static IReadOnlyList<CollectionResourceView> BuildResourceViews(
        IReadOnlySet<string> rootPaths,
        IReadOnlyDictionary<string, ObjectPathRedirection> redirectsByPath,
        IReadOnlyDictionary<string, IReadOnlyList<string>> dependenciesByPath,
        CancellationToken cancellationToken)
    {
        List<CollectionResourceView> views = new(rootPaths.Count);
        foreach (string rootPath in rootPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();

            views.Add(new CollectionResourceView(
                rootPath,
                redirectsByPath.Count == 0
                    ? []
                    : ResolveResourceViewRedirects(rootPath, redirectsByPath, dependenciesByPath, cancellationToken)));
        }

        return views
            .OrderBy(static view => view.RootPath, StringComparer.OrdinalIgnoreCase)
            .ToImmutableArray();
    }

    private static IReadOnlyList<ObjectPathRedirection> ResolveResourceViewRedirects(
        string rootPath,
        IReadOnlyDictionary<string, ObjectPathRedirection> redirectsByPath,
        IReadOnlyDictionary<string, IReadOnlyList<string>> dependenciesByPath,
        CancellationToken cancellationToken)
    {
        HashSet<string> reachablePaths = new(StringComparer.OrdinalIgnoreCase) { rootPath };
        Queue<string> pendingPaths = new();
        List<ObjectPathRedirection> viewRedirects = [];

        pendingPaths.Enqueue(rootPath);
        while (pendingPaths.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string requestedPath = pendingPaths.Dequeue();

            if (redirectsByPath.TryGetValue(requestedPath, out ObjectPathRedirection redirect))
            {
                viewRedirects.Add(redirect);
            }

            if (dependenciesByPath.TryGetValue(requestedPath, out IReadOnlyList<string>? dependencies))
            {
                EnqueueDependencies(dependencies, reachablePaths, pendingPaths, cancellationToken);
            }
        }

        return viewRedirects
            .OrderBy(static redirect => redirect.RequestedPath, StringComparer.OrdinalIgnoreCase)
            .ToImmutableArray();
    }
}
