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
            ? _browserSelection.Library.Selection.SelectedItemIds
            : [entry.Id];
        bool singleEntry = targetIds.Count == 1;
        bool containsPrefabMember = ObjectLibraryQuery.ContainsPrefabEntries(
            _objectLibrary.Current,
            targetIds.ToHashSet());
        EditorContextMenu.DrawFirstSectionLabel(
            singleEntry ? entry.Name : $"{targetIds.Count} presets selected");

        if (singleEntry)
        {
            _presetMenu.DrawPlaceAndCopy(entry.Preset);
        }

        EditorContextMenu.DrawSeparator();
        DrawLibraryFolderAssignmentMenu(targetIds, !containsPrefabMember);

        if (singleEntry && EditorContextMenu.DrawItem(FontAwesomeIcon.Edit, "Rename Preset"))
        {
            _dialogs.RenameEntry(entry);
        }

        EditorContextMenu.DrawSeparator();
        if (EditorContextMenu.DrawItem(
                FontAwesomeIcon.Trash,
                singleEntry ? "Remove from Library" : $"Remove {targetIds.Count} from Library",
                enabled: !containsPrefabMember,
                color: ThemeColors.DimRed,
                tooltip: containsPrefabMember ? "Dissolve the prefab before removing its members." : null)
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
            bool canPlacePrefab = _createActions.CanPlaceLibraryPrefab(group.AllEntries);
            using EditorContextMenu.SubMenuScope placeMenu = EditorContextMenu.BeginSubMenu(
                $"objectLibraryPlacePrefab:{libraryGroup.Id}",
                FontAwesomeIcon.Play,
                "Place Prefab",
                enabled: canPlacePrefab);
            if (placeMenu)
            {
                DrawPrefabPlacementMenu(prefab, group.AllEntries, atPlayer: true);
                DrawPrefabPlacementMenu(prefab, group.AllEntries, atPlayer: false);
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
                enabled: group.AllEntries.Count > 0))
        {
            _ = _browserSelection.Library.Selection.TryReplaceSelection(group.AllEntries.Select(static entry => entry.Id));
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
         && (prefab is null
             ? _objectLibrary.TrySetFolderColor(libraryGroup.Id, color)
             : _objectLibrary.TrySetPrefabColor(libraryGroup.Id, color)))
        {
            ImGui.CloseCurrentPopup();
        }
    }

    private void DrawPrefabPlacementMenu(ObjectLibraryPrefab prefab, IReadOnlyList<ObjectLibraryEntry> entries, bool atPlayer)
    {
        using EditorContextMenu.SubMenuScope menu = EditorContextMenu.BeginSubMenu(
            $"objectLibraryPlacePrefab:{prefab.Id}:{atPlayer}",
            atPlayer ? FontAwesomeIcon.User : FontAwesomeIcon.Globe,
            atPlayer ? "Place at Your Position" : "Place at World Position");

        if (!menu)
        {
            return;
        }

        if (EditorContextMenu.DrawItem(FontAwesomeIcon.ObjectGroup, "As Group"))
        {
            _ = _createActions.TryPlaceLibraryPrefab(prefab, entries, atPlayer, PrefabPlacementContainer.Group);
        }

        if (EditorContextMenu.DrawItem(FontAwesomeIcon.Folder, "As Folder"))
        {
            _ = _createActions.TryPlaceLibraryPrefab(prefab, entries, atPlayer, PrefabPlacementContainer.Folder);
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

    private void DrawLibraryFolderAssignmentMenu(IReadOnlyList<Guid> entryIds, bool enabled)
    {
        using EditorContextMenu.SubMenuScope folderMenu = EditorContextMenu.BeginSubMenu(
            "objectLibraryAssignFolder",
            FontAwesomeIcon.FolderOpen,
            "Assign Folder",
            enabled: enabled,
            tooltip: enabled ? null : "Dissolve the prefab before moving its members.");
        if (!folderMenu)
        {
            return;
        }

        ObjectLibrarySnapshot library = _objectLibrary.Current;
        bool hasCommonFolder = ObjectLibraryQuery.TryResolveCommonFolder(library, entryIds, out Guid? commonFolderId);
        FolderSelectionMenu.DrawLibraryFolders(library.Folders, folderId => _ = _objectLibrary.TryMoveEntries(entryIds, folderId),
            folderId => hasCommonFolder && commonFolderId == folderId);

        EditorContextMenu.DrawSeparator();
        if (EditorContextMenu.DrawItem(FontAwesomeIcon.FolderPlus, "New Folder..."))
        {
            Guid[] pendingIds = entryIds.ToArray();
            _dialogs.CreateFolder(folderName =>
                _objectLibrary.TryMoveEntriesToNewFolder(pendingIds, folderName, null, out _));
        }
    }
}
