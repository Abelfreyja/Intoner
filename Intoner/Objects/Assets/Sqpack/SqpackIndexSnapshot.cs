using Intoner.Objects.Resources;
using System.Collections.Frozen;
using System.Collections.Immutable;

namespace Intoner.Objects.Assets;

internal sealed class SqpackIndexSnapshot
{
    private readonly Dictionary<int, Index1Archive> _index1Entries;
    private readonly Dictionary<int, ReadOnlyMemory<uint>> _index2Entries;
    private readonly HashSet<string> _normalizedNamedPathSet;
    private readonly (SqpackIndex1EntryKey Key, string Path)[] _namedIndex1Paths;

    public SqpackIndexSnapshot(string gameVersion, IEnumerable<SqpackIndex1EntryKey> index1Entries,
        IEnumerable<SqpackIndex2EntryKey> index2Entries, IReadOnlyList<string> namedPaths)
        : this(gameVersion, BuildIndex(index1Entries, static entry => entry.IndexId, static entry => entry.PackedHash),
            BuildIndex(index2Entries, static entry => entry.IndexId, static entry => entry.FullHash), namedPaths)
    {
    }

    private SqpackIndexSnapshot(string gameVersion, Dictionary<int, ReadOnlyMemory<ulong>> index1, Dictionary<int, ReadOnlyMemory<uint>> index2,
        IReadOnlyList<string> namedPaths)
    {
        _index1Entries = index1.ToDictionary(static pair => pair.Key, static pair => new Index1Archive(pair.Value));
        _index2Entries = index2;
        _normalizedNamedPathSet = new(StringComparer.OrdinalIgnoreCase);
        List<(SqpackIndex1EntryKey Key, string Path)> index1Paths = new(namedPaths.Count);
        for (int i = 0; i < namedPaths.Count; ++i)
        {
            string path = namedPaths[i];
            string gamePath = ObjectResolvedPath.FromGamePath(path).Path;
            string normalizedPath = gamePath.Length == 0 ? GameAssetPathRules.NormalizeGamePath(path) : gamePath;

            if (!string.IsNullOrWhiteSpace(normalizedPath))
            {
                _normalizedNamedPathSet.Add(normalizedPath);
            }

            if (gamePath.Length > 0 && SqpackPathHash.TryCompute(gamePath, out SqpackPathHash hash))
            {
                index1Paths.Add((hash.Index1, gamePath.ToLowerInvariant()));
            }
        }

        _namedIndex1Paths = index1Paths.ToArray();
        GameVersion = gameVersion;
        NamedPaths = namedPaths;
    }

    public static SqpackIndexSnapshot Unavailable { get; } = new(string.Empty, index1: [], index2: [], namedPaths: []) { IsAvailable = false };
    public bool IsAvailable { get; private init; } = true;
    public string GameVersion { get; }
    public IReadOnlyList<string> NamedPaths { get; }
    public ReadOnlySpan<(SqpackIndex1EntryKey Key, string Path)> NamedIndex1Paths => _namedIndex1Paths;
    public int Index1Count => _index1Entries.Values.Sum(static archive => archive.Entries.Length);
    public int Index2Count => _index2Entries.Values.Sum(static entries => entries.Length);
    public bool HasEntries => _index1Entries.Count > 0 || _index2Entries.Count > 0 || NamedPaths.Count > 0;

    public bool ContainsPath(string path)
    {
        string normalizedPath = GameAssetPathRules.NormalizeGamePath(path);
        if (_normalizedNamedPathSet.Contains(normalizedPath))
        {
            return true;
        }

        return SqpackPathHash.TryCompute(normalizedPath, out SqpackPathHash hash)
            && (Contains(hash.Index1) || Contains(hash.Index2));
    }

    public bool ContainsBothIndexes(SqpackPathHash hash)
        => Contains(hash.Index1) && Contains(hash.Index2);

    public bool Contains(SqpackIndex1EntryKey entry)
        => GetIndex1Archive(entry.IndexId).GetFolderEntries(entry.FolderHash).Span.BinarySearch(entry.PackedHash) >= 0;

    public bool Contains(SqpackIndex2EntryKey entry)
        => _index2Entries.TryGetValue(entry.IndexId, out ReadOnlyMemory<uint> index)
        && index.Span.BinarySearch(entry.FullHash) >= 0;

    public bool ContainsFolder(int indexId, uint folderHash)
        => GetIndex1Archive(indexId).ContainsFolder(folderHash);

    public Index1Archive GetIndex1Archive(int indexId)
        => _index1Entries.TryGetValue(indexId, out Index1Archive? archive) ? archive : Index1Archive.Empty;

    public IEnumerable<(int IndexId, uint FolderHash)> EnumerateIndex1Folders(byte category)
    {
        foreach ((int indexId, Index1Archive archive) in _index1Entries)
        {
            if (indexId >> 16 != category)
            {
                continue;
            }

            foreach (uint folderHash in archive.FolderHashes)
            {
                yield return (indexId, folderHash);
            }
        }
    }

