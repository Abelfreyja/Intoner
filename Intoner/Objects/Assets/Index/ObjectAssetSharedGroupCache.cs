using Intoner.Objects.Resources;

namespace Intoner.Objects.Assets;

/// <summary> resolves shared group assets and reuses completed reads </summary>
internal interface IObjectAssetSharedGroupCache
{
    /// <summary> reads the group on demand, returning null for an invalid path </summary>
    SharedGroupAssetInfo? GetOrAnalyze(string sharedGroupPath, CancellationToken cancellationToken = default);
}

internal sealed class ObjectAssetSharedGroupCache : IObjectAssetSharedGroupCache
{
    private readonly SharedGroupAssetResolver _resolver;
    private readonly Dictionary<string, SharedGroupAssetInfo> _sharedGroups = new(StringComparer.OrdinalIgnoreCase);
    private readonly Lock _lock = new();

    public ObjectAssetSharedGroupCache(IObjectAssetFiles gameData)
        : this(new SharedGroupAssetResolver(gameData))
    { }

    private ObjectAssetSharedGroupCache(SharedGroupAssetResolver resolver)
        => _resolver = resolver;

    public static ObjectAssetSharedGroupCache ForDiscovery(IObjectAssetFiles gameData, LayoutDiscoveryMode mode = LayoutDiscoveryMode.ModelsAndVfx)
        => new(new SharedGroupAssetResolver(gameData, mode));

    public IReadOnlySet<string> GetLoadedPaths()
    {
        lock (_lock)
        {
            return _resolver.LoadedPaths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
    }

    public SharedGroupAssetInfo? GetOrAnalyze(string sharedGroupPath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string path = ObjectResolvedPath.FromGamePath(sharedGroupPath).Path;

        if (ObjectAssetPathRules.ClassifyKnownAssetPathNormalized(path) != AssetPathKind.SharedGroup)
        {
            return null;
        }

        lock (_lock)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (_sharedGroups.TryGetValue(path, out SharedGroupAssetInfo? cached))
            {
                return cached;
            }

            SharedGroupAssetInfo analyzed = _resolver.AnalyzeNormalizedSharedGroup(path, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            if (analyzed.IsComplete)
            {
                _sharedGroups.Add(path, analyzed);
            }

            return analyzed;
        }
    }
}