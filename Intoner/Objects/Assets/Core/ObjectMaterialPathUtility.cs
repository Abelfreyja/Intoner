using Intoner.Objects.Resources;
using Penumbra.GameData.Data;
using PenumbraMdlFile = Penumbra.GameData.Files.Models.MdlFile;
using PenumbraMtrlFile = Penumbra.GameData.Files.Materials.MtrlFile;

namespace Intoner.Objects.Assets;

internal static class ObjectMaterialPathUtility
{
    public static AssetDependencyPaths ReadModelMaterialPaths(IObjectAssetFiles gameData, string modelPath, ObjectResolvedPath source,
        CancellationToken cancellationToken = default, IReadOnlySet<ushort>? materialVariants = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        modelPath = ObjectResolvedPath.FromGamePath(modelPath).Path;
        if (!GameAssetPathRules.IsFileKind(modelPath, GameAssetFileKind.Mdl))
        {
            return AssetDependencyPaths.Empty;
        }

        var (model, complete) = ModelFileReader.ReadResolvedMetadata(gameData, source, cancellationToken);
        return model is not null
            ? CollectModelMaterialPaths(modelPath, model, gameData.FileExists, cancellationToken, materialVariants).WithReadStatus(complete)
            : new([], complete && materialVariants is not { Count: > 0 });
    }

    public static AssetDependencyPaths CollectMaterialDependencyPaths(
        IObjectAssetFiles gameData,
        ObjectResolvedPath materialPath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (materialPath.Kind == ObjectResolvedPathKind.GamePath
         && !GameAssetPathRules.IsFileKind(materialPath.Path, GameAssetFileKind.Mtrl))
        {
            return AssetDependencyPaths.Empty;
        }

        var (material, complete) = MaterialFile.Read(gameData, materialPath, cancellationToken);
        return material is null
            ? new([], complete)
            : CollectMaterialDependencyPaths(material, cancellationToken).WithReadStatus(complete);
    }

    public static AssetDependencyPaths ReadStaticMaterialPaths(IObjectAssetFiles gameData, ObjectResolvedPath source, CancellationToken cancellationToken)
    {
        var (model, complete) = ModelFileReader.ReadResolvedMetadata(gameData, source, cancellationToken);

        if (model is null)
            return AssetDependencyPaths.Incomplete;

        List<string> paths = new(model.Materials.Length);
        for (int slot = 0; slot < model.Materials.Length; ++slot)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if ((model.Flags3 & 2) != 0 && slot == model.BgChangeMaterialIndex)
                continue;

            string path = ObjectResolvedPath.FromGamePath(model.Materials[slot]).Path;

            if (GameAssetPathRules.IsFileKind(path, GameAssetFileKind.Mtrl) && path.Contains('/'))
                paths.Add(path);
            else
                complete = false;
        }

        return new(paths, complete);
    }

    /// <summary> resolves material paths from an already parsed model </summary>
    public static AssetDependencyPaths CollectModelMaterialPaths(
        string normalizedModelPath,
        PenumbraMdlFile model,
        Func<string, bool> fileExists,
        CancellationToken cancellationToken,
        IReadOnlySet<ushort>? materialVariants = null)
    {
        List<string> materialPaths = [];
        HashSet<string> seenPaths = new(StringComparer.OrdinalIgnoreCase);
        foreach (var material in ResolveModelMaterials(normalizedModelPath, model, fileExists, cancellationToken))
        {
            AddCandidatePath(materialPaths, seenPaths, material.Path);
        }

        if (materialVariants is { Count: > 0 })
        {
            if (model.BgChangeMaterialIndex >= model.Materials.Length)
            {
                return new(materialPaths, false);
            }

            foreach (ushort variant in materialVariants)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!HousingMaterialUtility.TryGetWallpaperMaterialPath(model.Materials[model.BgChangeMaterialIndex], variant, out string path))
                {
                    return new(materialPaths, false);
                }

                AddCandidatePath(materialPaths, seenPaths, path);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new(materialPaths);
    }

    internal static IEnumerable<(string Path, bool Exists)> ResolveModelMaterials(
        string modelPath, PenumbraMdlFile model, Func<string, bool> fileExists, CancellationToken cancellationToken)
    {
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (string name in model.Materials)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (GameMaterialRequest.Create(modelPath, name) is { } request && seen.Add(request.Name))
            {
                yield return request.Resolve(fileExists);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    private static AssetDependencyPaths CollectMaterialDependencyPaths(
        PenumbraMtrlFile material,
        CancellationToken cancellationToken)
    {
        List<string> dependencyPaths = [];
        HashSet<string> seenPaths = new(StringComparer.OrdinalIgnoreCase);
        foreach (PenumbraMtrlFile.Texture texture in material.Textures)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (TextureMapKindResolver.TryResolveTexturePath(texture, out string texturePath))
            {
                AddCandidatePath(dependencyPaths, seenPaths, texturePath);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        string shaderName = ObjectResolvedPath.FromGamePath(material.ShaderPackage.Name).Path;

        if (shaderName.Length > 0)
        {
            AddCandidatePath(dependencyPaths, seenPaths, GamePaths.Shader(shaderName));
        }

        return new(dependencyPaths);
    }

    private static void AddCandidatePath(ICollection<string> candidates, ISet<string> seenPaths, string path)
    {
        string normalized = ObjectResolvedPath.FromGamePath(path).Path;
        if (normalized.Length > 0 && seenPaths.Add(normalized))
        {
            candidates.Add(normalized);
        }
    }
}
