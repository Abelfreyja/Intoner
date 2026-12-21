using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Intoner.Displays;
using Intoner.Objects.Api;
using Intoner.Objects.Models;
using Intoner.Objects.UI.Components;
using Intoner.Objects.UI.Services;
using Intoner.Scene;
using System.Numerics;

namespace Intoner.Objects.UI;

internal sealed class SceneTransformEditor
{
    private readonly IHistoryCoordinator     _historyCoordinator;
    private readonly IObjectClipboardService _objectClipboard;
    private readonly Gizmo                   _gizmo;
    private (InspectorTransformTargets? Targets, SceneEditSession? Edit, SceneScaleEdit[]? ScaleEdits) _preview;
    private readonly SelectionAxisEditor<ObjectSceneItemSnapshot> _axes = new();
    private SceneItemSnapshot? _scaleStart;
    private SceneScaleEdit? _scaleEdit;

    private Vector3 _scaleInput;
    private bool _scaleAnchored;
    private bool _scaleUniform;
    private bool _scaleEdited;
    private int _scaleAxis;

    private bool InspectorUniformScaling
        => _scaleStart is { } start && _gizmo.Scaling.UsesInspectorUniform(start, _scaleAxis);

    public SceneTransformEditor(
        IHistoryCoordinator historyCoordinator,
        IObjectClipboardService objectClipboard,
        Gizmo gizmo)
    {
        _historyCoordinator = historyCoordinator;
        _objectClipboard    = objectClipboard;
        _gizmo              = gizmo;
    }

    private sealed record TransformField(ObjectTransformPart Part, FloatDragSettings Drag, Func<SceneItemSnapshot, Vector3> Read)
    {
        public string Label { get; } = Part.ToString();

        public string Title { get; } = $"Set {Part}";
        public string PivotTitle { get; } = $"Set Pivot {Part}";

        public SceneHistoryKind HistoryKind => Part == ObjectTransformPart.Position ? SceneHistoryKind.Move : SceneHistoryKind.Transform;

        public float SnapStep(SceneTransformSnapSettings settings)
        {
            (bool enabled, float step) = Part switch
            {
                ObjectTransformPart.Position => (settings.PositionEnabled, settings.PositionStep),
                ObjectTransformPart.Rotation => (settings.RotationEnabled, settings.RotationStepDegrees),
                _ => (settings.ScaleEnabled, settings.ScaleStep),
            };
            return GizmoInputUtility.IsTransformSnapActive(enabled) ? step : 0;
        }

        public SceneTransform SetPositionOrRotation(SceneTransform transform, Vector3 value)
            => Part == ObjectTransformPart.Position
                ? transform with { Position = value }
                : transform with { RotationDegrees = value };

        public (float Min, float Max) GetDragRange(InspectorSelection<ObjectSceneItemSnapshot> selection, int axis, bool uniformScale)
        {
            // limit the shared drag so objects keep their offsets at the edge of the allowed range
            float minimum = float.NegativeInfinity;
            float maximum = float.PositiveInfinity;
            foreach (ObjectSceneItemSnapshot item in selection.Items)
            {
                Vector3 start = Read(item);
                float original = start[axis];
                float lower = uniformScale && !SceneTransformMath.IsUniformScale(start)
                    ? SceneTransformMath.MinimumUniformScaleDelta(original, SceneTransformMath.MinimumUniformScaleFactor(start))
                    : MathF.Min(0f, Drag.Min - original);
                minimum = float.MaxNumber(minimum, lower);
                maximum = float.MinNumber(maximum, MathF.Max(0f, Drag.Max - original));
            }

            return (minimum, maximum);
        }
    }

    private static readonly TransformField Position = new(ObjectTransformPart.Position, new(-10000, 10000, .05f), static item => item.Transform.Position);
    private static readonly TransformField Rotation = new(ObjectTransformPart.Rotation, new(-360, 360, .5f), static item => item.Transform.RotationDegrees);
    private static readonly TransformField Scale = new(ObjectTransformPart.Scale, new(SceneTransformMath.MinimumScale, 100, .01f), static item => item.Transform.Scale);

    internal void DrawScaleClipboardRow(string id, ref Vector3 value)
        => DrawTransformClipboardRow(id, Scale, ref value);

