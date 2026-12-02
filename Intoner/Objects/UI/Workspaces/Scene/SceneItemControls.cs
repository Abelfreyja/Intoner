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
using Intoner.Scene;
using System.Numerics;

namespace Intoner.Objects.UI;

internal sealed class SceneItemControls
{
    private readonly IHistoryCoordinator     _historyCoordinator;
    private readonly IObjectClipboardService _objectClipboard;
    private readonly IObjectLayoutManager    _layoutManager;
    private readonly IObjectSceneView        _sceneView;
    private readonly EditorInteraction       _interaction;
    private readonly EditorSceneState        _sceneState;
    private readonly SceneEditorCommands     _sceneCommands;
    private readonly SceneListRow            _sceneListRow;
    private readonly IFurnitureStainService  _furnitureStainService;
    private readonly LibraryDialogs          _libraryDialogs;

    private readonly List<EditorIconButton.Item> _selectedActions = [];
    private readonly Action<string> _executeSelectedObjectAction;

    public SceneItemControls(
        IHistoryCoordinator historyCoordinator,
        IObjectClipboardService objectClipboard,
        EditorInteraction interaction,
        EditorSceneState sceneState,
        SceneEditorCommands sceneCommands,
        SceneListRow sceneListRow,
        IFurnitureStainService furnitureStainService,
        IObjectLayoutManager layoutManager,
        IObjectSceneView sceneView,
        LibraryDialogs libraryDialogs)
    {
        _historyCoordinator    = historyCoordinator;
        _objectClipboard       = objectClipboard;
        _layoutManager         = layoutManager;
        _sceneView             = sceneView;
        _interaction           = interaction;
        _sceneState            = sceneState;
        _sceneCommands         = sceneCommands;
        _sceneListRow          = sceneListRow;
        _furnitureStainService = furnitureStainService;
        _libraryDialogs        = libraryDialogs;

        _executeSelectedObjectAction = ExecuteSelectedObjectAction;
    }


    internal void DrawDisplayListEntry(
        DisplaySnapshot display,
        IReadOnlyList<Guid> selectableRowOrder,
        SceneListRow.Metrics rowMetrics)
    {
        string sourceDetail = SceneItemPresentation.BuildDisplaySourceStatus(display, includeKind: true);
        SceneListRow.Item row = new()
        {
            Id = $"displayEntry:{display.Id:N}",
            Name = display.Name,
            Detail = sourceDetail,
            TypeLabel = "Display",
            TypeIcon = FontAwesomeIcon.Desktop,
            Accent = ThemeColors.AccentPrimary,
            Emphasized = true,
            Visible = display.Visible,
            Locked = display.Locked,
            Selected = _interaction.Selection.Contains(display.Id),
        };
        DrawItemRow(display, row, rowMetrics, selectableRowOrder);
    }

    internal SceneListRow.RowGeometry DrawPlacedObjectCard(
        ObjectSnapshot snapshot,
        bool isActive,
        bool selected,
        IReadOnlyList<Guid> selectableRowOrder,
        SceneListRow.Metrics rowMetrics,
        float? leftInset = null,
        float? rightInset = null)
    {
        SceneListRow.Item row = new()
        {
            Id = $"placedObjectEntry:{snapshot.Id}",
            Name = snapshot.Name,
            Detail = ObjectSnapshotUtility.GetAssetName(snapshot),
            TypeLabel = snapshot.Kind.GetDisplayName(),
            TypeIcon = SceneItemPresentation.ResolveObjectKindIcon(snapshot.Kind),
            Status = SceneListRow.Status.Activity(isActive),
            Accent = ThemeColors.AccentPrimary,
            Emphasized = isActive,
            Visible = snapshot.Visible,
            Locked = snapshot.Locked,
            Selected = selected,
            ColorMarker = GetPlacedObjectColorMarker(snapshot.Model),
            LeftInset = leftInset,
            RightInset = rightInset,
        };
        return DrawItemRow(snapshot, row, rowMetrics, selectableRowOrder);
    }

