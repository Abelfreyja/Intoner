using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Intoner.Displays;
using Intoner.Objects.Catalog;
using Intoner.Objects.Models;
using Intoner.Objects.Runtime;
using Intoner.Objects.UI.Components;
using Intoner.Objects.UI.Services;
using Intoner.Objects.Utils;
using Intoner.Services.Configuration;
using Intoner.Services.Gpu;
using Intoner.UI.Performance;
using System.Numerics;
using ObjectPasteDestination = Intoner.Objects.Api.ObjectPasteDestination;

namespace Intoner.Objects.UI;

internal sealed class SceneWorkspace
{
    private readonly PlacedSceneList              _list;
    private readonly IObjectSceneView             _sceneView;
    private readonly IHistoryCoordinator          _historyCoordinator;
    private readonly IIntonerConfigurationService _configurationService;
    private readonly WindowsCaptureTargetService  _captureTargetService;
    private readonly EditorInteraction            _interaction;
    private readonly SceneEditorCommands          _sceneCommands;
    private readonly SceneListRow                 _sceneListRow;
    private readonly SceneItemControls            _sceneItems;
    private readonly SceneEnvironmentControls     _environmentControls;
    private readonly EditorFilterBar              _filterBar;
    private readonly LibraryDialogs               _libraryDialogs;
    private readonly EditorColumnPanel            _columnPanel;
    private readonly EditorTabBar                 _layoutTabBar = new();
    private string _objectFilter = string.Empty;
    private ObjectKind? _objectKindFilter;
    private const string SceneMenuPopupId = "##sceneMenu";

    public SceneWorkspace(
        PlacedSceneList list,
        IObjectSceneView sceneView,
        IHistoryCoordinator historyCoordinator,
        IIntonerConfigurationService configurationService,
        WindowsCaptureTargetService captureTargetService,
        EditorInteraction interaction,
        SceneEditorCommands sceneCommands,
        SceneListRow sceneListRow,
        SceneItemControls sceneItems,
        SceneEnvironmentControls environmentControls,
        EditorFilterBar filterBar,
        LibraryDialogs libraryDialogs,
        EditorColumnPanel columnPanel)
    {
        _list                 = list;
        _sceneView            = sceneView;
        _historyCoordinator   = historyCoordinator;
        _configurationService = configurationService;
        _captureTargetService = captureTargetService;
        _interaction          = interaction;
        _sceneCommands        = sceneCommands;
        _sceneListRow         = sceneListRow;
        _sceneItems           = sceneItems;
        _environmentControls  = environmentControls;
        _filterBar            = filterBar;
        _libraryDialogs       = libraryDialogs;
        _columnPanel          = columnPanel;
    }

    private void OpenClearPlacedObjectsDialog(SceneListState? owner)
    {
        _interaction.CommitPendingHistory();
        if (_list.CaptureClearTargets(owner) is not { CanClear: true } targets)
            return;

        string scope = owner?.Name ?? "the current workspace";
        _interaction.OpenDialog(EditorDialog.Request.TryConfirmation(
            "placed-objects-clear",
            "Clear Placed Objects",
            "Clear Objects",
            () => _historyCoordinator.TryClearPlacedObjects(targets)) with
        {
            Icon = FontAwesomeIcon.Ban,
            ConfirmIcon = FontAwesomeIcon.Trash,
            Accent = ThemeColors.DimRed,
            Description = DescribeClearTargets(targets, scope),
            FailureMessage = "The placed objects could not be cleared. The scene may have changed; close and reopen this dialog to try again.",
        });
    }

    private static string DescribeClearTargets(PlacedObjectsClearTargets targets, string scope)
    {
        if (targets.EnvironmentCount == 0 && targets.LockedEnvironmentCount == 0)
            return $"This removes every placed object from {scope}. You can undo the clear from History.";

        List<string> counts = [];
        AddCount(targets.ObjectCount, "object");
        AddCount(targets.GroupCount, "group");
        AddCount(targets.EnvironmentCount, "Environment");
        string contents = counts.Count == 1 ? counts[0] : $"{string.Join(", ", counts.SkipLast(1))} and {counts[^1]}";
        string locked = targets.LockedEnvironmentCount > 0
            ? $" {EditorTextUtility.FormatCount(targets.LockedEnvironmentCount, "locked Environment")} will remain."
            : string.Empty;
        return $"Remove {contents} from {scope}?{locked} You can undo the clear from History.";

        void AddCount(int count, string label)
        {
            if (count > 0)
                counts.Add(EditorTextUtility.FormatCount(count, label));
        }
    }

