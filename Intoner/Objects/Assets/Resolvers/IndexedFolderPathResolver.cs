using Intoner.Objects.Resources;
using Microsoft.Extensions.Logging;

namespace Intoner.Objects.Assets;

internal static class IndexedFolderPathResolver
{
    /// <summary> matches numbered folders and filenames using patterns already present in game files </summary>
    public static IReadOnlyList<string> FindNumberedVariants(
        SqpackIndexSnapshot index, IEnumerable<string> knownPaths, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!index.HasEntries)
        {
            return [];
        }

        Dictionary<AssetPathField, (int IndexId, HashSet<(string Prefix, string Suffix)> Names)> templates = [];
        foreach (string source in knownPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string path = ObjectResolvedPath.FromGamePath(source).Path.ToLowerInvariant();
            int nameOffset = path.LastIndexOf('/');
            int childOffset = nameOffset <= 0 ? -1 : path.LastIndexOf('/', nameOffset - 1);
            int numberOffset = childOffset <= 0 ? -1 : path.LastIndexOf('/', childOffset - 1);

            if (numberOffset <= 0)
            {
                continue;
            }

            ReadOnlySpan<char> child = path.AsSpan(childOffset + 1, nameOffset - childOffset - 1);
            bool supported = path.EndsWith(".sgb", StringComparison.Ordinal) ? child.SequenceEqual("asset")
                : path.EndsWith(".mdl", StringComparison.Ordinal) && (child.SequenceEqual("bgparts") || child.SequenceEqual("bgplate"));
            ReadOnlySpan<char> number = path.AsSpan(numberOffset + 1, childOffset - numberOffset - 1);

            if (!supported || number.Length is < 1 or > 4 || number.IndexOfAnyExceptInRange('0', '9') >= 0)
            {
                continue;
            }

            ReadOnlySpan<char> name = path.AsSpan(nameOffset + 1);
            int tokenOffset = name.IndexOf(number);

            if (tokenOffset < 0 || tokenOffset != name.LastIndexOf(number)
                || (tokenOffset > 0 && char.IsAsciiDigit(name[tokenOffset - 1]))
                || (tokenOffset + number.Length < name.Length && char.IsAsciiDigit(name[tokenOffset + number.Length])))
            {
                continue;
            }

            AssetPathField field = new(path[..nameOffset], (numberOffset + 1)..childOffset);

            if (!templates.TryGetValue(field, out (int IndexId, HashSet<(string Prefix, string Suffix)> Names) template))
            {
                if (!SqpackPathHash.TryCompute(path, out SqpackPathHash hash))
                {
                    continue;
                }

                template = (hash.IndexId, []);
                templates.Add(field, template);
            }

            template.Names.Add((name[..tokenOffset].ToString(), name[(tokenOffset + number.Length)..].ToString()));
        }

        if (templates.Count == 0)
        {
            return [];
        }

        SqpackPathNames paths = new();
        Span<char> candidate = new char[templates.Max(static pair => pair.Key.Path.Length + 1 + pair.Key.Width
            + pair.Value.Names.Max(static name => name.Prefix.Length + name.Suffix.Length))];
        foreach ((AssetPathField field, int value, uint folderHash) in FindNumberedFolders(index,
            templates.Select(static pair => (pair.Key, pair.Value.IndexId)), cancellationToken))
        {
            (int indexId, HashSet<(string Prefix, string Suffix)> names) = templates[field];
            field.Path.AsSpan().CopyTo(candidate);
            field.WriteValue(candidate, new(value));
            int folderLength = field.Path.Length;
            candidate[folderLength] = '/';
            ReadOnlySpan<char> number = candidate.Slice(field.Start, field.Width);
            Span<char> filename = candidate[(folderLength + 1)..];
            SqpackFolderCrc folderCrc = new(folderHash);
            foreach ((string prefix, string suffix) in names)
            {
                prefix.AsSpan().CopyTo(filename);
                number.CopyTo(filename[prefix.Length..]);
                suffix.AsSpan().CopyTo(filename[(prefix.Length + field.Width)..]);
                ReadOnlySpan<char> leaf = filename[..(prefix.Length + field.Width + suffix.Length)];
                SqpackIndex1EntryKey key = new(indexId, folderHash, Lumina.Misc.Crc32.Get(leaf));

                if (!index.Contains(key) || !index.Contains(new SqpackIndex2EntryKey(indexId, folderCrc.GetFullHash(leaf))))
                {
                    continue;
                }

                string path = candidate[..(folderLength + 1 + leaf.Length)].ToString();

                paths.Add(key, path);
            }
        }

