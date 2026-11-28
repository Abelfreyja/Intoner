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

        using ObjectAssetFileData file = source.Kind switch
        {
            ObjectResolvedPathKind.GamePath => gameData.ReadModelMetadata(source.Path, cancellationToken),
            ObjectResolvedPathKind.LocalFile => ModelFileReader.ReadLocalMetadata(source.Path, cancellationToken),
            _ => default,
        };
        PenumbraMdlFile? model = ModelFileReader.ReadMetadata(file.Data.GetValueOrDefault());
        cancellationToken.ThrowIfCancellationRequested();
        return model is not null
            ? CollectModelMaterialPaths(modelPath, model, gameData.FileExists, cancellationToken, materialVariants).WithReadStatus(file.IsComplete)
            : new([], file.Data is null && file.IsComplete && materialVariants is not { Count: > 0 });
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

        using ObjectAssetFileData file = ObjectAssetFileUtility.ReadResolvedFile(gameData, materialPath, cancellationToken);
        PenumbraMtrlFile? material = TryLoadMaterial(file.Data.GetValueOrDefault().Span, cancellationToken);
        return material is not null
            ? CollectMaterialDependencyPaths(material, cancellationToken).WithReadStatus(file.IsComplete)
            : new([], file.Data is null && file.IsComplete);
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

    private static PenumbraMtrlFile? TryLoadMaterial(ReadOnlySpan<byte> data, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (data.IsEmpty)
        {
            return null;
        }

        try
        {
            // material validation requires directories; the native loader also accepts dummy.tex :)
            PenumbraMtrlFile material = new(data);
            cancellationToken.ThrowIfCancellationRequested();
            return material;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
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
