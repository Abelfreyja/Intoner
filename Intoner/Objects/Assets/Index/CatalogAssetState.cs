using Dalamud.Game;
using Intoner.Objects.Assets.Cache;
using System.Collections.Immutable;

namespace Intoner.Objects.Assets;

internal sealed class CatalogAssetState(Lock? syncRoot = null)
{
    public Lock SyncRoot { get; } = syncRoot ?? new();

    private BgObjectAsset[]? _bgObjectSnapshot;
    private RuntimeVfxAsset[]? _standaloneVfxSnapshot;

    public string GameVersion { get; set; } = string.Empty;
    public string SqpackIndexFingerprint { get; set; } = string.Empty;
    public ClientLanguage Language { get; set; }
    public PathKnowledgeBase KnowledgeBase { get; } = new();
    public HashSet<string> StaticCollisionPaths { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, BgObjectAsset> GameDataBgObjects { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, ObservedBgModelState> BgModels { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, RuntimeVfxAssetState> VfxAssets { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, VfxTimelineReferenceInfo> StaticTimelineReferencedVfx { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, VfxTimelineReferenceInfo> RuntimeTimelineReferencedVfx { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, AssetPathSource> ProcessedTimelinePaths { get; } = new(StringComparer.OrdinalIgnoreCase);
    public VfxTimelineReferenceCache TimelineReferences { get; } = new();
    public long BgObjectSectionVersion { get; private set; }
    public long StandaloneVfxSectionVersion { get; private set; }
    public bool StaticVfxCacheable { get; set; }
    public ObjectAssetCacheSectionSet AwaitingNativePaths { get; set; }
    public ObjectAssetCacheSectionSet DirtyCacheSections { get; set; }
    public long CacheRevision { get; set; }
    public ImmutableDictionary<ObjectAssetCacheSectionKind, string> CacheSectionHashes { get; set; }
        = ImmutableDictionary<ObjectAssetCacheSectionKind, string>.Empty;

    public ObjectAssetCatalogSnapshot GetCatalogSnapshot(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        BgObjectAsset[] bgObjects = _bgObjectSnapshot ?? ObjectAssetBgModelCatalog.BuildSnapshot(this, cancellationToken);
        RuntimeVfxAsset[] standaloneVfx = _standaloneVfxSnapshot ?? ObjectAssetStandaloneVfxCatalog.BuildSnapshot(this, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        _bgObjectSnapshot = bgObjects;
        _standaloneVfxSnapshot = standaloneVfx;
        return new(bgObjects, BgObjectSectionVersion, standaloneVfx, StandaloneVfxSectionVersion);
    }

    public void InvalidateBgObjects()
    {
        _bgObjectSnapshot = null;
        ++BgObjectSectionVersion;
    }

    public void InvalidateStandaloneVfx()
    {
        _standaloneVfxSnapshot = null;
        ++StandaloneVfxSectionVersion;
    }

    public void MarkCacheSectionsDirty(ObjectAssetCacheSectionSet sections)
    {
        if (sections != ObjectAssetCacheSectionSet.None)
        {
            DirtyCacheSections |= sections;
            ++CacheRevision;
        }
    }
}
