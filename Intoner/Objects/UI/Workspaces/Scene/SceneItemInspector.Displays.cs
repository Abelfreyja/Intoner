using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Intoner.Displays;
using Intoner.Objects.UI.Components;
using Intoner.Scene;
using Intoner.Services.Gpu;
using System.Numerics;

namespace Intoner.Objects.UI;

internal sealed partial class SceneItemInspector
{
    private readonly List<EditorIconButton.Item> _displayActions = [];

    private void DrawDisplayInspectorHero(DisplaySnapshot selected)
    {
        bool inputActive = _sceneInputService.IsActiveFor(selected.Id);
        _displayActions.Clear();
        _displayActions.Add(new("displayInteract", FontAwesomeIcon.MousePointer,
            inputActive ? "Stop Interacting With Display" : "Interact With Display",
            _sceneInputService.CanActivate(selected.Id) || inputActive, inputActive));
        _displayActions.Add(new("displayDuplicate", FontAwesomeIcon.Copy, "Duplicate Display"));
        _displayActions.Add(new("displayVisibility", selected.Visible ? FontAwesomeIcon.EyeSlash : FontAwesomeIcon.Eye,
            selected.Visible ? "Hide Display" : "Show Display"));
        _displayActions.Add(new("displayLock", selected.Locked ? FontAwesomeIcon.Unlock : FontAwesomeIcon.Lock,
            selected.Locked ? "Unlock Display" : "Lock Display"));
        _displayActions.Add(_sceneItems.MoveToPlayerAction(_sceneState.ResolveSelectedCurrentItems()));
        _displayActions.Add(new("displayRemove", FontAwesomeIcon.Trash, "Remove Display",
            IconColor: ThemeColors.DimRed, TooltipTitleColor: ThemeColors.DimRed));
        EditorHeroCard.Draw(
            "display-inspector-hero",
            new EditorHeroCard.Content(
                FontAwesomeIcon.SlidersH,
                "Edit Display",
                SceneItemPresentation.BuildDisplayStatus(selected),
                ThemeColors.AccentPrimary,
                null),
            new EditorHeroCard.Actions(_displayActions, id => ExecuteDisplayInspectorAction(selected, id)));
    }

    private void ExecuteDisplayInspectorAction(DisplaySnapshot selected, string id)
    {
        switch (id)
        {
            case "displayInteract":
                if (_sceneInputService.IsActiveFor(selected.Id))
                    _sceneInputService.Deactivate();
                else
                    _ = _sceneInputService.TryActivate(selected.Id,
                        EditorInputUtility.CaptureScenePointerButtons(includeAuxiliaryButtons: true));
                break;
            case "displayDuplicate":
                _ = _historyCoordinator.TryDuplicateSceneItems([selected]);
                break;
            case "displayVisibility":
                _ = _sceneCommands.TrySetSceneItemsVisibleWithHistory([selected], !selected.Visible);
                break;
            case "displayLock":
                _ = _sceneCommands.TrySetSceneItemsLockedWithHistory([selected], !selected.Locked);
                break;
            case "objectMoveToPlayer":
                _ = _historyCoordinator.TryMoveItemsToPlayer(_sceneState.ResolveSelectedCurrentItems());
                break;
            case "displayRemove":
                _ = _historyCoordinator.TryRemoveSceneItems([selected]);
                break;
        }
    }

    private void DrawDisplayInspectorDetails(DisplaySnapshot selected)
    {
        EditorCard.DrawRemainingSpaceScrollCard("display-inspector-details", "##displayInspectorScroll", _editorOverlayLayer, _ =>
        {
            ImGui.TextUnformatted(selected.Name);
            ImGui.TextDisabled($"Display | created {EditorTimestampFormatter.FormatFull(selected.CreatedAtUtc)}");
            ImGuiHelpers.ScaledDummy(6f);
            DrawDisplaySnapshotEditor(selected);
        });
    }


    private void DrawDisplaySnapshotEditor(DisplaySnapshot snapshot)
    {
        using var inputScope = ImRaii.PushId(_inputScope ? 1 : 0);
        using var borders = new EditorFieldFrame.InputBorders(default);
        DisplaySnapshot updated = snapshot;
        using (var commonTable = EditorPropertyTable.Begin("displayCommon"))
        {
            if (commonTable)
            {
                string name = updated.Name;
                if (EditorPropertyTable.InputText("displayName", "Name", ref name, 128))
                {
                    updated = updated with { Name = name };
                    Record("DisplayName", SceneHistoryKind.Organization, "Rename Display");
                }

                bool visible = updated.Visible;
                if (EditorPropertyTable.Checkbox("displayVisible", "Visible", ref visible))
                {
                    updated = updated with { Visible = visible };
                    Record("DisplayVisible", SceneHistoryKind.Visibility, "Change Display Visibility", immediate: true);
                }

                bool locked = updated.Locked;
                if (EditorPropertyTable.Checkbox("displayLocked", "Locked", ref locked))
                {
                    updated = updated with { Locked = locked };
                    Record("DisplayLocked", SceneHistoryKind.Organization, "Change Display Lock", immediate: true);
                }

                SceneTransform transform = _transformEditor.DrawInspectorRows(snapshot);

                if (transform != updated.Transform)
                {
                    updated = updated with { Transform = transform };
                }
            }
        }

        DrawDisplaySettings(snapshot, updated);

        void Record(string id, SceneHistoryKind kind, string title, bool immediate = false)
            => _historyCoordinator.ApplyInspectorSnapshotEdit(id, kind, title, snapshot, updated, recordImmediately: immediate);
    }

