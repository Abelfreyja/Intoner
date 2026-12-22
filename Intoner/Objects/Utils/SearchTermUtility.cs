using Microsoft.Extensions.ObjectPool;
using System.Globalization;
using System.Text;

namespace Intoner.Objects.Utils;

internal static class SearchTermUtility
{
    private const int MaxRetainedCapacity = 512;

    private static readonly ObjectPool<HashSet<string>> TemporarySets
        = new DefaultObjectPoolProvider { MaximumRetained = 4 }.Create(new SearchTermSetPolicy());

    public static ulong GetCharacterMask(ReadOnlySpan<char> text)
    {
        ulong mask = 0;
        foreach (char character in text)
        {
            int bit;

            if (character is >= 'a' and <= 'z')
            {
                bit = character - 'a';
            }
            else if (character is >= '0' and <= '9')
            {
                bit = 26 + character - '0';
            }
            else
            {
                bit = char.IsAscii(character) ? 36 : 37 + character % 27;
            }

            ulong flag = 1UL << bit;

            if (bit < 26 && (mask & flag) != 0)
            {
                mask |= 1UL << (37 + bit);
            }

            mask |= flag;
        }

        return mask;
    }

    public static TermSetLease RentSet(out HashSet<string> terms)
    {
        terms = TemporarySets.Get();
        return new(terms);
    }

    public static void ClearSet(HashSet<string> terms)
    {
        terms.Clear();

        if (terms.Capacity > MaxRetainedCapacity)
        {
            terms.TrimExcess();
        }
    }

    public readonly ref struct TermSetLease(HashSet<string> terms)
    {
        public void Dispose() => TemporarySets.Return(terms);
    }

    private sealed class SearchTermSetPolicy : PooledObjectPolicy<HashSet<string>>
    {
        public override HashSet<string> Create()
            => new(StringComparer.OrdinalIgnoreCase);

        public override bool Return(HashSet<string> value)
        {
            if (value.Capacity > MaxRetainedCapacity)
            {
                return false;
            }

            value.Clear();
            return true;
        }
    }

    public static bool IsAsciiNumber(ReadOnlySpan<char> text)
    {
        foreach (char c in text)
        {
            if (!char.IsAsciiDigit(c))
            {
                return false;
            }
        }

        return !text.IsEmpty;
    }

    public static string[] BuildSearchTokens(string searchText)
        => BuildSearchTokens(searchText, allowQuotedPhrases: false, static (value, _) => NormalizeSearchText(value));

    public static T[] BuildSearchTokens<T>(string text, bool allowQuotedPhrases, Func<string, bool, T> create)
        where T : notnull
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        List<T>? tokens = null;
        HashSet<T>? seen = null;
        bool quoted = false;
        foreach (Range range in text.AsSpan().Split('"'))
        {
            ReadOnlySpan<char> part = text.AsSpan(range);
            int start = -1;
            for (int i = 0; i <= part.Length; ++i)
            {
                if (i < part.Length && char.IsLetterOrDigit(part[i]))
                {
                    if (start < 0)
                    {
                        start = i;
                    }
                }
                else if (start >= 0 && (!quoted || i == part.Length))
                {
                    if (start == 0 && i == text.Length)
                    {
                        return [create(text, quoted)];
                    }

                    string value = part[start..i].ToString();

                    T token = create(value, quoted);
                    if ((seen ??= []).Add(token))
                    {
                        (tokens ??= []).Add(token);
                    }

                    start = -1;
                }
            }

            quoted = allowQuotedPhrases && !quoted;
        }

