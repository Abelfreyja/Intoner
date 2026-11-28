using Intoner.Objects.Models;
using Intoner.Objects.Resources;
using Intoner.Objects.Utils;
using System.Collections.Frozen;

namespace Intoner.Objects.Assets;

internal sealed class LayoutAssetSource(uint rowId, string name, string path, ObjectTerritoryMetadata? territory = null)
{
    public uint RowId { get; } = rowId;
    public string Name { get; } = name;
    public string Path { get; } = ObjectResolvedPath.FromGamePath(path).Path;
    public ObjectTerritoryMetadata Territory { get; } = territory ?? ObjectTerritoryMetadata.Empty;
    private string? CutscenePath { get; init; }

    public LayoutAssetSource ForCutsceneReference(string path)
        => new(RowId, Name, path, Territory) { CutscenePath = Path };

    public IReadOnlyList<string> BgObjectSearchTerms => field ??= ObjectAssetCaptureSources.GetBgObjectSearchTerm(Name) is { } source
        ? [source, Path, ..Territory.SearchTerms] : [Path, ..Territory.SearchTerms];

    public IReadOnlyList<string> VfxSearchTerms => field ??= (CutscenePath, Name) switch
    {
        ({ } parent, _) => [Name, parent, Path],
        (_, ObjectAssetCaptureSources.Cutscene) => [Name, Path],
        _ => [Name, RowId.ToString(), Path, ..Territory.SearchTerms],
    };
}

internal abstract class LayoutAssetInfo(
    IReadOnlyList<string> bgObjectModelPaths,
    AssetReferenceSources sources,
    bool bgObjectsComplete,
    bool vfxComplete)
{
    public IReadOnlyList<string> BgObjectModelPaths { get; } = bgObjectModelPaths;
    public AssetReferenceSources Sources { get; } = sources;
    public bool BgObjectsComplete { get; } = bgObjectsComplete;
    public bool VfxComplete { get; } = vfxComplete;
    public bool IsComplete => BgObjectsComplete && VfxComplete;
    public IReadOnlyDictionary<string, IReadOnlyList<BgColliderDefinition>> ColliderDefinitions { get; init; }
        = FrozenDictionary<string, IReadOnlyList<BgColliderDefinition>>.Empty;
}