    internal void DrawObjectListPanel(EditorSceneState.EditorSceneData scene)
    {
        IReadOnlyList<SceneListState> listState = _list.Update(scene, _objectFilter, _objectKindFilter);
        float width = EditorLayout.Positive(ImGui.GetContentRegionAvail().X);
        float height = EditorLayout.ResolveRemainingRegionHeight();
        _columnPanel.DrawPanel("placedObjects", FontAwesomeIcon.FolderOpen, "Placed Objects",
            string.Empty,
            ThemeColors.AccentPrimary, width, height,
            header =>
            {
                float edge = EditorLayout.Scaled(30f);
                float right = header.Max.X - (header.Height - edge) * 0.5f;
                float left = right - edge;
                float badgeLeft = EditorColumnPanel.DrawHeaderBadges(header, "Placed Objects", _list.HeaderCounts, left, _list.CompactHeaderCounts);
                ImGui.SetCursorScreenPos(new Vector2(left, header.Min.Y + (header.Height - edge) * 0.5f));
                DrawSceneHeaderActions(listState, edge);
                return badgeLeft;
            },
            contentHeight => DrawPlacedObjectsList(_list.Update(scene, _objectFilter, _objectKindFilter), contentHeight),
            navigationWidth => DrawPlacedNavigation(listState, navigationWidth),
            contentHorizontalInset: EditorLayout.Scaled(4f));
    }

    private float DrawPlacedNavigation(IReadOnlyList<SceneListState> owners, float width)
    {
        Vector2 start = ImGui.GetCursorScreenPos();
        float inset = EditorLayout.Scaled(8f);
        float gap = EditorLayout.Scaled(4f);
        float innerWidth = MathF.Max(1f, width - inset * 2f);
        float searchY = start.Y + inset;
        PlacedLayoutView view = _configurationService.Current.Ui.PlacedLayoutView;
        if (view == PlacedLayoutView.Tabs && owners.Count > 1)
        {
            ImGui.SetCursorScreenPos(new Vector2(start.X + inset, searchY));
            string selected = _layoutTabBar.Draw("placedLayoutTabs", _list.Tabs,
                _list.LayoutId?.ToString("N") ?? "standalone", innerWidth, ThemeColors.AccentPrimary, "Find layout");
            _list.LayoutId = string.Equals(selected, "standalone", StringComparison.Ordinal) ? null : Guid.ParseExact(selected, "N");
            searchY += EditorTabBar.Height + gap;
        }

        ImGui.SetCursorScreenPos(new Vector2(start.X + inset, searchY));
        _ = EditorSearchField.Draw("objectListFilter", ref _objectFilter,
            new EditorSearchFieldOptions("Search placed objects", ThemeColors.AccentPrimary, Width: innerWidth));
        if (owners.Count == 1 && owners[0].Count == 0 && !_objectKindFilter.HasValue)
            return searchY + EditorSearchField.Height + gap - start.Y;
        ImGui.SetCursorScreenPos(new Vector2(start.X + inset, searchY + EditorSearchField.Height + gap));
        IReadOnlyList<ObjectCatalogFilterCount> counts = view == PlacedLayoutView.Tabs
            ? owners.First(owner => owner.LayoutId == _list.LayoutId).KindCounts
            : _list.KindCounts;
        string nextFilter = _filterBar.DrawWrappedFilterButtons("placedKind", _objectKindFilter?.ToString() ?? string.Empty, counts, innerWidth);
        _objectKindFilter = Enum.TryParse(nextFilter, out ObjectKind kind) ? kind : null;
        return ImGui.GetCursorScreenPos().Y + gap - start.Y;
    }