    internal SceneTransform DrawInspectorRows(SceneItemSnapshot snapshot, bool editGroupPivot = false)
    {
        if (!ImGui.IsAnyItemActive() || _scaleStart?.Id != snapshot.Id)
        {
            EndInspectorScaleEdit();
        }

        bool display = snapshot is DisplaySnapshot;
        string target = snapshot switch
        {
            SceneGroupSnapshot when editGroupPivot => "Group Pivot",
            SceneGroupSnapshot => "Group",
            DisplaySnapshot => "Display",
            _ => "Object",
        };
        SceneTransform transform = snapshot.Transform;
        var (positionIds, rotationIds) = (editGroupPivot, display) switch
        {
            (true, _) => (("pivotPosition", "PivotPosition"), ("pivotRotation", "PivotRotation")),
            (_, true) => (("displayPosition", "DisplayPosition"), ("displayRotation", "DisplayRotation")),
            _ => (("commonPosition", "CommonPosition"), ("commonRotation", "CommonRotation")),
        };
        DrawPositionOrRotation(Position, "Move", positionIds);
        DrawPositionOrRotation(Rotation, "Rotate", rotationIds);

        if (editGroupPivot)
            return transform;

        if (GizmoScaling.SupportsInspectorScale(snapshot))
        {
            Vector3 scale = _scaleEdit is null ? snapshot.Transform.Scale : _scaleInput;
            bool changed = DrawTransformClipboardRow(display ? "displayScale" : "commonScale", Scale, ref scale,
                axis => BeginInspectorScaleEdit(snapshot, axis), uniformScale: snapshot is SceneGroupSnapshot);

            if (ShouldApplyInspectorScaleEdit(changed))
                transform = ApplyInspectorScaleEdit(display ? "DisplayScale" : "CommonScale", $"Scale {target}", snapshot, scale);
        }

        if (!ImGui.IsItemActive())
        {
            EndInspectorScaleEdit();
        }

        return transform;

        void DrawPositionOrRotation(TransformField field, string action, (string Input, string Edit) ids)
        {
            Vector3 value = field.Read(snapshot);

            if (!DrawTransformClipboardRow(ids.Input, field, ref value))
                return;

            transform = field.SetPositionOrRotation(snapshot.Transform, value);
            ApplyInspectorTransformEdit(ids.Edit, $"{action} {target}", field.HistoryKind, snapshot, transform, editGroupPivot);
        }
    }

    internal void DrawInspectorRows(InspectorTransformTargets targets,
        IReadOnlyDictionary<Guid, SceneItemSnapshot> activeItems)
    {
        var selection = targets.Roots;
        using var disabled = ImRaii.Disabled(targets.Locked);
        Draw(Position);
        Draw(Rotation);

        if (targets.CanScale)
            Draw(Scale);

        void Draw(TransformField field)
        {
            InspectorAxes values = targets.GetAxes(field.Read);
            bool scale = field.Part == ObjectTransformPart.Scale;
            (float Min, float Max)? range = null;
            (bool Anchored, bool Uniform) scaleMode = default;

            if (TransformClipboardControls.NextRow(_objectClipboard, field.Label, field.Part, values.Shared,
                    uniformScale: scale && targets.RequiresUniformScale) is { } paste)
                ApplySelectionTransform(field, targets, -1, paste, InspectorAxisAction.Set, activeItems);

            _axes.Draw(field.Label, EditorPropertyTable.AxisLabels, selection, values,
                (axis, value, action) => ApplySelectionTransform(field, targets, axis, new Vector3(value), action, activeItems),
                field.Drag, ResolveDrag);

            (float Delta, bool Reapply) ResolveDrag(int axis, float rawDelta)
            {
                float snapped = SceneTransformSnapUtility.SnapValue(rawDelta, field.SnapStep(_gizmo.Settings.TransformSnapSettings));
                (bool Anchored, bool Uniform) mode = scale ? (_gizmo.Scaling.Anchored, _gizmo.Scaling.Uniform) : default;
                bool reapply = mode != scaleMode;
                if (mode.Uniform != scaleMode.Uniform)
                    range = null;
                scaleMode = mode;

                if (snapped == 0f)
                    return (0f, reapply);

                if (range is not { } limits)
                {
                    limits = field.GetDragRange(selection, axis, mode.Uniform);

                    if (scale)
                        limits.Min = targets.ClampGroupScaleDrag(limits.Min, _gizmo.SupportsScale);

                    range = limits;
                }

                return (Math.Clamp(snapped, limits.Min, limits.Max), reapply);
            }
        }
    }

