using System.Runtime.InteropServices;

namespace Intoner.Objects.Assets;

internal sealed class IndexedAssetFolder(string path, int indexId, uint folderHash) : SqpackFolder(path, indexId, folderHash)
{
    public List<string> Paths { get; } = [];
    public List<string>? LocalFieldPaths { get; set; }
    public List<uint> UnknownFiles { get; } = [];
    public Dictionary<string, IndexedAssetFamily> Families { get; } = new(StringComparer.Ordinal);
}

internal sealed class IndexedAssetFamily(IndexedAssetFolder folder, string prefix, IndexedAssetFamilyGroup group)
{
    private Dictionary<IndexedAssetFamily, bool>? _sharedResources;

    public IndexedAssetFolder Folder { get; } = folder;
    public string Prefix { get; } = prefix;
    public uint PrefixHash { get; } = Lumina.Misc.Crc32.Get(prefix);
    private uint FullPrefixHash { get; } = folder.GetFullHash(prefix);
    public IndexedAssetFamilyGroup Group { get; } = group;
    public HashSet<IndexedAssetSuffix> OriginalSuffixes { get; } = [];
    public SqpackPathNames? RecoveredNames { get; init; }
    public IReadOnlySet<IndexedAssetFamily>? RepeatedFieldSources { get; init; }

    public bool SharesResourcesWith(IndexedAssetFamily source, SqpackIndexSnapshot index, CancellationToken cancellationToken)
    {
        if (ReferenceEquals(this, source) || source.OriginalSuffixes.Count < 2)
        {
            return false;
        }

        _sharedResources ??= [];
        if (_sharedResources.TryGetValue(source, out bool related))
        {
            return related;
        }

        uint firstSource = 0;
        uint firstTarget = 0;
        bool found = false;
        bool distinctSource = false;
        bool distinctTarget = false;
        foreach (IndexedAssetSuffix suffix in source.OriginalSuffixes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            uint sourceHash = source.GetFileHash(suffix);
            uint targetHash = GetFileHash(suffix);

            if (!MatchesRecoveredName(targetHash, suffix)
                || !index.Contains(Folder.GetFileKey(targetHash))
                || !index.Contains(new SqpackIndex2EntryKey(Folder.IndexId, GetFullHash(suffix))))
            {
                continue;
            }

            if (!found)
            {
                firstSource = sourceHash;
                firstTarget = targetHash;
                found = true;
                continue;
            }

            distinctSource |= sourceHash != firstSource;
            distinctTarget |= targetHash != firstTarget;

            if (distinctSource && distinctTarget)
            {
                related = true;
                break;
            }
        }

        _sharedResources.Add(source, related);
        return related;
    }

    public bool MatchesRecoveredName(uint fileHash, IndexedAssetSuffix suffix)
    {
        if (RecoveredNames is null)
        {
            return true;
        }

        SqpackIndex1EntryKey key = Folder.GetFileKey(fileHash);

        if (!RecoveredNames.TryGetValue(key, out string? path) || path is null)
        {
            return false;
        }

        return MatchesPath(path, suffix);
    }

    public bool HasModelSuffix(IndexedAssetSuffix suffix, IndexedFilenameMatches matches)
    {
        if (OriginalSuffixes.Count < 2)
        {
            return false;
        }

        if (OriginalSuffixes.Contains(suffix))
        {
            return true;
        }

        SqpackIndex1EntryKey key = Folder.GetFileKey(GetFileHash(suffix));
        return matches.GetOriginalSourcePath(key) is { } path && MatchesPath(path, suffix);
    }

    public bool MatchesPath(string path, IndexedAssetSuffix suffix)
    {
        int start = Folder.Path.Length + 1;
        return path.Length == start + Prefix.Length + suffix.Text.Length
            && path.AsSpan(0, start - 1).SequenceEqual(Folder.Path) && path[start - 1] == '/'
            && path.AsSpan(start, Prefix.Length).SequenceEqual(Prefix)
            && path.AsSpan(start + Prefix.Length).SequenceEqual(suffix.Text);
    }

    public void AddOriginalSuffix(ReadOnlySpan<char> suffix)
        => OriginalSuffixes.Add(Group.AddSuffix(this, suffix));

    public uint GetFileHash(IndexedAssetSuffix suffix)
        => Prefix.Length == 0 ? Lumina.Misc.Crc32.Get(suffix.Text) : Lumina.Misc.Crc32.Get(suffix.Text, ~PrefixHash);

