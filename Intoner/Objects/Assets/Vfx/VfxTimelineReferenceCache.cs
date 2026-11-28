using Intoner.Objects.Resources;

namespace Intoner.Objects.Assets;

internal sealed class VfxTimelineReferenceCache
{
    private readonly Dictionary<string, TmbVfxReferenceCollection> _references = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _absent = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<string> LoadedPaths => _references.Keys;

    public TmbVfxReferenceCollection GetLoadedReferences(string path) => _references[path];

    public TmbVfxReferenceCollection Get(TmbVfxReferenceReader timelineReader, string timelinePath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ObjectResolvedPath normalizedPath = ObjectResolvedPath.FromGamePath(timelinePath);
        string path = normalizedPath.Path;

        if (_references.TryGetValue(path, out TmbVfxReferenceCollection references))
        {
            return references;
        }

        if (_absent.Contains(path))
        {
            return new([], true);
        }

        references = timelineReader.CollectReferences(normalizedPath, out bool parsedRoot, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        if (references.IsComplete)
        {
            if (parsedRoot)
            {
                _references.Add(path, references);
            }
            else
            {
                _absent.Add(path);
            }
        }

        return references;
    }
}
