using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Intoner.Displays;
using Intoner.Objects.Catalog;
using Intoner.Objects.Models;
using Intoner.Objects.UI.Components;
using Intoner.Objects.UI.Services;
using Intoner.Objects.Utils;
using Intoner.Scene;
using System.Numerics;

namespace Intoner.Objects.UI;

internal sealed class SceneItemControls
{
    private readonly IHistoryCoordinator    _historyCoordinator;
    private readonly ObjectDestinationMenu  _destinations;
    private readonly EditorInteraction      _interaction;
    private readonly EditorSceneState       _sceneState;
    private readonly SceneEditorCommands    _sceneCommands;
    private readonly SceneListRow           _sceneListRow;
    private readonly IFurnitureStainService _furnitureStainService;
    private readonly LibraryDialogs         _libraryDialogs;

    public SceneItemControls(
        IHistoryCoordinator historyCoordinator,
        EditorInteraction interaction,
        EditorSceneState sceneState,
        SceneEditorCommands sceneCommands,
        SceneListRow sceneListRow,
        IFurnitureStainService furnitureStainService,
        ObjectDestinationMenu destinations,
        LibraryDialogs libraryDialogs)
    {
        _historyCoordinator    = historyCoordinator;
        _destinations          = destinations;
        _interaction           = interaction;
        _sceneState            = sceneState;
        _sceneCommands         = sceneCommands;
        _sceneListRow          = sceneListRow;
        _furnitureStainService = furnitureStainService;
        _libraryDialogs        = libraryDialogs;
    }