    private SceneListRow.RowGeometry DrawItemRow(SceneItemSnapshot snapshot, SceneListRow.Item row,
        SceneListRow.Metrics rowMetrics, IReadOnlyList<Guid> selectableRowOrder)
    {
        EditorListCard.Interaction interaction = SceneListRow.DrawInteraction(row, rowMetrics);
        HandleContextMenuSelection(snapshot, interaction.RightClicked);
        using (EditorContextMenu.PopupScope contextMenu = EditorContextMenu.BeginForLastItem($"##{row.Id}:context"))
        {
            if (contextMenu)
            {
                DrawSceneItemContextMenu(snapshot, ResolveContextMenuItems(snapshot));
            }
        }

        _sceneListRow.DrawContent(row, rowMetrics, interaction);
        HandleSceneListSelection(snapshot, interaction.Clicked, selectableRowOrder);

        return new SceneListRow.RowGeometry(interaction.Min, interaction.Max);
    }

    private void HandleSceneListSelection(
        SceneItemSnapshot snapshot,
        bool clicked,
        IReadOnlyList<Guid> selectableRowOrder)
    {
        if (!clicked || snapshot.Locked)
        {
            return;
        }

        ImGuiIOPtr io = ImGui.GetIO();
        bool changed = io.KeyShift
            ? _interaction.Selection.TrySelectRange(snapshot.Id, selectableRowOrder, preserveSelection: io.KeyCtrl)
            : _interaction.Selection.TrySelect(snapshot.Id, toggleSelection: io.KeyCtrl);
        _interaction.SelectionChanged(changed);
    }

    internal SceneListRow.FolderResult DrawGroupRow(SceneGroupSnapshot group, string detail, int memberCount, bool isActive,
        SceneListRow.Metrics metrics, bool collapsed, IReadOnlyList<Guid> rowOrder, int depth)
    {
        SceneListRow.Folder row = new()
        {
            Id = $"sceneGroup:{group.Id:N}", Name = group.Name, Detail = detail,
            Status = SceneListRow.Status.Activity(isActive),
            Accent = EditorColors.GroupAccent, TypeIcon = FontAwesomeIcon.ObjectGroup, TypeLabel = "Group",
            ChildCount = memberCount, Collapsed = collapsed, Selectable = true,
            Selected = _interaction.Selection.Contains(group.Id),
            Locked = group.Locked,
        };
        SceneListRow.FolderResult result = _sceneListRow.DrawFolder(row, metrics, group,
            snapshot => DrawSceneItemContextMenu(snapshot, ResolveContextMenuItems(snapshot)),
            [SceneListRow.FolderAction.Visibility($"groupVisibility:{group.Id:N}", group.Visible, group.Visible ? "Hide group" : "Show group")],
            leftInset: depth == 0 ? null : metrics.ChildInset * depth,
            rightInset: depth == 0 ? null : metrics.ChildRightInset);
        HandleContextMenuSelection(group, result.RightClicked);
        HandleSceneListSelection(group, result.Clicked, rowOrder);
        return result;
    }

    private void HandleContextMenuSelection(SceneItemSnapshot invokedItem, bool rightClicked)
    {
        if (rightClicked && !invokedItem.Locked)
        {
            _interaction.SelectionChanged(_interaction.Selection.TrySelectForContextMenu(invokedItem.Id));
        }
    }

    private IReadOnlyList<SceneItemSnapshot> ResolveContextMenuItems(SceneItemSnapshot invokedItem)
    {
        if (!_interaction.Selection.Contains(invokedItem.Id))
        {
            if (invokedItem is SceneGroupSnapshot group)
                return [.. _sceneState.GetEditorSceneData().Objects.Where(snapshot => snapshot.GroupId == group.Id), group];
            return [invokedItem];
        }

        IReadOnlyList<SceneItemSnapshot> selectedItems = _sceneState.ResolveSelectedCurrentItems();
        return selectedItems.Count > 0
            ? selectedItems
            : [invokedItem];
    }

