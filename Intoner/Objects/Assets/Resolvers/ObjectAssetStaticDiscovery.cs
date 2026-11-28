using Intoner.Objects.Assets.Cache;
using Intoner.Objects.Resources;
using Intoner.Services.Loading;
using Microsoft.Extensions.Logging;

namespace Intoner.Objects.Assets;

internal sealed class ObjectAssetStaticDiscovery
{
    // THESE ARE NOT ARTIFICIAL WAITS, JUST "LOADING BAR" PROGRESS ESTIMATES !!!
    private const double IndexMilliseconds = 550d;
    private readonly ILogger<ObjectAssetStaticDiscovery> _logger;
    private readonly IObjectAssetGameData _gameData;
    private readonly ISqpackIndexLoader _sqpackIndexLoader;
    private readonly IGameDataLayoutAssetResolver _gameDataLayoutAssetResolver;
    private readonly StaticVfxDiscovery _vfxDiscovery;

    public ObjectAssetStaticDiscovery(
        ILogger<ObjectAssetStaticDiscovery> logger,
        IObjectAssetGameData gameData,
        ISqpackIndexLoader sqpackIndexLoader,
        IGameDataLayoutAssetResolver gameDataLayoutAssetResolver,
        StaticVfxDiscovery vfxDiscovery)
    {
        _logger = logger;
        _gameData = gameData;
        _sqpackIndexLoader = sqpackIndexLoader;
        _gameDataLayoutAssetResolver = gameDataLayoutAssetResolver;
        _vfxDiscovery = vfxDiscovery;
    }

    internal readonly record struct PreparedDiscovery(ObjectAssetCacheSnapshot? Snapshot, AssetDependencyPaths? NativePaths)
    {
        public ObjectAssetCacheSnapshot Cache => Snapshot ?? ObjectAssetCacheSnapshot.Empty;
        public ObjectAssetCacheSectionSet Sections => (ObjectAssetCacheSectionSet.AllStatic & ~Cache.Sections)
            | (NativePaths is { IsComplete: true } ? Cache.AwaitingNativePaths : ObjectAssetCacheSectionSet.None);

        public double EstimatedMilliseconds => EstimateMilliseconds(Sections);
    }

    internal static double EstimateMilliseconds(ObjectAssetCacheSectionSet sections)
    {
        if (sections == ObjectAssetCacheSectionSet.None)
        {
            return 0d;
        }

        double vfx = sections.HasAny(ObjectAssetCacheSectionSet.StaticResolvedVfx) ? StaticVfxDiscovery.EstimatedMilliseconds : 0d;
        return IndexMilliseconds + EstimateLayoutMilliseconds(sections) + vfx;
    }

    private static double EstimateLayoutMilliseconds(ObjectAssetCacheSectionSet sections)
    {
        if (sections.HasAny(ObjectAssetCacheSectionSet.StaticBgObjects))
        {
            return 15_500d;
        }

        return sections.HasAny(ObjectAssetCacheSectionSet.StaticResolvedVfx) ? 12_500d : 0d;
    }

    public PreparedDiscovery Prepare(ObjectAssetCacheSnapshot cache, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        AssetDependencyPaths? nativePaths = cache.AwaitingNativePaths != ObjectAssetCacheSectionSet.None
            ? NativeAssetPathReader.TryRead(_gameData, _logger, cancellationToken)
            : null;
        return new PreparedDiscovery(cache, nativePaths);
    }

