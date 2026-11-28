using Dalamud.Interface;
using Intoner.Objects.Library;
using Intoner.Objects.Models;
using Intoner.Objects.UI.Components;
using Intoner.Objects.UI.Services;
using Intoner.Objects.Utils;
using Intoner.Scene;

namespace Intoner.Objects.UI;

internal sealed class LibraryDialogs(IObjectLibrary libraryService, EditorInteraction interaction, SceneEditorCommands sceneCommands)
{
    internal void OpenSaveLibraryPrefabDialog(Guid? layoutId, string folderPath, string displayLabel, int objectCount)
        => OpenSaveLibraryPrefabDialog("Save Folder to Library", displayLabel, objectCount,
            (name, scope) => sceneCommands.TrySavePlacedFolderToLibrary(layoutId, folderPath, name, scope));

    internal void OpenSaveGroupAsPrefabDialog(SceneGroupSnapshot group, int objectCount)
        => OpenSaveLibraryPrefabDialog("Save Group to Library", group.Name, objectCount,
            (name, scope) => sceneCommands.TrySavePlacedGroupToLibrary(group.Id, name, scope));

    private void OpenSaveLibraryPrefabDialog(string title, string displayLabel, int objectCount, Func<string, SceneCreationContext, bool> save)
    {
        if (!sceneCommands.TryGetPrefabSaveContext(objectCount, out SceneCreationContext context))
        {
            return;
        }

        string objectCountLabel = objectCount == 1 ? "1 object" : $"{objectCount} objects";
        interaction.OpenDialog(EditorDialog.Request.TextInput(
            "object-library-prefab-save",
            title,
            "Save Prefab",
            input => save(input, context)) with
        {
            Icon = FontAwesomeIcon.LayerGroup,
            Accent = ThemeColors.AccentPrimary,
            InitialValue = displayLabel,
            Placeholder = "prefab name",
            Detail = $"Save {objectCountLabel} as one reusable prefab.",
            Validate = input => ValidateGroupName(input, null, "Prefab"),
            FailureMessage = "The prefab could not be saved to the Library.",
        });
    }

    public void CreateFolder(
        Func<string, bool>? create = null,
        Guid? parentFolderId = null)
    {
        interaction.OpenDialog(EditorDialog.Request.TextInput(
            "object-library-folder-create",
            "Create Library Folder",
            "Create Folder",
            input => create?.Invoke(input) ?? libraryService.TryCreateFolder(input, parentFolderId, out _)) with
        {
            Icon = FontAwesomeIcon.FolderPlus,
            Accent = ThemeColors.AccentPrimary,
            Placeholder = "folder name",
            Validate = input => ValidateGroupName(input, null, "Folder", parentFolderId),
            FailureMessage = "The Library folder could not be created.",
        });
    }

    public void RenameGroup(ObjectLibraryGroup group)
    {
        bool isPrefab = group is ObjectLibraryPrefab;
        string groupType = isPrefab ? "Prefab" : "Folder";
        interaction.OpenDialog(EditorDialog.Request.TextInput(
            "object-library-group-rename",
            $"Rename Library {groupType}",
            $"Rename {groupType}",
            input => isPrefab
                ? libraryService.TryRenamePrefab(group.Id, input)
                : libraryService.TryRenameFolder(group.Id, input)) with
        {
            Icon = FontAwesomeIcon.Edit,
            Accent = ThemeColors.AccentPrimary,
            InitialValue = group.Name,
            Placeholder = $"{groupType.ToLowerInvariant()} name",
            Detail = $"Current: {group.Name}",
            Validate = input => ValidateGroupName(input, group.Id, groupType),
            FailureMessage = $"The Library {groupType.ToLowerInvariant()} could not be renamed.",
        });
    }

    public void RenameEntry(ObjectLibraryEntry entry)
    {
        interaction.OpenDialog(EditorDialog.Request.TextInput(
            "object-library-entry-rename",
            "Rename Preset",
            "Rename",
            input => libraryService.TryRenameEntry(entry.Id, input)) with
        {
            Icon = FontAwesomeIcon.Edit,
            Accent = ThemeColors.AccentPrimary,
            InitialValue = entry.Name,
            Placeholder = "preset name",
            Detail = $"Current: {entry.Name}",
            Validate = input => ValidateLibraryEntryName(input, entry.Name),
            FailureMessage = "The preset could not be renamed.",
        });
    }

    private static string? ValidateLibraryEntryName(string input, string currentName)
    {
        string name = TextUtility.TrimOrEmpty(input);
        if (name.Length == 0)
        {
            return "Enter a preset name.";
        }

        if (name.Length > ObjectLibraryRules.MaximumNameLength)
        {
            return $"Preset names can be up to {ObjectLibraryRules.MaximumNameLength} characters.";
        }

        return string.Equals(name, currentName, StringComparison.OrdinalIgnoreCase)
            ? "Choose a different preset name."
            : null;
    }

    public string? ValidateGroupName(
        string input,
        Guid? currentGroupId,
        string groupType,
        Guid? parentFolderId = null)
    {
        string name = TextUtility.TrimOrEmpty(input);
        if (name.Length == 0)
        {
            return $"Enter a {groupType.ToLowerInvariant()} name.";
        }

        if (name.Length > ObjectLibraryRules.MaximumNameLength)
        {
            return $"{groupType} names can be up to {ObjectLibraryRules.MaximumNameLength} characters.";
        }

        ObjectLibrarySnapshot library = libraryService.Current;
        ObjectLibraryHierarchy hierarchy = ObjectLibraryHierarchy.Create(library);
        ObjectLibraryGroup? currentGroup = null;
        if (currentGroupId is { } groupId)
        {
            _ = hierarchy.TryGetGroup(groupId, out currentGroup!);
        }

        if (hierarchy.ContainsSiblingName(
                currentGroup?.ParentFolderId ?? parentFolderId,
                name,
                currentGroupId))
        {
            return "A Library folder or prefab already uses this name.";
        }

        return currentGroup is not null
            && string.Equals(currentGroup.Name, name, StringComparison.OrdinalIgnoreCase)
                ? $"Choose a different {groupType.ToLowerInvariant()} name."
                : null;
    }
}