    private void DrawSceneHeaderActions(IReadOnlyList<SceneListState> owners, float edge)
    {
        bool open = EditorIconButton.DrawToggle(
            "sceneMenu",
            FontAwesomeIcon.EllipsisH,
            new Vector2(edge),
            false,
            ThemeColors.AccentPrimary,
            ThemeColors.AccentPrimary,
            "Scene Menu");
        Vector2 menuAnchor = new(ImGui.GetItemRectMin().X, ImGui.GetItemRectMax().Y);
        using EditorContextMenu.PopupScope popup = EditorContextMenu.BeginDropdown(SceneMenuPopupId, open, menuAnchor, fitToContents: true);
        if (!popup)
        {
            return;
        }

        SceneListState? owner = _configurationService.Current.Ui.PlacedLayoutView == PlacedLayoutView.Tabs
            ? owners.First(item => item.LayoutId == _list.LayoutId)
            : null;
        Guid? destination = owner is null ? _sceneView.GetCreationLayoutId() : owner.LayoutId;
        DrawChildSelection(owner);

        EditorContextMenu.DrawSectionLabel("Paste");
        bool canPasteObjects = _sceneCommands.CanPasteSceneItems;
        if (EditorContextMenu.DrawItem(
                FontAwesomeIcon.Paste,
                "Paste Objects",
                enabled: canPasteObjects,
                tooltip: canPasteObjects ? null : "Clipboard does not contain Intoner objects."))
        {
            _ = _sceneCommands.PasteObjectsFromClipboard(destination, ObjectPasteDestination.KeepOrganization);
        }

        if (EditorContextMenu.DrawItem(
                FontAwesomeIcon.LevelDownAlt,
                "Paste Without Folders",
                enabled: canPasteObjects,
                tooltip: canPasteObjects ? null : "Clipboard does not contain Intoner objects."))
        {
            _ = _sceneCommands.PasteObjectsFromClipboard(destination, ObjectPasteDestination.Ungrouped);
        }

        EditorContextMenu.DrawSectionLabel("Create");
        if (EditorContextMenu.DrawItem(FontAwesomeIcon.Folder, "Create Folder"))
        {
            OpenCreateFolderDialog(destination);
        }

        if (EditorContextMenu.DrawItem(FontAwesomeIcon.ObjectGroup, "Create Group"))
            _ = _sceneCommands.TryCreateEmptyGroup(destination);

        _environmentControls.DrawAddMenuItem(destination);

        bool displayToolsEnabled = owner?.LayoutId is null;
        string? displayToolsTooltip = displayToolsEnabled ? null : "Displays belong to Unassigned.";

        if (EditorContextMenu.DrawItem(FontAwesomeIcon.Desktop, "Create Display", enabled: displayToolsEnabled, tooltip: displayToolsTooltip))
        {
            _sceneCommands.AddDisplay();
        }

        EditorContextMenu.DrawSectionLabel("Scene Tools");
        _environmentControls.DrawPauseMenuItem();

        if (EditorContextMenu.DrawItem(FontAwesomeIcon.Sync, "Refresh Capture Sources", enabled: displayToolsEnabled, tooltip: displayToolsTooltip))
        {
            _captureTargetService.RefreshTargets();
        }

        EditorContextMenu.DrawSectionLabel("Clear");
        bool canClear = owner?.HasClearableItems ?? owners.Any(static item => item.HasClearableItems);

        if (EditorContextMenu.DrawItem(FontAwesomeIcon.Trash, "Clear Placed Objects", enabled: canClear, color: ThemeColors.DimRed))
            OpenClearPlacedObjectsDialog(owner);
    }

    private void DrawChildSelection(SceneListState? owner)
    {
        IEnumerable<SceneListState> owners = owner is null ? _list.Owners : [owner];
        SceneSelectionMenu.DrawChildren(_interaction.Selection,
            owners.SelectMany(static layout => layout.AllItems),
            owners.SelectMany(static layout => layout.Environments, static (layout, entry) => (layout.LayoutId, entry)));
    }

