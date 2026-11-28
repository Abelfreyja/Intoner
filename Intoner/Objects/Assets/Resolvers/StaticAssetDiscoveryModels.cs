using Intoner.Objects.Assets.Cache;

namespace Intoner.Objects.Assets;

internal sealed record StaticAssetDiscoverySnapshot(
    string GameVersion,
    IReadOnlyList<string> StaticCollisionPaths,
    IReadOnlyCollection<BgObjectAsset> StaticGameDataBgObjects,
    IReadOnlyCollection<ResolvedVfxPath> StaticResolvedVfxPaths,
    ObjectAssetCacheSectionSet CacheableSections = ObjectAssetCacheSectionSet.AllStatic)
{
    public ObjectAssetCacheSectionSet AwaitingNativePaths { get; init; }

    public IReadOnlySet<string>? UnreadableVfxPaths { get; init; }

    public static StaticAssetDiscoverySnapshot FromCache(string gameVersion, ObjectAssetCacheSnapshot snapshot)
        => new(
            gameVersion,
            snapshot.StaticCollisionPaths,
            snapshot.StaticGameDataBgObjects,
            snapshot.StaticResolvedVfxEntries) { AwaitingNativePaths = snapshot.AwaitingNativePaths };
}

internal sealed record ResolvedVfxDiscoverySnapshot(
    IReadOnlyList<ResolvedVfxPath> ResolvedVfxPaths,
    bool IsComplete = true);