    public uint GetFullHash(IndexedAssetSuffix suffix)
        => Lumina.Misc.Crc32.Get(suffix.Text, ~FullPrefixHash);
}

internal sealed class IndexedAssetSuffix(string text, IndexedAssetFamily firstSource, IndexedAssetSuffix? next)
{
    private readonly IndexedAssetFamily _firstSource = firstSource;
    private List<IndexedAssetFamily>? _sources;

    public string Text { get; } = text;
    public IndexedAssetSuffix? Next { get; } = next;
    public ReadOnlySpan<IndexedAssetFamily> Sources => _sources is null ? new ReadOnlySpan<IndexedAssetFamily>(in _firstSource) : CollectionsMarshal.AsSpan(_sources);

    public void AddSource(IndexedAssetFamily source)
    {
        if (ReferenceEquals(source, _firstSource))
        {
            return;
        }

        if (_sources is null)
        {
            _sources = [_firstSource, source];
        }
        else if (!_sources.Contains(source))
        {
            _sources.Add(source);
        }
    }

    public bool TryGetNumberedModelStem(out int start, out int width, out bool lettered)
    {
        ReadOnlySpan<char> stem = Text.AsSpan(..^4); // .mdl
        lettered = !stem.IsEmpty && char.IsAsciiLetterLower(stem[^1]);
        ReadOnlySpan<char> numbered = lettered ? stem[..^1] : stem;
        start = numbered.LastIndexOfAnyExceptInRange('0', '9') + 1;
        width = numbered.Length - start;
        return start > 0 && width is 1 or 2 && char.IsAsciiLetterLower(numbered[start - 1]);
    }
}

internal sealed class IndexedAssetFamilyGroup
{
    public Dictionary<int, Dictionary<uint, IndexedAssetSuffix>> Suffixes { get; } = [];

    public Dictionary<int, List<IndexedAssetSuffix>> GetKnownModelSuffixes(IndexedFilenameMatches matches)
    {
        Dictionary<int, List<IndexedAssetSuffix>> patterns = [];
        foreach ((int length, Dictionary<uint, IndexedAssetSuffix> hashes) in Suffixes)
        {
            List<IndexedAssetSuffix> originals = [];
            foreach (IndexedAssetSuffix first in hashes.Values)
            {
                for (IndexedAssetSuffix? suffix = first; suffix is not null; suffix = suffix.Next)
                {
                    foreach (IndexedAssetFamily source in suffix.Sources)
                    {
                        if (source.HasModelSuffix(suffix, matches))
                        {
                            originals.Add(suffix);
                            break;
                        }
                    }
                }
            }

            if (originals.Count > 0)
            {
                patterns.Add(length, originals);
            }
        }

        return patterns;
    }

    public void Add(IndexedAssetFolder folder, ReadOnlySpan<char> filename, int prefixLength)
    {
        IndexedAssetFamily family = GetOrAddFamily(folder, filename[..prefixLength]);
        family.AddOriginalSuffix(filename[prefixLength..]);
    }

    public IndexedAssetFamily GetOrAddFamily(IndexedAssetFolder folder, ReadOnlySpan<char> prefix)
    {
        Dictionary<string, IndexedAssetFamily>.AlternateLookup<ReadOnlySpan<char>> lookup = folder.Families.GetAlternateLookup<ReadOnlySpan<char>>();

        if (!lookup.TryGetValue(prefix, out IndexedAssetFamily? family))
        {
            family = new(folder, prefix.ToString(), this);
            lookup[prefix] = family;
        }

        return family;
    }

    public IndexedAssetSuffix AddSuffix(IndexedAssetFamily family, ReadOnlySpan<char> suffix)
    {
        if (!Suffixes.TryGetValue(suffix.Length, out Dictionary<uint, IndexedAssetSuffix>? hashes))
        {
            hashes = [];
            Suffixes.Add(suffix.Length, hashes);
        }

        uint hash = Lumina.Misc.Crc32.Get(suffix);
        _ = hashes.TryGetValue(hash, out IndexedAssetSuffix? first);
        IndexedAssetSuffix? entry = first;
        while (entry is not null && !entry.Text.AsSpan().SequenceEqual(suffix))
        {
            entry = entry.Next;
        }

        if (entry is null)
        {
            entry = new(suffix.ToString(), family, first);
            hashes[hash] = entry;
        }
        else
        {
            entry.AddSource(family);
        }

        return entry;
    }
}
