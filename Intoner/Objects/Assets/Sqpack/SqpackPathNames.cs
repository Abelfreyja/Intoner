using Intoner.Objects.Resources;

namespace Intoner.Objects.Assets;

internal sealed class SqpackPathNames
{
    private readonly OrderedDictionary<SqpackIndex1EntryKey, string?> _names = [];

    public IEnumerable<string> Paths => _names.Values.OfType<string>();

    public void Add(SqpackIndex1EntryKey key, string? path)
    {
        if (path is not null && !ObjectResourcePathEncoding.TryGetGamePathByteCount(path, out _))
        {
            path = null;
        }

        if (!_names.TryAdd(key, path) && !string.Equals(_names[key], path, StringComparison.Ordinal))
        {
            _names[key] = null;
        }
    }

    public bool TryGetValue(SqpackIndex1EntryKey key, out string? path)
        => _names.TryGetValue(key, out path);

    public string[] GetSortedPaths()
        => Paths.Order(StringComparer.Ordinal).ToArray();
}