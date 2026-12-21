using Dalamud.Interface;
using Intoner.Displays;
using Intoner.Objects.Models;
using Intoner.Objects.Runtime;
using Intoner.Objects.UI.Services;
using Intoner.Objects.Utils;
using Intoner.Scene;

namespace Intoner.Objects.UI.Components;

internal sealed class InspectorHeader(
    ISceneInputService input,
    PlacementFixExecutor placement,
    EditorInteraction interaction,
    EditorSceneState scene,
    SceneEditorCommands commands,
    IHistoryCoordinator history)
{
    private readonly List<EditorIconButton.Item> _selectedActions = [];
    private Action<string>? _executeAction;

    public void Draw(SceneItemSnapshot? selected, bool multiple)
    {
        EditorHeroCard.Status? placementStatus = null;
        PlacementFixProposal? placementFix = null;
        if (!multiple && selected is ObjectSnapshot obj && scene.PlacementEvaluations.GetValueOrDefault(obj.Id) is { } evaluation)
        {
            placementFix = evaluation.Status == PlacementValidationStatus.Invalid && evaluation.Fixes.Count > 0
                ? evaluation.Fixes[0] : null;
            placementStatus = PlacementStatus(evaluation, placementFix);
        }

        var display = selected as DisplaySnapshot;
        bool statusActionClicked = EditorHeroCard.Draw(
            display is null ? "inspector-hero" : "display-inspector-hero",
            new EditorHeroCard.Content(
                FontAwesomeIcon.SlidersH,
                display is null ? "Edit Selected" : "Edit Display",
                display is null ? Subtitle(selected, multiple) : SceneItemPresentation.BuildDisplayStatus(display),
                ThemeColors.AccentPrimary,
                placementStatus),
            GetActions(selected));

        if (selected is not ObjectSnapshot selectedObject || !statusActionClicked || !placementFix.HasValue)
        {
            return;
        }

        interaction.CommitPendingHistory();
        _ = placement.TryApply(selectedObject, placementFix.Value);
    }

    private EditorHeroCard.Actions GetActions(SceneItemSnapshot? selected)
    {
        var items = scene.ResolveSelectedCurrentItems();
        var display = selected as DisplaySnapshot;
        bool enabled = items.Count > 0;
        bool locked = display?.Locked ?? (enabled && items.All(static item => item.Locked));
        _selectedActions.Clear();
        if (display is null)
        {
            bool canCopy = enabled && scene.HasSelectedClipboardObjects();
            _selectedActions.Add(new("objectCutClipboard", FontAwesomeIcon.Cut, "Cut Selected", canCopy));
            _selectedActions.Add(new("objectCopyClipboard", FontAwesomeIcon.Copy, "Copy Selected", canCopy));
        }
        else
        {
            bool active = input.IsActiveFor(display.Id);
            _selectedActions.Add(new("displayInteract", FontAwesomeIcon.MousePointer,
                active ? "Stop Interacting With Display" : "Interact With Display", active || input.CanActivate(display.Id), active));
        }

        _selectedActions.Add(new("objectDuplicate", FontAwesomeIcon.Copy, display is null ? "Duplicate Selected" : "Duplicate Display", enabled));
        if (display is not null)
        {
            _selectedActions.Add(new("displayVisibility", display.Visible ? FontAwesomeIcon.EyeSlash : FontAwesomeIcon.Eye,
                display.Visible ? "Hide Display" : "Show Display"));
            AddLock(locked ? "Unlock Display" : "Lock Display");
        }
        else if (selected is SceneGroupSnapshot)
            _selectedActions.Add(new("groupUngroup", FontAwesomeIcon.ObjectUngroup, "Ungroup"));
        else if (selected is ObjectSnapshot)
            _selectedActions.Add(new("objectGroup", FontAwesomeIcon.ObjectGroup, "Group Objects", SceneEditorCommands.CanGroupItems(items)));

        _selectedActions.Add(new("objectMoveToPlayer", FontAwesomeIcon.Running,
            SceneItemPresentation.MoveToPlayerLabel(items), scene.GetEditorSceneData().CanMoveToPlayer(items)));
        if (selected is SceneGroupSnapshot group)
            _selectedActions.Add(new("groupCenterPivot", FontAwesomeIcon.Crosshairs, "Center Group Pivot", !group.Locked));
        if (display is null)
            AddLock(locked ? "Unlock Selected" : "Lock Selected");
        _selectedActions.Add(new("objectRemoveSelected", FontAwesomeIcon.Trash, display is null ? "Remove Selected" : "Remove Display", enabled,
            IconColor: ThemeColors.DimRed, TooltipTitleColor: ThemeColors.DimRed));
        return new(_selectedActions, _executeAction ??= Execute);

        void AddLock(string label) => _selectedActions.Add(new("objectToggleSelectedLock", locked ? FontAwesomeIcon.Unlock : FontAwesomeIcon.Lock,
            label, enabled));
    }

    private void Execute(string id)
    {
        IReadOnlyList<SceneItemSnapshot> items = scene.ResolveSelectedCurrentItems();
        if (items.Count == 0)
            return;

        var primary = interaction.Selection.Items.Primary is { } primaryId ? scene.GetEditorSceneData().FindCurrentItem(primaryId) : null;
        if (primary is DisplaySnapshot display)
        {
            if (string.Equals(id, "displayInteract", StringComparison.Ordinal))
            {
                if (input.IsActiveFor(display.Id))
                    input.Deactivate();
                else
                    _ = input.TryActivate(display.Id, EditorInputUtility.CaptureScenePointerButtons(includeAuxiliaryButtons: true));
                return;
            }

            if (items.Count > 1 && !string.Equals(id, "objectMoveToPlayer", StringComparison.Ordinal))
                items = [display];
        }

        switch (id)
        {
            case "displayVisibility" when primary is DisplaySnapshot target:
                _ = commands.TrySetSceneItemsVisibleWithHistory(items, !target.Visible);
                break;
            case "objectCutClipboard":
                _ = commands.CopySelection(items, cut: true);
                break;
            case "objectCopyClipboard":
                _ = commands.CopySelection(items, cut: false);
                break;
            case "objectDuplicate":
                _ = history.TryDuplicateSceneItems(items);
                break;
            case "objectMoveToPlayer":
                _ = history.TryMoveItemsToPlayer(items);
                break;
            case "objectToggleSelectedLock":
                _ = commands.TrySetSceneItemsLockedWithHistory(items, !items.All(static item => item.Locked));
                break;
            case "objectRemoveSelected":
                _ = history.TryRemoveSceneItems(items);
                break;
            case "groupCenterPivot":
                if (primary is SceneGroupSnapshot group)
                    _ = commands.TryCenterGroupPivot(group);
                break;
            case "groupUngroup":
                _ = commands.TryUngroupItems(items);
                break;
            case "objectGroup":
                _ = commands.TryGroupItems(items);
                break;
        }
    }

    private string Subtitle(SceneItemSnapshot? selected, bool multiple)
    {
        if (selected is null)
        {
            return "No selection";
        }

        if (interaction.Selection.Items.Count == 1)
        {
            return $"{(selected is ObjectSnapshot snapshot ? snapshot.Kind.GetDisplayName() : "Group")} | {selected.Name}";
        }

        return !multiple ? $"{interaction.Selection.Items.Count} selected | primary {selected.Name}" : $"{interaction.Selection.Items.Count} selected";
    }

    private static EditorHeroCard.Status PlacementStatus(PlacementEvaluation evaluation, PlacementFixProposal? fix)
    {
        var (icon, accent) = evaluation.Status switch
        {
            PlacementValidationStatus.Valid   => (FontAwesomeIcon.CheckCircle, ThemeColors.AccentGreen),
            PlacementValidationStatus.Invalid => (FontAwesomeIcon.ExclamationTriangle, EditorColors.HousingPlacementInvalid),
            _                                 => (FontAwesomeIcon.QuestionCircle, ThemeColors.AccentYellow),
        };
        var messageColor = evaluation.Status == PlacementValidationStatus.Invalid
            ? ThemeColors.WithAlpha(accent, 0.95f) : ThemeColors.TextDisabled;
        return new(icon, "Housing Placement", PlacementSummary(evaluation), accent, messageColor,
            fix.HasValue ? FixAction(fix.Value) : null);
    }

    private static EditorHeroCard.StatusAction FixAction(PlacementFixProposal fix)
    {
        var (icon, accent) = fix.Kind switch
        {
            PlacementFixKind.SnapToSurface         => (FontAwesomeIcon.ArrowDown, ThemeColors.AccentBlue),
            PlacementFixKind.MoveToPlayerPlacement => (FontAwesomeIcon.Running, ThemeColors.AccentGreen),
            PlacementFixKind.ClearAttachmentParent => (FontAwesomeIcon.Unlink, ThemeColors.AccentYellow),
            _                                      => (FontAwesomeIcon.Magic, ThemeColors.AccentPrimary),
        };
        return new(icon, fix.Label, fix.Description, accent);
    }

    private static string PlacementSummary(PlacementEvaluation evaluation)
    {
        if (!string.IsNullOrWhiteSpace(evaluation.Message))
        {
            return evaluation.Message;
        }

        if (evaluation.Issues.Count > 0)
        {
            return evaluation.Issues[0].Message;
        }

        return evaluation.Status switch
        {
            PlacementValidationStatus.Valid   => "Placement satisfies the current housing rules.",
            PlacementValidationStatus.Invalid => "Placement does not satisfy the current housing rules.",
            _                                 => "Placement status is not available.",
        };
    }
}
