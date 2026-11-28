namespace Intoner.Objects.Assets;

internal sealed class MapModelSubgroupResolver(SqpackIndexSnapshot index, IndexedFilenameMatches matches, CancellationToken cancellationToken)
{
    private const int ModelPrefixLength = 8;

    public IReadOnlyList<IndexedAssetFamily> Find(IReadOnlyCollection<IndexedAssetFolder> folders, IndexedAssetFamilyGroup models)
    {
        Dictionary<int, List<IndexedAssetSuffix>> patterns = models.GetKnownModelSuffixes(matches);
        if (patterns.Count == 0)
        {
            return [];
        }

        Dictionary<IndexedAssetFolder, Dictionary<string, ModelPrefixProposal>> proposedFolders = FindModelPrefixes(folders, patterns);

        if (proposedFolders.Count == 0)
        {
            return [];
        }

        HashSet<(int, uint)> identities = proposedFolders.Keys.Select(static folder => (folder.IndexId, folder.FolderHash)).ToHashSet();
        SqpackPathNames knownNames = matches.GetKnownNames(folders, identities, cancellationToken);
        SqpackPathNames recoveredNames = new();
        List<IndexedAssetFamily> families = [];
        foreach ((IndexedAssetFolder folder, Dictionary<string, ModelPrefixProposal> proposals) in proposedFolders)
        {
            CollectKnownModelNames(folder, proposals, knownNames);
            foreach (ModelPrefixProposal proposal in proposals.Values)
            {
                if (RecoverModelFamily(folder, proposal, models, recoveredNames) is { } family)
                {
                    families.Add(family);
                }
            }
        }

        return families;
    }

    private Dictionary<IndexedAssetFolder, Dictionary<string, ModelPrefixProposal>> FindModelPrefixes(
        IReadOnlyCollection<IndexedAssetFolder> folders, Dictionary<int, List<IndexedAssetSuffix>> patterns)
    {
        Dictionary<IndexedAssetFolder, Dictionary<string, ModelPrefixProposal>> proposedFolders = [];
        char[] buffer = new char[ModelPrefixLength + patterns.Keys.Max()];
        foreach (IndexedAssetFolder folder in folders)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (folder.UnknownFiles.Count == 0 || !folder.Path.StartsWith("bg/", StringComparison.Ordinal))
            {
                continue;
            }

            string[] maps = folder.Families.Keys.Where(static prefix => prefix.Length == 4).ToArray();

            if (maps.Length == 0)
            {
                continue;
            }

            uint[] unknown = folder.UnknownFiles.Where(hash => !matches.HasCandidate(folder.GetFileKey(hash))).ToArray();

            if (unknown.Length == 0)
            {
                continue;
            }

            Dictionary<uint, int> hashes = new(unknown.Length);
            int[] next = new int[unknown.Length];
            Dictionary<string, ModelPrefixProposal> prefixes = new(StringComparer.Ordinal);
            foreach ((int length, List<IndexedAssetSuffix> suffixes) in patterns)
            {
                Span<char> filename = buffer.AsSpan(0, ModelPrefixLength + length);
                maps[0].AsSpan().CopyTo(filename);
                "_00_".AsSpan().CopyTo(filename[4..]);
                suffixes[0].Text.AsSpan().CopyTo(filename[ModelPrefixLength..]);
                SqpackCrcField layout = new(filename, 5, 2);
                hashes.Clear();
                for (int file = 0; file < unknown.Length; ++file)
                {
                    uint key = layout.GetHashKey(unknown[file]);
                    next[file] = hashes.GetValueOrDefault(key, -1);
                    hashes[key] = file;
                }

                foreach (string map in maps)
                {
                    map.AsSpan().CopyTo(filename);
                    foreach (IndexedAssetSuffix suffix in suffixes)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        suffix.Text.AsSpan().CopyTo(filename[ModelPrefixLength..]);
                        SqpackCrcField field = new(filename, 5, 2);

                        if (!hashes.TryGetValue(field.HashKey, out int head))
                        {
                            continue;
                        }

                        for (int file = head; file >= 0; file = next[file])
                        {
                            uint hash = unknown[file];

                            Span<char> subgroup = filename.Slice(5, 2);
                            if (!field.TryWriteCharacters(hash, subgroup) || subgroup.IndexOfAnyExcept("abcdefghijklmnopqrstuvwxyz0123456789") >= 0)
                            {
                                continue;
                            }

                            ReadOnlySpan<char> prefix = filename[..ModelPrefixLength];

                            if (folder.Families.GetAlternateLookup<ReadOnlySpan<char>>().ContainsKey(prefix)
                                || !index.Contains(new SqpackIndex2EntryKey(folder.IndexId, folder.GetFullHash(filename))))
                            {
                                continue;
                            }

                            Dictionary<string, ModelPrefixProposal>.AlternateLookup<ReadOnlySpan<char>> lookup =
                                prefixes.GetAlternateLookup<ReadOnlySpan<char>>();

                            if (!lookup.TryGetValue(prefix, out ModelPrefixProposal? proposal))
                            {
                                proposal = new(prefix.ToString());
                                lookup[prefix] = proposal;
                            }

                            if (!proposal.Suffixes.TryGetValue(hash, out List<IndexedAssetSuffix>? variants))
                            {
                                variants = [];
                                proposal.Suffixes.Add(hash, variants);
                            }

                            if (!variants.Contains(suffix))
                            {
                                variants.Add(suffix);
                            }
                        }
                    }
                }
            }

