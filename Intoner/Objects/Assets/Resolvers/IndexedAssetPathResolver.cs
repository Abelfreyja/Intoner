using Intoner.Objects.Resources;
using System.Numerics;

namespace Intoner.Objects.Assets
{
    internal sealed class IndexedAssetPathResolver
    {
        private readonly SqpackIndexSnapshot _index;
        private readonly CancellationToken _cancellationToken;
        private readonly Dictionary<string, IndexedAssetFolder> _folders = new(StringComparer.Ordinal);
        private readonly IndexedFilenameMatches _matches;
        private readonly HashSet<AssetPathField> _originalFields = [];
        private readonly IndexedAssetFamilyGroup _effectNames = new();
        private readonly IndexedAssetFamilyGroup _modelSubgroups = new();
        private readonly SqpackCrcField.Patterns _numericPatterns = new();
        private char[] _buffer = [];

        public IndexedAssetPathResolver(SqpackIndexSnapshot index, CancellationToken cancellationToken)
        {
            _index = index;
            _matches = new(index);
            _cancellationToken = cancellationToken;
        }

        public static IReadOnlyList<string> FindFilenameVariants(SqpackIndexSnapshot index, IEnumerable<string> knownPaths,
            CancellationToken cancellationToken, Action<SqpackIndex1EntryKey, List<string>>? readEffectFolders = null)
            => new IndexedAssetPathResolver(index, cancellationToken).Resolve(knownPaths, readEffectFolders).ToArray();

        public void ReserveModelPath(string path)
        {
            if (SqpackPathHash.TryCompute(path, out SqpackPathHash hash))
            {
                _matches.RecordKnown(hash.Index1);
            }
        }

        public void AddMaterialModel(string path)
            => CollectKnownPath(path, materialVerified: true);

        internal IEnumerable<string> Resolve(IEnumerable<string> knownPaths, Action<SqpackIndex1EntryKey, List<string>>? readEffectFolders = null)
        {
            _cancellationToken.ThrowIfCancellationRequested();

            if (!_index.HasEntries)
            {
                return [];
            }

            foreach ((SqpackIndex1EntryKey key, _) in _index.NamedIndex1Paths)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                _matches.RecordKnown(key);
            }

            foreach (string path in knownPaths)
            {
                CollectKnownPath(path, materialVerified: false);
            }

            foreach (IndexedAssetFolder folder in _folders.Values)
            {
                CollectUnknownFiles(folder);
            }

            CollectFields();
            CollectRelatedFamilies();
            CollectSharedFilenames();
            CollectComposedFields();
            if (_modelSubgroups.Suffixes.Count > 0)
            {
                MapModelSubgroupResolver subgroups = new(_index, _matches, _cancellationToken);
                foreach (IndexedAssetFamily family in subgroups.Find(_folders.Values, _modelSubgroups))
                {
                    CollectFamilyNames(family);
                }
            }

            _cancellationToken.ThrowIfCancellationRequested();

            if (readEffectFolders is not null)
            {
                CollectEffectsFromFolders(readEffectFolders);
            }

            return _matches.AcceptedPaths;
        }

        private void CollectKnownPath(string source, bool materialVerified)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            string path = ObjectResolvedPath.FromGamePath(source).Path.ToLowerInvariant();
            int separator = path.LastIndexOf('/');

            if (separator < 0 || path.AsSpan().ContainsAny('#', '?'))
            {
                return;
            }

            ReadOnlySpan<char> folder = path.AsSpan(0, separator);
            Dictionary<string, IndexedAssetFolder>.AlternateLookup<ReadOnlySpan<char>> lookup = _folders.GetAlternateLookup<ReadOnlySpan<char>>();

            if (!lookup.TryGetValue(folder, out IndexedAssetFolder? entry))
            {
                if (!SqpackPathHash.TryCompute(path, out SqpackPathHash hash))
                {
                    return;
                }

                entry = new(folder.ToString(), hash.IndexId, hash.FolderHash);
                lookup[folder] = entry;
            }

            SqpackPathHash file = entry.GetPathHash(path.AsSpan(separator + 1));

