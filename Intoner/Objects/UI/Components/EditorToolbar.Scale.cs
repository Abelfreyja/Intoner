using Dalamud.Interface;
using Intoner.Objects.Models;
using Intoner.Objects.UI.Components;
using System.Numerics;

namespace Intoner.Objects.UI;

internal sealed partial class EditorToolbar
{
    private static readonly EditorContextMenu.OptionsMenu ScaleOptions = new("##objectScaleOptions", FontAwesomeIcon.CompressArrowsAlt, "Scale", 280f);
    private const string ScaleAnchorLabel = "Anchored Scaling";
    private const string UniformScalingDescription = "Scale all axes proportionally. Group and multiple object selections always scale uniformly.";
    private const string AnchoredScalingDescription = "Resize from one side while keeping the other side in place.";
    private const float OptionHintSpacing = 2f;
    private bool _scaleUniformRequired;
    private string _scaleUnavailableReason = string.Empty;

    private IntonerTooltipKeyHint? UniformScaleHint => IntonerTooltipKeyHint.HoldOverride(
        _shortcuts.GetGesture(EditorShortcuts.InvertUniformScaling), _gizmo.Settings.UniformScaling,
        _scaleUniformRequired ? "to scale one axis on single objects" : "to scale one axis",
        _scaleUniformRequired ? "to scale all axes on single objects" : "to scale all axes");

    private IntonerTooltipKeyHint? AnchoredScaleHint => IntonerTooltipKeyHint.HoldOverride(
        _shortcuts.GetGesture(EditorShortcuts.InvertScaleAnchor), _gizmo.Settings.AnchoredScaling, "to scale from the center", "to anchor scaling");

    private void DrawScaleOptionsPopup()
    {
        Vector4 accent = EditorColors.TransformModeAccent(GizmoTransformMode.Scale);
        using var popup = ScaleOptions.Begin(accent);

        if (!popup)
        {
            return;
        }

        if (EditorContextMenu.DrawOption(FontAwesomeIcon.Link, EditorShortcuts.InvertUniformScaling.Name, _gizmo.Settings.UniformScaling,
                accent, enabled: _gizmo.CanToggleUniformScaling, tooltip: UniformScalingDescription))
            _gizmo.ToggleUniformScaling();

        IntonerTooltipContent.KeyHint(UniformScaleHint, accent, OptionHintSpacing);
        EditorContextMenu.DrawSeparator();

        if (EditorContextMenu.DrawOption(FontAwesomeIcon.Anchor, ScaleAnchorLabel, _gizmo.Settings.AnchoredScaling, accent, tooltip: AnchoredScalingDescription))
            _gizmo.Settings.AnchoredScaling = !_gizmo.Settings.AnchoredScaling;

        IntonerTooltipContent.KeyHint(AnchoredScaleHint, accent, OptionHintSpacing);
    }

    private void DrawScaleToolbarTooltip()
    {
        string description = _scaleUnavailableReason;

        if (description.Length == 0 && _gizmo.Scaling.AnchorUnavailable)
        {
            description = "The last scale edit was not applied because physical bounds were unavailable.";
        }

        List<IntonerTooltipKeyHint> keyHints = new(3) { GizmoModeKeyHints[0] };

        if (AnchoredScaleHint is { } anchorHint)
        {
            keyHints.Add(anchorHint);
        }

        if (UniformScaleHint is { } uniformHint)
        {
            keyHints.Add(uniformHint);
        }

        EditorToolbarTooltip.Draw(ScaleOptions.Icon, ScaleOptions.Title,
            EditorColors.TransformModeAccent(GizmoTransformMode.Scale),
            [new("Left click", "Toggle scale gizmo"), new("Right click", "Open options")],
            [new(FontAwesomeIcon.Link, EditorShortcuts.InvertUniformScaling.Name, _gizmo.Settings.UniformScaling),
                new(FontAwesomeIcon.Anchor, ScaleAnchorLabel, _gizmo.Settings.AnchoredScaling)],
            keyHints, description);
    }
}