    public IEnumerable<SqpackIndex1EntryKey> EnumerateIndex1Entries(int indexId, uint folderHash)
    {
        ReadOnlyMemory<ulong> entries = GetIndex1Archive(indexId).GetFolderEntries(folderHash);
        for (int i = 0; i < entries.Length; ++i)
        {
            yield return new(indexId, folderHash, SqpackIndex1EntryKey.ReadFileHash(entries.Span[i]));
        }
    }

    public IEnumerable<SqpackIndex1EntryKey> EnumerateIndex1Entries(byte category)
    {
        foreach ((int indexId, Index1Archive archive) in _index1Entries)
        {
            if (indexId >> 16 != category)
            {
                continue;
            }

            ReadOnlyMemory<ulong> entries = archive.Entries;
            for (int i = 0; i < entries.Length; ++i)
            {
                yield return new SqpackIndex1EntryKey(indexId, entries.Span[i]);
            }
        }
    }

    internal sealed class Index1Archive
    {
        private readonly FrozenDictionary<uint, (int Start, int Count)> _folders;
        public static Index1Archive Empty { get; } = new(default);
        public ReadOnlyMemory<ulong> Entries { get; }
        public ImmutableArray<uint> FolderHashes => _folders.Keys;

        public bool ContainsFolder(uint hash) => _folders.ContainsKey(hash);

        public ReadOnlyMemory<ulong> GetFolderEntries(uint hash)
            => _folders.TryGetValue(hash, out (int Start, int Count) folder) ? Entries.Slice(folder.Start, folder.Count) : default;

        public Index1Archive(ReadOnlyMemory<ulong> hashes)
        {
            Entries = hashes;
            ReadOnlySpan<ulong> entries = hashes.Span;
            int folderCount = entries.Length > 0 ? 1 : 0;
            for (int i = 1; i < entries.Length; ++i)
            {
                if (SqpackIndex1EntryKey.ReadFolderHash(entries[i]) != SqpackIndex1EntryKey.ReadFolderHash(entries[i - 1]))
                {
                    ++folderCount;
                }
            }

            Dictionary<uint, (int, int)> folders = new(folderCount);
            int start = 0;
            while (start < entries.Length)
            {
                uint hash = SqpackIndex1EntryKey.ReadFolderHash(entries[start]);
                int end = start + 1;
                while (end < entries.Length && SqpackIndex1EntryKey.ReadFolderHash(entries[end]) == hash)
                {
                    ++end;
                }
                folders.Add(hash, (start, end - start));
                start = end;
            }
            _folders = folders.ToFrozenDictionary();
        }
    }

    public static SqpackIndexSnapshot FromFiles(string gameVersion, IEnumerable<SqpackIndexFile> files, CancellationToken cancellationToken)
    {
        Dictionary<int, ReadOnlyMemory<ulong>> index1 = [];
        Dictionary<int, ReadOnlyMemory<uint>> index2 = [];
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        bool readAnyFile = false;
        foreach (SqpackIndexFile file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            readAnyFile = true;
            AddHashes(index1, file.IndexId, file.Index1Hashes);
            AddHashes(index2, file.IndexId, file.Index2Hashes);
            foreach (string namedPath in file.NamedPaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string path = GameAssetPathRules.NormalizeGamePath(namedPath);

                if (!string.IsNullOrWhiteSpace(path))
                {
                    names.Add(path);
                }
            }
        }

        return readAnyFile
            ? new(gameVersion, index1, index2, names.Order(StringComparer.OrdinalIgnoreCase).ToArray())
            : Unavailable;
    }

    private static Dictionary<int, ReadOnlyMemory<THash>> BuildIndex<TEntry, THash>(
        IEnumerable<TEntry> entries, Func<TEntry, int> indexId, Func<TEntry, THash> hash)
        where THash : struct, IComparable<THash>
    {
        Dictionary<int, ReadOnlyMemory<THash>> indexes = [];
        foreach (IGrouping<int, THash> group in entries.GroupBy(indexId, hash))
        {
            AddHashes(indexes, group.Key, group.ToArray());
        }

        return indexes;
    }

    private static void AddHashes<T>(Dictionary<int, ReadOnlyMemory<T>> index, int indexId, ReadOnlyMemory<T> hashes)
        where T : struct, IComparable<T>
    {
        if (hashes.IsEmpty)
            return;

        index.TryGetValue(indexId, out ReadOnlyMemory<T> previous);
        if (previous.IsEmpty)
        {
            ReadOnlySpan<T> values = hashes.Span;
            int i = 1;
            while (i < values.Length && values[i - 1].CompareTo(values[i]) < 0)
                ++i;

            if (i == values.Length)
            {
                index.Add(indexId, hashes);
                return;
            }
        }

        T[] sorted = [.. previous.Span, .. hashes.Span];
        Array.Sort(sorted);
        int count = 1;
        for (int i = 1; i < sorted.Length; ++i)
        {
            if (sorted[i].CompareTo(sorted[count - 1]) != 0)
                sorted[count++] = sorted[i];
        }

        if (count != sorted.Length)
            Array.Resize(ref sorted, count);
        index[indexId] = sorted;
    }
}
