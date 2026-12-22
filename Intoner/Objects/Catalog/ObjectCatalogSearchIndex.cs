using CommunityToolkit.HighPerformance.Buffers;
using Intoner.Objects.Assets;
using Intoner.Objects.Utils;
using Intoner.Services.Loading;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Catalog
{
    /// <summary> shares normalized fields and indexes their catalog entries </summary>
    internal sealed class ObjectCatalogSearchIndex
    {
        private readonly ObjectCatalogEntry[] _entries;
        private readonly CatalogSearchTerms _terms;
        private readonly Links _termEntries;
        private readonly CatalogPathReferences? _references;
        private readonly NameField[] _names;
        private readonly int[] _fileNameOrder;

        [Flags]
        private enum Match : byte
        {
            None = 0,
            Context = 1,
            ExactLabel = 2,
            RelatedName = 4,
            Association = 8,
            ExactAssociation = 16,
            PrimaryModel = 32,
            ExactPrimaryModel = 64,
        }

        [StructLayout(LayoutKind.Auto)]
        private readonly record struct NameField(int Term, int Length, ulong Characters);

        private enum FieldKind : byte
        {
            Descriptive,
            Filter,
            AssociatedName,
            SharedItemName,
            UniqueItemName,
        }

        // both directions of the index store the field kind alongside a 29 bit id
        private readonly struct Posting(int index, FieldKind kind)
        {
            private readonly uint _value = checked((uint)index * 8) | (uint)kind;

            public int Index => (int)(_value >> 3);
            public FieldKind Kind => (FieldKind)(_value & 7);
        }

        private readonly record struct Links(int[] Offsets, Posting[] Values)
        {
            public ReadOnlySpan<Posting> this[int index]
                => Values.AsSpan(Offsets[index], Offsets[index + 1] - Offsets[index]);
        }

        private ObjectCatalogSearchIndex(ObjectCatalogEntry[] entries, CatalogSearchTerms terms, Links termEntries,
            NameField[] names, CatalogPathReferences? references, int[] fileNameOrder)
        {
            _entries = entries;
            _terms = terms;
            _termEntries = termEntries;
            _names = names;
            _references = references;
            _fileNameOrder = fileNameOrder;
        }

        public static ObjectCatalogSearchIndex Build(ObjectCatalogEntry[] entries, LoadProgress progress)
            => new Builder(entries, progress).CreateIndex();

        public CatalogEntryResults FilterPath(string fragment)
            => _references?.Filter(_entries, fragment) ?? CatalogEntryResults.Empty;

        // preview updates replace the rows but preserve their order and searchable fields
        internal ObjectCatalogSearchIndex WithEntries(ObjectCatalogEntry[] entries)
            => new(entries, _terms, _termEntries, _names, _references, _fileNameOrder);

        public void FindCandidates(ObjectCatalogSearchQuery query, CatalogSearchMatches entries)
            => FindMatches(query, entries, default, default);

        private void FindMatches(ObjectCatalogSearchQuery query, CatalogSearchMatches entries,
            ReadOnlySpan<CatalogFurnitureModels.Alias[]> aliasGroups, Span<byte> evidence)
        {
            FindIndexedMatches(query, entries, aliasGroups, evidence);

            // ordinal filename comparison can match entries excluded by text normalization
            if (query.FileName is { } fileName)
            {
                foreach (int id in FindFileNameMatches(fileName))
                {
                    entries.Add(id);
                }
            }
        }

        public CatalogEntryResults FilterFileName(string fileName)
            => CatalogEntryResults.Create(_entries, FindFileNameMatches(fileName));

        private static int GetFileNameHash(ReadOnlySpan<char> name)
            => string.GetHashCode(name, StringComparison.OrdinalIgnoreCase);

        private ReadOnlySpan<int> FindFileNameMatches(string fileName)
        {
            int hash = GetFileNameHash(fileName);
            int start = 0;
            int end = _fileNameOrder.Length;
            while (start < end)
            {
                int middle = start + (end - start) / 2;
                if (GetFileNameHash(FileNameAt(_fileNameOrder[middle])) < hash)
                {
                    start = middle + 1;
                }
                else
                {
                    end = middle;
                }
            }

            end = start;
            while (end < _fileNameOrder.Length && GetFileNameHash(FileNameAt(_fileNameOrder[end])) == hash)
            {
                ++end;
            }

            ReadOnlySpan<int> candidates = _fileNameOrder.AsSpan(start, end - start);
            if (candidates.Length <= 1)
            {
                return candidates.IsEmpty || Matches(candidates[0]) ? candidates : [];
            }

            int[] matches = new int[candidates.Length];
            int count = 0;
            foreach (int id in candidates)
            {
                if (Matches(id))
                {
                    matches[count++] = id;
                }
            }

            matches.AsSpan(0, count).Sort();
            return matches.AsSpan(0, count);

            bool Matches(int id)
                => FileNameAt(id).Equals(fileName, StringComparison.OrdinalIgnoreCase);

            ReadOnlySpan<char> FileNameAt(int id) => Path.GetFileName(_entries[id].PlacementPath.AsSpan());
        }

        private void FindIndexedMatches(ObjectCatalogSearchQuery query, CatalogSearchMatches entries,
            ReadOnlySpan<CatalogFurnitureModels.Alias[]> aliasGroups, Span<byte> evidence)
        {
            ObjectCatalogSearchQuery.Token[] tokens = query.Tokens;
            if (tokens.Length == 0)
            {
                entries.SetAll();
                return;
            }

            using CatalogSearchMatches fields = new(_terms.Count);
            using CatalogSearchMatches next = new(tokens.Length > 1 ? entries.Capacity : 0);
            for (int token = 0; token < tokens.Length; ++token)
            {
                CatalogSearchMatches current = token == 0 ? entries : next;
                current.Words.Clear();
                ulong characters = tokens[token].Characters;
                _terms.Select(characters, fields);
                foreach (int term in fields)
                {
                    string field = _terms[term];
                    if (!tokens[token].MatchesByCharacter && !tokens[token].Matches(field))
                    {
                        continue;
                    }

                    if (evidence.IsEmpty)
                    {
                        ReadOnlySpan<Posting> postings = _termEntries[term];
                        if (postings.Length == entries.Capacity)
                        {
                            current.SetAll();
                            break;
                        }

                        foreach (Posting posting in postings)
                        {
                            current.Add(posting.Index);
                        }

                        continue;
                    }

                    bool exact = token == 0 && string.Equals(field, query.ExactName, StringComparison.Ordinal);
                    Match descriptive = exact ? Match.ExactLabel : Match.Context;
                    bool? matchesName = null;
                    foreach (Posting posting in _termEntries[term])
                    {
                        Match match = descriptive;
                        if (posting.Kind == FieldKind.Filter)
                        {
                            match = Match.None;
                        }
                        else if (posting.Kind is FieldKind.AssociatedName or FieldKind.SharedItemName or FieldKind.UniqueItemName)
                        {
                            if (posting.Kind is FieldKind.SharedItemName or FieldKind.UniqueItemName)
                            {
                                match |= Match.RelatedName;
                            }

                            if (token == 0 && (exact || (matchesName ??= query.MatchesRemainingTokens(field))))
                            {
                                match |= AssociationMatch(exact, posting.Kind == FieldKind.UniqueItemName);
                            }
                        }

                        current.Add(posting.Index);
                        evidence[posting.Index] |= (byte)match;
                    }
                }

                foreach (CatalogFurnitureModels.Alias[] aliases in aliasGroups)
                {
                    foreach (CatalogFurnitureModels.Alias alias in aliases)
                    {
                        if ((characters & alias.Characters) != characters || !tokens[token].Matches(alias.Name))
                        {
                            continue;
                        }

                        Match match = Match.RelatedName;
                        if (token == 0 && query.MatchesRemainingTokens(alias.Name))
                        {
                            bool exact = string.Equals(alias.Name, query.ExactName, StringComparison.Ordinal);
                            match |= AssociationMatch(exact, alias.MatchesFurnitureModel);
                        }

                        current.Add(alias.Entry);
                        evidence[alias.Entry] |= (byte)match;
                    }
                }

                if (token != 0)
                {
                    entries.Intersect(current.Words);
                }

                if (token + 1 < tokens.Length && !entries.Words.ContainsAnyExcept(0UL))
                {
                    return;
                }
            }
        }

        private static Match AssociationMatch(bool exact, bool primaryModel)
        {
            Match match = exact ? Match.ExactLabel | Match.ExactAssociation : Match.Association;
            if (primaryModel)
            {
                match |= exact ? Match.ExactPrimaryModel : Match.PrimaryModel;
            }

            return match;
        }

        private ObjectCatalogSearchRank GetRank(ObjectCatalogSearchQuery query, int entry, Match match)
        {
            NameField name = _names[entry];
            ObjectCatalogSearchRank rank = name.Length == 0 ? ObjectCatalogSearchRank.Context
                : query.GetNameRank(_terms[name.Term].AsSpan(0, name.Length), name.Characters);
            if (query.IsFileNameOf(_entries[entry].PlacementPath))
            {
                rank = ObjectCatalogSearchRank.ExactName;
            }
            else if (rank > ObjectCatalogSearchRank.ExactDirectory && _entries[entry].Kind != ObjectCatalogKind.Furniture
                && query.IdentifiesDirectoryOf(_entries[entry].PlacementPath))
            {
                rank = ObjectCatalogSearchRank.ExactDirectory;
            }
            else if ((match & Match.ExactLabel) != Match.None && rank > ObjectCatalogSearchRank.ExactLabel)
            {
                rank = ObjectCatalogSearchRank.ExactLabel;
            }
            else if (rank == ObjectCatalogSearchRank.Context)
            {
                if ((match & Match.RelatedName) != Match.None)
                {
                    rank = ObjectCatalogSearchRank.RelatedName;
                }
                else if ((match & Match.Context) == Match.None)
                {
                    rank = ObjectCatalogSearchRank.FilterOnly;
                }
            }

            return rank;
        }

        /// <summary> retains field matches and lazily ranks entries as they pass the active filters </summary>
        internal sealed class TextMatches(ObjectCatalogSearchIndex index)
        {
            private readonly ulong[] _words = new ulong[CatalogSearchMatches.WordCount(index._entries.Length)];
            private readonly byte[] _evidence = new byte[index._entries.Length];
            private readonly byte[] _ranks = new byte[index._entries.Length];
            private ObjectCatalogSearchQuery _query;
            private int _count;
            private CatalogEntryResults? _all;
            private bool _reorderedTies;

            public void Search(ObjectCatalogSearchQuery query, ReadOnlySpan<CatalogFurnitureModels.Alias[]> aliasGroups)
            {
                _query = query;
                _all = null;
                Array.Clear(_evidence);
                Array.Clear(_ranks);
                CatalogSearchMatches entries = new(_words, _evidence.Length);
                index.FindMatches(query, entries, aliasGroups, _evidence);
                _count = entries.Count();
            }

            public CatalogEntryResults Filter(string selectedFilter)
            {
                if (_count == 0)
                {
                    return CatalogEntryResults.Empty;
                }

                bool filtered = selectedFilter.Length != 0;
                if (_all is not null && (!filtered || !_reorderedTies))
                {
                    return _all.Filter(selectedFilter);
                }

                using SpanOwner<int> entryBuffer = SpanOwner<int>.Allocate(_count);
                using SpanOwner<byte> rankBuffer = SpanOwner<byte>.Allocate(_count);
                Span<int> candidates = entryBuffer.Span;
                Span<byte> ranks = rankBuffer.Span;
                CatalogSearchTies? exactNames = null;
                CatalogSearchTies? relatedNames = null;
                try
                {
                    int total = 0;
                    Span<int> offsets = stackalloc int[CatalogSearchOrder.RankCount];
                    offsets.Clear();
                    foreach (int entry in new CatalogSearchMatches(_words, _evidence.Length))
                    {
                        if (filtered && !index._entries[entry].MatchesFilter(selectedFilter))
                        {
                            continue;
                        }

                        int candidate = total++;
                        candidates[candidate] = entry;
                        Match match = (Match)_evidence[entry];
                        if (_ranks[entry] == 0)
                        {
                            _ranks[entry] = (byte)((int)index.GetRank(_query, entry, match) + 1);
                        }

                        ObjectCatalogSearchRank rank = (ObjectCatalogSearchRank)(_ranks[entry] - 1);
                        if (rank == ObjectCatalogSearchRank.ExactLabel && (match & Match.ExactAssociation) != Match.None)
                        {
                            (exactNames ??= CatalogSearchTies.Pool.Get()).Add(candidate, entry, index._entries[entry].VfxInfo, (match & Match.ExactPrimaryModel) != Match.None);
                        }
                        else if (rank is ObjectCatalogSearchRank.RelatedName or ObjectCatalogSearchRank.Context
                            && (match & Match.Association) != Match.None)
                        {
                            (relatedNames ??= CatalogSearchTies.Pool.Get()).Add(candidate, entry, index._entries[entry].VfxInfo, (match & Match.PrimaryModel) != Match.None);
                        }

                        ranks[candidate] = (byte)rank;
                        ++offsets[(int)rank];
                    }

                    exactNames?.Apply(candidates);
                    relatedNames?.Apply(candidates);

                    CatalogSearchOrder.SetRankOffsets(offsets);
                    if (total == 0)
                    {
                        return CatalogEntryResults.Empty;
                    }

                    using SpanOwner<int> idBuffer = SpanOwner<int>.Allocate(total);
                    Span<int> ids = idBuffer.Span;
                    for (int candidate = 0; candidate < total; ++candidate)
                    {
                        ids[offsets[ranks[candidate]]++] = candidates[candidate];
                    }

                    CatalogEntryResults result = CatalogEntryResults.Create(index._entries, ids);
                    if (!filtered)
                    {
                        _all = result;
                        _reorderedTies = exactNames?.Reorders == true || relatedNames?.Reorders == true;
                    }

                    return result;
                }
                finally
                {
                    if (exactNames is not null)
                    {
                        CatalogSearchTies.Pool.Return(exactNames);
                    }
                    if (relatedNames is not null)
                    {
                        CatalogSearchTies.Pool.Return(relatedNames);
                    }
                }
            }
        }

        private sealed class Builder(ObjectCatalogEntry[] entries, LoadProgress progress)
        {
            private readonly Dictionary<string, int> _termIds = new(StringComparer.Ordinal);
            private readonly List<Term> _terms = [];
            private readonly List<Posting> _memberships = [];

            private readonly record struct Term(string Text, int Count, int LastEntry);

            public ObjectCatalogSearchIndex CreateIndex()
            {
                CancellationToken cancellationToken = progress.CancellationToken;
                cancellationToken.ThrowIfCancellationRequested();
                ReserveFields();
                CatalogPathReferences.Builder? references = null;
                List<string> entryPaths = [];
                int[] documentOffsets = new int[entries.Length + 1];
                NameField[] names = new NameField[entries.Length];
                LoadProgress fieldsProgress = progress.Slice(0d, 0.9d);
                fieldsProgress.ReportItems(0, entries.Length);
                using var lease = SearchTermUtility.RentSet(out HashSet<string> sharedFields);
                HashSet<string>? variantFields = null;
                for (int entry = 0; entry < entries.Length; ++entry)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ObjectCatalogEntry asset = entries[entry];
                    HashSet<string> fields = asset.FurnitureInfo is null ? sharedFields : variantFields ??= new(StringComparer.Ordinal);
                    asset.AddSearchTerms(fields, entryPaths);
                    names[entry] = IndexName(asset, fields);

                    if ((asset.VfxInfo?.ActionNames ?? asset.BgObjectInfo?.ItemNames) is { Count: > 0 } associated)
                    {
                        FieldKind kind = asset.BgObjectInfo?.ItemNames.Count switch
                        {
                            null => FieldKind.AssociatedName,
                            1 => FieldKind.UniqueItemName,
                            _ => FieldKind.SharedItemName,
                        };
                        for (int i = 0; i < associated.Count; ++i)
                        {
                            AddMembership(entry, GetTerm(associated[i]), kind);
                        }
                    }

                    foreach (string field in fields)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        bool filterOnly = string.Equals(field, asset.Category, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(field, asset.Source, StringComparison.OrdinalIgnoreCase);
                        AddMembership(entry, GetTerm(field), filterOnly ? FieldKind.Filter : FieldKind.Descriptive);
                    }

                    SearchTermUtility.ClearSet(fields);

                    if (asset.Kind != ObjectCatalogKind.Furniture)
                    {
                        (references ??= new()).Add(entry, entryPaths);
                        entryPaths.Clear();
                        AddDirectories(entry);
                    }

                    documentOffsets[entry + 1] = _memberships.Count;
                    fieldsProgress.ReportItems(entry + 1, entries.Length, 1024);
                }

                int[] offsets = new int[_terms.Count + 1];
                string[] terms = new string[_terms.Count];
                int end = 0;
                for (int term = 0; term < _terms.Count; ++term)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    end = checked(end + _terms[term].Count);
                    offsets[term] = end;
                    terms[term] = _terms[term].Text;
                }

                // fill each term backwards so its end offset becomes its start
                offsets[^1] = end;
                Posting[] postings = new Posting[end];
                for (int entry = entries.Length - 1; entry >= 0; --entry)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    for (int at = documentOffsets[entry]; at < documentOffsets[entry + 1]; ++at)
                    {
                        Posting membership = _memberships[at];
                        postings[--offsets[membership.Index]] = new(entry, membership.Kind);
                    }
                }

                cancellationToken.ThrowIfCancellationRequested();
                CatalogPathReferences? paths = references?.Build(entries, cancellationToken);
                CatalogSearchTerms searchTerms = new(terms, cancellationToken);
                int[] fileNameOrder = BuildFileNameOrder(cancellationToken);
                progress.Report(1d);
                cancellationToken.ThrowIfCancellationRequested();
                return new(entries, searchTerms, new(offsets, postings), names, paths, fileNameOrder);
            }

            private void ReserveFields()
            {
                int nameAndFileCount = checked(entries.Length * 2);
                _terms.EnsureCapacity(nameAndFileCount);
                _termIds.EnsureCapacity(checked(nameAndFileCount + entries.Length));

                int memberships = nameAndFileCount;
                foreach (ObjectCatalogEntry entry in entries)
                {
                    progress.CancellationToken.ThrowIfCancellationRequested();
                    memberships = checked(memberships + entry.AdditionalSearchTerms.Count);
                }

                _memberships.EnsureCapacity(memberships);
            }

            private int[] BuildFileNameOrder(CancellationToken cancellationToken)
            {
                int[] order = new int[entries.Length];
                using SpanOwner<int> hashes = SpanOwner<int>.Allocate(entries.Length);
                int count = 0;
                for (int entry = 0; entry < entries.Length; ++entry)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ReadOnlySpan<char> name = Path.GetFileName(entries[entry].PlacementPath.AsSpan());
                    if (ObjectCatalogSearchQuery.IsPlacementFileName(name))
                    {
                        hashes.Span[count] = GetFileNameHash(name);
                        order[count++] = entry;
                    }
                }

                Array.Resize(ref order, count);
                hashes.Span[..count].Sort(order.AsSpan());
                cancellationToken.ThrowIfCancellationRequested();
                return order;
            }

            private NameField IndexName(ObjectCatalogEntry entry, HashSet<string> fields)
            {
                ReadOnlySpan<char> file = Path.GetFileName(entry.PlacementPath.AsSpan());
                if (GameAssetPathRules.ClassifyNormalizedFilePath(file) != GameAssetFileKind.Unknown
                    && Path.GetFileNameWithoutExtension(file).Equals(entry.Name, StringComparison.OrdinalIgnoreCase)
                    && fields.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(file, out string? fileName))
                {
                    // the filename already contains the full display name
                    fields.Remove(entry.Name);
                    int fileTerm = GetTerm(fileName);
                    ReadOnlySpan<char> text = _terms[fileTerm].Text;
                    int length = Math.Max(0, text.LastIndexOf(' '));
                    return new(fileTerm, length, SearchTermUtility.GetCharacterMask(text[..length]));
                }

                int term = GetTerm(TextUtility.TrimOrEmpty(entry.FurnitureInfo?.PrimaryVariant.Name ?? entry.Name));
                return term < 0 ? default : new(term, _terms[term].Text.Length, SearchTermUtility.GetCharacterMask(_terms[term].Text));
            }

            private void AddDirectories(int entry)
            {
                ReadOnlySpan<char> directory = Path.GetDirectoryName(entries[entry].PlacementPath.AsSpan());
                var lookup = _termIds.GetAlternateLookup<ReadOnlySpan<char>>();
                foreach (Range range in directory.Split('/'))
                {
                    ReadOnlySpan<char> segment = directory[range];
                    if (!segment.IsEmpty && !SearchTermUtility.IsAsciiNumber(segment))
                    {
                        int id = lookup.TryGetValue(segment, out int known) ? known : GetTerm(segment.ToString());
                        AddMembership(entry, id, FieldKind.Filter);
                    }
                }
            }

            private void AddMembership(int entry, int id, FieldKind kind)
            {
                if (id < 0 || _terms[id].LastEntry == entry)
                {
                    return;
                }

                Term term = _terms[id];
                _terms[id] = term with { Count = term.Count + 1, LastEntry = entry };
                _memberships.Add(new(id, kind));
            }

            private int GetTerm(string raw)
            {
                if (_termIds.TryGetValue(raw, out int id))
                {
                    return id;
                }

                string text = SearchTermUtility.NormalizeWords(raw);

                if (text.Length == 0)
                {
                    id = -1;
                }
                else if (!_termIds.TryGetValue(text, out id))
                {
                    id = _terms.Count;
                    _terms.Add(new(text, 0, -1));
                    _termIds.Add(text, id);
                }

                _termIds[raw] = id;
                return id;
            }
        }
    }
}