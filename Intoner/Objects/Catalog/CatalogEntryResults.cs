using CommunityToolkit.HighPerformance.Buffers;
using System.Collections;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Catalog;

internal sealed class CatalogEntryResults : IReadOnlyList<ObjectCatalogEntry>
{
    private readonly ObjectCatalogEntry[] _entries;
    private readonly int[]? _ids;
    private readonly Run[]? _runs;
    private readonly int _start;

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Run(int End, int Offset);

    public static CatalogEntryResults Empty { get; } = new([], []);
    public int Count { get; }
    public bool IsFull => _ids is null && _runs is null && Count == _entries.Length;

    public CatalogEntryResults(ObjectCatalogEntry[] entries) : this(entries, entries.Length)
    { }

    private CatalogEntryResults(ObjectCatalogEntry[] entries, int count, int start = 0)
    {
        _entries = entries;
        Count = count;
        _start = start;
    }

    private CatalogEntryResults(ObjectCatalogEntry[] entries, int[] ids) : this(entries, ids.Length)
        => _ids = ids;

    private CatalogEntryResults(ObjectCatalogEntry[] entries, Run[] runs, int count) : this(entries, count)
        => _runs = runs;

    public ObjectCatalogEntry this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Count);
            if (_runs is null)
            {
                return _entries[_ids is null ? _start + index : _ids[index]];
            }

            int first = 0;
            int last = _runs.Length - 1;
            while (first < last)
            {
                int middle = first + ((last - first) >> 1);
                if (index < _runs[middle].End)
                {
                    last = middle;
                }
                else
                {
                    first = middle + 1;
                }
            }

            return _entries[index + _runs[first].Offset];
        }
    }

    public static CatalogEntryResults Create(ObjectCatalogEntry[] entries, ReadOnlySpan<int> ids)
    {
        if (ids.IsEmpty)
        {
            return Empty;
        }

        int maxRuns = Math.Max(1, ids.Length / 4);
        int runCount = 1;
        for (int i = 1; i < ids.Length && runCount <= maxRuns; ++i)
        {
            if (ids[i] != ids[i - 1] + 1)
            {
                ++runCount;
            }
        }

        if (runCount == 1)
        {
            return new(entries, ids.Length, ids[0]);
        }

        if (runCount > maxRuns)
        {
            return new(entries, ids.ToArray());
        }

        Run[] runs = new Run[runCount];
        int at = 0;
        int offset = ids[0];
        for (int i = 1; i < ids.Length; ++i)
        {
            if (ids[i] - i != offset)
            {
                runs[at++] = new(i, offset);
                offset = ids[i] - i;
            }
        }

        runs[at] = new(ids.Length, offset);
        return new(entries, runs, ids.Length);
    }

    public CatalogEntryResults Filter(string selectedFilter)
    {
        if (Count == 0 || selectedFilter.Length == 0)
        {
            return this;
        }

        if (Count == 1)
        {
            return this[0].MatchesFilter(selectedFilter) ? this : Empty;
        }

        using SpanOwner<int> buffer = SpanOwner<int>.Allocate(Count);
        Span<int> selected = buffer.Span;
        int count = 0;
        int run = 0;
        for (int i = 0; i < Count; ++i)
        {
            int id = NextId(i, ref run);
            if (_entries[id].MatchesFilter(selectedFilter))
            {
                selected[count++] = id;
            }
        }

        return count == Count ? this : Create(_entries, selected[..count]);
    }

    private int NextId(int index, ref int run)
    {
        if (_runs is null)
        {
            return _ids is null ? _start + index : _ids[index];
        }

        if (index == _runs[run].End)
        {
            ++run;
        }

        return index + _runs[run].Offset;
    }

    public IEnumerator<ObjectCatalogEntry> GetEnumerator()
    {
        int run = 0;
        for (int i = 0; i < Count; ++i)
        {
            yield return _entries[NextId(i, ref run)];
        }
    }

    IEnumerator IEnumerable.GetEnumerator()
        => GetEnumerator();
}
