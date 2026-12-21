using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Intoner.Objects.Library;
using Intoner.Objects.Utils;

namespace Intoner.Objects.UI.Components;

internal static class FolderSelectionMenu
{
    public const string RootLabel = "No Folder";

    public static void DrawPaths(
        IReadOnlyList<string> paths,
        string? selectedPath,
        Action<string> select,
        string rootLabel = RootLabel,
        FontAwesomeIcon rootIcon = FontAwesomeIcon.TimesCircle)
    {
        if (DrawRoot(selectedPath is not null && string.IsNullOrWhiteSpace(selectedPath), rootLabel, rootIcon))
        {
            select(string.Empty);
            return;
        }

        if (HierarchyIndex<string, string>.TryCreate(paths, static path => path, ObjectFolderUtility.GetParentFolderPath,
                string.Empty, StringComparer.OrdinalIgnoreCase, out var hierarchy, out _))
        {
            DrawFolders(hierarchy, ObjectFolderUtility.GetFolderName,
                path => string.Equals(selectedPath, path, StringComparison.OrdinalIgnoreCase), select);
        }
    }

    public static void DrawLibraryFolders(IEnumerable<ObjectLibraryFolder> folders, Action<Guid?> select, Func<Guid?, bool>? isSelected = null)
    {
        if (DrawRoot(isSelected?.Invoke(null) == true, RootLabel, FontAwesomeIcon.TimesCircle))
        {
            select(null);
            return;
        }

        var ordered = folders.OrderBy(static folder => folder.Name, StringComparer.OrdinalIgnoreCase);
        if (ObjectLibraryHierarchy.TryIndex(ordered, out var hierarchy, out _))
        {
            DrawFolders(hierarchy, static folder => folder.Name, id => isSelected?.Invoke(id) == true, id => select(id));
        }
    }

    private static bool DrawRoot(bool selected, string label, FontAwesomeIcon icon)
    {
        using var id = ImRaii.PushId("folderRoot");
        return EditorContextMenu.DrawItem(icon, label, selected);
    }

    private static void DrawFolders<TId, TFolder>(HierarchyIndex<TId, TFolder> hierarchy, Func<TFolder, string> label,
        Func<TId, bool> isSelected, Action<TId> select) where TId : notnull
    {
        if (hierarchy.Roots.Count == 0)
        {
            EditorContextMenu.DrawHint("No folders available");
            return;
        }

        EditorContextMenu.DrawSeparator();
        foreach (TFolder folder in hierarchy.Roots)
            DrawFolder(folder);

        void DrawFolder(TFolder folder)
        {
            TId id = hierarchy.GetId(folder);
            var children = hierarchy.GetChildren(id);
            if (children.Count == 0)
            {
                if (EditorContextMenu.DrawItem(FontAwesomeIcon.Folder, label(folder), isSelected(id), id: id.ToString()))
                    select(id);

                return;
            }

            using var menu = EditorContextMenu.BeginSubMenu($"folderSelection:{id}", FontAwesomeIcon.Folder, label(folder));
            if (!menu)
                return;

            if (EditorContextMenu.DrawItem(FontAwesomeIcon.FolderOpen, "This Folder", isSelected(id), id: $"{id}:self"))
                select(id);

            EditorContextMenu.DrawSeparator();
            foreach (TFolder child in children)
                DrawFolder(child);
        }
    }
}
