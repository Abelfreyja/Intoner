using Intoner.Objects.Resources;
using Intoner.Objects.Utils;
using System.Diagnostics.CodeAnalysis;

namespace Intoner.Objects.Assets;

internal sealed class PathKnowledgeBase
{
    private readonly Dictionary<string, KnownAssetPath> _paths = new(StringComparer.OrdinalIgnoreCase);

    public int Count
        => _paths.Count;

    public bool AddPath(
        string path,
        AssetPathSource source,
        AssetPathContract contract = AssetPathContract.None,
        IReadOnlyList<string>? searchTerms = null,
        KnownVfxFamily vfxFamily = KnownVfxFamily.None)
        => AddPath(ObjectResolvedPath.FromGamePath(path), source, contract, searchTerms, vfxFamily);

    public bool AddPath(
        ObjectResolvedPath path,
        AssetPathSource source,
        AssetPathContract contract,
        IReadOnlyList<string>? searchTerms,
        KnownVfxFamily vfxFamily = KnownVfxFamily.None)
    {
        if (path.Kind != ObjectResolvedPathKind.GamePath || string.IsNullOrEmpty(path.Path))
        {
            return false;
        }

        if (!_paths.TryGetValue(path.Path, out KnownAssetPath? current))
        {
            AssetPathKind kind = ObjectAssetPathRules.ClassifyKnownAssetPathNormalized(path.Path);

            if (kind == AssetPathKind.Unknown)
            {
                return false;
            }

            IReadOnlyList<string> terms = SearchTermUtility.MergeTerms([], searchTerms);
            _paths.Add(path.Path, new(path.Path, kind, source, contract, vfxFamily, terms));
            return source != AssetPathSource.None || contract != AssetPathContract.None || vfxFamily != KnownVfxFamily.None || terms.Count != 0;
        }

        source |= current.Sources;
        contract |= current.Contracts;
        vfxFamily |= current.VfxFamily;
        IReadOnlyList<string> mergedTerms = SearchTermUtility.MergeTerms(current.SearchTerms, searchTerms);

        if (source == current.Sources && contract == current.Contracts && vfxFamily == current.VfxFamily
            && ReferenceEquals(mergedTerms, current.SearchTerms))
        {
            return false;
        }

        _paths[path.Path] = current with { Sources = source, Contracts = contract, VfxFamily = vfxFamily, SearchTerms = mergedTerms };
        return true;
    }

    public bool TryGetPath(ObjectResolvedPath path, [NotNullWhen(true)] out KnownAssetPath? asset)
    {
        asset = null;
        return path.Kind == ObjectResolvedPathKind.GamePath && !string.IsNullOrEmpty(path.Path) && _paths.TryGetValue(path.Path, out asset);
    }
}
