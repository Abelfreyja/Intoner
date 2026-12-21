using Intoner.Objects.Models;
using Intoner.Scene;
using System.Numerics;

namespace Intoner.Objects.Utils;

internal static class ObjectFolderUtility
{
    public static string GetItemFolderPath(SceneItemSnapshot item)
        => item is ObjectSceneItemSnapshot snapshot ? snapshot.FolderPath
            : throw new ArgumentException("item does not support folders", nameof(item));

    public static Guid? GetItemLayoutId(SceneItemSnapshot item)
        => item is ObjectSceneItemSnapshot snapshot ? snapshot.LayoutId
            : throw new ArgumentException("item does not support layout ownership", nameof(item));

    public static string SanitizeFolderPath(string? folderPath)
    {
        if (string.IsNullOrEmpty(folderPath))
            return string.Empty;

        string path = folderPath.Replace('\\', '/');
        foreach (Range range in path.AsSpan().Split('/'))
        {
            ReadOnlySpan<char> segment = path.AsSpan(range);

            if (segment.IsEmpty || segment.Trim().Length != segment.Length)
                return string.Join('/', path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }

        return path;
    }

    public static string GetFolderName(string? folderPath)
    {
        string path = SanitizeFolderPath(folderPath);
        int separatorIndex = path.LastIndexOf('/');
        return separatorIndex < 0 ? path : path[(separatorIndex + 1)..];
    }

    public static string GetParentFolderPath(string? folderPath)
    {
        string path = SanitizeFolderPath(folderPath);
        int separatorIndex = path.LastIndexOf('/');
        return separatorIndex < 0 ? string.Empty : path[..separatorIndex];
    }

    public static string CombineFolderPath(string? parentPath, string? folderName)
        => SanitizeFolderPath($"{SanitizeFolderPath(parentPath)}/{folderName?.Trim()}");

    public static bool IsDescendantOf(string? candidatePath, string? ancestorPath)
    {
        string candidate = SanitizeFolderPath(candidatePath);
        string ancestor = SanitizeFolderPath(ancestorPath);
        return candidate.Length > ancestor.Length && IsSameOrDescendantPath(candidate, ancestor);
    }

    public static IEnumerable<SceneEnvironment> EnvironmentsInFolder(IEnumerable<SceneEnvironment> entries, string folderPath)
        => entries.Where(entry => IsSameOrDescendant(entry.FolderPath, folderPath));

    public static bool IsSameOrDescendant(string? candidatePath, string? ancestorPath)
    {
        string candidate = SanitizeFolderPath(candidatePath);
        string ancestor = SanitizeFolderPath(ancestorPath);
        return IsSameOrDescendantPath(candidate, ancestor);
    }

    private static bool IsSameOrDescendantPath(string candidate, string ancestor)
        => ancestor.Length > 0
        && candidate.StartsWith(ancestor, StringComparison.OrdinalIgnoreCase)
        && (candidate.Length == ancestor.Length || candidate[ancestor.Length] == '/');

    public static string RebaseFolderPath(string? folderPath, string? sourcePath, string? destinationPath)
    {
        string path = SanitizeFolderPath(folderPath);
        string source = SanitizeFolderPath(sourcePath);
        string destination = SanitizeFolderPath(destinationPath);
        if (!IsSameOrDescendantPath(path, source))
        {
            return path;
        }

        if (path.Length == source.Length)
        {
            return destination;
        }

        string relative = path[(source.Length + 1)..];
        return destination.Length == 0 ? relative : $"{destination}/{relative}";
    }

    public static IReadOnlyDictionary<string, string> CreateDissolveFolderPathMap(
        string folderPath,
        IEnumerable<string> sceneFolders)
    {
        string source = SanitizeFolderPath(folderPath);
        Dictionary<string, string> pathMap = new(StringComparer.OrdinalIgnoreCase);
        if (source.Length == 0)
        {
            return pathMap;
        }

        IReadOnlyList<string> folders = ExpandFolders(sceneFolders.Append(source));
        string parent = GetParentFolderPath(source);
        pathMap.Add(source, parent);
        HashSet<string> occupied = folders
            .Where(path => !IsSameOrDescendant(path, source))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string child in folders.Where(path => string.Equals(
                     GetParentFolderPath(path),
                     source,
                     StringComparison.OrdinalIgnoreCase)))
        {
            string destination = ResolveAvailableFolderPath(
                CombineFolderPath(parent, GetFolderName(child)),
                occupied);
            foreach (string descendant in folders.Where(path => IsSameOrDescendant(path, child)))
            {
                string mappedPath = RebaseFolderPath(descendant, child, destination);
                pathMap.Add(descendant, mappedPath);
                _ = occupied.Add(mappedPath);
            }
        }

        return pathMap;
    }

