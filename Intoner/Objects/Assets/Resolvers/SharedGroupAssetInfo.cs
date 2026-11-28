namespace Intoner.Objects.Assets;

internal sealed class SharedGroupAssetInfo(
    IReadOnlyList<PreviewModelInfo> previewModels,
    IReadOnlyList<string> bgObjectModelPaths,
    IReadOnlyList<string> nestedSharedGroupPaths,
    IReadOnlyList<string> autoplayVfxPaths,
    IReadOnlyList<string> referencedVfxPaths,
    AssetReferenceSources sources,
    bool bgObjectsComplete = true,
    bool vfxComplete = true,
    bool exists = true) : LayoutAssetInfo(bgObjectModelPaths, sources, bgObjectsComplete, vfxComplete)
{
    public static SharedGroupAssetInfo Empty { get; } = new([], [], [], [], [], AssetReferenceSources.Empty);
    public static SharedGroupAssetInfo Missing { get; } = new([], [], [], [], [], AssetReferenceSources.Empty, exists: false);

    public IReadOnlyList<PreviewModelInfo> PreviewModels { get; } = previewModels;
    public IReadOnlyList<string> NestedSharedGroupPaths { get; } = nestedSharedGroupPaths;
    public IReadOnlyList<string> AutoplayVfxPaths { get; } = autoplayVfxPaths;
    public IReadOnlyList<string> ReferencedVfxPaths { get; } = referencedVfxPaths;
    public bool Exists { get; } = exists;
}
