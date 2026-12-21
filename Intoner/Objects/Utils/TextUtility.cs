namespace Intoner.Objects.Utils;

internal static class TextUtility
{
    public static string TrimOrEmpty(string? value)
        => string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();

    public static string TrimOrFallback(string? value, string fallbackValue)
    {
        string normalizedValue = TrimOrEmpty(value);
        return normalizedValue.Length > 0
            ? normalizedValue
            : fallbackValue;
    }

    public static string ResolveAvailableName(string preferred, IReadOnlySet<string> unavailableNames, int maximumLength = int.MaxValue)
    {
        int nextSuffix = 2;
        return ResolveAvailableName(preferred, unavailableNames, ref nextSuffix, maximumLength);
    }

    /// <summary> reserves unique names for a batch without rescanning earlier suffixes </summary>
    internal sealed class NameReservations(HashSet<string> names)
    {
        private Dictionary<string, int>? _nextSuffix;

        public NameReservations() : this(new HashSet<string>(StringComparer.OrdinalIgnoreCase)) { }

        public void Register(string name) => names.Add(name);

        public string Reserve(string preferred, int maximumLength = int.MaxValue)
        {
            int suffix = _nextSuffix?.GetValueOrDefault(preferred, 2) ?? 2;
            string name = ResolveAvailableName(preferred, names, ref suffix, maximumLength);

            if (suffix > 2)
                (_nextSuffix ??= new(names.Comparer))[preferred] = suffix;

            names.Add(name);
            return name;
        }
    }

    private static string ResolveAvailableName(string preferred, IReadOnlySet<string> unavailableNames, ref int nextSuffix, int maximumLength)
    {
        if (preferred.Length == 0 || !unavailableNames.Contains(preferred))
        {
            return preferred;
        }

        for (int number = nextSuffix; number < int.MaxValue; ++number)
        {
            string suffix = $" ({number})";
            int baseLength = Math.Min(preferred.Length, maximumLength - suffix.Length);
            string candidate = preferred[..baseLength].TrimEnd() + suffix;

            if (!unavailableNames.Contains(candidate))
            {
                nextSuffix = number + 1;
                return candidate;
            }
        }

        return string.Empty;
    }
}
