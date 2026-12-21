using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Intoner.Objects.Library;
using Intoner.Objects.UI.Components;

namespace Intoner.Objects.UI;

internal sealed partial class ObjectLibraryBrowser
{
    private void DrawLibraryEntryContextMenu(ObjectLibraryEntry entry)
    {
        IReadOnlyList<Guid> targetIds = _browserSelection.Library.Selection.Contains(entry.Id)
            ? _browserSelection.Library.Selection.Ids
            : [entry.Id];
        bool singleEntry = targetIds.Count == 1;
        var selection = ObjectLibraryQuery.GetSelection(_objectLibrary.Current, targetIds);
        EditorContextMenu.DrawFirstSectionLabel(
            singleEntry ? entry.Name : $"{targetIds.Count} presets selected");

        if (singleEntry && entry.Preset is { } preset)
        {
            _presetMenu.DrawPlaceAndCopy(preset);
        }
        else if (singleEntry && entry.Environment is { } environment)
        {
            if (EditorContextMenu.DrawItem(FontAwesomeIcon.Play, "Place Environment", enabled: _createActions.CanPlaceEnvironment))
                _ = _createActions.TryPlaceEnvironment(environment);

            if (EditorContextMenu.DrawItem(FontAwesomeIcon.Copy, "Copy Environment"))
                _ = _objectClipboard.CopyEnvironments([environment]);
        }

        EditorContextMenu.DrawSeparator();
        DrawLibraryFolderAssignmentMenu(targetIds, selection);

        if (singleEntry && EditorContextMenu.DrawItem(FontAwesomeIcon.Edit, "Rename Preset"))
        {
            _dialogs.RenameEntry(entry);
        }

        EditorContextMenu.DrawSeparator();
        if (EditorContextMenu.DrawItem(
                FontAwesomeIcon.Trash,
                singleEntry ? "Remove from Library" : $"Remove {targetIds.Count} from Library",
                enabled: selection.CanManage,
                color: ThemeColors.DimRed,
                tooltip: !selection.CanManage ? "Dissolve the prefab before removing its members." : null)
         && _objectLibrary.TryRemoveEntries(targetIds))
        {
            _ = _browserSelection.Library.Selection.TryClear();
        }
    }

    private void DrawLibraryGroupContextMenu(LibraryBrowserView.Group group)
    {
        ObjectLibraryGroup libraryGroup = group.Source;
        ObjectLibraryPrefab? prefab = libraryGroup as ObjectLibraryPrefab;
        string groupType = prefab is null ? "Folder" : "Prefab";
        EditorContextMenu.DrawFirstSectionLabel(libraryGroup.Name);
        if (prefab is not null)
        {
            var entries = group.GetEntries();
            bool canPlace = _createActions.CanPlaceLibraryPrefab(prefab, entries);

            if (group.Counts.Objects == 0)
            {
                if (EditorContextMenu.DrawItem(FontAwesomeIcon.Play, "Place Prefab", enabled: canPlace))
                    _ = _createActions.TryPlaceLibraryPrefab(prefab, entries, false, PrefabPlacementContainer.Folder);
            }
            else
            {
                using var menu = EditorContextMenu.BeginSubMenu($"objectLibraryPlacePrefab:{libraryGroup.Id}",
                    FontAwesomeIcon.Play, "Place Prefab", enabled: canPlace);

                if (menu)
                {
                    DrawPrefabPlacementMenu(prefab, group, atPlayer: true);
                    DrawPrefabPlacementMenu(prefab, group, atPlayer: false);
                }
            }
        }
        else
        {
            _ = EditorContextMenu.DrawItem(
                FontAwesomeIcon.Play,
                "Place Prefab",
                enabled: false,
                tooltip: "Save a folder from Placed + Edit to create a prefab.");
        }

        if (EditorContextMenu.DrawItem(FontAwesomeIcon.Copy, $"Copy {groupType}"))
        {
            _ = _objectClipboard.CopyLibraryGroup(libraryGroup);
        }

        EditorContextMenu.DrawSeparator();

        DrawLibraryGroupFolderMenu(libraryGroup);
        if (prefab is null
         && EditorContextMenu.DrawItem(FontAwesomeIcon.FolderPlus, "New Folder Here..."))
        {
            _dialogs.CreateFolder(parentFolderId: libraryGroup.Id);
        }

        EditorContextMenu.DrawSeparator();

        if (EditorContextMenu.DrawItem(
                FontAwesomeIcon.Check,
                "Select All Children",
                enabled: group.Counts.Total > 0))
        {
            _ = _browserSelection.Library.Selection.TryReplace(group.GetEntries().Select(static entry => entry.Id));
        }

        if (EditorContextMenu.DrawItem(FontAwesomeIcon.Edit, $"Rename {groupType}"))
        {
            _dialogs.RenameGroup(libraryGroup);
        }

        EditorContextMenu.DrawSeparator();
        if (EditorContextMenu.DrawItem(
                FontAwesomeIcon.Unlink,
                $"Dissolve {groupType}",
                color: ThemeColors.DimRed))
        {
            bool dissolved = prefab is null
                ? _objectLibrary.TryDissolveFolder(libraryGroup.Id)
                : _objectLibrary.TryDissolvePrefab(libraryGroup.Id);
            if (dissolved)
            {
                _browserSelection.Library.SetExpanded(libraryGroup.Id, false);
            }
        }

        EditorContextMenu.DrawSectionLabel($"{groupType} Color");
        if (FolderColorPicker.Draw($"objectLibraryGroupColor:{libraryGroup.Id}", libraryGroup.Color) is { } color
         && _objectLibrary.TrySetGroupColor(libraryGroup.Id, color))
        {
            ImGui.CloseCurrentPopup();
        }
    }