    internal SceneListRow.RowGeometry DrawDisplayListEntry(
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
            Selected = _interaction.Selection.Items.Includes(display.Id),
        };
        return DrawItemRow(display, row, rowMetrics, selectableRowOrder);
    }

    internal SceneListRow.RowGeometry DrawPlacedObjectCard(
        ObjectSnapshot snapshot,
        bool isActive,
        IReadOnlyList<Guid> selectableRowOrder,
        SceneListRow.Metrics rowMetrics,
        int depth = 0)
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
            Selected = _interaction.Selection.Items.Includes(snapshot.Id),
            ColorMarker = GetPlacedObjectColorMarker(snapshot.Model),
        };
        return DrawItemRow(snapshot, row, rowMetrics, selectableRowOrder, depth);
    }

    private SceneListRow.RowGeometry DrawItemRow(SceneItemSnapshot snapshot, SceneListRow.Item row,
        SceneListRow.Metrics rowMetrics, IReadOnlyList<Guid> selectableRowOrder, int depth = 0)
    {
        var interaction = _sceneListRow.DrawItem(row, rowMetrics, (Controls: this, Snapshot: snapshot),
            static context => context.Controls.DrawSceneItemContextMenu(context.Snapshot), depth);
        HandleSceneListSelection(snapshot, interaction.Clicked, selectableRowOrder);

        return new SceneListRow.RowGeometry(interaction.Min, interaction.Max);
    }

    private void HandleSceneListSelection(SceneItemSnapshot snapshot, bool clicked, IReadOnlyList<Guid> rowOrder)
    {
        if (clicked && !snapshot.Locked)
            SceneListRow.Select(_interaction.Selection.Items, snapshot.Id, rowOrder);
    }

    internal SceneListRow.FolderResult DrawGroupRow(PlacedTreeNode node, SceneListRow.Metrics metrics,
        IReadOnlyList<Guid> rowOrder, bool collapsed, int depth)
    {
        SceneGroupSnapshot group = node.SceneGroup!;
        SceneListRow.Folder row = new()
        {
            Id = node.RowId, Name = node.DisplayLabel, Detail = node.Detail, Status = node.Status,
            Accent = node.Accent, TypeIcon = FontAwesomeIcon.ObjectGroup, TypeLabel = "Group",
            ChildCount = node.MemberCount, Collapsed = collapsed, Selectable = true,
            Selected = _interaction.Selection.Items.Includes(group.Id),
            Locked = group.Locked,
        };
        SceneListRow.FolderResult result = _sceneListRow.DrawFolder(row, metrics, (Controls: this, Group: group),
            static context => context.Controls.DrawSceneItemContextMenu(context.Group), node.Actions, depth: depth);
        HandleSceneListSelection(group, result.Clicked, rowOrder);
        return result;
    }

    private void DrawGroupContextActions(IReadOnlyList<SceneItemSnapshot> contextItems)
    {
        if (EditorContextMenu.DrawItem(FontAwesomeIcon.ObjectGroup, "Group Objects",
                enabled: SceneEditorCommands.CanGroupItems(contextItems)))
            _ = _sceneCommands.TryGroupItems(contextItems);

        if (contextItems.Count > 0 && contextItems.All(static item => item is ObjectSnapshot))
        {
            IReadOnlyList<SceneGroupSnapshot> targets = _sceneState.GetEditorSceneData().Groups.Items;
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
    }

    private void DrawSceneItemContextMenu(SceneItemSnapshot invokedItem)
    {
        var selection = _interaction.Selection.Items;
        if (!invokedItem.Locked && ImGui.IsWindowAppearing())
            selection.TrySelectForContextMenu(invokedItem.Id);

        SceneGroupSnapshot? group = invokedItem as SceneGroupSnapshot;
        var members = group is null ? [] : _sceneState.GetEditorSceneData().Groups.Members(group.Id);
        IReadOnlyList<SceneItemSnapshot> contextItems = selection.Includes(invokedItem.Id)
            ? _sceneState.ResolveSelectedCurrentItems() : [];
        if (contextItems.Count == 0)
            contextItems = [.. members, invokedItem];

        SceneListRow.DrawContextActions(
            selection: group is null ? null : () => SceneSelectionMenu.DrawChildren(_interaction.Selection, members),
            clipboard: () => DrawSceneItemClipboardActions(contextItems, group),
            organize: () =>
            {
                if (group is not null)
                    DrawGroupOrganization(group, contextItems, members.Count);
                else if (invokedItem is ObjectSnapshot snapshot)
                    DrawObjectOrganization(snapshot, contextItems);
                else if (invokedItem is DisplaySnapshot
                    && EditorContextMenu.DrawItem(FontAwesomeIcon.Running, SceneItemPresentation.MoveToPlayerLabel(contextItems),
                        enabled: _sceneState.GetEditorSceneData().CanMoveToPlayer(contextItems)))
                    _ = _historyCoordinator.TryMoveItemsToPlayer(contextItems);
            },
            state: () => DrawSceneItemVisibilityActions(contextItems),
            removal: () =>
            {
                if (invokedItem is not DisplaySnapshot && contextItems.Any(static item => item is SceneGroupSnapshot)
                    && EditorContextMenu.DrawItem(FontAwesomeIcon.ObjectUngroup, "Ungroup"))
                    _ = _sceneCommands.TryUngroupItems(contextItems);
                DrawSceneItemDeleteAction(contextItems);
            });
    }

    private void DrawGroupOrganization(SceneGroupSnapshot group, IReadOnlyList<SceneItemSnapshot> contextItems, int memberCount)
    {
        if (EditorContextMenu.DrawItem(FontAwesomeIcon.LayerGroup, "Save Group to Library",
                enabled: _sceneCommands.TryGetPrefabSaveContext(memberCount, out _)))
            _libraryDialogs.OpenSaveGroupAsPrefabDialog(group, memberCount);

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
    }

    private void DrawObjectOrganization(ObjectSnapshot snapshot, IReadOnlyList<SceneItemSnapshot> contextItems)
    {
        DrawSceneItemDestinationMenu(snapshot, contextItems);
        List<ObjectSnapshot> selectedObjects = contextItems.OfType<ObjectSnapshot>().ToList();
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

        DrawGroupContextActions(contextItems);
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

    private void DrawSceneItemClipboardActions(IReadOnlyList<SceneItemSnapshot> contextItems, SceneGroupSnapshot? group)
    {
        bool canCopyObjects = ObjectOrganizationUtility.AreAllObjects(contextItems);
        if (EditorContextMenu.DrawItem(
                FontAwesomeIcon.Copy,
                ResolveContextActionTitle("Copy", contextItems, objects: true),
                enabled: canCopyObjects))
        {
            _ = _sceneCommands.CopySelection(contextItems, cut: false);
        }

        if (EditorContextMenu.DrawItem(
                FontAwesomeIcon.Cut,
                ResolveContextActionTitle("Cut", contextItems, objects: true),
                enabled: canCopyObjects))
        {
            _ = _sceneCommands.CopySelection(contextItems, cut: true);
        }

        if (group is not null)
        {
            string? unavailableReason = _sceneCommands.GetPasteIntoGroupUnavailableReason(group);
            if (EditorContextMenu.DrawItem(FontAwesomeIcon.Paste, "Paste into Group", enabled: unavailableReason is null,
                    tooltip: unavailableReason ?? "Place clipboard objects in this group without moving them. Copied folders and groups are not retained."))
                _ = _sceneCommands.PasteObjectsIntoGroup(group);
        }

        if (EditorContextMenu.DrawItem(
                FontAwesomeIcon.Copy,
                ResolveContextActionTitle("Duplicate", contextItems)))
        {
            _ = _historyCoordinator.TryDuplicateSceneItems(contextItems);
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
        ObjectSceneItemSnapshot invokedObject,
        IReadOnlyList<SceneItemSnapshot> selectedObjects)
    {
        if (!ObjectOrganizationUtility.AreAllObjects(selectedObjects))
            return;
        string? folder = ObjectDestinationMenu.CommonFolder(selectedObjects,
            item => item is ObjectSceneItemSnapshot obj && obj.LayoutId == invokedObject.LayoutId ? obj.FolderPath : null);
        _destinations.DrawMoveTo(invokedObject.Id, invokedObject.LayoutId, folder,
            (layoutId, path) => _sceneCommands.TrySetObjectDestinationWithHistory(selectedObjects, layoutId, path));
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
}