    public static string ApplyFolderPathMap(
        string? folderPath,
        IReadOnlyDictionary<string, string> pathMap)
    {
        string path = SanitizeFolderPath(folderPath);
        return pathMap.TryGetValue(path, out string? mappedPath) ? mappedPath : path;
    }

    public static IReadOnlyList<string> OrderFolders(IEnumerable<string> folderPaths)
        => CreateFolderSet(folderPaths).Order(StringComparer.OrdinalIgnoreCase).ToList();

    public static IReadOnlyList<string> ExpandFolders(IEnumerable<string> folderPaths)
        => CreateFolderSet(folderPaths, includeParents: true).Order(StringComparer.OrdinalIgnoreCase).ToList();

    public static HashSet<string> CreateFolderSet(IEnumerable<string> paths, bool includeParents = false)
    {
        HashSet<string> folders = new(StringComparer.OrdinalIgnoreCase);
        foreach (string path in paths)
            AddFolderPath(folders, path, includeParents);

        return folders;
    }

    private static string AddFolderPath(HashSet<string> folders, string value, bool includeParents)
    {
        string path = SanitizeFolderPath(value);

        if (path.Length == 0 || !folders.Add(path) || !includeParents)
            return path;

        for (int end = path.LastIndexOf('/'); end > 0; end = path.LastIndexOf('/', end - 1))
        {
            if (!folders.Add(path[..end]))
                break;
        }

        return path;
    }

    public static IReadOnlyList<ObjectFolderSnapshot> OrderFolderEntries(IEnumerable<ObjectFolderSnapshot> folders)
        => CollectFolders(folders, includeParents: false);

    public static IReadOnlyList<ObjectFolderSnapshot> ExpandFolderEntries(
        IEnumerable<ObjectFolderSnapshot> folders,
        IEnumerable<ObjectSnapshot> objects,
        IEnumerable<SceneGroupSnapshot>? groups = null,
        IEnumerable<SceneEnvironment>? environments = null)
        => CollectFolders(folders, includeParents: true, GetFolderPaths(objects.Concat<ObjectSceneItemSnapshot>(groups ?? []), environments));

    public static IReadOnlyList<ObjectFolderSnapshot> ExpandFolderEntries(IEnumerable<ObjectFolderSnapshot> folders)
        => CollectFolders(folders, includeParents: true);

    public static IEnumerable<string> GetFolderPaths(IEnumerable<ObjectSceneItemSnapshot> items, IEnumerable<SceneEnvironment>? environments)
    {
        foreach (var item in items)
            yield return item.FolderPath;

        if (environments is not null)
            foreach (var environment in environments)
                yield return environment.FolderPath;
    }

    private static IReadOnlyList<ObjectFolderSnapshot> CollectFolders(IEnumerable<ObjectFolderSnapshot> folders,
        bool includeParents, IEnumerable<string>? itemPaths = null)
    {
        HashSet<string> paths = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> colors = new(StringComparer.OrdinalIgnoreCase);
        foreach (ObjectFolderSnapshot folder in folders)
        {
            string path = AddFolderPath(paths, folder.Path, includeParents);

            if (path.Length > 0 && SanitizeFolderColorValue(folder.Color) is { Length: > 0 } color)
                colors.TryAdd(path, color);
        }

        if (itemPaths is not null)
        {
            foreach (string path in itemPaths)
                AddFolderPath(paths, path, includeParents);
        }

        return ToFolderEntries(paths, colors);
    }