    private void DrawPlacedObjectsList(IReadOnlyList<SceneListState> owners, float height)
    {
        PlacedLayoutView view = _configurationService.Current.Ui.PlacedLayoutView;
        bool sections = view == PlacedLayoutView.Sections && owners.Count > 1;
        var rowOrder = _list.GetRowOrder(sections);
        SceneListRow.Metrics metrics = SceneListRow.ResolveMetrics(_configurationService.Current.Ui.PlacedListRowSize);
        using var spacing = ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(ImGui.GetStyle().ItemSpacing.X, 0f));
        bool first = true;
        foreach (SceneListState owner in owners)
        {
            if (!sections && owner.LayoutId != _list.LayoutId)
                continue;

            using var id = ImRaii.PushId(owner.LayoutId?.ToString("N") ?? "standalone");
            if (!first)
                ImGui.Dummy(new Vector2(0f, EditorLayout.Scaled(4f)));
            first = false;
            if (sections && (DrawLayoutSection(owner) || !owner.HasVisibleItems))
                continue;
            if (sections)
                ImGui.Dummy(new Vector2(0f, metrics.ItemSpacing));

            Vector2 bodyStart = ImGui.GetCursorScreenPos();
            using (ImRaii.PushIndent(sections ? EditorLayout.Scaled(16f) : 0f))
            {
                if (!owner.HasVisibleItems)
                {
                    EditorEmptyState.Draw(_objectFilter.Length > 0 || _objectKindFilter.HasValue
                        ? "No matching items." : "No placed items.", height);
                }
                else
                {
                    UiVirtualList.Draw(owner.RootItems, UiVirtualListOptions.Rows(metrics.ItemHeight, metrics.ItemSpacing),
                        (item, _) => DrawSceneItem(owner.LayoutId, item, rowOrder, metrics, 0));

                    if (owner.RootItems.Count > 0 && owner.RootNodes.Count > 0)
                        ImGui.Dummy(new Vector2(0f, metrics.ItemSpacing));

                    for (int index = 0; index < owner.RootNodes.Count; ++index)
                    {
                        DrawPlacedTree(owner.RootNodes[index], rowOrder, metrics, depth: 0);
                        if (index + 1 < owner.RootNodes.Count)
                            ImGui.Dummy(new Vector2(0f, metrics.ItemSpacing));
                    }
                }
            }
            if (sections)
            {
                float x = bodyStart.X + EditorLayout.Scaled(9f);
                Vector4 accent = owner.LayoutId.HasValue ? ThemeColors.AccentPrimary : ThemeColors.AccentRose;
                ImGui.GetWindowDrawList().AddLine(new Vector2(x, bodyStart.Y),
                    new Vector2(x, ImGui.GetCursorScreenPos().Y), ImGui.GetColorU32(accent with { W = 0.22f }), EditorLayout.Scaled(1f));
            }
        }
    }

    private bool DrawLayoutSection(SceneListState owner)
    {
        Guid id = owner.LayoutId ?? Guid.Empty;
        bool collapsed = _list.IsCollapsed(id);
        Vector4 accent = owner.LayoutId.HasValue ? ThemeColors.AccentPrimary : ThemeColors.AccentRose;
        EditorListCard.Interaction interaction = _sceneListRow.DrawSection("layoutSection", owner.Name,
            owner.LayoutId.HasValue ? FontAwesomeIcon.LayerGroup : FontAwesomeIcon.Cubes, owner.Badges, collapsed, accent);
        if (interaction.Clicked)
        {
            _list.Toggle(id);
            collapsed = !collapsed;
        }

        using EditorContextMenu.PopupScope popup = EditorContextMenu.BeginForLastItem("##layoutSectionMenu");
        if (popup)
            DrawLayoutSectionActions(owner);
        return collapsed;
    }

    private void DrawLayoutSectionActions(SceneListState owner)
    {
        SceneListRow.DrawContextActions(
            selection: () => DrawChildSelection(owner),
            clipboard: () =>
            {
                if (EditorContextMenu.DrawItem(FontAwesomeIcon.Paste, "Paste Objects", enabled: _sceneCommands.CanPasteSceneItems))
                    _ = _sceneCommands.PasteObjectsFromClipboard(owner.LayoutId, ObjectPasteDestination.KeepOrganization);
            },
            organize: () =>
            {
                if (EditorContextMenu.DrawItem(FontAwesomeIcon.Plus, "Create Folder"))
                    OpenCreateFolderDialog(owner.LayoutId);
                if (EditorContextMenu.DrawItem(FontAwesomeIcon.ObjectGroup, "Create Group"))
                    _ = _sceneCommands.TryCreateEmptyGroup(owner.LayoutId);
            });
    }

    private SceneListRow.RowGeometry DrawSceneItem(Guid? layoutId, SceneListItem item, PlacedSceneList.RowOrder order,
        SceneListRow.Metrics metrics, int depth)
        => item.Snapshot switch
        {
            DisplaySnapshot display => _sceneItems.DrawDisplayListEntry(display, order.Items, metrics),
            ObjectSnapshot snapshot => _sceneItems.DrawPlacedObjectCard(snapshot, _list.ActiveObjectIds.Contains(snapshot.Id),
                order.Items, metrics, depth),
            _ => _environmentControls.DrawRow(layoutId, item.Environment!, metrics, order.Environments, depth),
        };

    private void OpenCreateFolderDialog(Guid? layoutId, string? parentFolderPath = null)
    {
        string parentPath = ObjectFolderUtility.SanitizeFolderPath(parentFolderPath);
        _interaction.OpenDialog(EditorDialog.Request.TextInput(
            "folder-libraryBrowser",
            "Create Folder",
            "Create Folder",
            input => _sceneCommands.TryCreateFolderWithHistory(layoutId, ObjectFolderUtility.CombineFolderPath(parentPath, input))) with
        {
            Icon = FontAwesomeIcon.FolderPlus,
            Accent = ThemeColors.AccentPrimary,
            Placeholder = "folder name",
            Detail = parentPath.Length > 0 ? $"Inside: {parentPath}" : string.Empty,
            Validate = input => ValidateFolderName(layoutId, input, parentPath),
        });
    }

    private void OpenRenameFolderDialog(Guid? layoutId, string folderPath)
    {
        string parentPath = ObjectFolderUtility.GetParentFolderPath(folderPath);
        _interaction.OpenDialog(EditorDialog.Request.TextInput(
            "folder-rename",
            "Rename Folder",
            "Rename Folder",
            input => _sceneCommands.TryRenameFolderWithHistory(
                layoutId,
                folderPath,
                ObjectFolderUtility.CombineFolderPath(parentPath, input))) with
        {
            Icon = FontAwesomeIcon.Pen,
            Accent = ThemeColors.AccentPrimary,
            InitialValue = ObjectFolderUtility.GetFolderName(folderPath),
            Placeholder = "folder name",
            Detail = $"Current: {folderPath}",
            Validate = input => ValidateFolderName(layoutId, input, parentPath, folderPath),
        });
    }

    private string? ValidateFolderName(
        Guid? layoutId,
        string input,
        string? parentFolderPath = null,
        string? currentFolderPath = null)
    {
        string name = input.Trim();
        if (name.Length == 0)
        {
            return "Enter a folder name.";
        }

        if (name.Contains('/') || name.Contains('\\'))
        {
            return "Folder names cannot contain path separators.";
        }

        string folderPath = ObjectFolderUtility.CombineFolderPath(parentFolderPath, name);
        if (currentFolderPath is not null && string.Equals(
                folderPath,
                ObjectFolderUtility.SanitizeFolderPath(currentFolderPath),
                StringComparison.OrdinalIgnoreCase))
        {
            return "Choose a different folder name.";
        }

        if (_sceneView.GetPlacedFolders(layoutId).Contains(folderPath, StringComparer.OrdinalIgnoreCase))
        {
            return "A folder with this name already exists here.";
        }

        return null;
    }

    private SceneListRow.RowGeometry DrawPlacedTree(PlacedTreeNode group, PlacedSceneList.RowOrder rowOrder,
        SceneListRow.Metrics rowMetrics, int depth)
    {
        bool collapsed = _list.IsCollapsed(group);
        SceneListRow.FolderResult result;

        if (group.SceneGroup is not null)
        {
            result = _sceneItems.DrawGroupRow(group, rowMetrics, rowOrder.Items, collapsed, depth);
        }
        else
        {
            SceneListRow.Folder folder = new()
            {
                Id = group.RowId,
                Name = group.DisplayLabel,
                Detail = rowMetrics.Size == SceneListRowSize.Large
                    ? group.Detail
                    : string.Empty,
                Accent = group.Accent,
                ChildCount = group.MemberCount,
                Collapsed = collapsed,
            };
            result = _sceneListRow.DrawFolder(
                folder, rowMetrics, (Workspace: this, Group: group),
                static context => context.Workspace.DrawPlacedFolderContextMenu(context.Group),
                group.Actions,
                depth: depth);
        }

        if (result.Collapsed != collapsed)
        {
            _list.Toggle(group);
        }

        if (result.ClickedAction == 0)
        {
            _ = _sceneCommands.TrySetSceneItemsVisibleWithHistory(group.GetActionItems(), !group.AllVisible);
        }
        else if (result.ClickedAction == 1)
        {
            _ = _sceneCommands.TrySetSceneItemsLockedWithHistory(group.GetActionItems(), !group.AllLocked);
        }

        if (!result.Collapsed)
        {
            SceneListRow.DrawFolderChildren(group.VisibleItems, group.Children, rowMetrics, group.Accent, depth,
                (Workspace: this, LayoutId: group.LayoutId, Order: rowOrder, Metrics: rowMetrics),
                static (item, childDepth, context) => context.Workspace.DrawSceneItem(context.LayoutId, item, context.Order, context.Metrics, childDepth),
                static (child, childDepth, context) => context.Workspace.DrawPlacedTree(child, context.Order, context.Metrics, childDepth));
        }

        return result.Geometry;
    }

    private void DrawPlacedFolderContextMenu(PlacedTreeNode group)
    {
        SceneListRow.DrawContextActions(
            selection: () => SceneSelectionMenu.DrawChildren(_interaction.Selection, group.AllObjects,
                    ObjectFolderUtility.EnvironmentsInFolder(_sceneView.GetPlacedEnvironments(group.LayoutId), group.FolderKey)
                        .Select(entry => (group.LayoutId, entry))),
            clipboard: () => DrawFolderClipboardActions(group),
            organize: () => DrawFolderOrganization(group),
            removal: () =>
            {
                if (EditorContextMenu.DrawItem(
                        FontAwesomeIcon.Unlink,
                        "Dissolve Folder",
                        color: ThemeColors.DimRed))
                {
                    _ = _sceneCommands.TryDissolveFolderWithHistory(group.LayoutId, group.FolderKey);
                }
            });
    }

    private void DrawFolderClipboardActions(PlacedTreeNode group)
    {
        if (EditorContextMenu.DrawItem(FontAwesomeIcon.Copy, "Copy Folder"))
        {
            _ = _sceneCommands.CopyPlacedFolder(group.LayoutId, group.FolderKey, cut: false);
        }

        if (EditorContextMenu.DrawItem(FontAwesomeIcon.Cut, "Cut Folder", enabled: !group.HasLockedEnvironment,
                tooltip: group.HasLockedEnvironment ? "Unlock the Environments in this folder before cutting it." : null))
        {
            _ = _sceneCommands.CopyPlacedFolder(group.LayoutId, group.FolderKey, cut: true);
        }

        bool canPasteIntoFolder = _sceneCommands.CanPasteSceneItems;
        if (EditorContextMenu.DrawItem(
                FontAwesomeIcon.Paste,
                "Paste into Folder",
                enabled: canPasteIntoFolder,
                tooltip: canPasteIntoFolder
                    ? "Place clipboard objects in this folder."
                    : "Clipboard does not contain Intoner objects."))
        {
            _ = _sceneCommands.PasteObjectsFromClipboard(group.LayoutId, ObjectPasteDestination.Folder(group.FolderKey));
        }
    }

    private void DrawFolderOrganization(PlacedTreeNode group)
    {
        if (EditorContextMenu.DrawItem(
                FontAwesomeIcon.LayerGroup,
                "Save Folder to Library",
                enabled: _sceneCommands.TryGetPrefabSaveContext(group.MemberCount, out _)))
        {
            _libraryDialogs.OpenSaveLibraryPrefabDialog(group);
        }

        DrawPlacedFolderMoveMenu(group);
        if (EditorContextMenu.DrawItem(FontAwesomeIcon.FolderPlus, "New Folder Here..."))
        {
            OpenCreateFolderDialog(group.LayoutId, group.FolderKey);
        }
        if (EditorContextMenu.DrawItem(FontAwesomeIcon.ObjectGroup, "New Group Here"))
            _ = _sceneCommands.TryCreateEmptyGroup(group.LayoutId, group.FolderKey);

        if (EditorContextMenu.DrawItem(FontAwesomeIcon.Edit, "Rename Folder"))
        {
            OpenRenameFolderDialog(group.LayoutId, group.FolderKey);
        }

        EditorContextMenu.DrawSectionLabel("Folder Color");
        if (FolderColorPicker.Draw($"placedFolderColor:{group.FolderKey}", group.ColorValue) is { } colorValue
         && _sceneCommands.TrySetFolderColorWithHistory(group.LayoutId, group.FolderKey, colorValue))
        {
            ImGui.CloseCurrentPopup();
        }
    }

    private void DrawPlacedFolderMoveMenu(PlacedTreeNode group)
    {
        using EditorContextMenu.SubMenuScope moveMenu = EditorContextMenu.BeginSubMenu(
            $"placedFolderMove:{group.FolderKey}",
            FontAwesomeIcon.FolderOpen,
            "Move to Folder");
        if (!moveMenu)
        {
            return;
        }

        IReadOnlyList<string> folders = _sceneView.GetPlacedFolders(group.LayoutId)
            .Where(folder => !ObjectFolderUtility.IsSameOrDescendant(folder, group.FolderKey))
            .ToArray();
        string currentParent = ObjectFolderUtility.GetParentFolderPath(group.FolderKey);
        string folderName = ObjectFolderUtility.GetFolderName(group.FolderKey);
        FolderSelectionMenu.DrawPaths(folders, currentParent, folder => _sceneCommands.TryRenameFolderWithHistory(
            group.LayoutId, group.FolderKey, ObjectFolderUtility.CombineFolderPath(folder, folderName)));
    }
}