    private void DrawGroupContextActions(IReadOnlyList<SceneItemSnapshot> contextItems)
    {
        if (EditorContextMenu.DrawItem(FontAwesomeIcon.ObjectGroup, "Group Objects",
                enabled: SceneEditorCommands.CanGroupItems(contextItems)))
            _ = _sceneCommands.TryGroupItems(contextItems);

        bool hasGroups = contextItems.Any(static item => item is SceneGroupSnapshot);
        if (contextItems.Count > 0 && contextItems.All(static item => item is ObjectSnapshot))
        {
            IReadOnlyList<SceneGroupSnapshot> targets = _sceneView.GetPlacedGroups();
            using (EditorContextMenu.SubMenuScope add = EditorContextMenu.BeginSubMenu("addToGroup", FontAwesomeIcon.ObjectGroup, "Add To Group",
                enabled: targets.Count > 0, tooltip: targets.Count == 0 ? "No groups exist. Use Group Objects to create one from the selection." : null))
            {
                if (add)
                {
                    foreach (SceneGroupSnapshot target in targets)
                    {
                        string? unavailableReason = SceneEditorCommands.GetAddToGroupUnavailableReason(contextItems, target);
                        if (EditorContextMenu.DrawItem(FontAwesomeIcon.ObjectGroup, target.Name,
                                enabled: unavailableReason is null, id: $"addToGroup:{target.Id:N}", tooltip: unavailableReason))
                            _ = _sceneCommands.TryAddToGroup(contextItems, target);
                    }
                }
            }
            if (contextItems.Any(static snapshot => snapshot is ObjectSnapshot { GroupId: not null })
                && EditorContextMenu.DrawItem(FontAwesomeIcon.ObjectUngroup, "Remove From Group"))
                _ = _sceneCommands.TryRemoveFromGroups(contextItems);
        }
        if (hasGroups && EditorContextMenu.DrawItem(FontAwesomeIcon.ObjectUngroup, "Ungroup"))
            _ = _sceneCommands.TryUngroupItems(contextItems);
        EditorContextMenu.DrawSeparator();
    }

    private void DrawGroupContextMenu(SceneGroupSnapshot group, IReadOnlyList<SceneItemSnapshot> contextItems)
    {
        ObjectSnapshot[] members = _sceneState.GetEditorSceneData().Objects.Where(snapshot => snapshot.GroupId == group.Id).ToArray();
        SceneSelectionMenu.DrawChildren(_interaction, members);
        EditorContextMenu.DrawSeparator();
        DrawSceneItemClipboardActions(contextItems);
        string? unavailableReason = _sceneCommands.GetPasteIntoGroupUnavailableReason(group);
        bool canPaste = unavailableReason is null && _objectClipboard.CanPasteObjects(requireObjects: true);
        if (EditorContextMenu.DrawItem(FontAwesomeIcon.Paste, "Paste into Group", enabled: canPaste,
                tooltip: unavailableReason ?? (canPaste
                    ? "Place clipboard objects in this group without moving them. Copied folders and groups are not retained."
                    : "Clipboard does not contain Intoner objects.")))
            _ = _sceneCommands.PasteObjectsIntoGroup(group);
        DrawSceneItemDuplicateAction(contextItems);
        EditorContextMenu.DrawSeparator();

        if (EditorContextMenu.DrawItem(FontAwesomeIcon.LayerGroup, "Save Group to Library",
                enabled: _sceneCommands.TryGetPrefabSaveContext(members.Length, out _)))
            _libraryDialogs.OpenSaveGroupAsPrefabDialog(group, members.Length);

        DrawSceneItemDestinationMenu(group, contextItems);
        if (EditorContextMenu.DrawItem(FontAwesomeIcon.Edit, "Rename Group"))
        {
            _interaction.OpenDialog(EditorDialog.Request.TextInput("group-rename", "Rename Group", "Rename",
                input => _historyCoordinator.TryApplySceneChanges(SceneHistoryKind.Organization, "Rename Group",
                    [group], [group with { Name = input.Trim() }], [group.Id])) with
            {
                InitialValue = group.Name, Placeholder = "group name", Icon = FontAwesomeIcon.ObjectGroup,
                Accent = EditorColors.GroupAccent,
                Validate = input => string.IsNullOrWhiteSpace(input) ? "Enter a group name." : null,
            });
        }
        EditorContextMenu.DrawSeparator();
        DrawSceneItemVisibilityActions(contextItems);
        EditorContextMenu.DrawSeparator();
        if (EditorContextMenu.DrawItem(FontAwesomeIcon.ObjectUngroup, "Ungroup"))
            _ = _sceneCommands.TryUngroupItems(contextItems);
        DrawSceneItemDeleteAction(contextItems);
    }