    private static List<ObjectFolderSnapshot> ToFolderEntries(HashSet<string> paths, Dictionary<string, string> colors)
        => paths.Order(StringComparer.OrdinalIgnoreCase)
            .Select(path => new ObjectFolderSnapshot(path, colors.GetValueOrDefault(path))).ToList();

    public static bool FolderEntriesMatch(IReadOnlyList<ObjectFolderSnapshot> left, IReadOnlyList<ObjectFolderSnapshot> right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left.Count != right.Count)
        {
            return false;
        }

        for (int index = 0; index < left.Count; ++index)
        {
            if (!string.Equals(left[index].Path, right[index].Path, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(left[index].Color, right[index].Color, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    public static IReadOnlyList<ObjectFolderSnapshot> FromFolderColorMap(
        IEnumerable<string> paths,
        IReadOnlyDictionary<string, string> colors)
    {
        Dictionary<string, string> normalizedColors = new(StringComparer.OrdinalIgnoreCase);
        foreach ((string key, string value) in colors)
        {
            string path = SanitizeFolderPath(key);
            string color = SanitizeFolderColorValue(value);
            if (path.Length > 0 && color.Length > 0)
            {
                normalizedColors[path] = color;
            }
        }

        return ToFolderEntries(CreateFolderSet(paths), normalizedColors);
    }

    public static IReadOnlyDictionary<string, string> ToFolderColorMap(IEnumerable<ObjectFolderSnapshot> folders)
    {
        Dictionary<string, string> colors = new(StringComparer.OrdinalIgnoreCase);
        foreach (ObjectFolderSnapshot folder in folders.Where(static folder => !string.IsNullOrEmpty(folder.Color)))
        {
            colors[folder.Path] = folder.Color!;
        }

        return colors;
    }

    public static string ResolveAvailableFolderPath(string preferredPath, IEnumerable<string> existingPaths)
        => ResolveAvailableFolderPath(
            preferredPath,
            CreateFolderSet(existingPaths));

    private static string ResolveAvailableFolderPath(string preferredPath, IReadOnlySet<string> existingPaths)
    {
        string preferred = SanitizeFolderPath(preferredPath);
        return TextUtility.ResolveAvailableName(preferred, existingPaths);
    }

    public static string SanitizeFolderColorValue(string? colorValue)
    {
        if (!TryParseFolderColorValue(colorValue, out var parsedColor))
        {
            return string.Empty;
        }

        return FormatFolderColorValue(parsedColor);
    }

    public static string GetFolderColorValue(IEnumerable<ObjectFolderSnapshot> folders, string folderPath)
    {
        string path = SanitizeFolderPath(folderPath);
        if (path.Length == 0)
            return string.Empty;

        foreach (var folder in folders)
        {
            if (string.Equals(SanitizeFolderPath(folder.Path), path, StringComparison.OrdinalIgnoreCase)
                && SanitizeFolderColorValue(folder.Color) is { Length: > 0 } color)
                return color;
        }

        return string.Empty;
    }

    public static bool TryParseFolderColorValue(string? colorValue, out Vector4 color)
    {
        if (string.IsNullOrWhiteSpace(colorValue))
        {
            color = default;
            return false;
        }

        if (ColorUtility.TryParseHexColor(colorValue.Trim(), out color))
        {
            return true;
        }

        color = default;
        return false;
    }

    public static string FormatFolderColorValue(Vector4 color)
    {
        var byteColor = ColorUtility.ToByteColor(color);
        return byteColor.A >= 255
            ? $"#{byteColor.R:X2}{byteColor.G:X2}{byteColor.B:X2}"
            : $"#{byteColor.R:X2}{byteColor.G:X2}{byteColor.B:X2}{byteColor.A:X2}";
    }
}