            if (!_index.ContainsBothIndexes(file))
            {
                return;
            }

            _matches.RecordKnown(file.Index1);

            if (materialVerified)
            {
                (entry.LocalFieldPaths ??= []).Add(path);
            }
            else
            {
                entry.Paths.Add(path);
            }
        }

        private void CollectEffectsFromFolders(Action<SqpackIndex1EntryKey, List<string>> readEffectFolders)
        {
            if (_effectNames.Suffixes.Count == 0)
            {
                return;
            }

            Dictionary<uint, string?> filenames = new(_effectNames.Suffixes.Values.Sum(static names => names.Count));
            foreach (Dictionary<uint, IndexedAssetSuffix> names in _effectNames.Suffixes.Values)
            {
                foreach ((uint hash, IndexedAssetSuffix first) in names)
                {
                    for (IndexedAssetSuffix? suffix = first; suffix is not null; suffix = suffix.Next)
                    {
                        if (suffix.Sources[0].OriginalSuffixes.Contains(suffix) && !filenames.TryAdd(hash, suffix.Text))
                        {
                            filenames[hash] = null;
                        }
                    }
                }
            }

            List<string> evidenceFolders = [];
            foreach (SqpackIndex1EntryKey key in _index.EnumerateIndex1Entries(0x08))
            {
                _cancellationToken.ThrowIfCancellationRequested();

                if (!filenames.TryGetValue(key.FileHash, out string? filename) || filename is null
                    || !_matches.NeedsEvidence(key, filename))
                {
                    continue;
                }

                evidenceFolders.Clear();
                readEffectFolders(key, evidenceFolders);
                foreach (string path in evidenceFolders)
                {
                    if (!_folders.TryGetValue(path, out IndexedAssetFolder? folder))
                    {
                        folder = new(path, key.IndexId, key.FolderHash);
                        _folders.Add(path, folder);
                    }

                    if (folder.IndexId == key.IndexId)
                    {
                        _matches.Add(folder, filename);
                    }
                }
            }
        }

        private void CollectUnknownFiles(IndexedAssetFolder folder)
        {
            foreach (SqpackIndex1EntryKey entry in _index.EnumerateIndex1Entries(folder.IndexId, folder.FolderHash))
            {
                _cancellationToken.ThrowIfCancellationRequested();

                if (!_matches.IsKnown(entry))
                {
                    folder.UnknownFiles.Add(entry.FileHash);
                }
            }
        }

        private void CollectFields()
        {
            Dictionary<AssetPathField, (int First, int Last, uint Letters)> ranges = [];
            AssetPathField.Collector fields = new();
            SqpackCrcField.PatternIndex<AssetPathField> numeric = new();
            List<(AssetPathField Field, SqpackCrcField.FieldValue Value)> matches = [];
            foreach (IndexedAssetFolder folder in _folders.Values)
            {
                _cancellationToken.ThrowIfCancellationRequested();

                if (folder.UnknownFiles.Count == 0)
                {
                    continue;
                }

                ranges.Clear();
                numeric.Clear();
                fields.Collect(folder.Paths, ranges, _cancellationToken);

                if (folder.LocalFieldPaths is { } localPaths)
                {
                    fields.Collect(localPaths, ranges, _cancellationToken);
                }

                foreach ((AssetPathField field, (int first, int last, uint letters)) in ranges)
                {
                    _cancellationToken.ThrowIfCancellationRequested();
                    ReadOnlySpan<char> filename = field.Path.AsSpan(folder.Path.Length + 1);
                    int start = field.Start - folder.Path.Length - 1;
                    bool hasAlphabet = field.Alphabet.Length > 0;

                    if (field.IsCompound && (first == last || BitOperations.PopCount(letters) < 2))
                    {
                        continue;
                    }

                    if (hasAlphabet && first == last && start != filename.LastIndexOf('.') - 1
                        && !field.IsVfxNumberVariant && !field.IsVfxLetterBeforeUnderscore)
                    {
                        continue;
                    }

                    if (!field.IsSparse)
                    {
                        _originalFields.Add(field);
                    }

                    if (field.IsSparse || field.IsCompound || field.Count >= 3 && !hasAlphabet && !field.IsVfxSuffix)
                    {
                        numeric.Add(field.CreateNumericPattern(_numericPatterns, folder.Path.Length + 1), field);
                    }
                    else
                    {
                        CollectField(folder, field);
                    }
                }

                foreach (uint hash in folder.UnknownFiles)
                {
                    _cancellationToken.ThrowIfCancellationRequested();
                    numeric.FindMatches(hash, matches);
                    foreach ((AssetPathField field, SqpackCrcField.FieldValue value) in matches)
                    {
                        ApplyNumericField(folder, field, value);
                    }
                }
            }
        }

        private void CollectField(IndexedAssetFolder folder, AssetPathField field, SqpackIndex1EntryKey? source = null)
        {
            ReadOnlySpan<char> filename = field.Path.AsSpan(folder.Path.Length + 1);
            int start = field.Start - folder.Path.Length - 1;
            int width = field.Width;
            ReadOnlySpan<char> alphabet = source.HasValue && field.IsVfxNumberVariant ? [] : field.Alphabet;

            Span<char> candidate = GetBuffer(filename.Length);
            filename.CopyTo(candidate);

            Span<char> valueField = candidate.Slice(start, width);
            bool vfxSuffix = field.IsVfxSuffix;
            int count = alphabet.IsEmpty ? width switch { 1 => 10, 2 => 100, 3 => 1000, _ => 10000 } : alphabet.Length;

            if (vfxSuffix || folder.UnknownFiles.Count < count)
            {
                ReadOnlySpan<char> allowed = alphabet.IsEmpty ? "0123456789" : alphabet;
                SqpackCrcField decoder = new(filename, start, width);
                foreach (uint hash in folder.UnknownFiles)
                {
                    _cancellationToken.ThrowIfCancellationRequested();
                    if (decoder.TryWriteCharacters(hash, valueField)
                        && (vfxSuffix ? AssetPathField.IsVfxSuffixValue(valueField) : valueField.IndexOfAnyExcept(allowed) < 0))
                    {
                        _matches.Add(folder, candidate, source);
                    }
                }

                return;
            }

            for (int value = 0; value < count; ++value)
            {
                _cancellationToken.ThrowIfCancellationRequested();

                if (!alphabet.IsEmpty)
                {
                    candidate[start] = alphabet[value];
                }
                else
                {
                    AssetPathField.WriteNumber(value, valueField);
                }

                _matches.Add(folder, candidate, source);
            }
        }

        private void ApplyNumericField(IndexedAssetFolder folder, AssetPathField field, SqpackCrcField.FieldValue value)
        {
            ReadOnlySpan<char> filename = field.Path.AsSpan(folder.Path.Length + 1);
            Span<char> candidate = GetBuffer(filename.Length);
            filename.CopyTo(candidate);
            field.WriteValue(candidate, value, folder.Path.Length + 1);

            SqpackIndex1EntryKey? source = field.IsSparse
                ? folder.GetFileKey(Lumina.Misc.Crc32.Get(filename)) : null;
            _matches.Add(folder, candidate, source);
        }

        private void CollectComposedFields()
        {
            Dictionary<AssetPathField, (int First, int Last, uint Letters)> ranges = [];
            AssetPathField.Collector fields = new(AssetPathField.FieldMode.Simple);
            foreach ((SqpackIndex1EntryKey key, IndexedAssetFolder folder, string path) in _matches.SnapshotDirectMatches())
            {
                _cancellationToken.ThrowIfCancellationRequested();
                ranges.Clear();
                fields.Collect([path], ranges, _cancellationToken);
                foreach (AssetPathField field in ranges.Keys)
                {
                    if (_originalFields.Contains(field))
                    {
                        continue;
                    }

                    CollectField(folder, field, key);
                }
            }
        }

        private void CollectRelatedFamilies()
        {
            Dictionary<string, IndexedAssetFamilyGroup> groups = new(StringComparer.Ordinal);
            Dictionary<AssetPathField, HashSet<IndexedAssetFamily>> numericFolders = [];
            foreach (IndexedAssetFolder folder in _folders.Values)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                ReadOnlySpan<char> region = ObjectAssetPathRules.GetBgRegionRoot(folder.Path);
                string familyScope;
                string identifier = string.Empty;
                int prefixLength;
                int numberWidth = 0;
                bool numberedCutscene = false;
                bool model;

                if (!region.IsEmpty && region[(region.LastIndexOf('/') + 1)..] is [.., '_', _, _]
                    && folder.Path.AsSpan(region.Length + 1).Contains('/')
                    && (folder.Path.EndsWith("/bgparts", StringComparison.Ordinal) || folder.Path.EndsWith("/bgplate", StringComparison.Ordinal)))
                {
                    familyScope = "bg";
                    prefixLength = 4;
                    model = true;
                }
                else if (folder.Path.StartsWith("vfx/", StringComparison.Ordinal) && folder.Path.EndsWith("/eff", StringComparison.Ordinal))
                {
                    int end = folder.Path.Length - "/eff".Length;
                    int separator = folder.Path.LastIndexOf('/', end - 1);
                    if (separator < 0)
                    {
                        continue;
                    }

                    identifier = folder.Path[(separator + 1)..end];
                    int number = identifier.AsSpan().LastIndexOfAnyExceptInRange('0', '9') + 1;
                    numberWidth = identifier.Length - number;
                    bool numeric = number > 0 && numberWidth > 0 && !char.IsAsciiDigit(identifier[0])
                        && identifier.AsSpan(0, number).IndexOfAnyExcept("abcdefghijklmnopqrstuvwxyz0123456789_") < 0;
                    familyScope = numeric ? folder.Path[..(separator + 1 + number)] : string.Empty;
                    prefixLength = numeric ? identifier.Length : 0;
                    model = false;
                }
                else
                {
                    continue;
                }

                IndexedAssetFamilyGroup? group = null;

                if (prefixLength > 0 && !groups.TryGetValue(familyScope, out group))
                {
                    group = new();
                    groups.Add(familyScope, group);
                }

                foreach (string path in folder.Paths)
                {
                    _cancellationToken.ThrowIfCancellationRequested();
                    ReadOnlySpan<char> filename = path.AsSpan(folder.Path.Length + 1);

                    if (filename.Length <= 5 || !IsFamilyFilename(filename)
                        || !(model ? path.EndsWith(".mdl", StringComparison.Ordinal) : path.EndsWith(".avfx", StringComparison.Ordinal)))
                    {
                        continue;
                    }

                    if (!model)
                    {
                        _effectNames.Add(folder, filename, 0);
                    }

                    const int sequenceSuffixLength = 9; // _00a.avfx
                    if (!numberedCutscene && numberWidth == 5 && folder.Path.StartsWith("vfx/cut/", StringComparison.Ordinal)
                        && filename.Length > numberWidth + sequenceSuffixLength && IsCutsceneSequenceSuffix(filename[^sequenceSuffixLength..]))
                    {
                        ReadOnlySpan<char> sequence = filename[..^sequenceSuffixLength];
                        numberedCutscene = char.IsAsciiLetterLower(sequence[^(numberWidth + 1)])
                            && sequence.EndsWith(identifier.AsSpan(identifier.Length - numberWidth), StringComparison.Ordinal);
                    }

                    if (group is null || filename.Length <= prefixLength + 5
                        || (model ? !ObjectAssetPathRules.HasSceneModelPrefix(filename[..^4]) : !filename.StartsWith(identifier, StringComparison.Ordinal)))
                    {
                        continue;
                    }

                    group.Add(folder, filename, prefixLength);

                    if (model)
                    {
                        int modelPrefixLength = ObjectAssetPathRules.GetSceneModelPrefixLength(filename[..^4]);

                        if (modelPrefixLength > 0)
                        {
                            _modelSubgroups.Add(folder, filename, modelPrefixLength);
                        }
                    }
                }

                if (numberWidth is > 0 and <= 5 && group is not null
                    && (numberedCutscene || folder.Families.ContainsKey(identifier)))
                {
                    AssetPathField field = new(folder.Path, (folder.Path.Length - 4 - numberWidth)..(folder.Path.Length - 4));

                    if (!numericFolders.TryGetValue(field, out HashSet<IndexedAssetFamily>? sources))
                    {
                        sources = [];
                        numericFolders.Add(field, sources);
                    }

                    sources.Add(group.GetOrAddFamily(folder, identifier));
                }
            }

            HashSet<(IndexedAssetFamilyGroup Group, int PrefixLength)> cutsceneSequences = [];
            foreach ((AssetPathField pattern, HashSet<IndexedAssetFamily> sources) in numericFolders)
            {
                if (!pattern.Path.StartsWith("vfx/cut/", StringComparison.Ordinal) || sources.Count < 2)
                {
                    continue;
                }

                IndexedAssetFamily? witness = sources.Where(static family =>
                    family.OriginalSuffixes.Any(static suffix => IsCutsceneSequenceSuffix(suffix.Text))).Skip(1).FirstOrDefault();
                if (witness is not null)
                {
                    cutsceneSequences.Add((witness.Group, witness.Prefix.Length));
                }
            }

            CollectNumericFolders(numericFolders);
            foreach ((IndexedAssetFolder folder, string path) in _matches.UniquePaths)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                ReadOnlySpan<char> filename = path.AsSpan(folder.Path.Length + 1);
                if (!IsFamilyFilename(filename))
                {
                    continue;
                }

                foreach (IndexedAssetFamily family in folder.Families.Values)
                {
                    if (filename.StartsWith(family.Prefix, StringComparison.Ordinal))
                    {
                        family.Group.AddSuffix(family, filename[family.Prefix.Length..]);
                    }
                }
            }

            foreach (IndexedAssetFolder folder in _folders.Values)
            {
                if (folder.UnknownFiles.Count == 0)
                {
                    continue;
                }

                foreach (IndexedAssetFamily family in folder.Families.Values)
                {
                    CollectFamilyNames(family);
                    if (family.Group == _modelSubgroups && family.OriginalSuffixes.Count >= 3)
                    {
                        CollectNumberedModelVariants(family);
                    }

                    if (cutsceneSequences.Contains((family.Group, family.Prefix.Length)))
                    {
                        CollectCutsceneSequence(family);
                    }
                }
            }
        }

        private void CollectNumberedModelVariants(IndexedAssetFamily subgroup)
        {
            Dictionary<(string Stem, int Width), IndexedAssetFamily> stems = [];
            HashSet<IndexedAssetFamily> targets = [];
            IndexedAssetFamilyGroup singleDigit = new();
            IndexedAssetFamilyGroup doubleDigit = new();
            foreach (IndexedAssetSuffix suffix in subgroup.OriginalSuffixes)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                if (!suffix.TryGetNumberedModelStem(out int start, out int width, out bool lettered))
                {
                    continue;
                }

                string prefix = string.Concat(subgroup.Prefix, suffix.Text.AsSpan(0, start));
                if (!stems.TryGetValue((prefix, width), out IndexedAssetFamily? family))
                {
                    family = new(subgroup.Folder, prefix, width == 1 ? singleDigit : doubleDigit);
                    stems.Add((prefix, width), family);
                }

                if (lettered)
                {
                    family.AddOriginalSuffix(suffix.Text.AsSpan(start));
                }
                else
                {
                    targets.Add(family);
                }
            }

            foreach (IndexedAssetFamily target in targets)
            {
                CollectFamilyNames(target);
            }
        }

        private static bool IsFamilyFilename(ReadOnlySpan<char> filename)
            => filename.IndexOfAnyExceptInRange((char)32, (char)126) < 0;

        private static bool IsCutsceneSequenceSuffix(ReadOnlySpan<char> suffix)
            => suffix.Length == "_00a.avfx".Length && suffix[0] == '_' && char.IsAsciiDigit(suffix[1])
                && char.IsAsciiDigit(suffix[2]) && char.IsAsciiLetterLower(suffix[3]) && suffix.EndsWith(".avfx", StringComparison.Ordinal);

        private void CollectCutsceneSequence(IndexedAssetFamily family)
        {
            IndexedAssetFolder folder = family.Folder;
            string path = string.Concat(folder.Path, "/", family.Prefix, "_00a.avfx");
            AssetPathField field = new(path, ^8..^5);
            SqpackCrcField.Pattern pattern = field.CreateNumericPattern(_numericPatterns, folder.Path.Length + 1);
            Span<SqpackCrcField.FieldValue> values = stackalloc SqpackCrcField.FieldValue[2];
            foreach (uint hash in folder.UnknownFiles)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                int count = pattern.ReadValues(hash, values);
                for (int i = 0; i < count; ++i)
                {
                    ApplyNumericField(folder, field, values[i]);
                }
            }
        }

        private void CollectFamilyNames(IndexedAssetFamily family)
        {
            IndexedAssetFolder folder = family.Folder;
            Span<byte> zeros = stackalloc byte[ObjectResourcePathEncoding.MaxGamePathByteCount];
            zeros.Clear();
            foreach ((int length, Dictionary<uint, IndexedAssetSuffix> hashes) in family.Group.Suffixes)
            {
                uint delta = family.Prefix.Length == 0 ? 0 : Lumina.Misc.Crc32.Get(zeros[..length], family.PrefixHash);
                foreach (uint fileHash in folder.UnknownFiles)
                {
                    _cancellationToken.ThrowIfCancellationRequested();

                    if (!hashes.TryGetValue(fileHash ^ delta, out IndexedAssetSuffix? suffixes))
                    {
                        continue;
                    }

                    for (IndexedAssetSuffix? suffix = suffixes; suffix is not null; suffix = suffix.Next)
                    {
                        if (!family.MatchesRecoveredName(fileHash, suffix))
                        {
                            continue;
                        }

                        Span<char> filename = GetBuffer(family.Prefix.Length + suffix.Text.Length);
                        family.Prefix.AsSpan().CopyTo(filename);
                        suffix.Text.AsSpan().CopyTo(filename[family.Prefix.Length..]);
                        foreach (IndexedAssetFamily source in suffix.Sources)
                        {
                            bool original = source.OriginalSuffixes.Contains(suffix);
                            bool repeated = original && (family.RepeatedFieldSources?.Contains(source) ?? false);

                            if (!repeated && !family.SharesResourcesWith(source, _index, _cancellationToken)
                                && !(original && family.Prefix.Length == 0 && IsActorEffectCopy(folder, source.Folder, suffix.Text)))
                            {
                                continue;
                            }

                            SqpackIndex1EntryKey? dependency = original ? null
                                : source.Folder.GetFileKey(source.GetFileHash(suffix));
                            _matches.Add(folder, filename, dependency);

                            if (original)
                            {
                                break;
                            }
                        }
                    }
                }
            }
        }

        private static bool IsActorEffectCopy(IndexedAssetFolder target, IndexedAssetFolder source, string filename)
        {
            if (target.Paths.Count == 0 || source.Paths.Count == 0)
            {
                return false;
            }

            string actorFolder;
            if (string.Equals(target.Path, GameDataAssetPathUtility.CommonEffectFolder, StringComparison.Ordinal))
            {
                actorFolder = source.Path;
            }
            else if (string.Equals(source.Path, GameDataAssetPathUtility.CommonEffectFolder, StringComparison.Ordinal))
            {
                actorFolder = target.Path;
            }
            else
            {
                return false;
            }

            const string root = "vfx/monster/";
            if (actorFolder.Length != root.Length + 5 + "/eff".Length || !actorFolder.StartsWith(root, StringComparison.Ordinal)
                || !actorFolder.EndsWith("/eff", StringComparison.Ordinal))
            {
                return false;
            }

            ReadOnlySpan<char> id = actorFolder.AsSpan(root.Length, 5);
            return id[0] is 'm' or 'd' && id[1..].IndexOfAnyExceptInRange('0', '9') < 0
                && filename.Length > id.Length && !char.IsAsciiDigit(filename[id.Length]) && filename.AsSpan().StartsWith(id, StringComparison.Ordinal);
        }

        private void CollectNumericFolders(Dictionary<AssetPathField, HashSet<IndexedAssetFamily>> patterns)
        {
            if (patterns.Count == 0)
            {
                return;
            }

            HashSet<(int IndexId, uint FolderHash)> known = _folders.Values
                .Select(static folder => (folder.IndexId, folder.FolderHash)).ToHashSet();
            foreach ((AssetPathField pattern, int value, uint hash) in IndexedFolderPathResolver.FindNumberedFolders(_index,
                patterns.Select(static pair => (pair.Key, pair.Value.First().Folder.IndexId)), _cancellationToken))
            {
                HashSet<IndexedAssetFamily> sources = patterns[pattern];
                IndexedAssetFamily source = sources.First();
                int indexId = source.Folder.IndexId;

                if (known.Contains((indexId, hash)))
                {
                    continue;
                }

                Span<char> text = GetBuffer(pattern.Path.Length);
                pattern.Path.AsSpan().CopyTo(text);
                pattern.WriteValue(text, new(value));
                string path = text.ToString();
                IndexedAssetFolder folder = new(path, indexId, hash);
                CollectUnknownFiles(folder);
                int end = path.Length - 4;
                int start = path.LastIndexOf('/', end - 1) + 1;
                IndexedAssetFamily family = new(folder, path[start..end], source.Group) { RepeatedFieldSources = sources };
                folder.Families.Add(family.Prefix, family);
                IndexedAssetFamily wholeSource = source.Folder.Families[string.Empty];
                _ = wholeSource.Group.GetOrAddFamily(folder, []);
                _folders.Add(path, folder);
            }
        }

        private void CollectSharedFilenames()
        {
            const string HousingScope = "bgcommon/hou";
            Dictionary<string, List<IndexedAssetFolder>> regions = new(StringComparer.Ordinal);
            HashSet<string> modelPatterns = new(StringComparer.Ordinal);
            HashSet<string> effectPatterns = new(StringComparer.Ordinal);
            foreach (IndexedAssetFolder folder in _folders.Values)
            {
                _cancellationToken.ThrowIfCancellationRequested();

                ReadOnlySpan<char> region = ObjectAssetPathRules.GetBgRegionRoot(folder.Path);
                if (folder.Paths.Count == 0 || region.IsEmpty)
                {
                    continue;
                }

                Dictionary<string, List<IndexedAssetFolder>>.AlternateLookup<ReadOnlySpan<char>> lookup = regions.GetAlternateLookup<ReadOnlySpan<char>>();

                if (!lookup.TryGetValue(region, out List<IndexedAssetFolder>? folders))
                {
                    folders = [];
                    lookup[region] = folders;
                }

                folders.Add(folder);

                if ((folder.Path.EndsWith("/common/bgparts", StringComparison.Ordinal)
                    || folder.Path.EndsWith("/common/bgplate", StringComparison.Ordinal))
                    && folder.Paths.Any(static path => path.EndsWith(".mdl", StringComparison.Ordinal)))
                {
                    _ = modelPatterns.GetAlternateLookup<ReadOnlySpan<char>>().Add(folder.Path.AsSpan(region.Length + 1));
                }
                else if (folder.Path.EndsWith("/common/vfx/eff", StringComparison.Ordinal)
                    && folder.Paths.Any(static path => path.EndsWith(".avfx", StringComparison.Ordinal)))
                {
                    _ = effectPatterns.GetAlternateLookup<ReadOnlySpan<char>>().Add(folder.Path.AsSpan(region.Length + 1));
                }
            }

            Dictionary<string, Dictionary<uint, List<IndexedAssetFolder>>> modelFiles = new(StringComparer.Ordinal);
            Dictionary<uint, List<IndexedAssetFolder>> effectFiles = [];
            foreach ((string region, List<IndexedAssetFolder> folders) in regions)
            {
                foreach (string pattern in modelPatterns)
                {
                    AddTarget(folders[0].IndexId, region + "/" + pattern, region);
                }

                foreach (string pattern in effectPatterns)
                {
                    AddTarget(folders[0].IndexId, region + "/" + pattern, null);
                }
            }

            foreach (IndexedAssetFolder folder in _folders.Values)
            {
                if (folder.Path.StartsWith("bgcommon/", StringComparison.Ordinal)
                    && folder.Paths.Any(static path => path.EndsWith(".avfx", StringComparison.Ordinal)))
                {
                    AddCopyTarget(folder, null);
                }

                if (folder.Path.StartsWith(HousingScope + "/", StringComparison.Ordinal)
                    && folder.Path.EndsWith("/bgparts", StringComparison.Ordinal)
                    && folder.Paths.Any(static path => path.EndsWith(".mdl", StringComparison.Ordinal)))
                {
                    AddCopyTarget(folder, HousingScope);
                }
            }

            foreach ((string region, List<IndexedAssetFolder> folders) in regions)
            {
                if (!modelFiles.TryGetValue(region, out Dictionary<uint, List<IndexedAssetFolder>>? files))
                {
                    continue;
                }

                CollectCopies(folders.Where(static folder => folder.Path.EndsWith("/bgparts", StringComparison.Ordinal)
                    || folder.Path.EndsWith("/bgplate", StringComparison.Ordinal))
                    .SelectMany(static folder => folder.Paths).Where(static path => path.EndsWith(".mdl", StringComparison.Ordinal)), files);
            }

            if (modelFiles.TryGetValue(HousingScope, out Dictionary<uint, List<IndexedAssetFolder>>? housingFiles))
            {
                CollectCopies(_folders.Values.Where(static folder => folder.Path.StartsWith(HousingScope + "/", StringComparison.Ordinal))
                    .SelectMany(static folder => folder.Paths).Where(static path => path.EndsWith(".mdl", StringComparison.Ordinal)), housingFiles);
            }

            if (effectFiles.Count > 0)
            {
                CollectCopies(_folders.Values.SelectMany(static folder => folder.Paths)
                    .Where(static path => path.EndsWith(".avfx", StringComparison.Ordinal)), effectFiles);
            }

            void CollectCopies(IEnumerable<string> paths, Dictionary<uint, List<IndexedAssetFolder>> files)
            {
                foreach (string path in paths)
                {
                    _cancellationToken.ThrowIfCancellationRequested();
                    ReadOnlySpan<char> filename = path.AsSpan(path.LastIndexOf('/') + 1);

                    if (files.TryGetValue(Lumina.Misc.Crc32.Get(filename), out List<IndexedAssetFolder>? folders))
                    {
                        foreach (IndexedAssetFolder target in folders)
                        {
                            _matches.Add(target, filename);
                        }
                    }
                }
            }

            void AddTarget(int indexId, string folder, string? modelScope)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                uint folderHash = Lumina.Misc.Crc32.Get(folder);

                if (!_index.ContainsFolder(indexId, folderHash))
                {
                    return;
                }

                if (!_folders.TryGetValue(folder, out IndexedAssetFolder? target))
                {
                    target = new(folder, indexId, folderHash);
                    CollectUnknownFiles(target);
                }

                AddCopyTarget(target, modelScope);
            }

            void AddCopyTarget(IndexedAssetFolder folder, string? modelScope)
            {
                if (folder.UnknownFiles.Count == 0)
                {
                    return;
                }

                Dictionary<uint, List<IndexedAssetFolder>>? files = effectFiles;
                if (modelScope is not null && !modelFiles.TryGetValue(modelScope, out files))
                {
                    files = [];
                    modelFiles.Add(modelScope, files);
                }

                foreach (uint hash in folder.UnknownFiles)
                {
                    _cancellationToken.ThrowIfCancellationRequested();
                    if (!files.TryGetValue(hash, out List<IndexedAssetFolder>? folders))
                    {
                        folders = [];
                        files.Add(hash, folders);
                    }

                    folders.Add(folder);
                }
            }
        }

        private Span<char> GetBuffer(int length)
        {
            if (_buffer.Length < length)
            {
                _buffer = new char[length];
            }

            return _buffer.AsSpan(0, length);
        }
    }
}
