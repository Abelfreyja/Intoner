using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Intoner.Objects.Models;
using Intoner.Objects.UI.Components;
using Intoner.Objects.Utils;
using Intoner.Scene;
using System.Numerics;

namespace Intoner.Objects.UI;

internal sealed partial class EditorToolbar
{
    private const string TransformSnapPopupId = "##objectTransformSnapPopup";
    private const float TransformSnapPopupSectionSpacing = 4f;
    private const float TransformSnapStepEqualityTolerance = 0.0001f;
    private static readonly SnapField PositionSnap = new("Position", FontAwesomeIcon.ArrowsAlt,
        GizmoTransformMode.Translation, new(0.001f, 1000f, 0.005f));
    private static readonly SnapField RotationSnap = new("Rotation", FontAwesomeIcon.SyncAlt,
        GizmoTransformMode.Rotation, new(0.01f, 360f, 0.10f));
    private static readonly SnapField ScaleSnap = new("Scale", FontAwesomeIcon.CompressArrowsAlt,
        GizmoTransformMode.Scale, new(0.001f, 10f, 0.005f));

    private void DrawTransformSnapToolbarButton(ToolbarSurfaceMode mode)
    {
        SceneTransformSnapSettings settings = _gizmo.Settings.TransformSnapSettings;
        var accent = ThemeColors.AccentPrimary;
        DrawHeaderActionButton(
            "##objectGizmoSnap",
            FontAwesomeIcon.BorderAll,
            "Snap",
            string.Empty,
            IsTransformSnapPopupOpen(),
            ToggleAllTransformSnapModes,
            settings.PositionEnabled || settings.RotationEnabled || settings.ScaleEnabled ? accent : null,
            useNeutralHoverFill: true,
            hoverBorderColor: accent,
            drawBackground: DrawTransformSnapToolbarButtonBackground,
            drawTooltip: DrawTransformSnapToolbarTooltip,
            mode: mode);

        if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
        {
            ImGui.OpenPopup(TransformSnapPopupId);
        }

        var anchorMin = ImGui.GetItemRectMin();
        var anchorMax = ImGui.GetItemRectMax();
        DrawTransformSnapPopup(anchorMin, anchorMax);
    }

    private void DrawTransformSnapToolbarButtonBackground(ImDrawListPtr drawList, Vector2 min, Vector2 max, bool hovered, bool active)
    {
        SceneTransformSnapSettings settings = _gizmo.Settings.TransformSnapSettings;
        float peakAlpha = hovered ? 0.38f : 0.31f;
        if (active)
        {
            peakAlpha = 0.44f;
        }
        DrawToolbarStateBands(drawList, min, max,
            [
                (PositionSnap.Accent, settings.PositionEnabled),
                (RotationSnap.Accent, settings.RotationEnabled),
                (ScaleSnap.Accent, settings.ScaleEnabled),
            ], peakAlpha);
    }

    private void DrawTransformSnapToolbarTooltip()
    {
        SceneTransformSnapSettings settings = _gizmo.Settings.TransformSnapSettings;
        EditorToolbarTooltip.Draw(
            FontAwesomeIcon.BorderAll,
            "Transform Snap",
            ThemeColors.AccentPrimary,
            [
                new("Left click", "Toggle all modes"),
                new("Right click", "Open options"),
            ],
            [
                PositionSnap.Status(settings.PositionEnabled, settings.PositionStep),
                RotationSnap.Status(settings.RotationEnabled, settings.RotationStepDegrees),
                ScaleSnap.Status(settings.ScaleEnabled, settings.ScaleStep),
                new(FontAwesomeIcon.MousePointer, "Surface dragging", settings.PositionDragEnabled, Accent: PositionSnap.Accent),
            ],
            [new IntonerTooltipKeyHint(GizmoInputUtility.PrecisionSnapModifier, "to invert snapping while dragging")]);
    }

