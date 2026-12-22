using Intoner.Objects.Models;
using Intoner.Scene;

namespace Intoner.Objects.Utils;

internal static class ObjectFolderEdits
{
    public static SceneContentState WithFolders(this SceneContentState state, Guid? owner, IReadOnlyList<ObjectFolderSnapshot> folders)
        => state.WithOwner(owner, state[owner] with { Folders = folders });

    public static IReadOnlyList<ObjectSceneItemSnapshot> GetFolderItems(this SceneContentState state, Guid? owner, string folderPath)
    {
        ObjectSceneContent content = state[owner];
        return content.Objects.Concat<ObjectSceneItemSnapshot>(content.Groups)
            .Where(item => ObjectFolderUtility.IsSameOrDescendant(item.FolderPath, folderPath)).ToArray();
    }

    public static SceneContentState AddFolder(SceneContentState state, Guid? layoutId, string folderPath)
    {
        var sanitizedFolderPath = ObjectFolderUtility.SanitizeFolderPath(folderPath);
        if (string.IsNullOrEmpty(sanitizedFolderPath))
        {
            return state;
        }

        return state.WithOwner(layoutId, state[layoutId].AddFolders([new(sanitizedFolderPath)]));
    }

    public static ObjectSceneContent AddFolders(this ObjectSceneContent current, IReadOnlyList<ObjectFolderSnapshot> folders)
        => folders.Count == 0 ? current
            : current with { Folders = ObjectFolderUtility.OrderFolderEntries(current.Folders.Concat(folders)) };

    public static SceneContentState RemoveFolderSubtree(SceneContentState state, Guid? layoutId, string folderPath)
    {
        string sanitizedFolderPath = ObjectFolderUtility.SanitizeFolderPath(folderPath);
        return sanitizedFolderPath.Length == 0
            ? state
            : TransformFolderPaths(
                state,
                layoutId,
                path => ObjectFolderUtility.IsSameOrDescendant(path, sanitizedFolderPath) ? null : path);
    }

    public static SceneContentState SetFolderColor(SceneContentState state, Guid? layoutId, string folderPath, string colorValue)
    {
        string path = ObjectFolderUtility.SanitizeFolderPath(folderPath);

        if (path.Length == 0)
            return state;

        string? color = ColorUtility.NormalizeHexColor(colorValue);
        IEnumerable<ObjectFolderSnapshot> folders = state[layoutId].Folders;

        if (color is not null)
            folders = folders.Append(new(path));

        return state.WithFolders(layoutId, ObjectFolderUtility.OrderFolderEntries(folders.Select(folder =>
            string.Equals(ObjectFolderUtility.SanitizeFolderPath(folder.Path), path, StringComparison.OrdinalIgnoreCase)
                ? folder with { Color = color }
                : folder)));
    }

    internal static SceneContentState TransformFolderPaths(
        SceneContentState state,
        Guid? layoutId,
        Func<string, string?> transform,
        Func<string, bool>? includeColor = null)
    {
        var current = state[layoutId];
        return state.WithOwner(layoutId, current with
        {
            Folders = TransformFolderSet(current.Folders, transform, includeColor),
            Environments = current.Environments.TransformFolderPaths(transform),
        });
    }

    private static IReadOnlyList<ObjectFolderSnapshot> TransformFolderSet(
        IReadOnlyList<ObjectFolderSnapshot> folders,
        Func<string, string?> transform,
        Func<string, bool>? includeColor)
    {
        List<ObjectFolderSnapshot> transformedFolders = [];
        foreach (ObjectFolderSnapshot folder in folders)
        {
            string sourcePath = ObjectFolderUtility.SanitizeFolderPath(folder.Path);
            string destinationPath = ObjectFolderUtility.SanitizeFolderPath(transform(sourcePath));
            if (destinationPath.Length == 0)
            {
                continue;
            }

            transformedFolders.Add(new ObjectFolderSnapshot(
                destinationPath,
                (includeColor?.Invoke(sourcePath) ?? true) ? folder.Color : null));
        }

        return ObjectFolderUtility.OrderFolderEntries(transformedFolders);
    }
}
