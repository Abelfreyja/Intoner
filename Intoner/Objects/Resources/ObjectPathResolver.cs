using Dalamud.Plugin.Services;
using Intoner.Objects.Assets;
using Penumbra.Api.Enums;

namespace Intoner.Objects.Resources;

/// <summary> object root path kind </summary>
internal enum ObjectRootPathKind
{
    BgModel,
    FurnitureSharedGroup,
    Vfx,
    LightProjection,
}

/// <summary> resolved object root path status </summary>
internal enum ObjectResolvedRootPathStatus
{
    Ready,
    ResourceHooksUnavailable,
    InvalidRedirectKind,
    UnsupportedLocalFile,
    UnsupportedMemoryResource,
    InvalidNativePath,
    MissingAsset,
}

/// <summary> resolved object root resource request </summary>
internal readonly record struct ObjectResolvedRootPath(
    string RequestedPath,
    string CreatePath,
    ObjectResourceScope Scope,
    ObjectResolvedPathKind ResolvedPathKind,
    ObjectResolvedRootPathStatus Status)
{
    public bool Redirected
        => !string.Equals(RequestedPath, Scope.ResolvedPath, StringComparison.OrdinalIgnoreCase);

    public bool IsReady
        => Status == ObjectResolvedRootPathStatus.Ready;
}

/// <summary> resolves object root paths against their resource collections </summary>
internal sealed class ObjectPathResolver(ObjectFileReadService fileReadService, IObjectResourceLoader resourceLoader, IDataManager gameData)
{
    public ObjectResolvedRootPath ResolveRootPath(ObjectRootPathKind kind, string requestedPath, ObjectCollectionResolveData? collection)
    {
        ObjectResolvedPath resolvedPath = ObjectResolvedPath.FromGamePath(requestedPath);
        string normalizedRequestedPath = resolvedPath.Path;

        if (normalizedRequestedPath.Length == 0)
        {
            return new ObjectResolvedRootPath(string.Empty, string.Empty, new(string.Empty, string.Empty),
                ObjectResolvedPathKind.GamePath, ObjectResolvedRootPathStatus.InvalidNativePath);
        }

        ObjectCollectionResolveData? active = collection is { Redirects.Count: > 0 } ? collection : null;
        var status = ObjectResolvedRootPathStatus.Ready;
        if (active is not null)
        {
            if (!resourceLoader.CanResolveCollectionResources(kind))
            {
                status = ObjectResolvedRootPathStatus.ResourceHooksUnavailable;
            }
            else if (active.TryResolvePath(normalizedRequestedPath, out ObjectResolvedPath redirectedPath))
            {
                resolvedPath = redirectedPath;
                string gamePath = redirectedPath.Kind == ObjectResolvedPathKind.GamePath ? redirectedPath.ResourceGamePath : normalizedRequestedPath;
                if (!IsValidRootPath(kind, gamePath))
                {
                    status = ObjectResolvedRootPathStatus.InvalidRedirectKind;
                }
            }
        }

        long resourceScopeId = active?.ResourceScopeId ?? 0;
        string createPath = ObjectScopedResourcePathUtility.Create(resourceScopeId, normalizedRequestedPath);

        if (status == ObjectResolvedRootPathStatus.Ready
         && (createPath.Length == 0
          || (!string.Equals(normalizedRequestedPath, resolvedPath.Path, StringComparison.Ordinal)
              && ObjectScopedResourcePathUtility.Create(resourceScopeId, resolvedPath.Path).Length == 0)))
        {
            status = ObjectResolvedRootPathStatus.InvalidNativePath;
        }

        if (status == ObjectResolvedRootPathStatus.Ready
            && resolvedPath.IsLocalFile
            && !fileReadService.CanLoadLocalFilePath(resolvedPath.Path, ResourceType.FromPath(normalizedRequestedPath)))
        {
            status = ObjectResolvedRootPathStatus.UnsupportedLocalFile;
        }
        else if (status == ObjectResolvedRootPathStatus.Ready
            && resolvedPath.IsMemory
            && !fileReadService.CanLoadMemoryResourcePath(resolvedPath.Path))
        {
            status = ObjectResolvedRootPathStatus.UnsupportedMemoryResource;
        }

        if (status == ObjectResolvedRootPathStatus.Ready && !ObjectResourcePathUtility.Exists(gameData, resolvedPath))
            status = ObjectResolvedRootPathStatus.MissingAsset;

        return new ObjectResolvedRootPath(
            normalizedRequestedPath,
            createPath,
            ObjectResourceScope.FromCollection(active, resolvedPath.Path),
            resolvedPath.Kind,
            status);
    }

    internal static bool IsValidRootPath(ObjectRootPathKind kind, string resourcePath)
        => kind switch
        {
            ObjectRootPathKind.BgModel => ObjectAssetPathRules.IsCatalogModelPath(resourcePath),
            ObjectRootPathKind.FurnitureSharedGroup => ObjectAssetPathRules.IsCatalogSharedGroupPath(resourcePath),
            ObjectRootPathKind.Vfx => GameAssetPathRules.IsFileKind(resourcePath, GameAssetFileKind.Avfx),
            ObjectRootPathKind.LightProjection => GameAssetPathRules.IsFileKind(resourcePath, GameAssetFileKind.Tex),
            _ => false,
        };
}
