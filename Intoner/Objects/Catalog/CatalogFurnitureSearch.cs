using CommunityToolkit.HighPerformance.Buffers;
using System.Collections;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Catalog;

internal sealed class CatalogFurnitureSearch(ObjectCatalogEntry[] entries, ObjectCatalogSearchIndex index)
{
    private readonly List<VariantMatch> _matches = [];
    private int _entryCount;
    private ObjectCatalogFurnitureResult[]? _all;

    private readonly record struct VariantMatch(int Entry, ObjectCatalogFurnitureVariant Variant, ObjectCatalogSearchRank Rank);

    internal sealed class DefaultBrowse : IReadOnlyList<ObjectCatalogFurnitureResult>
    {
        private readonly ObjectCatalogEntry[] _entries;
        private readonly int[]? _ids;

        public DefaultBrowse(ObjectCatalogEntry[] entries) : this(entries,
            Array.Exists(entries, static entry => entry.FurnitureInfo is null)
                ? Enumerable.Range(0, entries.Length).Where(id => entries[id].FurnitureInfo is not null).ToArray()
                : null)
        { }

        private DefaultBrowse(ObjectCatalogEntry[] entries, int[]? ids)
        {
            _entries = entries;
            _ids = ids;
        }

        public int Count => _ids?.Length ?? _entries.Length;

        public ObjectCatalogFurnitureResult this[int index]
        {
            get
            {
                ObjectCatalogEntry entry = _entries[_ids is null ? index : _ids[index]];
                return new(entry, entry.FurnitureInfo!.PrimaryVariant);
            }
        }

        public DefaultBrowse WithEntries(ObjectCatalogEntry[] entries)
            => new(entries, _ids);

        public IEnumerator<ObjectCatalogFurnitureResult> GetEnumerator()
        {
            for (int i = 0; i < Count; ++i)
            {
                yield return this[i];
            }
        }

        IEnumerator IEnumerable.GetEnumerator()
            => GetEnumerator();
    }

    public static ObjectCatalogFurnitureResult[] Browse(IReadOnlyList<ObjectCatalogEntry> entries, string category)
    {
        if (entries.Count == 0)
        {
            return [];
        }

        List<ObjectCatalogFurnitureResult> rows = [];
        foreach (ObjectCatalogEntry entry in entries)
        {
            if (entry.FurnitureInfo?.GetDefaultVariant(category) is { } variant)
            {
                rows.Add(new(entry, variant));
            }
        }

        return rows.ToArray();
    }

    public void Search(ObjectCatalogSearchQuery query)
    {
        using CatalogSearchMatches candidates = new(entries.Length);
        index.FindCandidates(query, candidates);
        _all = null;
        _matches.Clear();
        _entryCount = 0;
        foreach (int id in candidates)
        {
            ObjectCatalogEntry entry = entries[id];
            if (entry.FurnitureInfo is not { } furniture)
            {
                continue;
            }

            int start = _matches.Count;
            for (int i = 0; i < furniture.Variants.Count; ++i)
            {
                if (furniture.MatchVariant(i, query) is { } rank)
                {
                    _matches.Add(new(id, furniture.Variants[i], rank));
                }
            }

            if (_matches.Count > start)
            {
                ++_entryCount;
            }
        }
    }

    public ObjectCatalogFurnitureResult[] Filter(string category)
    {
        if (_entryCount == 0)
        {
            return [];
        }

        if (category.Length == 0 && _all is not null)
        {
            return _all;
        }

        Span<int> offsets = stackalloc int[CatalogSearchOrder.RankCount];
        offsets.Clear();
        var matches = CollectionsMarshal.AsSpan(_matches);
        using SpanOwner<int> buffer = SpanOwner<int>.Allocate(_entryCount);
        Span<int> selected = buffer.Span;
        int count = 0;
        for (int i = 0; i < matches.Length; ++i)
        {
            ref readonly VariantMatch match = ref matches[i];
            if (!match.Variant.MatchesCategory(category))
            {
                continue;
            }

            if (count != 0 && matches[selected[count - 1]].Entry == match.Entry)
            {
                ObjectCatalogSearchRank previous = matches[selected[count - 1]].Rank;
                if (match.Rank >= previous)
                {
                    continue;
                }

                --offsets[(int)previous];
                --count;
            }

            selected[count++] = i;
            ++offsets[(int)match.Rank];
        }

        CatalogSearchOrder.SetRankOffsets(offsets);
        ObjectCatalogFurnitureResult[] results = count == 0 ? [] : new ObjectCatalogFurnitureResult[count];
        foreach (int i in selected[..count])
        {
            ref readonly VariantMatch match = ref matches[i];
            results[offsets[(int)match.Rank]++] = new(entries[match.Entry], match.Variant);
        }

        if (category.Length == 0)
        {
            _all = results;
        }

        return results;
    }
}