    private void ApplySelectionTransform(TransformField field, InspectorTransformTargets targets, int axis, Vector3 input,
        InspectorAxisAction action, IReadOnlyDictionary<Guid, SceneItemSnapshot> activeItems)
    {
        if (action == InspectorAxisAction.Cancel)
        {
            ResetSelectionPreview();
            return;
        }

        var start = targets.Roots;
        bool relative = action != InspectorAxisAction.Set;
        bool samePreview = ReferenceEquals(targets, _preview.Targets);
        bool preview = relative && (samePreview || targets.Affected.Items.All(x => activeItems.ContainsKey(x.Id)));

        if (action == InspectorAxisAction.Drag && !preview)
            return;

        if (preview && !samePreview)
        {
            ResetSelectionPreview();
            _preview = (targets, _historyCoordinator.BeginInspectorPreview(targets.Affected.Items, targets.Revision), null);
        }

        if (preview && _preview.Edit is null)
        {
            if (action == InspectorAxisAction.Release)
                ResetSelectionPreview();

            return;
        }

        SceneScaleEdit[]? scaleEdits = null;

        if (field.Part == ObjectTransformPart.Scale)
        {
            scaleEdits = _preview.ScaleEdits ?? CreateScaleEdits(targets, axis);

            if (scaleEdits is null)
            {
                ResetSelectionPreview();
                return;
            }

            if (preview)
                _preview.ScaleEdits = scaleEdits;
        }

        if (!relative)
        {
            if (field.Part == ObjectTransformPart.Scale)
                input = SceneTransformSnapUtility.SnapVector(input, field.SnapStep(_gizmo.Settings.TransformSnapSettings));

            input = field.Drag.Clamp(input);
        }

        ObjectSceneItemSnapshot[] roots = new ObjectSceneItemSnapshot[start.Items.Count];
        for (int i = 0; i < roots.Length; ++i)
        {
            ObjectSceneItemSnapshot item = start.Items[i];
            Vector3 value = input;

            if (axis >= 0)
            {
                value = field.Read(item);
                value[axis] = relative ? value[axis] + input[axis] : input[axis];
            }

            SceneTransform transform = item.Transform;

            if (scaleEdits is null)
                transform = field.SetPositionOrRotation(transform, value);
            else if (!_gizmo.Scaling.TryApplyInspectorEdit(scaleEdits[i], transform, value, axis,
                         _gizmo.Scaling.UsesInspectorUniform(item, axis), out transform))
            {
                ResetSelectionPreview();
                return;
            }

            roots[i] = item with { Transform = transform };
        }

        if (!targets.TryExpand(roots, _gizmo.SupportsScale, out var changes))
        {
            ResetSelectionPreview();
            return;
        }

        string title = targets.Pivot ? field.PivotTitle : field.Title;

        if (!preview)
        {
            _historyCoordinator.TryApplySceneChanges(field.HistoryKind, title, targets.Affected.Items, changes, targets.SelectionIds, targets.Revision);
            return;
        }

        SceneEditSession edit = _preview.Edit!;
        bool applied = edit.Update(changes, out var updated).IsFullyApplied();

        if (action != InspectorAxisAction.Release)
            return;

        if (applied)
            _historyCoordinator.TryCommitSceneEdit(edit, field.HistoryKind, title, targets.Affected.Items, updated, targets.SelectionIds, targets.SelectionIds);

        ResetSelectionPreview();
    }

    private SceneScaleEdit[]? CreateScaleEdits(InspectorTransformTargets targets, int axis)
    {
        var items = targets.Roots.Items;
        var bounds = _gizmo.GetBoundsLookup();
        var edits = new SceneScaleEdit[items.Count];
        for (int i = 0; i < items.Count; ++i)
        {
            if (!_gizmo.Scaling.TryCreateInspectorEdit(items[i], axis, bounds, out SceneScaleEdit? edit, targets.GetGroupMembers(items[i].Id)))
                return null;

            edits[i] = edit;
        }

        return edits;
    }

    internal void EndFrame()
        => _axes.EndFrame();

    internal void Reset()
    {
        _axes.Reset();
        EndInspectorScaleEdit();
        ResetSelectionPreview();
    }

    private void ResetSelectionPreview()
    {
        _preview.Edit?.Dispose();
        _preview = default;
    }