        return tokens?.ToArray() ?? [];
    }

    /// <summary> folds case and separates words for catalog phrase and identifier matching </summary>
    public static string NormalizeWords(string text)
    {
        int length = NormalizeWords(text, default, out bool unchanged);
        if (unchanged)
        {
            return text;
        }

        return length == 0 ? string.Empty : string.Create(length, text,
            static (span, value) => NormalizeWords(value, span, out _));
    }

    private static int NormalizeWords(string text, Span<char> output, out bool unchanged)
    {
        bool space = false;
        unchanged = true;
        int length = 0;
        foreach (char character in text)
        {
            if (!char.IsLetterOrDigit(character))
            {
                space = length > 0;
                unchanged &= character == ' ';
                continue;
            }

            if (space)
            {
                if (!output.IsEmpty)
                {
                    output[length] = ' ';
                }

                ++length;
                space = false;
            }

            char lower = char.ToLowerInvariant(character);
            unchanged &= lower == character;
            if (!output.IsEmpty)
            {
                output[length] = lower;
            }

            ++length;
        }

        unchanged &= length == text.Length;
        return length;
    }

    public static string NormalizeSearchText(string searchText)
    {
        if (string.IsNullOrWhiteSpace(searchText))
        {
            return string.Empty;
        }

        int length = 0;
        bool unchanged = true;
        foreach (char character in searchText)
        {
            char normalized = NormalizeSearchCharacter(character);
            length += normalized == '\0' ? 0 : 1;
            unchanged &= normalized != '\0' && normalized == character;
        }

        if (unchanged)
        {
            return searchText;
        }

        return length == 0 ? string.Empty : string.Create(length, searchText, static (output, text) =>
        {
            int offset = 0;
            foreach (char character in text)
            {
                char normalized = NormalizeSearchCharacter(character);

                if (normalized != '\0')
                {
                    output[offset++] = normalized;
                }
            }
        });
    }

    public static bool MatchesFields(IReadOnlyList<string> tokens, params ReadOnlySpan<string?> fields)
        => tokens.Count == 0 || MatchesSearchText(string.Join('\n', fields), tokens);

    public static bool MatchesSearchText(string searchText, IReadOnlyList<string> searchTokens)
        => MatchesNormalizedSearchText(NormalizeSearchText(searchText), searchTokens);

    public static bool MatchesNormalizedSearchText(string normalizedSearchText, IReadOnlyList<string> searchTokens)
    {
        if (searchTokens.Count == 0)
        {
            return true;
        }

        if (normalizedSearchText.Length == 0)
        {
            return false;
        }

        for (int index = 0; index < searchTokens.Count; ++index)
        {
            string token = searchTokens[index];

            if (!normalizedSearchText.Contains(token, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    public static HashSet<string> CreateSet(params string?[] searchTerms)
        => CreateSet((IEnumerable<string?>)searchTerms);

    public static HashSet<string> CreateSet(IEnumerable<string?> searchTerms)
    {
        HashSet<string> normalizedSearchTerms = new(StringComparer.OrdinalIgnoreCase);
        _ = AddTerms(normalizedSearchTerms, searchTerms);
        return normalizedSearchTerms;
    }

    public static bool AddTerms(HashSet<string> searchTerms, IEnumerable<string?> values)
    {
        if (values.TryGetNonEnumeratedCount(out int count))
        {
            searchTerms.EnsureCapacity(count);
        }

        bool changed = false;

        if (values is HashSet<string?> set)
        {
            foreach (string? value in set)
            {
                changed |= AddTerm(searchTerms, value);
            }

            return changed;
        }

        if (values is IReadOnlyList<string?> list)
        {
            for (int i = 0; i < list.Count; ++i)
            {
                changed |= AddTerm(searchTerms, list[i]);
            }

            return changed;
        }

        foreach (string? value in values)
        {
            changed |= AddTerm(searchTerms, value);
        }

        return changed;
    }

    public static bool AddTerm(HashSet<string> searchTerms, string? value)
    {
        string normalizedValue = TextUtility.TrimOrEmpty(value);
        return normalizedValue.Length > 0 && searchTerms.Add(normalizedValue);
    }

    public static bool AddTerm(HashSet<string> searchTerms, uint value)
        => AddTerm(searchTerms.GetAlternateLookup<ReadOnlySpan<char>>(), value);

    public static bool AddTerm(HashSet<string>.AlternateLookup<ReadOnlySpan<char>> searchTerms, uint value)
    {
        Span<char> digits = stackalloc char[10];
        _ = value.TryFormat(digits, out int written, provider: CultureInfo.InvariantCulture);
        return searchTerms.Add(digits[..written]);
    }

    public static bool AddPathSegments(HashSet<string> searchTerms, string? path)
    {
        ReadOnlySpan<char> pathSpan = path.AsSpan().Trim();

        if (pathSpan.IsEmpty)
        {
            return false;
        }

        bool changed = false;
        HashSet<string>.AlternateLookup<ReadOnlySpan<char>> lookup = searchTerms.GetAlternateLookup<ReadOnlySpan<char>>();
        foreach (Range segment in pathSpan.Split('/'))
        {
            ReadOnlySpan<char> value = pathSpan[segment].Trim();

            if (!value.IsEmpty)
            {
                changed |= lookup.Add(value);
            }
        }

        return changed;
    }

    public static string[] BuildStableTerms(params string?[] searchTerms)
        => BuildStableTerms((IEnumerable<string?>)searchTerms);

    public static string[] BuildStableTerms(
        IEnumerable<string?> seedTerms,
        params IReadOnlyList<string>?[] relatedTerms)
    {
        using var lease = RentSet(out HashSet<string> normalizedSearchTerms);
        _ = AddTerms(normalizedSearchTerms, seedTerms);
        foreach (IReadOnlyList<string>? terms in relatedTerms)
        {
            if (terms is not null)
            {
                _ = AddTerms(normalizedSearchTerms, terms);
            }
        }

        return DistinctStringSet.ToSortedArray(normalizedSearchTerms);
    }

    public static IReadOnlyList<string> MergeTerms(IReadOnlyList<string> primaryTerms, IReadOnlyList<string>? secondaryTerms)
    {
        if (secondaryTerms is null or { Count: 0 })
        {
            return primaryTerms;
        }

        if (primaryTerms.Count == 0 && AreStableTerms(secondaryTerms))
        {
            return secondaryTerms.ToArray();
        }

        using var lease = RentSet(out HashSet<string> terms);
        AddTerms(terms, primaryTerms);
        return AddTerms(terms, secondaryTerms) || !AreStableTerms(primaryTerms)
            ? DistinctStringSet.ToSortedArray(terms)
            : primaryTerms;
    }

    private static bool AreStableTerms(IReadOnlyList<string> terms)
    {
        string? previous = null;
        for (int i = 0; i < terms.Count; ++i)
        {
            string term = terms[i];

            if (string.IsNullOrEmpty(term) || char.IsWhiteSpace(term[0]) || char.IsWhiteSpace(term[^1])
                || StringComparer.OrdinalIgnoreCase.Compare(previous, term) >= 0)
            {
                return false;
            }

            previous = term;
        }

        return true;
    }

    public static string BuildSearchText(IEnumerable<string?> searchTerms)
    {
        StringBuilder builder = new(128);
        HashSet<string> seenTerms = new(StringComparer.OrdinalIgnoreCase);
        foreach (string? searchTerm in searchTerms)
        {
            string normalizedSearchTerm = TextUtility.TrimOrEmpty(searchTerm);
            if (normalizedSearchTerm.Length == 0 || !seenTerms.Add(normalizedSearchTerm))
            {
                continue;
            }

            if (builder.Length > 0)
            {
                builder.Append('\n');
            }

            builder.Append(normalizedSearchTerm);
        }

        return builder.ToString();
    }

    private static char NormalizeSearchCharacter(char character)
    {
        if (char.IsLetterOrDigit(character))
        {
            return char.ToLowerInvariant(character);
        }

        return character == '\n' ? '\n' : '\0';
    }
}
