namespace Intoner.Objects.Assets;

internal static class ObjectAssetPathRules
{
    public static bool IsPlacementFileName(ReadOnlySpan<char> path)
        => GameAssetPathRules.ClassifyNormalizedFilePath(path) is GameAssetFileKind.Mdl or GameAssetFileKind.Sgb or GameAssetFileKind.Avfx;

    public static bool IsCatalogModelPath(string modelPath)
        => ClassifyKnownAssetPath(modelPath) == AssetPathKind.Model;

    public static bool IsCatalogSharedGroupPath(string sharedGroupPath)
        => ClassifyKnownAssetPath(sharedGroupPath) == AssetPathKind.SharedGroup;

    public static bool IsCatalogLayoutPath(string path)
    {
        ReadOnlySpan<char> file = path.AsSpan().TrimEnd();
        return (file.EndsWith(".lvb", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".lgb", StringComparison.OrdinalIgnoreCase))
            && GameAssetPathRules.IsBackgroundPath(GameAssetPathRules.NormalizeGamePath(path));
    }

    public static bool IsBgObjectModelPath(string modelPath)
    {
        string normalizedPath = GameAssetPathRules.NormalizeGamePath(modelPath);
        return ClassifyKnownAssetPathNormalized(normalizedPath) == AssetPathKind.Model
            && !normalizedPath.Contains("/bgplate/", StringComparison.OrdinalIgnoreCase)
            && (normalizedPath.Contains("/bgparts/", StringComparison.OrdinalIgnoreCase)
                || normalizedPath.Contains("/evt/", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary> returns the <c>bg/{repository}/{folder}</c> prefix, e.g. <c>bg/ffxiv/roc_r1</c> </summary>
    public static ReadOnlySpan<char> GetBgRegionRoot(string path)
    {
        if (!path.StartsWith("bg/", StringComparison.Ordinal))
        {
            return [];
        }

        int repositoryEnd = path.IndexOf('/', 3);
        int regionEnd = repositoryEnd <= 3 ? -1 : path.IndexOf('/', repositoryEnd + 1);
        return regionEnd > repositoryEnd + 1 ? path.AsSpan(0, regionEnd) : [];
    }

    public static bool HasSceneModelPrefix(ReadOnlySpan<char> stem)
        => stem.Length > 5 && stem[4] == '_'
            && stem[..4].IndexOfAnyExcept("abcdefghijklmnopqrstuvwxyz0123456789") < 0;

    public static int GetSceneModelPrefixLength(ReadOnlySpan<char> stem)
    {
        if (!HasSceneModelPrefix(stem))
        {
            return 0;
        }

        int width = stem[5..].IndexOf('_');
        return width > 0 && stem.Length > width + 6
            && stem.Slice(5, width).IndexOfAnyExcept("abcdefghijklmnopqrstuvwxyz0123456789") < 0 ? width + 6 : 0;
    }

    public static AssetPathKind ClassifyKnownAssetPath(string path)
        => ClassifyKnownAssetPathNormalized(GameAssetPathRules.NormalizeGamePath(path));

    public static AssetPathKind ClassifyKnownAssetPathNormalized(string path)
        => GameAssetPathRules.ClassifyNormalizedFilePath(path) switch
        {
            GameAssetFileKind.Mdl when GameAssetPathRules.IsBackgroundPath(path) => AssetPathKind.Model,
            GameAssetFileKind.Sgb when GameAssetPathRules.IsBackgroundPath(path) => AssetPathKind.SharedGroup,
            GameAssetFileKind.Avfx => AssetPathKind.Vfx,
            GameAssetFileKind.Tmb => AssetPathKind.Timeline,
            GameAssetFileKind.Mtrl => AssetPathKind.Material,
            GameAssetFileKind.Eid => AssetPathKind.Eid,
            _ => AssetPathKind.Unknown,
        };

    public static GameAssetFileKind ClassifyResourcePath(string path)
    {
        GameAssetFileKind kind = GameAssetPathRules.ClassifyNormalizedFilePath(GameAssetPathRules.NormalizeGamePath(path));
        return kind is GameAssetFileKind.Mdl or GameAssetFileKind.Sgb or GameAssetFileKind.Tmb or GameAssetFileKind.Sklb
            or GameAssetFileKind.Pap or GameAssetFileKind.Mtrl or GameAssetFileKind.Tex or GameAssetFileKind.Shpk
            or GameAssetFileKind.Avfx or GameAssetFileKind.Atex or GameAssetFileKind.Scd or GameAssetFileKind.Pcb
                ? kind : GameAssetFileKind.Unknown;
    }

    public static bool IsSupportedResourcePath(string path)
        => ClassifyResourcePath(path) != GameAssetFileKind.Unknown;

    public static IEnumerable<string> CollectBgModelAnimationResourcePaths(string modelPath)
    {
        string normalizedModelPath = GameAssetPathRules.NormalizeGamePath(modelPath);
        if (GameAssetPathRules.ClassifyNormalizedFilePath(normalizedModelPath) != GameAssetFileKind.Mdl)
        {
            yield break;
        }

        int extensionIndex = normalizedModelPath.LastIndexOf('.');
        if (extensionIndex <= 0)
        {
            yield break;
        }

        string basePath = normalizedModelPath[..extensionIndex];
        yield return $"{basePath}.sklb";
        yield return $"{basePath}.pap";
    }

    public static bool IsRuntimeCaptureKind(AssetPathKind kind)
        => kind is AssetPathKind.Model or AssetPathKind.SharedGroup or AssetPathKind.Vfx or AssetPathKind.Timeline;

    public static bool IsRelevantSqpackCatalogSeedPath(string path)
    {
        AssetPathKind kind = ClassifyKnownAssetPath(path);
        return IsRuntimeCaptureKind(kind) || kind == AssetPathKind.Eid;
    }
}
