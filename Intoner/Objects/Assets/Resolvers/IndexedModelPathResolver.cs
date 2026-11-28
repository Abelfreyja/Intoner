using Intoner.Objects.Resources;
using System.Text;

namespace Intoner.Objects.Assets;

/// <summary> resolves indexed model names from their material references and observed folder patterns </summary>
internal sealed class IndexedModelPathResolver
{
    private const string WorldRoot = "bgcommon/world/";
    private const string ModelDirectory = "/bgparts";
    private readonly SqpackIndexSnapshot _index;
    private readonly CancellationToken _cancellationToken;
    private readonly Dictionary<(int Index, uint Hash), List<ModelFolder>> _folders = [];
    private readonly Dictionary<string, Dictionary<uint, List<string>>> _materialModelNames = new(StringComparer.Ordinal);
    private readonly Dictionary<int, ModelSuffixes> _sceneModelSuffixes = [];

    private sealed class ModelSuffixes
    {
        public Dictionary<uint, string?> Names { get; } = [];
        public SqpackCrcField.PatternIndex<AssetPathField> NumericPatterns { get; } = new();
    }

    private sealed class ModelFolder(string path, int indexId, uint folderHash, bool observed) : SqpackFolder(path, indexId, folderHash)
    {
        public bool IsObserved { get; } = observed;
        public bool IsWorld { get; } = IsWorldFolder(path);
        public string? MaterialRoot { get; } = path.EndsWith(ModelDirectory, StringComparison.Ordinal) ? GetMaterialRoot(path) : null;
        public HashSet<string> ModelPrefixes { get; } = new(StringComparer.Ordinal) { string.Empty };

        private static bool IsWorldFolder(string folder)
            => folder.StartsWith(WorldRoot, StringComparison.Ordinal) && folder.Length == WorldRoot.Length + 15
                && folder.AsSpan(WorldRoot.Length, 3).IndexOfAnyExceptInRange('a', 'z') < 0 && folder[WorldRoot.Length + 3] == '/'
                && folder.AsSpan(WorldRoot.Length + 4, 3).IndexOfAnyExceptInRange('0', '9') < 0
                && folder.EndsWith(ModelDirectory, StringComparison.Ordinal);
    }

    public IndexedModelPathResolver(SqpackIndexSnapshot index, IEnumerable<string> knownModels, CancellationToken cancellationToken)
    {
        _index = index;
        _cancellationToken = cancellationToken;
        cancellationToken.ThrowIfCancellationRequested();
        int? worldIndexId = null;
        int capacity = knownModels.TryGetNonEnumeratedCount(out int count) ? count : 0;
        HashSet<SqpackIndex1EntryKey> known = new(capacity);
        List<string> originals = new(capacity);
        Dictionary<string, ModelFolder> observed = new(StringComparer.Ordinal);
        foreach (string source in knownModels)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string path = ObjectResolvedPath.FromGamePath(source).Path.ToLowerInvariant();

            if (!ObjectAssetPathRules.IsBgObjectModelPath(path))
            {
                continue;
            }

            ReadOnlySpan<char> folder = path.AsSpan(0, path.LastIndexOf('/'));
            ReadOnlySpan<char> filename = path.AsSpan(folder.Length + 1);
            int prefixLength = ObjectAssetPathRules.GetSceneModelPrefixLength(filename[..^4]);
            observed.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(folder, out ModelFolder? entry);

            SqpackPathHash hash;

            if (entry is not null)
            {
                hash = entry.GetPathHash(filename);
            }
            else if (!SqpackPathHash.TryCompute(path, out hash))
            {
                continue;
            }

            if (!_index.ContainsBothIndexes(hash))
            {
                continue;
            }

            known.Add(hash.Index1);
            originals.Add(path);

            if (entry is null)
            {
                entry = AddFolder(folder.ToString(), hash.IndexId, hash.FolderHash, true);
                observed.Add(entry.Path, entry);
                if (entry.IsWorld)
                {
                    worldIndexId = hash.IndexId;
                }
            }

            if (prefixLength > 0)
            {
                entry.ModelPrefixes.GetAlternateLookup<ReadOnlySpan<char>>().Add(filename[..prefixLength]);
            }
        }

        if (worldIndexId is { } indexId)
        {
            CollectWorldFolders(indexId);
        }

