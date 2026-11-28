using Intoner.Objects.Assets;
using Intoner.Objects.Utils;

namespace Intoner.Objects.Catalog;

/// <summary> selects catalog search fields from asset discovery metadata </summary>
internal static class ObjectCatalogSearchFields
{
    public static void AddFileName(HashSet<string> fields, string path)
    {
        ReadOnlySpan<char> name = Path.GetFileName(path.AsSpan());
        if (!name.IsEmpty)
        {
            fields.GetAlternateLookup<ReadOnlySpan<char>>().Add(name);
        }
    }

    private static void AddHousingArea(HashSet<string> fields, string path)
    {
        if (path.StartsWith(GameAssetPathRules.IndoorHousingPrefix, StringComparison.OrdinalIgnoreCase))
        {
            fields.Add("indoor");
        }
        else if (path.StartsWith(GameAssetPathRules.OutdoorHousingPrefix, StringComparison.OrdinalIgnoreCase))
        {
            fields.Add("outdoor");
        }
    }

    private static void AddRelatedPath(HashSet<string> fields, string path, ObjectCatalogKind kind)
    {
        GameAssetFileKind file = GameAssetPathRules.ClassifyNormalizedFilePath(path);
        if (file is GameAssetFileKind.Mdl or GameAssetFileKind.Sgb or GameAssetFileKind.Avfx or GameAssetFileKind.Tmb
            || ObjectAssetPathRules.IsCatalogLayoutPath(path)
            || (kind == ObjectCatalogKind.Vfx && path.EndsWith(".envb", StringComparison.OrdinalIgnoreCase)))
        {
            AddFileName(fields, path);
        }

        if (file == GameAssetFileKind.Sgb && kind != ObjectCatalogKind.Furniture)
        {
            AddHousingArea(fields, path);
        }
        else if (file == GameAssetFileKind.Tmb && path.StartsWith(GameDataAssetPathUtility.ActionTimelinePrefix, StringComparison.OrdinalIgnoreCase))
        {
            ReadOnlySpan<char> folder = Path.GetDirectoryName(path.AsSpan(GameDataAssetPathUtility.ActionTimelinePrefix.Length));
            if (!folder.IsEmpty)
            {
                fields.GetAlternateLookup<ReadOnlySpan<char>>().Add(folder);
            }
        }
    }

    public static void AddContext(HashSet<string> fields, ObjectCatalogEntry entry)
    {
        string path = entry.PlacementPath;
        bool isBgObject = entry.Kind == ObjectCatalogKind.BgObject;
        if (isBgObject)
        {
            AddLabel(entry.Source);
            AddHousingArea(fields, path);
        }

        for (int i = 0; i < entry.AdditionalSearchTerms.Count; ++i)
        {
            string term = entry.AdditionalSearchTerms[i];
            if (term.Length == 0 || term.Equals(path, StringComparison.OrdinalIgnoreCase) || term.Equals(entry.Source, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (ObjectCatalogSearchQuery.IsPath(term))
            {
                AddRelatedPath(fields, term, entry.Kind);
            }
            else if (!SearchTermUtility.IsAsciiNumber(term) && !ContainsDirectory(path, term))
            {
                AddLabel(term);
            }
        }

        void AddLabel(string term)
            => SearchTermUtility.AddTerm(fields, isBgObject ? ObjectAssetCaptureSources.GetBgObjectSearchTerm(term) : term);
    }

    internal static bool ContainsDirectory(string path, string segment)
    {
        ReadOnlySpan<char> directory = Path.GetDirectoryName(path.AsSpan());
        int offset = 0;
        while (offset < directory.Length)
        {
            int found = directory[offset..].IndexOf(segment, StringComparison.OrdinalIgnoreCase);
            if (found < 0)
            {
                break;
            }

            int start = offset + found;
            int end = start + segment.Length;
            if ((start == 0 || directory[start - 1] == '/') && (end == directory.Length || directory[end] == '/'))
            {
                return true;
            }

            offset = start + 1;
        }

        return false;
    }
}
