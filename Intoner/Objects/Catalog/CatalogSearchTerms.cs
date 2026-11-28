using Intoner.Objects.Utils;
using System.Numerics;

namespace Intoner.Objects.Catalog;

/// <summary> indexes the characters present in each normalized field </summary>
internal sealed class CatalogSearchTerms
{
    private readonly string[] _text;
    private readonly ulong[] _characters;

    private int WordCount { get; }
    public int Count => _text.Length;
    public string this[int index] => _text[index];

    public CatalogSearchTerms(string[] text, CancellationToken cancellationToken)
    {
        _text = text;
        WordCount = CatalogSearchMatches.WordCount(text.Length);
        _characters = new ulong[checked(64 * WordCount)];
        for (int id = 0; id < text.Length; ++id)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ulong field = 1UL << (id & 63);
            ulong mask = SearchTermUtility.GetCharacterMask(text[id]);
            while (mask != 0)
            {
                _characters[BitOperations.TrailingZeroCount(mask) * WordCount + (id >> 6)] |= field;
                mask &= mask - 1;
            }
        }
    }

    public void Select(ulong characters, CatalogSearchMatches fields)
    {
        if (characters == 0)
        {
            fields.SetAll();
            return;
        }

        GetRow(characters).CopyTo(fields.Words);
        characters &= characters - 1;
        while (characters != 0)
        {
            fields.Intersect(GetRow(characters));

            characters &= characters - 1;
        }
    }

    private ReadOnlySpan<ulong> GetRow(ulong characters)
        => _characters.AsSpan(BitOperations.TrailingZeroCount(characters) * WordCount, WordCount);
}
