using Intoner.Objects.Assets;
using Microsoft.Extensions.ObjectPool;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Catalog;

internal enum ObjectCatalogSearchRank
{
    ExactName,
    WholeName,
    ExactDirectory,
    Name,
    ExactLabel,
    PartialName,
    RelatedName,
    Context,
    FilterOnly,
}

internal static class CatalogSearchOrder
{
    public const int RankCount = (int)ObjectCatalogSearchRank.FilterOnly + 1;

    public static void SetRankOffsets(Span<int> counts)
    {
        int start = 0;
        foreach (ref int offset in counts)
        {
            int count = offset;
            offset = start;
            start += count;
        }
    }
}

/// <summary> orders associated results within their original slots, preserving catalog order for equal scores </summary>
internal sealed class CatalogSearchTies : IResettable
{
    public static readonly ObjectPool<CatalogSearchTies> Pool = new DefaultObjectPoolProvider { MaximumRetained = 4 }.Create<CatalogSearchTies>();

    private readonly List<(int Position, int Entry, uint Score)> _matches = [];
    private readonly Dictionary<uint, int> _offsets = [];
    private readonly List<uint> _scores = [];
    public bool Reorders { get; private set; }

    public void Add(int position, int entry, ObjectCatalogVfxInfo? effect, bool matchingModel)
    {
        uint score = (uint)(effect?.ActionNames.Count ?? (matchingModel ? 0 : 1));
        if (effect is not null && !string.Equals(effect.Category, VfxPathClassifier.ActionCategory, StringComparison.Ordinal))
        {
            score |= 1u << 31;
        }

        Reorders |= _matches.Count != 0 && score < _matches[^1].Score;
        _matches.Add((position, entry, score));
    }

    public bool TryReset()
    {
        _matches.Clear();
        _offsets.Clear();
        _scores.Clear();
        Reorders = false;
        return true;
    }

    public void Apply(Span<int> entries)
    {
        if (!Reorders)
        {
            return;
        }

        var matches = CollectionsMarshal.AsSpan(_matches);
        foreach (ref readonly var match in matches)
        {
            ref int count = ref CollectionsMarshal.GetValueRefOrAddDefault(_offsets, match.Score, out bool found);
            if (!found)
            {
                _scores.Add(match.Score);
            }

            ++count;
        }

        _scores.Sort();
        int start = 0;
        foreach (uint score in _scores)
        {
            ref int offset = ref CollectionsMarshal.GetValueRefOrNullRef(_offsets, score);
            int count = offset;
            offset = start;
            start += count;
        }

        foreach (ref readonly var match in matches)
        {
            ref int offset = ref CollectionsMarshal.GetValueRefOrNullRef(_offsets, match.Score);
            entries[matches[offset++].Position] = match.Entry;
        }
    }
}