            if (prefixes.Count > 0)
            {
                proposedFolders.Add(folder, prefixes);
            }
        }

        return proposedFolders;
    }

    private void CollectKnownModelNames(IndexedAssetFolder folder, Dictionary<string, ModelPrefixProposal> proposals,
        SqpackPathNames knownNames)
    {
        Dictionary<string, ModelPrefixProposal>.AlternateLookup<ReadOnlySpan<char>> lookup = proposals.GetAlternateLookup<ReadOnlySpan<char>>();
        int folderLength = folder.Path.Length;
        int prefixStart = folderLength + 1;
        foreach (SqpackIndex1EntryKey key in index.EnumerateIndex1Entries(folder.IndexId, folder.FolderHash))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (knownNames.TryGetValue(key, out string? path) && path is not null
                && path.Length >= prefixStart + ModelPrefixLength && path[folderLength] == '/'
                && path.AsSpan(0, folderLength).SequenceEqual(folder.Path)
                && lookup.TryGetValue(path.AsSpan(prefixStart, ModelPrefixLength), out ModelPrefixProposal? proposal))
            {
                (proposal.KnownNames ??= []).Add((key, path));
            }
        }
    }

    private IndexedAssetFamily? RecoverModelFamily(IndexedAssetFolder folder, ModelPrefixProposal proposal,
        IndexedAssetFamilyGroup models, SqpackPathNames recoveredNames)
    {
        SqpackPathNames evidence = new();
        string pathPrefix = string.Concat(folder.Path, "/", proposal.Prefix);

        if (proposal.KnownNames is { } knownNames)
        {
            foreach ((SqpackIndex1EntryKey key, string path) in knownNames)
            {
                evidence.Add(key, path);
                recoveredNames.Add(key, path);
            }
        }

        foreach ((uint hash, List<IndexedAssetSuffix> suffixes) in proposal.Suffixes)
        {
            if (suffixes.Count == 1)
            {
                evidence.Add(folder.GetFileKey(hash), pathPrefix + suffixes[0].Text);
            }
        }

        IndexedAssetFamily target = new(folder, proposal.Prefix, models) { RecoveredNames = evidence };
        bool supported = false;
        foreach ((uint hash, List<IndexedAssetSuffix> suffixes) in proposal.Suffixes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (IndexedAssetSuffix suffix in suffixes)
            {
                foreach (IndexedAssetFamily source in suffix.Sources)
                {
                    if (!source.HasModelSuffix(suffix, matches) || !target.SharesResourcesWith(source, index, cancellationToken))
                    {
                        continue;
                    }

                    supported = true;
                    recoveredNames.Add(folder.GetFileKey(hash), pathPrefix + suffix.Text);
                    break;
                }
            }
        }

        return supported ? new(folder, proposal.Prefix, models) { RecoveredNames = recoveredNames } : null;
    }

    private sealed class ModelPrefixProposal(string prefix)
    {
        public string Prefix { get; } = prefix;
        public List<(SqpackIndex1EntryKey Key, string Path)>? KnownNames { get; set; }
        public Dictionary<uint, List<IndexedAssetSuffix>> Suffixes { get; } = [];
    }
}
