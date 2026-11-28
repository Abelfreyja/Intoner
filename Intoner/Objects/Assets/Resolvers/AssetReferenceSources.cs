using Intoner.Objects.Utils;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Assets;

internal sealed class AssetReferenceSources
{
    private readonly Dictionary<string, string[]> _sources;

    private AssetReferenceSources(Dictionary<string, string[]> sources)
        => _sources = sources;

    public static AssetReferenceSources Empty { get; } = new(new(StringComparer.OrdinalIgnoreCase));

    public IReadOnlyList<string> this[string assetPath]
        => _sources.TryGetValue(assetPath, out string[]? paths) ? paths : [];

    internal sealed class Builder
    {
        private readonly Dictionary<string, DistinctStringSet> _sources = new(StringComparer.OrdinalIgnoreCase);

        public void Add(string assetPath, string sourcePath)
            => CollectionsMarshal.GetValueRefOrAddDefault(_sources, assetPath, out _).Add(TextUtility.TrimOrEmpty(sourcePath));

        public bool Add(string assetPath, IReadOnlyCollection<string> sourcePaths)
        {
            if (sourcePaths.Count == 0)
            {
                return false;
            }

            ref DistinctStringSet paths = ref CollectionsMarshal.GetValueRefOrAddDefault(_sources, assetPath, out bool exists);

            if (sourcePaths is HashSet<string> set)
            {
                foreach (string path in set)
                {
                    paths.Add(TextUtility.TrimOrEmpty(path));
                }
            }
            else
            {
                foreach (string path in sourcePaths)
                {
                    paths.Add(TextUtility.TrimOrEmpty(path));
                }
            }

            return !exists;
        }

        public AssetReferenceSources Build()
            => _sources.Count == 0 ? Empty : new(DistinctStringSet.ToSortedLookup(_sources));
    }
}
