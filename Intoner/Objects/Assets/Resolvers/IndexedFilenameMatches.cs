using Intoner.Objects.Resources;

namespace Intoner.Objects.Assets;

internal sealed class IndexedFilenameMatches(SqpackIndexSnapshot index)
{
    private readonly HashSet<SqpackIndex1EntryKey> _known = [];
    private readonly Dictionary<SqpackIndex1EntryKey, FilenameCandidate?> _candidates = [];

    public IEnumerable<string> AcceptedPaths
        => _candidates.Values.OfType<FilenameCandidate>().Where(HasValidSource).Select(static candidate => candidate.Path).Order(StringComparer.Ordinal);

    public IEnumerable<(IndexedAssetFolder Folder, string Path)> UniquePaths
        => _candidates.Values.OfType<FilenameCandidate>().Select(static candidate => (candidate.Folder, candidate.Path));

    public void RecordKnown(SqpackIndex1EntryKey key) => _known.Add(key);
    public bool IsKnown(SqpackIndex1EntryKey key) => _known.Contains(key);
    public bool HasCandidate(SqpackIndex1EntryKey key) => _candidates.ContainsKey(key);

    public string? GetOriginalSourcePath(SqpackIndex1EntryKey key)
        => _candidates.TryGetValue(key, out FilenameCandidate? candidate) && candidate is not null && HasOriginalSource(candidate)
            ? candidate.Path : null;

    public bool NeedsEvidence(SqpackIndex1EntryKey key, string filename)
    {
        if (_known.Contains(key))
        {
            return false;
        }

        if (!_candidates.TryGetValue(key, out FilenameCandidate? candidate))
        {
            return true;
        }

        return candidate is not null && (!HasValidSource(candidate) || !candidate.Filename.SequenceEqual(filename));
    }

    public List<(SqpackIndex1EntryKey Key, IndexedAssetFolder Folder, string Path)> SnapshotDirectMatches()
    {
        List<(SqpackIndex1EntryKey Key, IndexedAssetFolder Folder, string Path)> sources = [];
        foreach ((SqpackIndex1EntryKey key, FilenameCandidate? source) in _candidates)
        {
            if (source is { HasDirectMatch: true })
            {
                sources.Add((key, source.Folder, source.Path));
            }
        }

        return sources;
    }

    public SqpackPathNames GetKnownNames(IReadOnlyCollection<IndexedAssetFolder> folders,
        HashSet<(int, uint)> identities, CancellationToken cancellationToken)
    {
        SqpackPathNames names = new();
        foreach ((SqpackIndex1EntryKey key, string path) in index.NamedIndex1Paths)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (identities.Contains((key.IndexId, key.FolderHash)))
            {
                names.Add(key, path);
            }
        }

        foreach (IndexedAssetFolder folder in folders)
        {
            if (!identities.Contains((folder.IndexId, folder.FolderHash)))
            {
                continue;
            }

            IEnumerable<string> paths = folder.LocalFieldPaths is { } localPaths ? folder.Paths.Concat(localPaths) : folder.Paths;
            foreach (string path in paths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                uint hash = Lumina.Misc.Crc32.Get(path.AsSpan(folder.Path.Length + 1));
                names.Add(folder.GetFileKey(hash), path);
            }
        }

        foreach ((SqpackIndex1EntryKey key, FilenameCandidate? candidate) in _candidates)
        {
            if (!identities.Contains((key.IndexId, key.FolderHash)))
            {
                continue;
            }

            if (candidate is not null && HasValidSource(candidate))
            {
                names.Add(key, candidate.Path);
            }
            else
            {
                names.Add(key, null);
            }
        }

        return names;
    }

    private bool HasValidSource(FilenameCandidate candidate)
    {
        if (HasOriginalSource(candidate))
        {
            return true;
        }

        foreach (SqpackIndex1EntryKey source in candidate.FieldSources!)
        {
            if (_candidates.TryGetValue(source, out FilenameCandidate? match) && match is not null && HasOriginalSource(match))
            {
                return true;
            }
        }

        return false;
    }

    private bool HasOriginalSource(FilenameCandidate candidate)
        => candidate.FieldSources is not { } sources || _known.Overlaps(sources);

    public void Add(IndexedAssetFolder folder, ReadOnlySpan<char> filename, SqpackIndex1EntryKey? source = null)
    {
        SqpackIndex1EntryKey key = folder.GetFileKey(Lumina.Misc.Crc32.Get(filename));

        if (_known.Contains(key) || !index.Contains(key))
        {
            return;
        }

        if (!index.Contains(new SqpackIndex2EntryKey(key.IndexId, folder.GetFullHash(filename))))
        {
            return;
        }

        if (!_candidates.TryGetValue(key, out FilenameCandidate? candidate))
        {
            string path = string.Concat(folder.Path, "/", filename);
            _candidates.Add(key, ObjectResourcePathEncoding.TryGetGamePathByteCount(path, out _) ? new(folder, path, source) : null);
        }
        else if (candidate is not null)
        {
            if (!string.Equals(candidate.Folder.Path, folder.Path, StringComparison.Ordinal) || !candidate.Filename.SequenceEqual(filename))
            {
                _candidates[key] = null;
            }
            else if (source is { } dependency)
            {
                candidate.FieldSources?.Add(dependency);
            }
            else
            {
                candidate.FieldSources = null;
            }
        }
    }

    private sealed class FilenameCandidate(IndexedAssetFolder folder, string path, SqpackIndex1EntryKey? source)
    {
        public IndexedAssetFolder Folder { get; } = folder;
        public string Path { get; } = path;
        public ReadOnlySpan<char> Filename => Path.AsSpan(Folder.Path.Length + 1);
        public bool HasDirectMatch => FieldSources is null;
        public HashSet<SqpackIndex1EntryKey>? FieldSources { get; set; } = source is { } dependency ? [dependency] : null;
    }
}
