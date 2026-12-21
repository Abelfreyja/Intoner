using Dalamud.Interface;
using Intoner.Objects.Library;
using Intoner.Objects.UI.Components;
using Intoner.Objects.Utils;
using Intoner.Services;
using System.Numerics;

namespace Intoner.Objects.UI;

internal sealed class LibraryPresetMenu(IObjectLibrary libraryService, IClipboardTextService clipboard,
    ObjectCreateActions createActions, LibraryDialogs dialogs)
{
    internal bool DrawPresetButton(string name, ObjectLibraryPreset? preset, float edge,
        string addTooltip = "Save these settings to the Library")
    {
        IReadOnlyList<ObjectLibraryEntry> exactEntries = preset is not null
            ? ObjectLibraryQuery.FindEntries(libraryService.Current, preset)
            : [];
        bool saved = exactEntries.Count > 0;
        string tooltip = exactEntries.Count switch
        {
            0 => addTooltip,
            1 => "Open this preset in the Library",
            _ => "Choose which saved copy to open in the Library",
        };
        bool clicked = EditorIconButton.DrawToggle(
            "presetLibrary",
            saved ? FontAwesomeIcon.LayerGroup : FontAwesomeIcon.FolderPlus,
            new Vector2(edge),
            saved,
            ThemeColors.AccentPrimary,
            ThemeColors.AccentOrange,
            tooltip,
            enabled: preset is not null);

        bool opened = false;
        using (EditorContextMenu.PopupScope entriesMenu = EditorContextMenu.BeginDropdownForLastItem(
                   "##presetLibraryEntries", clicked && exactEntries.Count > 1))
        {
            if (entriesMenu)
            {
                opened = DrawLibraryEntryChoices("presetLibrary", exactEntries);
            }
        }

        return opened || (clicked && preset is not null && OpenOrSavePreset(name, preset, exactEntries));
    }

    internal bool DrawPresetMenuItem(string label, string name, ObjectLibraryPreset preset)
    {
        IReadOnlyList<ObjectLibraryEntry> entries = ObjectLibraryQuery.FindEntries(libraryService.Current, preset);
        FontAwesomeIcon icon = SceneItemPresentation.ResolveObjectKindIcon(preset.Kind);

        if (entries.Count > 1)
        {
            using EditorContextMenu.SubMenuScope menu = EditorContextMenu.BeginSubMenu("savedCopies", icon, label,
                tooltip: "Choose which saved copy to open in the Library");
            return menu && DrawLibraryEntryChoices("savedCopies", entries);
        }

        return EditorContextMenu.DrawItem(icon, label,
                tooltip: entries.Count == 0 ? "Add to Library" : "Open this preset in the Library")
            && OpenOrSavePreset(name, preset, entries);
    }

    private bool OpenOrSavePreset(string name, ObjectLibraryPreset preset, IReadOnlyList<ObjectLibraryEntry> entries)
    {
        if (entries.Count == 1)
        {
            return createActions.TryOpenLibraryEntry(libraryService.Current, entries[0].Id);
        }

        if (entries.Count == 0)
        {
            _ = libraryService.TryAdd(name, preset, null, out _);
        }

        return false;
    }

    internal void DrawCatalogEntryMenu(string id, string name, ObjectLibraryPreset preset)
        => DrawCatalogEntryMenu(id, name, preset, static value => value);

    internal void DrawCatalogEntryMenu<T>(string id, string name, T entry, Func<T, ObjectLibraryPreset> getPreset)
    {
        using EditorContextMenu.PopupScope contextMenu = EditorContextMenu.BeginForLastItem($"##catalogLibrary:{id}");
        if (contextMenu)
        {
            DrawCatalogActions(id, name, getPreset(entry));
        }
    }

    private void DrawCatalogActions(string id, string name, ObjectLibraryPreset preset)
    {
        EditorContextMenu.DrawFirstSectionLabel(name);
        DrawPlaceAndCopy(preset);

        EditorContextMenu.DrawSeparator();
        ObjectLibrarySnapshot library = libraryService.Current;
        IReadOnlyList<ObjectLibraryEntry> sourceEntries = ObjectLibraryQuery.FindEntriesBySource(library, preset);
        if (sourceEntries.Count > 0)
        {
            DrawOpenLibraryAction($"catalogLibraryOpen:{id}", sourceEntries);
        }

        using EditorContextMenu.SubMenuScope addMenu = EditorContextMenu.BeginSubMenu(
            $"catalogLibraryAdd:{id}",
            FontAwesomeIcon.FolderPlus,
            "Add to Library");
        if (!addMenu)
        {
            return;
        }

        FolderSelectionMenu.DrawLibraryFolders(library.Folders, folderId => _ = libraryService.TryAdd(name, preset, folderId, out _));

        EditorContextMenu.DrawSeparator();
        if (EditorContextMenu.DrawItem(FontAwesomeIcon.FolderPlus, "New Folder..."))
        {
            dialogs.CreateFolder(folderName =>
                libraryService.TryAddToNewFolder(name, preset, folderName, null, out _, out _));
        }
    }

    public void DrawPlaceAndCopy(ObjectLibraryPreset preset)
    {
        if (EditorContextMenu.DrawItem(
                FontAwesomeIcon.Play,
                ObjectEditorCatalog.ResolvePlacementActionLabel(preset.Kind),
                enabled: createActions.CanPlaceObjectPreset(preset)))
        {
            _ = createActions.TryPlaceObjectPreset(preset);
        }

        string assetPath = ObjectSnapshotUtility.GetRootResourcePath(preset.Model);
        if (EditorContextMenu.DrawItem(
                FontAwesomeIcon.Copy,
                "Copy Asset Path",
                enabled: assetPath.Length > 0))
        {
            clipboard.WriteText(assetPath);
        }
    }

    private void DrawOpenLibraryAction(string id, IReadOnlyList<ObjectLibraryEntry> entries)
    {
        if (entries.Count == 1)
        {
            if (EditorContextMenu.DrawItem(FontAwesomeIcon.LayerGroup, "Open in Library"))
            {
                createActions.TryOpenLibraryEntry(libraryService.Current, entries[0].Id);
            }

            return;
        }

        using EditorContextMenu.SubMenuScope entriesMenu = EditorContextMenu.BeginSubMenu(
            id,
            FontAwesomeIcon.LayerGroup,
            "Open in Library");
        if (entriesMenu)
        {
            DrawLibraryEntryChoices(id, entries);
        }
    }

    private bool DrawLibraryEntryChoices(string idPrefix, IReadOnlyList<ObjectLibraryEntry> entries)
    {
        ObjectLibraryHierarchy hierarchy = ObjectLibraryHierarchy.Create(libraryService.Current);
        bool opened = false;
        foreach (IGrouping<ObjectLibraryGroup?, ObjectLibraryEntry> location in entries.GroupBy(hierarchy.GetEntryGroup)
                     .OrderBy(group => group.Key is null ? string.Empty : hierarchy.GetGroupPath(group.Key), StringComparer.OrdinalIgnoreCase))
        {
            ObjectLibraryGroup? group = location.Key;
            FontAwesomeIcon icon = group switch
            {
                ObjectLibraryPrefab => FontAwesomeIcon.Cubes,
                ObjectLibraryFolder => FontAwesomeIcon.Folder,
                _ => FontAwesomeIcon.TimesCircle,
            };
            string id = $"{idPrefix}:location:{group?.Id.ToString() ?? "ungrouped"}";
            string label = group is null ? "Ungrouped" : hierarchy.GetGroupPath(group);
            ObjectLibraryEntry[] copies = location.ToArray();

            if (copies.Length == 1)
            {
                opened |= EditorContextMenu.DrawItem(icon, label, id: id) && createActions.TryOpenLibraryEntry(libraryService.Current, copies[0].Id);
            }
            else
            {
                using EditorContextMenu.SubMenuScope menu = EditorContextMenu.BeginSubMenu(id, icon, label);
                opened |= menu && DrawLibraryPresetChoices(id, copies);
            }
        }

        return opened;
    }

    private bool DrawLibraryPresetChoices(string idPrefix, IReadOnlyList<ObjectLibraryEntry> entries)
    {
        Dictionary<string, int> totals = new(StringComparer.OrdinalIgnoreCase);
        foreach (string name in entries.Select(static entry => entry.Name))
        {
            totals.TryGetValue(name, out int total);
            totals[name] = total + 1;
        }

        Dictionary<string, int> positions = new(StringComparer.OrdinalIgnoreCase);
        foreach (ObjectLibraryEntry entry in entries)
        {
            positions.TryGetValue(entry.Name, out int position);
            positions[entry.Name] = ++position;
            string label = totals[entry.Name] > 1
                ? $"{entry.Name} #{position}"
                : entry.Name;
            if (EditorContextMenu.DrawItem(
                    SceneItemPresentation.ResolveObjectKindIcon(entry.Preset!.Kind),
                    label,
                    id: $"{idPrefix}:{entry.Id}"))
            {
                return createActions.TryOpenLibraryEntry(libraryService.Current, entry.Id);
            }
        }

        return false;
    }
}
