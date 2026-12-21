namespace Intoner.Objects.Utils;

internal static class ObjectCollectionKeyUtility
{
    public static string NormalizeCollectionId(string? collectionId)
        => TextUtility.TrimOrEmpty(collectionId).ToLowerInvariant();

    public static bool Matches(string? left, string? right)
        => left.AsSpan().Trim().Equals(right.AsSpan().Trim(), StringComparison.OrdinalIgnoreCase);

    public static string NormalizeModDirectory(string? modDirectory)
        => TextUtility.TrimOrEmpty(modDirectory).ToLowerInvariant();
}