    private void DrawSceneItemContextMenu(
        SceneItemSnapshot invokedItem,
        IReadOnlyList<SceneItemSnapshot> contextItems)
    {
        if (invokedItem is SceneGroupSnapshot group)
        {
            DrawGroupContextMenu(group, contextItems);
            return;
        }
        if (invokedItem is ObjectSnapshot)
        {
            List<ObjectSnapshot> selectedObjects = contextItems.OfType<ObjectSnapshot>().ToList();
            DrawSceneItemDestinationMenu(invokedItem, contextItems);
            bool canUnassignCollection = SceneEditorCommands.HasAnyObjectCollectionAssignment(selectedObjects);
            string unassignCollectionLabel = selectedObjects.Count == 1
                ? "Remove from Collection"
                : "Remove from Collections";
            if (EditorContextMenu.DrawItem(
                    FontAwesomeIcon.Unlink,
                    unassignCollectionLabel,
                    enabled: canUnassignCollection,
                    tooltip: canUnassignCollection
                        ? null
                        : "The selected objects have no collection assignment")
                && canUnassignCollection)
            {
                _sceneCommands.UnassignObjectCollections(selectedObjects);
            }
        }

        if (invokedItem is DisplaySnapshot
            && EditorContextMenu.DrawItem(FontAwesomeIcon.Running, SceneItemPresentation.MoveToPlayerLabel(contextItems),
                enabled: _sceneState.GetEditorSceneData().CanMoveToPlayer(contextItems)))
            _ = _historyCoordinator.TryMoveItemsToPlayer(contextItems);

        EditorContextMenu.DrawSeparator();

        DrawSceneItemVisibilityActions(contextItems);
        EditorContextMenu.DrawSeparator();
        DrawSceneItemDuplicateAction(contextItems);
        DrawSceneItemClipboardActions(contextItems);
        EditorContextMenu.DrawSeparator();

        if (invokedItem is ObjectSnapshot)
            DrawGroupContextActions(contextItems);

        DrawSceneItemDeleteAction(contextItems);
    }

    private void DrawSceneItemVisibilityActions(IReadOnlyList<SceneItemSnapshot> contextItems)
    {
        bool allVisible = contextItems.All(static item => item.Visible);
        bool nextVisible = !allVisible;
        if (EditorContextMenu.DrawItem(
                nextVisible ? FontAwesomeIcon.Eye : FontAwesomeIcon.EyeSlash,
                ResolveContextActionTitle(nextVisible ? "Show" : "Hide", contextItems)))
        {
            _ = _sceneCommands.TrySetSceneItemsVisibleWithHistory(contextItems, nextVisible);
        }

        bool allLocked = contextItems.All(static item => item.Locked);
        bool nextLocked = !allLocked;
        if (EditorContextMenu.DrawItem(
                nextLocked ? FontAwesomeIcon.Lock : FontAwesomeIcon.Unlock,
                ResolveContextActionTitle(nextLocked ? "Lock" : "Unlock", contextItems)))
        {
            _ = _sceneCommands.TrySetSceneItemsLockedWithHistory(contextItems, nextLocked);
        }
    }

    private void DrawSceneItemDuplicateAction(IReadOnlyList<SceneItemSnapshot> contextItems)
    {
        if (EditorContextMenu.DrawItem(
                FontAwesomeIcon.Copy,
                ResolveContextActionTitle("Duplicate", contextItems)))
        {
            _ = _historyCoordinator.TryDuplicateSceneItems(contextItems);
        }
    }

    private void DrawSceneItemClipboardActions(IReadOnlyList<SceneItemSnapshot> contextItems)
    {
        bool canCopyObjects = contextItems.All(static item => item is ObjectSnapshot or SceneGroupSnapshot);
        if (EditorContextMenu.DrawItem(
                FontAwesomeIcon.Copy,
                ResolveContextActionTitle("Copy", contextItems, objects: true),
                enabled: canCopyObjects)
            && canCopyObjects)
        {
            _ = _objectClipboard.CopyObjects(contextItems);
        }

        if (EditorContextMenu.DrawItem(
                FontAwesomeIcon.Cut,
                ResolveContextActionTitle("Cut", contextItems, objects: true),
                enabled: canCopyObjects)
            && canCopyObjects)
        {
            _ = _sceneCommands.CutObjectsToClipboard(contextItems);
        }
    }