    private void DrawTransformSnapPopup(Vector2 anchorMin, Vector2 anchorMax)
    {
        if (!IsTransformSnapPopupOpen())
        {
            return;
        }

        var scale = ImGuiHelpers.GlobalScale;
        var accent = ThemeColors.AccentPrimary;
        var popupWidth = 300f * scale;
        ImGui.SetNextWindowPos(new Vector2(anchorMin.X, anchorMax.Y + (8f * scale)), ImGuiCond.Appearing);
        ImGui.SetNextWindowSize(new Vector2(popupWidth, 0f), ImGuiCond.Appearing);
        ImGui.SetNextWindowSizeConstraints(new Vector2(popupWidth, 0f), new Vector2(popupWidth, float.MaxValue));

        using var popupStyle = EditorContextMenu.PushStyle();
        using var windowRounding = ImRaii.PushStyle(ImGuiStyleVar.WindowRounding, 12f * scale);
        using var popupBg = ImRaii.PushColor(ImGuiCol.PopupBg, ThemeColors.WithAlpha(_editorOverlayLayer.BackgroundColor, 0.98f));
        using var popupBorder = ImRaii.PushColor(ImGuiCol.Border, ThemeColors.WithAlpha(accent, 0.42f));

        using var popup = ImRaii.Popup(TransformSnapPopupId, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        if (!popup)
        {
            return;
        }

        SceneTransformSnapSettings settings = _gizmo.Settings.TransformSnapSettings;
        SceneTransformSnapSettings defaults = GizmoSettings.DefaultTransformSnapSettings;
        float spacing = EditorLayout.Scaled(6f);

        if (PositionSnap.DrawToggle(settings.PositionEnabled))
            settings = settings with { PositionEnabled = !settings.PositionEnabled };

        ImGui.SameLine(0f, spacing);

        if (RotationSnap.DrawToggle(settings.RotationEnabled))
            settings = settings with { RotationEnabled = !settings.RotationEnabled };

        ImGui.SameLine(0f, spacing);

        if (ScaleSnap.DrawToggle(settings.ScaleEnabled))
            settings = settings with { ScaleEnabled = !settings.ScaleEnabled };

        ImGui.SameLine(0f, spacing);

        if (DrawTransformSnapActionButton("transformSnapDraggingToggle", FontAwesomeIcon.LocationArrow, PositionSnap.Accent,
                settings.PositionDragEnabled, "Toggle snapping for object dragging (based on position snap value)"))
            settings = settings with { PositionDragEnabled = !settings.PositionDragEnabled };

        ImGui.SameLine(0f, spacing);

        if (DrawTransformSnapActionButton("transformSnapReset", FontAwesomeIcon.Undo, ThemeColors.DimRed, false,
                "Reset snap settings to defaults", useAccentWhenInactive: true))
            settings = defaults;

        if (PositionSnap.DrawStep(settings.PositionEnabled, settings.PositionStep, defaults.PositionStep) is { } position)
            settings = settings with { PositionStep = position };

        if (RotationSnap.DrawStep(settings.RotationEnabled, settings.RotationStepDegrees, defaults.RotationStepDegrees) is { } rotation)
            settings = settings with { RotationStepDegrees = rotation };

        if (ScaleSnap.DrawStep(settings.ScaleEnabled, settings.ScaleStep, defaults.ScaleStep) is { } scaleStep)
            settings = settings with { ScaleStep = scaleStep };

        _gizmo.Settings.TransformSnapSettings = settings;

        ImGuiHelpers.ScaledDummy(TransformSnapPopupSectionSpacing);
        DrawTransformSnapFooter();
    }

    private sealed class SnapField(string title, FontAwesomeIcon icon, GizmoTransformMode mode, FloatDragSettings drag)
    {
        private readonly string _id = $"transformSnap{title}";
        private readonly string _toggleId = $"transformSnap{title}Toggle";
        private readonly string _tooltip = $"Toggle {title.ToLowerInvariant()} snap";
        private readonly string _rowId = $"##transformSnap{title}Row";
        private readonly string _stepId = $"##transformSnap{title}Step";
        private readonly string _decreaseId = $"-##transformSnap{title}StepDown";
        private readonly string _increaseId = $"+##transformSnap{title}StepUp";

        public Vector4 Accent => EditorColors.TransformModeAccent(mode);

        public EditorToolbarTooltipStatus Status(bool enabled, float step)
            => new(icon, title, enabled, mode == GizmoTransformMode.Rotation ? $"{step:0.###}°" : step.ToString("0.###"), Accent);

        public bool DrawToggle(bool enabled)
            => DrawTransformSnapActionButton(_toggleId, icon, Accent, enabled, _tooltip);

        public float? DrawStep(bool enabled, float step, float defaultStep)
        {
            ImGuiHelpers.ScaledDummy(TransformSnapPopupSectionSpacing);
            var card = new EditorCard(
                ThemeColors.WithAlpha(ThemeColors.ButtonDefault, enabled ? 0.28f : 0.18f),
                ThemeColors.WithAlpha(Accent, enabled ? 0.42f : 0.20f))
            {
                Padding = EditorLayout.ScaledVector(8f, 6f),
            };
            float? change = null;
            card.Draw(_id, () => change = DrawRow(step, defaultStep));
            return change;
        }

        private float? DrawRow(float step, float defaultStep)
        {
            const ImGuiTableFlags flags = ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadInnerX | ImGuiTableFlags.NoPadOuterX;
            using var table = ImRaii.Table(_rowId, 3, flags);

            if (!table)
                return null;

            float scale = ImGuiHelpers.GlobalScale;
            float iconWidth = MathF.Max(24f * scale, EditorIcon.Measure(icon).Size.X + 8f * scale);
            ImGui.TableSetupColumn("Icon", ImGuiTableColumnFlags.WidthFixed, iconWidth);
            ImGui.TableSetupColumn("Label", ImGuiTableColumnFlags.WidthFixed, 58f * scale);
            ImGui.TableSetupColumn("Value", ImGuiTableColumnFlags.WidthStretch, 1f);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            Vector2 min = ImGui.GetCursorScreenPos();
            Vector2 size = new(iconWidth - 2f * scale, ImGui.GetFrameHeight());
            ImGui.Dummy(size);
            EditorIcon.DrawCentered(ImGui.GetWindowDrawList(), icon, min, min + size, Accent);

            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(title);
            ImGui.TableNextColumn();

            float buttonWidth = 24f * scale;
            float gap = 4f * scale;
            float inputWidth = MathF.Max(40f * scale, ImGui.GetContentRegionAvail().X - 2f * (buttonWidth + gap));
            bool changed = DrawStepButton(_decreaseId, buttonWidth);
            float value = changed ? step - drag.Speed : step;

            ImGui.SameLine(0f, gap);
            ImGui.SetNextItemWidth(inputWidth);
            using var border = ImRaii.PushColor(ImGuiCol.Border, ThemeColors.WithAlpha(Accent, 0.90f));
            using var borderSize = ImRaii.PushStyle(ImGuiStyleVar.FrameBorderSize, scale);
            string format = mode == GizmoTransformMode.Rotation ? "%.2f" : "%.3f";
            changed |= ImGui.DragFloat(_stepId, ref value, drag.Speed, drag.Min, drag.Max, format);

            if (ImGui.IsItemClicked(ImGuiMouseButton.Right))
            {
                value = defaultStep;
                changed = true;
            }

            ImGui.SameLine(0f, gap);

            if (DrawStepButton(_increaseId, buttonWidth))
            {
                value += drag.Speed;
                changed = true;
            }

            if (!changed || !float.IsFinite(value))
                return null;

            value = drag.Clamp(value);
            return NumericsUtility.IsNearlyEqual(step, value, TransformSnapStepEqualityTolerance) ? null : value;
        }

        private bool DrawStepButton(string id, float width)
        {
            using var colors = ImRaii.PushColor(ImGuiCol.Button, ThemeColors.WithAlpha(ThemeColors.ButtonDefault, 0.82f))
                .Push(ImGuiCol.ButtonHovered, ThemeColors.WithAlpha(Accent, 0.14f))
                .Push(ImGuiCol.ButtonActive, ThemeColors.WithAlpha(Accent, 0.20f))
                .Push(ImGuiCol.Border, ThemeColors.WithAlpha(Accent, 0.56f));
            using var style = ImRaii.PushStyle(ImGuiStyleVar.FrameBorderSize, MathF.Max(ImGuiHelpers.GlobalScale, 1f))
                .Push(ImGuiStyleVar.FrameRounding, EditorLayout.Scaled(6f));
            return ImGui.Button(id, new Vector2(width, 0f));
        }
    }

    private static void DrawTransformSnapFooter()
    {
        IntonerTooltipContent.KeyHint("Off: hold", GizmoInputUtility.PrecisionSnapModifier, "to apply snap.");
        IntonerTooltipContent.KeyHint("On: hold", GizmoInputUtility.PrecisionSnapModifier, "to bypass snap.");
    }

    private static bool DrawTransformSnapActionButton(string id, FontAwesomeIcon icon, Vector4 accent, bool selected, string tooltip, bool useAccentWhenInactive = false)
    {
        float edge = MathF.Max(30f * ImGuiHelpers.GlobalScale, EditorIconButton.MeasureEdge(icon));
        return EditorIconButton.DrawToggle(id, icon, new Vector2(edge), selected, accent,
            useAccentWhenInactive ? accent : ThemeColors.AccentGrey, tooltip,
            style: useAccentWhenInactive ? EditorToggleIconButtonStyle.Outlined : EditorToggleIconButtonStyle.MutedOutline);
    }

    private void ToggleAllTransformSnapModes()
    {
        SceneTransformSnapSettings settings = _gizmo.Settings.TransformSnapSettings;
        bool enableAll = !(settings.PositionEnabled && settings.RotationEnabled && settings.ScaleEnabled);
        _gizmo.Settings.TransformSnapSettings = settings with
        {
            PositionEnabled = enableAll,
            RotationEnabled = enableAll,
            ScaleEnabled = enableAll,
        };
    }

    private static bool IsTransformSnapPopupOpen()
        => ImGui.IsPopupOpen(TransformSnapPopupId);
}
