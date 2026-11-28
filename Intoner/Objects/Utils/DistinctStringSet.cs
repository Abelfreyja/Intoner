namespace Intoner.Objects.Utils;

/// <summary> keeps the first spelling and allocates a set only for multiple distinct values </summary>
internal struct DistinctStringSet
{
    private string? _first;
    private HashSet<string>? _multiple;

    public bool Add(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || StringComparer.OrdinalIgnoreCase.Equals(_first, value))
        {
            return false;
        }

        if (_first is null)
        {
            _first = value;
            return true;
        }

        return (_multiple ??= new(StringComparer.OrdinalIgnoreCase) { _first }).Add(value);
    }

    public readonly string[] ToSortedArray()
    {
        if (_multiple is not null)
        {
            return ToSortedArray(_multiple);
        }

        return _first is null ? [] : [_first];
    }

    public static Dictionary<string, string[]> ToSortedLookup(Dictionary<string, DistinctStringSet> sets)
    {
        Dictionary<string, string[]> lookup = new(sets.Count, sets.Comparer);
        string[] previous = [];
        foreach ((string key, DistinctStringSet set) in sets)
        {
            if (set._multiple is not null || previous.Length != 1 || !string.Equals(previous[0], set._first, StringComparison.Ordinal))
            {
                previous = set.ToSortedArray();
            }

            lookup.Add(key, previous);
        }

        return lookup;
    }

    public static string[] ToSortedArray(HashSet<string> values, ReadOnlySpan<string> distinctAdditionalValues = default)
    {
        int count = values.Count;
        foreach (string value in distinctAdditionalValues)
        {
            count += values.Contains(value) ? 0 : 1;
        }

        string[] sorted = count == 0 ? [] : new string[count];
        values.CopyTo(sorted);
        int index = values.Count;
        foreach (string value in distinctAdditionalValues)
        {
            if (!values.Contains(value))
            {
                sorted[index++] = value;
            }
        }

        Array.Sort(sorted, static (left, right) => StringComparer.OrdinalIgnoreCase.Compare(left, right));
        return sorted;
    }
}