    private void DrawDisplaySettings(DisplaySnapshot original, DisplaySnapshot current)
    {
        using var table = EditorPropertyTable.Begin("displaySettings");
        if (!table)
            return;

        DisplaySettings settings = current.Settings;
        WindowsCaptureTargetDescriptor target = settings.Target;
        if (DrawDisplayCaptureTargetRow(ref target))
            Apply("DisplaySource", "Change Display Source", settings with { Target = target }, immediate: true);

        Vector2 size = settings.Size;
        if (EditorPropertyTable.FloatRow("displaySize", "Surface Size", ref size, 0.1f, 100f, dragSpeed: 0.01f))
            Apply("DisplaySize", "Resize Display", settings with { Size = size });

        Vector4 tint = settings.Tint;
        if (_models.Colors.Draw("displayTint_selected", "Tint", ref tint, out bool applied, alpha: true))
            Apply("DisplayTint", "Change Display Tint", settings with { Tint = tint }, immediate: applied);

        Vector2 cropMin = new(settings.UvRect.X, settings.UvRect.Y);
        if (EditorPropertyTable.FloatRow("displayCropMin", "Crop Min", ref cropMin, 0f, 1f, dragSpeed: 0.005f))
            Apply("DisplayCropMin", "Change Display Crop", settings with { UvRect = settings.UvRect with { X = cropMin.X, Y = cropMin.Y } });

        Vector2 cropMax = new(settings.UvRect.Z, settings.UvRect.W);
        if (EditorPropertyTable.FloatRow("displayCropMax", "Crop Max", ref cropMax, 0f, 1f, dragSpeed: 0.005f))
            Apply("DisplayCropMax", "Change Display Crop", settings with { UvRect = settings.UvRect with { Z = cropMax.X, W = cropMax.Y } });

        bool twoSided = settings.TwoSided;
        if (EditorPropertyTable.Checkbox("displayTwoSided", "Two Sided", ref twoSided))
            Apply("DisplayTwoSided", "Change Display Sides", settings with { TwoSided = twoSided }, immediate: true);

        bool useSceneDepth = settings.UseSceneDepth;
        if (EditorPropertyTable.Checkbox("displaySceneDepth", "Scene Occlusion", ref useSceneDepth))
            Apply("DisplaySceneDepth", "Change Display Occlusion", settings with { UseSceneDepth = useSceneDepth }, immediate: true);

        bool nameplatesAboveDisplay = settings.NameplatesAboveDisplay;
        if (EditorPropertyTable.Checkbox("displayNameplatesAboveDisplay", "Nameplates Above Display", ref nameplatesAboveDisplay))
            Apply("DisplayNameplateOrder", "Change Nameplate Order", settings with { NameplatesAboveDisplay = nameplatesAboveDisplay }, immediate: true);

        void Apply(string id, string title, DisplaySettings next, bool immediate = false)
        {
            settings = next;
            _historyCoordinator.ApplyInspectorSnapshotEdit(id, SceneHistoryKind.Appearance, title, original, current with { Settings = next }, immediate);
        }
    }

    private bool DrawDisplayCaptureTargetRow(ref WindowsCaptureTargetDescriptor target)
    {
        IReadOnlyList<WindowsCaptureTarget> targets = _captureTargetService.GetTargets();
        WindowsCaptureTarget resolvedTarget = default;
        bool available = target.IsConfigured && _captureTargetService.TryResolve(target, out resolvedTarget);
        string preview = "<none>";
        if (target.IsConfigured)
        {
            preview = available ? target.Name : $"{target.Name} (unavailable)";
        }

        EditorPropertyTable.NextRow("Capture Source");
        using var combo = EditorFieldFrame.Combo("##displaySource", preview);
        if (!combo)
        {
            return false;
        }

        bool changed = false;
        if (ImGui.Selectable("<none>##displaySourceNone", !target.IsConfigured))
        {
            target = new WindowsCaptureTargetDescriptor();
            changed = true;
        }

        foreach (WindowsCaptureTarget candidate in targets)
        {
            bool selected = available
                ? candidate.Handle == resolvedTarget.Handle
                  && candidate.Target.Kind == resolvedTarget.Target.Kind
                : target.HasSameCaptureSource(candidate.Target);
            string kind = SceneItemPresentation.GetDisplaySourceKind(candidate.Target);
            if (ImGui.Selectable(
                    $"[{kind}] {candidate.Target.Name}##displaySource:{candidate.Handle:X}",
                    selected))
            {
                target = candidate.Target;
                changed = true;
            }

            if (selected)
            {
                ImGui.SetItemDefaultFocus();
            }
        }

        return changed;
    }
}
