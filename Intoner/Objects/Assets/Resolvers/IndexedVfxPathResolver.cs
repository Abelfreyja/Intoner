using Penumbra.GameData.Files;

namespace Intoner.Objects.Assets;

internal static class IndexedVfxPathResolver
{
    private static readonly IReadOnlyList<string> SearchTerms = ["indexed vfx"];

    public static bool Collect(ResolvedVfxPaths resolvedPaths, IIndexedAssetFiles gameData, CancellationToken cancellationToken)
    {
        SqpackIndexSnapshot index = resolvedPaths.Index;
        bool complete = true;
        IEnumerable<string> paths = IndexedAssetPathResolver.FindFilenameVariants(index, resolvedPaths.Paths, cancellationToken, ReadEffectFolders);
        foreach (string path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (GameAssetPathRules.IsFileKind(path, GameAssetFileKind.Avfx))
            {
                resolvedPaths.MergeKnown(new(path, VfxPathClassifier.GetFamily(path), RuntimeVfxEvidence.None,
                    AssetPathSource.GameData, AssetPathContract.DeterministicBuilder, SearchTerms));
            }
        }

        return complete;

        void ReadEffectFolders(SqpackIndex1EntryKey key, List<string> folders)
        {
            try
            {
                using ObjectAssetFileData file = gameData.ReadIndexedFile(key, AvfxMagic.AvfxBase, cancellationToken);
                AssetDependencyPaths dependencies = VfxAssetAnalyzer.CollectAvfxDependencyPaths(file, cancellationToken);

                if (!dependencies.IsComplete)
                {
                    complete = false;
                    return;
                }

                foreach (string dependency in dependencies.Paths)
                {
                    if (FindEffectFolder(index, key, dependency) is { } folder)
                    {
                        folders.Add(folder);
                    }
                }
            }
            catch (Exception ex) when (ObjectAssetFileUtility.IsReadFailure(ex))
            {
                complete = false;
            }
        }
    }

    private static string? FindEffectFolder(SqpackIndexSnapshot index, SqpackIndex1EntryKey key, string dependency)
    {
        if (!dependency.EndsWith(".atex", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string texture = dependency.ToLowerInvariant();
        int leaf = texture.LastIndexOf('/');

        if (leaf < 0 || !texture.AsSpan(0, leaf).EndsWith("/texture", StringComparison.Ordinal) || !texture.StartsWith("vfx/", StringComparison.Ordinal))
        {
            return null;
        }

        ReadOnlySpan<char> parent = texture.AsSpan(0, leaf - "/texture".Length);
        return Lumina.Misc.Crc32.Get("/eff", ~Lumina.Misc.Crc32.Get(parent)) == key.FolderHash && index.ContainsPath(texture)
            ? string.Concat(parent, "/eff")
            : null;
    }
}