    private void DrawSceneItemDeleteAction(IReadOnlyList<SceneItemSnapshot> contextItems)
    {
        if (EditorContextMenu.DrawItem(
                FontAwesomeIcon.Trash,
                ResolveContextActionTitle("Delete", contextItems),
                color: ThemeColors.DimRed))
        {
            _ = _historyCoordinator.TryRemoveSceneItems(contextItems);
        }
    }

    private static string ResolveContextActionTitle(string action, IReadOnlyList<SceneItemSnapshot> items, bool objects = false)
    {
        if (SceneGroupUtility.ResolveSelectedGroup(items) is not null)
            return $"{action} Group";
        if (objects && items.All(static item => item is ObjectSnapshot))
            return items.Count == 1 ? $"{action} Object" : $"{action} Objects";
        return SceneEditorCommands.ResolveSceneItemActionTitle(action, items.Count);
    }

    private void DrawSceneItemDestinationMenu(
        SceneItemSnapshot invokedObject,
        IReadOnlyList<SceneItemSnapshot> selectedObjects)
    {
        if (selectedObjects.Any(static item => item is not (ObjectSnapshot or SceneGroupSnapshot)))
            return;
        Guid? owner = ObjectFolderUtility.GetItemLayoutId(invokedObject);
        using EditorContextMenu.SubMenuScope assignFolder = EditorContextMenu.BeginSubMenu(
            $"placedObjectDestination:{invokedObject.Id}",
            FontAwesomeIcon.FolderOpen,
            "Move To");
        if (!assignFolder)
        {
            return;
        }

        string? selectedFolder = selectedObjects.All(item => ObjectFolderUtility.GetItemLayoutId(item) == owner)
            ? ObjectFolderUtility.GetCommonFolderPath(selectedObjects) : null;
        IReadOnlyList<string> localFolders = _sceneView.GetPlacedFolders(owner);
        if (localFolders.Count > 0)
        {
            using var folderIds = ImRaii.PushId("currentLayoutFolders");
            FolderSelectionMenu.DrawPaths(localFolders, selectedFolder,
                folder => SelectDestination(owner, folder));
            EditorContextMenu.DrawSeparator();
        }

        ObjectDestinationMenu.Draw(
            _layoutManager.GetEnabledLayouts(),
            _sceneView.GetPlacedFolders,
            owner,
            selectedFolder,
            SelectDestination);

        void SelectDestination(Guid? layoutId, string folderPath)
            => _ = _sceneCommands.TrySetObjectDestinationWithHistory(selectedObjects, layoutId, folderPath);
    }

    private SceneListRow.ColorMarker? GetPlacedObjectColorMarker(ObjectData model)
    {
        const float epsilon = 0.001f;
        switch (model)
        {
            case BgObjectModel bg when !NumericsUtility.IsNearlyEqual(bg.DyeColor, Vector4.One, epsilon):
                return RgbMarker(bg.DyeColor, "Dye Color");

            case FurnitureModel furniture when furniture.Color.UseCustomColor:
                Vector4 color = furniture.Color.CustomColor;
                var rgb = ColorUtility.ToOpaqueByteColor(color);
                string label = $"{rgb.R}, {rgb.G}, {rgb.B}";
                return new(ColorUtility.ClampOpaqueNormalizedColor(color), label, $"Custom Color: {label}");

            case FurnitureModel furniture when furniture.Color.StainId != 0:
                var stain = FurnitureStainSelector.Find(_furnitureStainService.GetStains(), furniture.Color.StainId);
                string finish = stain.IsMetallic ? "glossy" : "matte";
                return new(stain.PreviewColor, $"{stain.Id:000} | {stain.Name}", $"Stain {stain.Id:000}: {stain.Name} ({finish})");

            case LightModel light when !NumericsUtility.IsNearlyEqual(light.Color, LightModel.DefaultColor, epsilon):
                return RgbMarker(new(light.GetDisplayColor(), 1f), "Light Color");

            default:
                return null;
        }

        static SceneListRow.ColorMarker RgbMarker(Vector4 color, string title)
        {
            string label = $"{color.X:0.##}, {color.Y:0.##}, {color.Z:0.##}";
            return new(ColorUtility.ClampOpaqueNormalizedColor(color), label, $"{title}: {label}");
        }
    }