    public StaticAssetDiscoverySnapshot Discover(string gameVersion, PreparedDiscovery prepared = default, LoadProgress progress = default)
    {
        CancellationToken cancellationToken = progress.CancellationToken;
        cancellationToken.ThrowIfCancellationRequested();
        ObjectAssetCacheSnapshot cache = prepared.Cache;
        ObjectAssetCacheSectionSet work = prepared.Sections;

        if (work == ObjectAssetCacheSectionSet.None)
        {
            _logger.LogInformation(
                "loaded static object asset discovery snapshot from cache with {CollisionPathCount} sqpack named paths, {GameDataBgObjectCount} game data bgobject models, and {ResolvedVfxCount} resolved vfx paths",
                cache.StaticCollisionPaths.Count, cache.StaticGameDataBgObjects.Count, cache.StaticResolvedVfxEntries.Count);
            progress.Report(1d);
            return StaticAssetDiscoverySnapshot.FromCache(gameVersion, cache);
        }

        ObjectAssetCacheSectionSet awaiting = cache.AwaitingNativePaths;
        IReadOnlyCollection<BgObjectAsset> resolvedBgObjectAssets = cache.StaticGameDataBgObjects;
        IReadOnlyCollection<ResolvedVfxPath> resolvedVfxAssets = cache.StaticResolvedVfxEntries;
        bool discoverModels = work.HasAny(ObjectAssetCacheSectionSet.StaticBgObjects);
        bool discoverVfx = work.HasAny(ObjectAssetCacheSectionSet.StaticResolvedVfx);

        LoadProgressPlan progressPlan = progress.CreatePlan(prepared.EstimatedMilliseconds);
        SqpackIndexSnapshot indexSnapshot = _sqpackIndexLoader.Load(cancellationToken);
        bool discoverCollisionPaths = work.HasAny(ObjectAssetCacheSectionSet.StaticCollisionPaths);
        IReadOnlyList<string> resolvedCollisionPaths = discoverCollisionPaths
            ? BuildStaticCollisionPaths(indexSnapshot.NamedPaths, cancellationToken)
            : cache.StaticCollisionPaths;
        progressPlan.Next(IndexMilliseconds).Report(1d);

        ObjectAssetCacheSectionSet cacheableSections = ObjectAssetCacheSectionSet.AllStatic;

        if (discoverCollisionPaths && !indexSnapshot.IsAvailable)
        {
            cacheableSections &= ~ObjectAssetCacheSectionSet.StaticCollisionPaths;
        }

        HashSet<string>? unreadableVfxPaths = null;

        if (discoverModels || discoverVfx)
        {
            TmbVfxReferenceReader timelineReader = new(_gameData, cacheParsedFiles: true);
            LoadProgress layoutProgress = progressPlan.Next(EstimateLayoutMilliseconds(work));
            LayoutDiscoveryMode mode = (discoverModels, discoverVfx) switch
            {
                (true, true) => LayoutDiscoveryMode.ModelsAndVfx,
                (true, false) => LayoutDiscoveryMode.ModelsOnly,
                _ => LayoutDiscoveryMode.VfxOnly,
            };
            LayoutAssetDiscoveryResult layout = _gameDataLayoutAssetResolver.Resolve(indexSnapshot, layoutProgress,
                prepared.NativePaths, mode, timelineReader);
            layoutProgress.Report(1d);
            bool nativePathsComplete = layout.NativePathsComplete;

            if (discoverModels)
            {
                resolvedBgObjectAssets = SelectAssets(ObjectAssetCacheSectionSet.StaticBgObjects, resolvedBgObjectAssets,
                    layout.BgObjects, layout.BgObjectsComplete);
            }

            if (layout.VfxPaths is { } vfxPaths)
            {
                ResolvedVfxDiscoverySnapshot vfx = _vfxDiscovery.Resolve(vfxPaths, layout.VfxComplete, timelineReader,
                    progressPlan.Next(StaticVfxDiscovery.EstimatedMilliseconds));
                foreach (ResolvedVfxPath path in vfx.ResolvedVfxPaths.Where(static asset => asset.Analysis is null))
                {
                    (unreadableVfxPaths ??= new(StringComparer.OrdinalIgnoreCase)).Add(path.Path);
                }

                resolvedVfxAssets = SelectAssets(ObjectAssetCacheSectionSet.StaticResolvedVfx, resolvedVfxAssets,
                    vfx.ResolvedVfxPaths, vfx.IsComplete);
            }

            IReadOnlyCollection<T> SelectAssets<T>(ObjectAssetCacheSectionSet section, IReadOnlyCollection<T> cached,
                IReadOnlyCollection<T> discovered, bool complete)
            {
                if (!complete)
                {
                    if (cache.Sections.HasAny(section))
                    {
                        return cached;
                    }

                    cacheableSections &= ~section;
                }
                else if (nativePathsComplete)
                {
                    awaiting &= ~section;
                }
                else
                {
                    awaiting |= section;
                }

                return discovered;
            }
        }

        string resolvedGameVersion = !string.IsNullOrWhiteSpace(gameVersion)
            ? gameVersion
            : indexSnapshot.GameVersion;

        cancellationToken.ThrowIfCancellationRequested();

        _logger.LogInformation(
            "built static asset discovery snapshot with {CollisionPathCount} sqpack named paths, {GameDataBgObjectCount} game data bgobject models, and {ResolvedVfxCount} resolved vfx paths",
            resolvedCollisionPaths.Count,
            resolvedBgObjectAssets.Count,
            resolvedVfxAssets.Count);

        progress.Report(1d);
        return new StaticAssetDiscoverySnapshot(
            resolvedGameVersion,
            resolvedCollisionPaths,
            resolvedBgObjectAssets,
            resolvedVfxAssets,
            cacheableSections) { AwaitingNativePaths = awaiting, UnreadableVfxPaths = unreadableVfxPaths };
    }

    private static IReadOnlyList<string> BuildStaticCollisionPaths(
        IEnumerable<string> paths,
        CancellationToken cancellationToken)
    {
        HashSet<string> collisionPaths = new(StringComparer.OrdinalIgnoreCase);
        foreach (string path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string normalizedPath = ObjectResolvedPath.FromGamePath(path).Path;
            if (ObjectAssetPathRules.IsRelevantSqpackCatalogSeedPath(normalizedPath))
            {
                _ = collisionPaths.Add(normalizedPath);
            }
        }

        return collisionPaths
            .OrderBy(static path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
}