    private bool DrawTransformClipboardRow(string id, TransformField field, ref Vector3 value, Action<int>? onActivated = null, bool uniformScale = false)
    {
        if (uniformScale)
            value = new Vector3(value.X);

        Vector3? paste = TransformClipboardControls.NextRow(_objectClipboard, id, field.Part, value, uniformScale);
        if (paste is { } next)
        {
            value = field.Drag.Clamp(next);
            onActivated?.Invoke(-1);
        }

        bool changed;
        if (uniformScale)
        {
            using var border = ImRaii.PushColor(ImGuiCol.Border, ThemeColors.AccentPrimary with { W = 0.90f });
            using var borderSize = ImRaii.PushStyle(ImGuiStyleVar.FrameBorderSize, EditorLayout.Scaled(1f));
            ImGui.SetNextItemWidth(MathF.Max(1f, ImGui.GetContentRegionAvail().X));
            float scale = value.X;
            changed = EditorPropertyTable.DrawDragFloatInput(id, ref scale, field.Drag, "%.3f x");

            if (onActivated is not null && ImGui.IsItemActivated())
                onActivated(-1);

            value = new Vector3(scale);
        }
        else
        {
            float snapStep = field.Part == ObjectTransformPart.Scale ? 0f : field.SnapStep(_gizmo.Settings.TransformSnapSettings);
            changed = EditorPropertyTable.DrawDragFloat3Inputs(id, ref value, field.Drag, EditorPropertyTable.AxisLabels, onActivated, snapStep);
        }

        return changed || paste.HasValue;
    }

    private void ApplyInspectorTransformEdit(string editId, string title, SceneHistoryKind kind, SceneItemSnapshot snapshot, SceneTransform nextTransform, bool editGroupPivot = false)
    {
        if (Equals(snapshot.Transform, nextTransform))
        {
            return;
        }

        if (editGroupPivot && snapshot is SceneGroupSnapshot group)
        {
            _historyCoordinator.ApplyInspectorGroupPivotEdit(editId, title, group, nextTransform.Position, nextTransform.RotationDegrees);
            return;
        }

        _historyCoordinator.ApplyInspectorSnapshotEdit(
            editId,
            kind,
            title,
            snapshot,
            snapshot with { Transform = nextTransform });
    }

    private bool ShouldApplyInspectorScaleEdit(bool changed)
    {
        _scaleEdited |= changed;
        return changed || _scaleEdited && ImGui.IsItemActive() && _scaleEdit is not null
            && (_scaleAnchored != _gizmo.Scaling.Anchored || _scaleUniform != InspectorUniformScaling);
    }

    private SceneTransform ApplyInspectorScaleEdit(string editId, string title, SceneItemSnapshot snapshot, Vector3 scale)
    {
        if (_scaleStart is not { } start || _scaleEdit is not { } edit)
        {
            return snapshot.Transform;
        }

        _scaleInput = scale;
        _scaleAnchored = _gizmo.Scaling.Anchored;
        _scaleUniform = InspectorUniformScaling;

        if (_scaleAxis >= 0)
            _scaleInput = SceneTransformMath.WithAxisScale(start.Transform.Scale, _scaleAxis, scale[_scaleAxis], _scaleUniform);

        Vector3 snapped = SceneTransformSnapUtility.SnapScale(_scaleInput, Scale.SnapStep(_gizmo.Settings.TransformSnapSettings));

        if (!_gizmo.Scaling.TryApplyInspectorEdit(edit, start.Transform, snapped, _scaleAxis, _scaleUniform, out SceneTransform nextTransform))
        {
            return snapshot.Transform;
        }

        ApplyInspectorTransformEdit(editId, title, SceneHistoryKind.Transform, snapshot, nextTransform);
        return nextTransform;
    }

    private void BeginInspectorScaleEdit(SceneItemSnapshot snapshot, int axis)
    {
        _scaleStart = snapshot;
        _scaleInput = snapshot.Transform.Scale;
        _scaleAnchored = _gizmo.Scaling.Anchored;
        _scaleAxis = axis;
        _scaleEdited = false;
        _scaleUniform = InspectorUniformScaling;
        _gizmo.Scaling.TryCreateInspectorEdit(snapshot, axis, _gizmo.GetBoundsLookup(), out _scaleEdit);
    }

    private void EndInspectorScaleEdit()
    {
        _scaleStart = null;
        _scaleEdit = null;
        _scaleEdited = false;
    }
}