        return paths.GetSortedPaths();
    }

    private readonly record struct NumberedFolderPattern(AssetPathField Field, int Offset = 0);

    internal static IEnumerable<(AssetPathField Field, int Value, uint Hash)> FindNumberedFolders(SqpackIndexSnapshot index,
        IEnumerable<(AssetPathField Field, int IndexId)> patterns, CancellationToken cancellationToken)
    {
        SqpackCrcField.Patterns layouts = new();
        SqpackCrcField.PatternIndex<NumberedFolderPattern> lookup = new();
        List<(NumberedFolderPattern Source, SqpackCrcField.FieldValue Value)> matches = [];
        foreach (IGrouping<int, AssetPathField> archive in patterns.GroupBy(static entry => entry.IndexId, static entry => entry.Field))
        {
            lookup.Clear();
            foreach (AssetPathField field in archive)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (field.Width <= 4)
                {
                    lookup.Add(field.CreateNumericPattern(layouts), new(field));
                }
                else
                {
                    AddFiveDigitField(field);
                }
            }

            foreach (uint hash in index.GetIndex1Archive(archive.Key).FolderHashes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                lookup.FindMatches(hash, matches);
                foreach ((NumberedFolderPattern source, SqpackCrcField.FieldValue value) in matches)
                {
                    yield return (source.Field, source.Offset + value.Number, hash);
                }
            }
        }

        void AddFiveDigitField(AssetPathField field)
        {
            char[] path = field.Path.ToCharArray();
            int start = field.Start;
            ReadOnlySpan<int> tail = [start + 1, start + 2, start + 3, start + 4];
            for (int digit = 0; digit < 10; ++digit)
            {
                path[start] = (char)('0' + digit);
                lookup.Add(layouts.Create(path, tail), new(field, digit * 10000));
            }
        }
    }

    public static (IEnumerable<string> Paths, bool Complete) FindSharedGroups(SqpackIndexSnapshot index,
        IIndexedAssetFiles gameData, IReadOnlyCollection<string> loadedPaths, ILogger logger, CancellationToken cancellationToken)
    {
        HashSet<string> folders = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<(int IndexId, uint FolderHash), List<string>> folderNames = [];
        foreach (string path in loadedPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadOnlySpan<char> folder = path.AsSpan(0, path.LastIndexOf('/'));

            if (folders.GetAlternateLookup<ReadOnlySpan<char>>().Contains(folder) || !SqpackPathHash.TryCompute(path, out SqpackPathHash hash))
            {
                continue;
            }

            if (!folderNames.TryGetValue((hash.IndexId, hash.FolderHash), out List<string>? names))
            {
                names = [];
                folderNames.Add((hash.IndexId, hash.FolderHash), names);
            }

            string folderName = folder.ToString().ToLowerInvariant();
            folders.Add(folderName);
            names.Add(folderName);
        }

        HashSet<string> layerNames = new(StringComparer.Ordinal);
        LayoutLayerVisitor collectName = (reader, offset, layer) =>
        {
            string name = reader.ReadOptionalString(offset, layer.OffsetLayerName);

            if (name.Length > 0 && name.AsSpan().IndexOfAny('/', '\\') < 0)
            {
                layerNames.Add(name.ToLowerInvariant() + ".sgb");
            }
        };
        SqpackPathNames inferredPaths = new();
        bool complete = gameData.VisitFilesInFolders(folders, loadedPaths, LayoutFileReader.SharedGroupMagic, CollectFile, cancellationToken);
        return (inferredPaths.Paths, complete);

        bool CollectFile(ReadOnlySpan<SqpackIndex1EntryKey> aliases, ReadOnlySpan<byte> data)
        {
            layerNames.Clear();
            try
            {
                LayoutFileReader.SectionReader sections = new(new(data, "indexed shared group"), cancellationToken);
                while (sections.TryRead(LayoutFileReader.SceneSection, out LayoutFileReader scene))
                {
                    scene.VisitSceneLayers(collectName, cancellationToken);
                }
            }
            catch (InvalidDataException ex)
            {
                SqpackIndex1EntryKey alias = aliases[0];
                logger.LogDebug(ex, "skipping unsupported indexed shared group {IndexId:X6}:{FolderHash:X8}/{FileHash:X8}",
                    alias.IndexId, alias.FolderHash, alias.FileHash);
                return true;
            }

            foreach (SqpackIndex1EntryKey alias in aliases)
            {
                if (!folderNames.TryGetValue((alias.IndexId, alias.FolderHash), out List<string>? names))
                {
                    continue;
                }

                foreach (string filename in layerNames)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (Lumina.Misc.Crc32.Get(filename) != alias.FileHash)
                    {
                        continue;
                    }

                    foreach (string folder in names)
                    {
                        string path = $"{folder}/{filename}";

                        if (index.Contains(new SqpackIndex2EntryKey(alias.IndexId, Lumina.Misc.Crc32.Get(path))))
                        {
                            inferredPaths.Add(alias, path);
                        }
                    }
                }
            }

            return true;
        }
    }

    public static IReadOnlyList<string> FindTerritoryLayouts(
        SqpackIndexSnapshot index, IEnumerable<string> knownLayouts, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!index.HasEntries)
        {
            return [];
        }

        Dictionary<string, int> regions = new(StringComparer.Ordinal);
        HashSet<string> kinds = new(StringComparer.Ordinal);
        foreach (string source in knownLayouts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string path = ObjectResolvedPath.FromGamePath(source).Path.ToLowerInvariant();

            ReadOnlySpan<char> region = ObjectAssetPathRules.GetBgRegionRoot(path);
            if (region.IsEmpty)
            {
                continue;
            }

            int kindStart = region.Length + 1;
            int kindEnd = path.IndexOf('/', kindStart);
            if (kindEnd <= kindStart)
            {
                continue;
            }

            if (!regions.GetAlternateLookup<ReadOnlySpan<char>>().ContainsKey(region)
                && SqpackPathHash.TryCompute(path, out SqpackPathHash hash))
            {
                regions.Add(region.ToString(), hash.IndexId);
            }

            ReadOnlySpan<char> kind = path.AsSpan(kindStart, kindEnd - kindStart);
            if (!kinds.GetAlternateLookup<ReadOnlySpan<char>>().Contains(kind))
            {
                kinds.Add(kind.ToString());
            }
        }

        if (regions.Count == 0 || kinds.Count == 0)
        {
            return [];
        }

        SqpackPathNames paths = new();
        Dictionary<uint, List<(string Region, string Kind)>> prefixes = [];
        Span<char> candidate = new char[regions.Keys.Max(static path => path.Length) + kinds.Max(static kind => kind.Length) + 32];
        Span<char> folderSuffix = stackalloc char["0000/level".Length];
        "/level".AsSpan().CopyTo(folderSuffix[4..]);
        Span<char> code = folderSuffix[..4];
        Span<byte> zeros = stackalloc byte[folderSuffix.Length];
        zeros.Clear();
        SqpackCrcField mapCode = new("0000.lvb", 0, code.Length);
        foreach (IGrouping<int, string> archive in regions.GroupBy(static pair => pair.Value, static pair => pair.Key))
        {
            cancellationToken.ThrowIfCancellationRequested();
            int indexId = archive.Key;
            ReadOnlySpan<ulong> entries = index.GetIndex1Archive(indexId).Entries.Span;

            if (entries.IsEmpty)
            {
                continue;
            }

            prefixes.Clear();
            foreach (string region in archive)
            {
                foreach (string kind in kinds)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    candidate.TryWrite($"{region}/{kind}/", out int length);
                    uint prefixHash = Lumina.Misc.Crc32.Get(candidate[..length]);
                    uint contribution = Lumina.Misc.Crc32.Get(zeros, prefixHash);

                    if (!prefixes.TryGetValue(contribution, out List<(string Region, string Kind)>? matching))
                    {
                        matching = [];
                        prefixes.Add(contribution, matching);
                    }

                    matching.Add((region, kind));
                }
            }

            foreach (ulong packedHash in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                SqpackIndex1EntryKey entry = new(indexId, packedHash);
                if (!mapCode.TryWriteCharacters(entry.FileHash, code)
                    || !char.IsAsciiLetterLower(code[0]) || !char.IsAsciiDigit(code[1]) || !char.IsAsciiLetterLower(code[2])
                    || !(char.IsAsciiDigit(code[3]) || char.IsAsciiLetterLower(code[3])))
                {
                    continue;
                }

                uint hash = entry.FolderHash ^ Lumina.Misc.Crc32.Get(folderSuffix);

                if (!prefixes.TryGetValue(hash, out List<(string Region, string Kind)>? matching))
                {
                    continue;
                }

                foreach ((string region, string kind) in matching)
                {
                    candidate.TryWrite($"{region}/{kind}/{folderSuffix}/{code}.lvb", out int length);
                    ReadOnlySpan<char> path = candidate[..length];

                    if (index.Contains(new SqpackIndex2EntryKey(indexId, Lumina.Misc.Crc32.Get(path))))
                    {
                        paths.Add(entry, path.ToString());
                    }
                }
            }
        }

        return paths.GetSortedPaths();
    }
}