        CollectMaterialModelNames(originals, known);
        cancellationToken.ThrowIfCancellationRequested();
        Folders = _folders.Values.SelectMany(static folders => folders).Select(static folder => folder.Path)
            .Order(StringComparer.Ordinal).ToArray();
    }

    public IReadOnlyCollection<string> Folders { get; }

    public IReadOnlyList<string> Resolve(ReadOnlySpan<SqpackIndex1EntryKey> aliases, IReadOnlyList<string> materials)
    {
        SqpackPathNames? matches = null;
        List<(AssetPathField Field, SqpackCrcField.FieldValue Value)>? numericMatches = null;
        Span<char> filename = stackalloc char[ObjectResourcePathEncoding.MaxGamePathByteCount];
        Span<byte> zeros = stackalloc byte[ObjectResourcePathEncoding.MaxGamePathByteCount];
        zeros.Clear();
        foreach (string source in materials)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            string material = ObjectResolvedPath.FromGamePath(source).Path.ToLowerInvariant();

            if (!GameAssetPathRules.IsFileKind(material, GameAssetFileKind.Mtrl))
            {
                continue;
            }

            int start = material.LastIndexOf('/') + 1;
            ReadOnlySpan<char> stem = material.AsSpan(start, material.Length - start - ".mtrl".Length);

            if (stem.Length == 0 || stem.Length + ".mdl".Length >= filename.Length)
            {
                continue;
            }

            bool housing = material.StartsWith("bgcommon/hou/", StringComparison.Ordinal);
            int materialPrefix = 0;

            if (stem.StartsWith("mt_", StringComparison.Ordinal))
            {
                materialPrefix = 3;
            }
            else if (stem[0] == '_')
            {
                materialPrefix = 1;
            }
            else if (housing && (stem.StartsWith("fun_", StringComparison.Ordinal) || stem.StartsWith("gar_", StringComparison.Ordinal)))
            {
                materialPrefix = 4;
            }

            ReadOnlySpan<char> materialDirectory = material.AsSpan(0, start);
            _materialModelNames.GetAlternateLookup<ReadOnlySpan<char>>()
                .TryGetValue(materialDirectory, out Dictionary<uint, List<string>>? copiedNames);
            ReadOnlySpan<char> materialStem = stem[materialPrefix..];
            int materialScenePrefix = ObjectAssetPathRules.GetSceneModelPrefixLength(materialStem);
            foreach (SqpackIndex1EntryKey alias in aliases)
            {
                if (!_folders.TryGetValue((alias.IndexId, alias.FolderHash), out List<ModelFolder>? folders))
                {
                    continue;
                }

                foreach (ModelFolder folder in folders)
                {
                    if (folder.IsWorld && materialDirectory.SequenceEqual(folder.MaterialRoot))
                    {
                        Span<char> name = filename[.."w_aaa_000_ab1.mdl".Length];
                        if (TryReadWorldModelName(folder.Path, materialStem, alias.FileHash, name))
                        {
                            AddCandidate(folder, alias, name);
                        }
                    }

                    if (!folder.IsObserved)
                    {
                        continue;
                    }

                    if (copiedNames is not null && copiedNames.TryGetValue(alias.FileHash, out List<string>? filenames))
                    {
                        foreach (string name in filenames)
                        {
                            AddCandidate(folder, alias, name);
                        }
                    }

                    if (materialScenePrefix == 0 || !folder.Path.StartsWith("bg/", StringComparison.Ordinal)
                        || !materialDirectory.SequenceEqual(folder.MaterialRoot))
                    {
                        continue;
                    }

                    ReadOnlySpan<char> prefix = materialStem[..materialScenePrefix];
                    Span<char> variant = filename[..(materialStem.Length - 1 + ".mdl".Length)];
                    if (folder.ModelPrefixes.GetAlternateLookup<ReadOnlySpan<char>>().Contains(prefix)
                        && TryReadMaterialVariant(materialStem, materialScenePrefix, alias.FileHash, variant))
                    {
                        AddCandidate(folder, alias, variant);
                    }

                    uint prefixHash = Lumina.Misc.Crc32.Get(prefix);
                    foreach ((int length, ModelSuffixes suffixes) in _sceneModelSuffixes)
                    {
                        _cancellationToken.ThrowIfCancellationRequested();

                        if (prefix.Length + length >= filename.Length)
                        {
                            continue;
                        }

                        uint delta = Lumina.Misc.Crc32.Get(zeros[..length], prefixHash);
                        uint suffixHash = alias.FileHash ^ delta;

                        if (suffixes.Names.TryGetValue(suffixHash, out string? suffix) && suffix is not null)
                        {
                            prefix.CopyTo(filename);
                            suffix.AsSpan().CopyTo(filename[prefix.Length..]);
                            AddCandidate(folder, alias, filename[..(prefix.Length + suffix.Length)]);
                        }

                        numericMatches ??= [];
                        suffixes.NumericPatterns.FindMatches(suffixHash, numericMatches);
                        foreach ((AssetPathField field, SqpackCrcField.FieldValue value) in numericMatches)
                        {
                            prefix.CopyTo(filename);
                            field.Path.AsSpan().CopyTo(filename[prefix.Length..]);
                            field.WriteValue(filename[prefix.Length..], value);
                            AddCandidate(folder, alias, filename[..(prefix.Length + field.Path.Length)]);
                        }
                    }
                }
            }

            int prefixes = materialPrefix == 0 ? 1 : 2;
            for (int prefix = 0; prefix < prefixes; ++prefix)
            {
                ReadOnlySpan<char> name = stem[(prefix == 0 ? 0 : materialPrefix)..];

                if (name.IsEmpty)
                {
                    continue;
                }

                ReadOnlySpan<int> suffixes = [0];

                if (char.IsAsciiLetter(name[^1]))
                {
                    suffixes = [0, 1];
                }

                if (housing && name.Length >= 3 && name[^3] == '_' && char.IsAsciiDigit(name[^2]) && char.IsAsciiLetterLower(name[^1]))
                {
                    suffixes = [0, 1, 3];
                }

                foreach (int suffix in suffixes)
                {
                    ReadOnlySpan<char> candidate = name[..(name.Length - suffix)];

                    if (candidate.IsEmpty)
                    {
                        continue;
                    }

                    int scenePrefixLength = ObjectAssetPathRules.GetSceneModelPrefixLength(candidate);
                    foreach (SqpackIndex1EntryKey alias in aliases)
                    {
                        if (!_folders.TryGetValue((alias.IndexId, alias.FolderHash), out List<ModelFolder>? folders))
                        {
                            continue;
                        }

                        foreach (ModelFolder folder in folders)
                        {
                            if (!folder.IsObserved && (folder.MaterialRoot is null || !material.StartsWith(folder.MaterialRoot, StringComparison.Ordinal)))
                            {
                                continue;
                            }

                            foreach (string modelPrefix in folder.ModelPrefixes)
                            {
                                _cancellationToken.ThrowIfCancellationRequested();

                                if (modelPrefix.Length > 0 && (scenePrefixLength == 0 || candidate.StartsWith(modelPrefix, StringComparison.Ordinal)))
                                {
                                    continue;
                                }

                                ReadOnlySpan<char> suffixName = candidate[(modelPrefix.Length > 0 ? scenePrefixLength : 0)..];
                                int length = modelPrefix.Length + suffixName.Length + ".mdl".Length;

                                if (length >= filename.Length)
                                {
                                    continue;
                                }

                                modelPrefix.AsSpan().CopyTo(filename);
                                suffixName.CopyTo(filename[modelPrefix.Length..]);
                                ".mdl".AsSpan().CopyTo(filename[(length - ".mdl".Length)..]);
                                ReadOnlySpan<char> leaf = filename[..length];

                                AddCandidate(folder, alias, leaf);
                            }
                        }
                    }
                }
            }
        }

        _cancellationToken.ThrowIfCancellationRequested();
        return matches?.GetSortedPaths() ?? [];

        void AddCandidate(ModelFolder folder, SqpackIndex1EntryKey alias, ReadOnlySpan<char> leaf)
        {
            _cancellationToken.ThrowIfCancellationRequested();

            if (folder.GetFileKey(Lumina.Misc.Crc32.Get(leaf)) != alias || !_index.Contains(alias))
            {
                return;
            }

            if (matches is not null && matches.TryGetValue(alias, out string? existing)
                && (existing is null || existing.Length == folder.Path.Length + leaf.Length + 1
                    && existing.AsSpan(0, folder.Path.Length).SequenceEqual(folder.Path)
                    && existing[folder.Path.Length] == '/'
                    && existing.AsSpan(folder.Path.Length + 1).SequenceEqual(leaf)))
            {
                return;
            }

            if (_index.Contains(new SqpackIndex2EntryKey(alias.IndexId, folder.GetFullHash(leaf))))
            {
                (matches ??= new()).Add(alias, string.Concat(folder.Path, "/", leaf));
            }
        }
    }

    private static bool TryReadWorldModelName(string folder, ReadOnlySpan<char> stem, uint fileHash, Span<char> filename)
    {
        const int prefixLength = 10; // w_{kind}_{number}_
        if (stem.Length - prefixLength is not (4 or 5) || !stem.StartsWith("w_", StringComparison.Ordinal))
        {
            return false;
        }

        if (!stem.Slice(2, 3).SequenceEqual(folder.AsSpan(WorldRoot.Length, 3)) || stem[5] != '_' || stem[9] != '_'
            || !stem.Slice(6, 3).SequenceEqual(folder.AsSpan(WorldRoot.Length + 4, 3)))
        {
            return false;
        }

        ReadOnlySpan<char> selector = stem[prefixLength..];
        if (selector[..^2].IndexOfAnyExceptInRange('a', 'z') >= 0 || !char.IsAsciiDigit(selector[^2]) || !char.IsAsciiLetterLower(selector[^1]))
        {
            return false;
        }

        stem[..(prefixLength + 2)].CopyTo(filename);
        filename[prefixLength + 2] = selector[^2];
        ".mdl".AsSpan().CopyTo(filename[(prefixLength + 3)..]);
        SqpackCrcField field = new(filename, prefixLength, 2);
        Span<char> letters = filename.Slice(prefixLength, 2);
        return field.TryWriteCharacters(fileHash, letters) && letters.IndexOfAnyExceptInRange('a', 'z') < 0;
    }

    private static bool TryReadMaterialVariant(ReadOnlySpan<char> stem, int prefixLength, uint fileHash, Span<char> filename)
    {
        ReadOnlySpan<char> suffix = stem[prefixLength..];
        if (suffix.Length < 6 || suffix[..^3].IndexOfAnyExceptInRange('a', 'z') >= 0
            || !(char.IsAsciiLetterLower(suffix[^3]) || char.IsAsciiDigit(suffix[^3]))
            || !char.IsAsciiDigit(suffix[^2]) || !char.IsAsciiLetterLower(suffix[^1]))
        {
            return false;
        }

        // the material slot follows the two bytes that can differ in the model name
        int start = stem.Length - 3;
        stem[..^1].CopyTo(filename);
        ".mdl".AsSpan().CopyTo(filename[(start + 2)..]);
        SqpackCrcField field = new(filename, start, 2);
        return field.TryWriteCharacters(fileHash, filename[start..])
            && (char.IsAsciiLetterLower(filename[start]) || char.IsAsciiDigit(filename[start]))
            && char.IsAsciiDigit(filename[start + 1]);
    }

    private void CollectMaterialModelNames(List<string> originals, HashSet<SqpackIndex1EntryKey> known)
    {
        HashSet<uint> unknownFiles = [];
        foreach (((int index, uint folder), List<ModelFolder> folders) in _folders)
        {
            if (!folders.Any(static name => name.IsObserved))
            {
                continue;
            }

            foreach (SqpackIndex1EntryKey entry in _index.EnumerateIndex1Entries(index, folder))
            {
                _cancellationToken.ThrowIfCancellationRequested();

                if (!known.Contains(entry))
                {
                    unknownFiles.Add(entry.FileHash);
                }
            }
        }

        if (unknownFiles.Count == 0)
        {
            return;
        }

        foreach (string path in originals)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            int separator = path.LastIndexOf('/');
            ReadOnlySpan<char> folder = path.AsSpan(0, separator);
            ReadOnlySpan<char> filename = path.AsSpan(separator + 1);

            if (!folder.EndsWith(ModelDirectory, StringComparison.Ordinal))
            {
                continue;
            }

            uint fileHash = Lumina.Misc.Crc32.Get(filename);

            if (unknownFiles.Contains(fileHash))
            {
                AddMaterialModelName(GetMaterialRoot(folder), fileHash, filename);
            }
        }

        CollectSceneModelSuffixes(originals);
    }

    private void CollectSceneModelSuffixes(List<string> originals)
    {
        foreach (string path in originals)
        {
            _cancellationToken.ThrowIfCancellationRequested();

            if (!path.StartsWith("bg/", StringComparison.Ordinal))
            {
                continue;
            }

            ReadOnlySpan<char> filename = path.AsSpan(path.LastIndexOf('/') + 1);
            int prefix = ObjectAssetPathRules.GetSceneModelPrefixLength(filename[..^4]);

            if (prefix == 0)
            {
                continue;
            }

            ReadOnlySpan<char> suffix = filename[prefix..];
            int length = Encoding.UTF8.GetByteCount(suffix);

            if (length >= ObjectResourcePathEncoding.MaxGamePathByteCount)
            {
                continue;
            }

            if (!_sceneModelSuffixes.TryGetValue(length, out ModelSuffixes? suffixes))
            {
                suffixes = new();
                _sceneModelSuffixes.Add(length, suffixes);
            }

            uint hash = Lumina.Misc.Crc32.Get(suffix);

            if (!suffixes.Names.TryGetValue(hash, out string? previous))
            {
                suffixes.Names.Add(hash, suffix.ToString());
            }
            else if (previous is not null && !suffix.SequenceEqual(previous))
            {
                suffixes.Names[hash] = null;
            }
        }

        Dictionary<AssetPathField, (int First, int Last, uint Letters)> ranges = [];
        AssetPathField.Collector fields = new(AssetPathField.FieldMode.Numbers);
        SqpackCrcField.Patterns patterns = new();
        foreach (ModelSuffixes suffixes in _sceneModelSuffixes.Values)
        {
            ranges.Clear();
            fields.Collect(suffixes.Names.Values.OfType<string>(), ranges, _cancellationToken);
            foreach (AssetPathField field in ranges.Keys)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                suffixes.NumericPatterns.Add(field.CreateNumericPattern(patterns), field);
            }
        }
    }

    private void AddMaterialModelName(string materialRoot, uint fileHash, ReadOnlySpan<char> name)
    {
        if (!_materialModelNames.TryGetValue(materialRoot, out Dictionary<uint, List<string>>? names))
        {
            names = [];
            _materialModelNames.Add(materialRoot, names);
        }

        if (!names.TryGetValue(fileHash, out List<string>? filenames))
        {
            names.Add(fileHash, [name.ToString()]);
            return;
        }

        foreach (string filename in filenames)
        {
            if (name.SequenceEqual(filename))
            {
                return;
            }
        }

        filenames.Add(name.ToString());
    }

    private ModelFolder AddFolder(string path, int indexId, uint folderHash, bool observed)
    {
        (int, uint) key = (indexId, folderHash);
        if (!_folders.TryGetValue(key, out List<ModelFolder>? folders))
        {
            folders = [];
            _folders.Add(key, folders);
        }

        ModelFolder entry = new(path, indexId, folderHash, observed);
        folders.Add(entry);
        return entry;
    }

    private static string GetMaterialRoot(ReadOnlySpan<char> folder)
        => string.Concat(folder[..^ModelDirectory.Length], "/material/");

    private void CollectWorldFolders(int indexId)
    {
        List<uint> hashes = [];
        foreach (uint folderHash in _index.GetIndex1Archive(indexId).FolderHashes)
        {
            _cancellationToken.ThrowIfCancellationRequested();

            if (!_folders.ContainsKey((indexId, folderHash)))
            {
                hashes.Add(folderHash);
            }
        }

        if (hashes.Count == 0)
        {
            return;
        }

        Dictionary<uint, ushort> families = new(26 * 26 * 26);
        Span<char> prefix = stackalloc char[WorldRoot.Length + 4];
        WorldRoot.AsSpan().CopyTo(prefix);
        prefix[^1] = '/';
        Span<byte> zeros = stackalloc byte[3 + ModelDirectory.Length];
        zeros.Clear();
        for (ushort code = 0; code < 26 * 26 * 26; ++code)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            WriteFamily(prefix[WorldRoot.Length..], code);
            uint prefixHash = Lumina.Misc.Crc32.Get(prefix);
            families.Add(Lumina.Misc.Crc32.Get(zeros, prefixHash), code);
        }

        Span<char> suffix = stackalloc char[3 + ModelDirectory.Length];
        ModelDirectory.AsSpan().CopyTo(suffix[3..]);
        for (int number = 0; number < 1000; ++number)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            number.TryFormat(suffix[..3], out _, "D3", System.Globalization.CultureInfo.InvariantCulture);
            uint suffixHash = Lumina.Misc.Crc32.Get(suffix);
            foreach (uint folderHash in hashes)
            {
                if (families.TryGetValue(folderHash ^ suffixHash, out ushort code))
                {
                    WriteFamily(prefix[WorldRoot.Length..], code);
                    AddFolder(string.Concat(prefix, suffix), indexId, folderHash, false);
                }
            }
        }
    }

    private static void WriteFamily(Span<char> output, ushort code)
    {
        output[0] = (char)('a' + code / (26 * 26));
        output[1] = (char)('a' + code / 26 % 26);
        output[2] = (char)('a' + code % 26);
    }
}