    private void DrawPrefabPlacementMenu(ObjectLibraryPrefab prefab, LibraryBrowserView.Group group, bool atPlayer)
    {
        FontAwesomeIcon icon = atPlayer ? FontAwesomeIcon.User : FontAwesomeIcon.Globe;
        string label = atPlayer ? "Place at Your Position" : "Place at World Position";

        using EditorContextMenu.SubMenuScope menu = EditorContextMenu.BeginSubMenu($"objectLibraryPlacePrefab:{prefab.Id}:{atPlayer}", icon, label);

        if (!menu)
        {
            return;
        }

        bool canGroup = group.Counts.Environments == 0;

        if (EditorContextMenu.DrawItem(FontAwesomeIcon.ObjectGroup, "As Group", enabled: canGroup,
                tooltip: canGroup ? null : "Groups can't contain Environments."))
        {
            _ = _createActions.TryPlaceLibraryPrefab(prefab, group.GetEntries(), atPlayer, PrefabPlacementContainer.Group);
        }

        if (EditorContextMenu.DrawItem(FontAwesomeIcon.Folder, "As Folder"))
        {
            _ = _createActions.TryPlaceLibraryPrefab(prefab, group.GetEntries(), atPlayer, PrefabPlacementContainer.Folder);
        }
    }

    private void DrawLibraryGroupFolderMenu(ObjectLibraryGroup group)
    {
        using EditorContextMenu.SubMenuScope folderMenu = EditorContextMenu.BeginSubMenu(
            $"objectLibraryMoveGroup:{group.Id}",
            FontAwesomeIcon.FolderOpen,
            "Move to Folder");
        if (!folderMenu)
        {
            return;
        }

        ObjectLibrarySnapshot library = _objectLibrary.Current;
        ObjectLibraryHierarchy hierarchy = ObjectLibraryHierarchy.Create(library);
        IEnumerable<ObjectLibraryFolder> folders = library.Folders
            .Where(folder => folder.Id != group.Id
                && (group is not ObjectLibraryFolder || !hierarchy.IsDescendantOf(folder.Id, group.Id)));
        FolderSelectionMenu.DrawLibraryFolders(folders, folderId => _ = _objectLibrary.TryMoveGroup(group.Id, folderId),
            folderId => group.ParentFolderId == folderId);
    }

    private void DrawLibraryFolderAssignmentMenu(IReadOnlyList<Guid> entryIds, ObjectLibraryQuery.EntrySelection selection)
    {
        using EditorContextMenu.SubMenuScope folderMenu = EditorContextMenu.BeginSubMenu(
            "objectLibraryAssignFolder",
            FontAwesomeIcon.FolderOpen,
            "Assign Folder",
            enabled: selection.CanManage,
            tooltip: selection.CanManage ? null : "Dissolve the prefab before moving its members.");
        if (!folderMenu)
        {
            return;
        }

        ObjectLibrarySnapshot library = _objectLibrary.Current;
        FolderSelectionMenu.DrawLibraryFolders(library.Folders, folderId => _ = _objectLibrary.TryMoveEntries(entryIds, folderId), selection.IsInFolder);

        EditorContextMenu.DrawSeparator();
        if (EditorContextMenu.DrawItem(FontAwesomeIcon.FolderPlus, "New Folder..."))
        {
            Guid[] pendingIds = entryIds.ToArray();
            _dialogs.CreateFolder(folderName =>
                _objectLibrary.TryMoveEntriesToNewFolder(pendingIds, folderName, null, out _));
        }
    }
}
