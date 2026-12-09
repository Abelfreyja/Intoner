using Intoner.Scene;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Intoner.Objects.UI;

internal enum GizmoSurfaceDragRotationAxis
{
    Yaw,
    Pitch,
}

[StructLayout(LayoutKind.Auto)]
internal readonly record struct GizmoSurfaceDragRotationStep(GizmoSurfaceDragRotationAxis Axis, int StepCount);

/// <summary> runtime session for one active surface drag </summary>
internal sealed class GizmoSurfaceDragSession
{
    private readonly GizmoDragSnapshotState _snapshots = new();
    private readonly List<GizmoSurfaceDragRotationStep> _rotationSteps = [];

    public bool IsDragging { get; private set; }

    public Guid ItemId { get; private set; }

    public IReadOnlyList<GizmoSelectionEntry> SelectionEntries
        => _snapshots.SelectionEntries;

    public IReadOnlySet<Guid>? ExcludedBoundsIds { get; private set; }

    public SceneItemSnapshot StartSnapshot
        => _snapshots.PrimarySnapshot;

    public SceneItemSnapshot CurrentSingleSnapshot
        => _snapshots.TryGetAppliedSnapshot(ItemId, out SceneItemSnapshot appliedSnapshot)
            ? appliedSnapshot
            : StartSnapshot;

    public Quaternion StartRotationQuaternion { get; private set; } = Quaternion.Identity;

    public SceneSurfaceTargets? GeometryTargets { get; private set; }

    public IReadOnlyList<GizmoSurfaceDragRotationStep> RotationSteps
        => _rotationSteps;

    public Vector3 LastResolvedPosition { get; private set; }

    public Vector3 LastResolvedRotationDegrees { get; private set; }

    public SceneSurfaceHit? LastAppliedHit { get; private set; }

    public bool Matches(Guid itemId)
        => IsDragging && ItemId == itemId;

    public bool MatchesSelection(IReadOnlyList<SceneItemSnapshot> snapshots)
        => _snapshots.MatchesSelection(snapshots);

    public bool IsSingleSelection
        => SelectionEntries.Count == 1;

    public bool IsMultiSelection
        => SelectionEntries.Count > 1;

    public GizmoSelectionEntry PrimaryEntry
        => SelectionEntries[0];

    public void Begin(in GizmoContext context, SceneSurfaceTargetShape? target, ISceneSurfaceService surfaces)
    {
        Reset();
        if (target.HasValue)
        {
            var ids = context.EditSnapshots.Select(static item => item.Id).ToHashSet();

            if (target == SceneSurfaceTargetShape.Geometry)
                GeometryTargets = surfaces.CaptureGeometryTargets(ids);
            else
                ExcludedBoundsIds = ids;
        }

        SceneItemSnapshot primary = context.PrimarySnapshot;
        ItemId = primary.Id;
        _snapshots.Begin(GizmoSelectionTransformUtility.CreateSelectionEntries(context.EditSnapshots, context.BoundsLookup, context.PivotPosition), primary);
        IsDragging = true;
        StartRotationQuaternion = SceneTransformMath.CreateRotationQuaternion(primary.Transform.RotationDegrees);
        LastResolvedPosition = context.PivotPosition;
        LastResolvedRotationDegrees = primary.Transform.RotationDegrees;
    }

    public void AddRotationSteps(int yawSteps, int pitchSteps)
    {
        AppendRotationStep(GizmoSurfaceDragRotationAxis.Yaw, yawSteps);
        AppendRotationStep(GizmoSurfaceDragRotationAxis.Pitch, pitchSteps);
    }

    public void RecordSingleApply(SceneItemSnapshot appliedSnapshot)
    {
        _snapshots.Record(appliedSnapshot);
        LastResolvedPosition = appliedSnapshot.Transform.Position;
        LastResolvedRotationDegrees = appliedSnapshot.Transform.RotationDegrees;
    }

    public void RecordSelectionApply(Vector3 resolvedPivotPosition, Vector3 resolvedRotationDegrees, SceneSurfaceHit hit,
        IReadOnlyList<SceneItemSnapshot> appliedSnapshots)
    {
        _snapshots.Record(appliedSnapshots);
        LastResolvedPosition = resolvedPivotPosition;
        LastResolvedRotationDegrees = resolvedRotationDegrees;
        LastAppliedHit = hit;
    }

    public bool TryGetHistorySnapshots(out SceneItemSnapshot[] beforeSnapshots, out SceneItemSnapshot[] afterSnapshots)
    {
        if (!IsDragging)
        {
            beforeSnapshots = [];
            afterSnapshots = [];
            return false;
        }

        return _snapshots.TryGetHistorySnapshots(out beforeSnapshots, out afterSnapshots);
    }

    public Vector3 ResolveReferenceRotationDegrees(Guid itemId)
        => _snapshots.ResolveReferenceRotationDegrees(itemId);

    public void Reset()
    {
        IsDragging = false;
        ItemId = Guid.Empty;
        _snapshots.Reset();
        ExcludedBoundsIds = null;
        _rotationSteps.Clear();
        StartRotationQuaternion = Quaternion.Identity;
        GeometryTargets = null;
        LastResolvedPosition = default;
        LastResolvedRotationDegrees = default;
        LastAppliedHit = null;
    }

    private void AppendRotationStep(GizmoSurfaceDragRotationAxis axis, int stepCount)
    {
        if (stepCount == 0)
        {
            return;
        }

        var lastIndex = _rotationSteps.Count - 1;
        if (lastIndex >= 0 && _rotationSteps[lastIndex].Axis == axis)
        {
            var mergedStepCount = _rotationSteps[lastIndex].StepCount + stepCount;
            if (mergedStepCount == 0)
            {
                _rotationSteps.RemoveAt(lastIndex);
            }
            else
            {
                _rotationSteps[lastIndex] = new GizmoSurfaceDragRotationStep(axis, mergedStepCount);
            }

            return;
        }

        _rotationSteps.Add(new GizmoSurfaceDragRotationStep(axis, stepCount));
    }
}
