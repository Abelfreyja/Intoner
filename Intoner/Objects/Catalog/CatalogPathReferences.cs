using CommunityToolkit.HighPerformance.Buffers;

namespace Intoner.Objects.Catalog;

/// <summary> indexes shared resource references for catalog directory searches </summary>
internal sealed class CatalogPathReferences
{
    private const byte ReferenceMatch = 1;
    private const byte PlacementMatch = 2;
    private readonly (string Path, int End)[] _paths;
    private readonly Range[] _runs;
    private readonly int[] _directoryEnds;

    private CatalogPathReferences((string Path, int End)[] paths, Range[] runs, int[] directoryEnds)
    {
        _paths = paths;
        _runs = runs;
        _directoryEnds = directoryEnds;
    }

    public CatalogEntryResults Filter(ObjectCatalogEntry[] entries, string fragment)
    {
        using SpanOwner<byte> buffer = SpanOwner<byte>.Allocate(entries.Length, AllocationMode.Clear);
        Span<byte> matches = buffer.Span;
        MarkReferences(matches, fragment);

        int direct = MarkPlacementPaths(entries, matches, fragment);
        if (direct == entries.Length)
        {
            return new(entries);
        }

        int related = matches.Count(ReferenceMatch);
        if (direct + related == 0)
        {
            return CatalogEntryResults.Empty;
        }

        using SpanOwner<int> idBuffer = SpanOwner<int>.Allocate(direct + related);
        Span<int> ids = idBuffer.Span;
        int ownIndex = 0;
        int relatedIndex = direct;
        for (int i = 0; i < entries.Length; ++i)
        {
            if (matches[i] == PlacementMatch)
            {
                ids[ownIndex++] = i;
            }
            else if (matches[i] == ReferenceMatch)
            {
                ids[relatedIndex++] = i;
            }
        }

        return CatalogEntryResults.Create(entries, ids);
    }

    private void MarkReferences(Span<byte> matches, string fragment)
    {
        int start = 0;
        foreach ((string path, int end) in _paths)
        {
            if (path.Contains(fragment, StringComparison.OrdinalIgnoreCase))
            {
                foreach (Range run in _runs.AsSpan(start, end - start))
                {
                    matches[run].Fill(ReferenceMatch);
                }
            }

            start = end;
        }
    }

    private int MarkPlacementPaths(ObjectCatalogEntry[] entries, Span<byte> matches, ReadOnlySpan<char> fragment)
    {
        int split = fragment.LastIndexOf('/') + 1;
        ReadOnlySpan<char> prefix = fragment[..split];
        int direct = 0;
        int start = 0;
        foreach (int end in _directoryEnds)
        {
            ReadOnlySpan<char> directory = GetDirectory(entries[start].PlacementPath);
            if (directory.Contains(fragment, StringComparison.OrdinalIgnoreCase))
            {
                matches[start..end].Fill(PlacementMatch);
                direct += end - start;
            }
            else if (directory.EndsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                for (int i = start; i < end; ++i)
                {
                    if (entries[i].PlacementPath.AsSpan(directory.Length).StartsWith(fragment[split..], StringComparison.OrdinalIgnoreCase))
                    {
                        matches[i] = PlacementMatch;
                        ++direct;
                    }
                }
            }

            start = end;
        }

        return direct;
    }

    private static ReadOnlySpan<char> GetDirectory(string path)
        => path.AsSpan(0, path.LastIndexOf('/') + 1);

    internal sealed class Builder
    {
        private readonly Dictionary<string, List<Range>> _references = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _entryPaths = new(StringComparer.OrdinalIgnoreCase);
        private int _runCount;

        public void Add(int entry, ObjectCatalogEntry asset)
        {
            _entryPaths.Clear();
            asset.AddReferencedPaths(_entryPaths);
            foreach (string path in _entryPaths)
            {
                if (!_references.TryGetValue(path, out List<Range>? runs))
                {
                    runs = [];
                    _references.Add(path, runs);
                }
                else if (runs[^1].End.Value == entry)
                {
                    runs[^1] = runs[^1].Start..(entry + 1);
                    continue;
                }

                runs.Add(entry..(entry + 1));
                ++_runCount;
            }
        }

        public CatalogPathReferences Build(ObjectCatalogEntry[] entries, CancellationToken cancellationToken)
        {
            (string Path, int End)[] paths = new (string, int)[_references.Count];
            Range[] runs = new Range[_runCount];
            int index = 0;
            int end = 0;
            foreach ((string path, List<Range> group) in _references)
            {
                cancellationToken.ThrowIfCancellationRequested();
                group.CopyTo(runs, end);
                end += group.Count;
                paths[index++] = (path, end);
            }

            List<int> directoryEnds = [];
            ReadOnlySpan<char> previous = default;
            for (int entry = 0; entry < entries.Length; ++entry)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ReadOnlySpan<char> directory = GetDirectory(entries[entry].PlacementPath);
                if (entry != 0 && !directory.Equals(previous, StringComparison.OrdinalIgnoreCase))
                {
                    directoryEnds.Add(entry);
                }

                previous = directory;
            }

            if (entries.Length != 0)
            {
                directoryEnds.Add(entries.Length);
            }

            return new(paths, runs, directoryEnds.ToArray());
        }
    }
}