    internal EditorIconButton.Item MoveToPlayerAction(IReadOnlyList<SceneItemSnapshot> items)
        => new("objectMoveToPlayer", FontAwesomeIcon.Running,
            SceneItemPresentation.MoveToPlayerLabel(items), _sceneState.GetEditorSceneData().CanMoveToPlayer(items));

    internal EditorHeroCard.Actions GetSelectedObjectActions(SceneItemSnapshot? selected)
    {
        IReadOnlyList<SceneItemSnapshot> items = _sceneState.ResolveSelectedCurrentItems();
        bool hasSelection = items.Count > 0;
        bool canCopy = hasSelection && items.All(static item => item is ObjectSnapshot or SceneGroupSnapshot);
        bool allLocked = hasSelection && items.All(static item => item.Locked);
        _selectedActions.Clear();
        _selectedActions.Add(new("objectCutClipboard", FontAwesomeIcon.Cut, "Cut Selected", canCopy));
        _selectedActions.Add(new("objectCopyClipboard", FontAwesomeIcon.Copy, "Copy Selected", canCopy));
        _selectedActions.Add(new("objectDuplicate", FontAwesomeIcon.Copy, "Duplicate Selected", hasSelection));
        if (selected is SceneGroupSnapshot)
            _selectedActions.Add(new("groupUngroup", FontAwesomeIcon.ObjectUngroup, "Ungroup"));
        else if (selected is ObjectSnapshot)
            _selectedActions.Add(new("objectGroup", FontAwesomeIcon.ObjectGroup, "Group Objects", SceneEditorCommands.CanGroupItems(items)));
        _selectedActions.Add(MoveToPlayerAction(items));
        if (selected is SceneGroupSnapshot group)
            _selectedActions.Add(new("groupCenterPivot", FontAwesomeIcon.Crosshairs, "Center Group Pivot", !group.Locked));
        _selectedActions.Add(new("objectToggleSelectedLock", allLocked ? FontAwesomeIcon.Unlock : FontAwesomeIcon.Lock,
            allLocked ? "Unlock Selected" : "Lock Selected", hasSelection));
        _selectedActions.Add(new("objectRemoveSelected", FontAwesomeIcon.Trash, "Remove Selected", hasSelection,
            IconColor: ThemeColors.DimRed, TooltipTitleColor: ThemeColors.DimRed));
        return new EditorHeroCard.Actions(_selectedActions, _executeSelectedObjectAction);
    }

    private void ExecuteSelectedObjectAction(string id)
    {
        IReadOnlyList<SceneItemSnapshot> items = _sceneState.ResolveSelectedCurrentItems();
        if (items.Count == 0)
            return;

        switch (id)
        {
            case "objectCutClipboard":
                _ = _sceneCommands.CutObjectsToClipboard(items);
                break;
            case "objectCopyClipboard":
                _ = _objectClipboard.CopyObjects(items);
                break;
            case "objectDuplicate":
                _ = _historyCoordinator.TryDuplicateSceneItems(items);
                break;
            case "objectMoveToPlayer":
                _ = _historyCoordinator.TryMoveItemsToPlayer(items);
                break;
            case "objectToggleSelectedLock":
                _ = _sceneCommands.TrySetSceneItemsLockedWithHistory(items, !items.All(static item => item.Locked));
                break;
            case "objectRemoveSelected":
                _ = _historyCoordinator.TryRemoveSceneItems(items);
                break;
            case "groupCenterPivot":
                if (items.FirstOrDefault(item => item.Id == _interaction.Selection.PrimaryItemId) is SceneGroupSnapshot group)
                    _ = _sceneCommands.TryCenterGroupPivot(group);
                break;
            case "groupUngroup":
                _ = _sceneCommands.TryUngroupItems(items);
                break;
            case "objectGroup":
                _ = _sceneCommands.TryGroupItems(items);
                break;
        }
    }

}
