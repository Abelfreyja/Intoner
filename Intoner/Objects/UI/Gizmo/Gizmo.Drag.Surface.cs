using FFXIVClientStructs.FFXIV.Client.System.Input;
using Intoner.Scene;
using System.Collections.Immutable;
using System.Numerics;

namespace Intoner.Objects.UI;

internal sealed partial class Gizmo
{
    private void BeginGizmoSurfaceDrag(in GizmoContext context)
    {
        _host.PrepareHistoryMutation();
        ResetGizmoSurfaceDrag();
        _surfaceEdit = _sceneItemService.BeginEdit(context.EditSnapshots);
        if (_surfaceEdit is null)
        {
            return;
        }

        SceneSurfaceTargetShape? target = Settings.SurfaceItemTargetsEnabled ? Settings.SurfaceTargetShape : null;
        State.BeginSurfaceDrag(context, target, _surfaceService);
        SurfaceDragKeyboardInputLease = _keyboardInput.BeginSuppression(GizmoConstants.SurfaceDragSuppressedKeys);
    }

    private void UpdateGizmoSurfaceDrag(in GizmoContext context)
    {
        if (!TryQuerySurfaceHit(context, out var hit))
            return;

        int yaw = SurfaceDragKeyboardInputLease?.ConsumePressedCount(SeVirtualKey.R) ?? 0;
        int pitch = SurfaceDragKeyboardInputLease?.ConsumePressedCount(SeVirtualKey.T) ?? 0;
        bool single = SurfaceDragState.IsSingleSelection;

        if (single && SurfaceAlignToNormal)
            pitch = 0;

        SurfaceDragState.AddRotationSteps(yaw, pitch);

        if (hit is { } surface)
        {
            if (single)
                UpdateSingleGizmoSurfaceDrag(context, surface);
            else
                UpdateMultiGizmoSurfaceDrag(context, surface);
        }
        else if (single && !SurfaceAlignToNormal && (yaw != 0 || pitch != 0))
        {
            RotateSurfaceDragWithoutHit(context);
        }
    }

    private void UpdateMultiGizmoSurfaceDrag(in GizmoContext context, SceneSurfaceHit hit)
    {
        if (!TryResolveMultiGizmoSurfaceDragResult(context, hit, out var result))
        {
            return;
        }

        _ = TryApplySurfaceDragSelectionResult(result, hit);
    }

    private bool TryResolveMultiGizmoSurfaceDragResult(
        in GizmoContext context,
        SceneSurfaceHit hit,
        out GizmoSurfaceDragSelectionResult result)
        => GizmoSurfaceDragSolver.TryResolveSelection(
            hit,
            SurfaceDragState.StartRotationQuaternion,
            SurfaceDragState.SelectionEntries,
            context.ManipulationOptions.SurfaceAlignmentAxis,
            context.ManipulationOptions.ForceSurfaceAlignment,
            SurfaceAlignToNormal,
            SurfaceDragState.RotationSteps,
            context.CameraRight,
            out result);

    private void RotateSurfaceDragWithoutHit(in GizmoContext context)
    {
        var rotationQuaternion = GizmoSurfaceDragSolver.ResolveRotationSteps(
            SurfaceDragState.StartRotationQuaternion,
            SurfaceDragState.RotationSteps,
            surfaceNormal: null,
            context.CameraRight);

        var transform = SurfaceDragState.StartSnapshot.Transform with
        {
            Position = SurfaceDragState.LastResolvedPosition,
            RotationDegrees = SceneTransformMath.ToRotationDegrees(rotationQuaternion, SurfaceDragState.LastResolvedRotationDegrees),
        };

        _ = TryApplyAndRecordSingleSurfaceDragTransform(context, transform, hit: null);
    }

    private void UpdateSingleGizmoSurfaceDrag(in GizmoContext context, SceneSurfaceHit hit)
    {
        var result = GizmoSurfaceDragSolver.ResolveSingle(
            hit,
            SurfaceDragState.StartSnapshot,
            SurfaceDragState.StartRotationQuaternion,
            SurfaceDragState.RotationSteps,
            context.CameraRight,
            SurfaceDragState.PrimaryEntry,
            context.ManipulationOptions.SurfaceAlignmentAxis,
            context.Manipulation.UsesSurfaceOrigin(SurfaceDragState.StartSnapshot, hit),
            context.ManipulationOptions.ForceSurfaceAlignment,
            SurfaceAlignToNormal);
        var transform = result.Transform with
        {
            RotationDegrees = SceneTransformMath.ToRotationDegrees(result.RotationQuaternion, SurfaceDragState.LastResolvedRotationDegrees),
        };
        _ = TryApplyAndRecordSingleSurfaceDragTransform(context, transform, hit);
    }

    private bool TryApplyAndRecordSingleSurfaceDragTransform(
        in GizmoContext context,
        SceneTransform transform,
        SceneSurfaceHit? hit)
    {
        var entry = SurfaceDragState.PrimaryEntry;
        var rotation = SceneTransformMath.CreateRotationQuaternion(transform.RotationDegrees);
        var pivotOffset = entry.ResolvePivotOffset(rotation);
        var pivotPosition = transform.Position - pivotOffset;
        var snapPolicy = ResolveSurfaceDragSnapPolicy(pivotPosition);
        var snappedPivotPosition = snapPolicy.SnapPosition(pivotPosition);
        var appliedTransform = transform with { Position = snappedPivotPosition + pivotOffset };
        SceneItemSnapshot baseSnapshot = hit.HasValue
            ? SurfaceDragState.StartSnapshot
            : SurfaceDragState.CurrentSingleSnapshot;
        SceneItemSnapshot nextSnapshot = context.Manipulation.ApplySurfaceState(
            baseSnapshot with { Transform = appliedTransform },
            hit);

        if (Equals(nextSnapshot, SurfaceDragState.CurrentSingleSnapshot)
            || _surfaceEdit is null
            || !_surfaceEdit.Update([nextSnapshot], out IReadOnlyList<SceneItemSnapshot> appliedSnapshots).IsApplied())
        {
            return false;
        }

        SurfaceDragState.RecordSingleApply(appliedSnapshots[0]);
        return true;
    }

    private bool TryApplySurfaceDragSelectionResult(
        in GizmoSurfaceDragSelectionResult result,
        SceneSurfaceHit hit)
    {
        var snappedPivotPosition = ResolveSurfaceDragSnapPolicy(result.PivotPosition).SnapPosition(result.PivotPosition);
        var resolvedGroupRotationDegrees = ResolveSurfaceDragSelectionRotationDegrees(result);

        if (!HasSurfaceDragTransformChanged(snappedPivotPosition, SurfaceDragState.LastResolvedPosition,
                resolvedGroupRotationDegrees, SurfaceDragState.LastResolvedRotationDegrees)
            && SurfaceDragState.LastAppliedHit == hit)
        {
            return false;
        }

        var groupDelta = SceneTransformMath.ResolveRotationDelta(SurfaceDragState.StartRotationQuaternion, result.GroupRotation);
        var selectionEntries = SurfaceDragState.SelectionEntries;
        var snapshots = new SceneItemSnapshot[selectionEntries.Count];
        for (var index = 0; index < selectionEntries.Count; ++index)
        {
            var entry = selectionEntries[index];
            if (!TryGetManipulation(entry.Snapshot, out SceneItemManipulationPolicy? manipulation, out _))
            {
                return false;
            }

            SceneItemSnapshot transformed = entry.Snapshot with
            {
                Transform = GizmoSelectionTransformUtility.ApplyRigidRotation(
                    entry,
                    snappedPivotPosition,
                    groupDelta,
                    SurfaceDragState.ResolveReferenceRotationDegrees(entry.Snapshot.Id)),
            };
            snapshots[index] = manipulation.ApplySurfaceState(transformed, hit);
        }

        if (_surfaceEdit is null || !_surfaceEdit.Update(snapshots, out IReadOnlyList<SceneItemSnapshot> appliedSnapshots).IsApplied())
        {
            return false;
        }

        SurfaceDragState.RecordSelectionApply(snappedPivotPosition, resolvedGroupRotationDegrees, hit, appliedSnapshots);
        return true;
    }

    private Vector3 ResolveSurfaceDragSelectionRotationDegrees(in GizmoSurfaceDragSelectionResult result)
        => SceneTransformMath.ToRotationDegrees(result.GroupRotation, SurfaceDragState.LastResolvedRotationDegrees);

    private bool TryQuerySurfaceHit(in GizmoContext context, out SceneSurfaceHit? hit)
    {
        hit = null;
        ImmutableArray<SceneSurfaceGeometryTarget> targets = default;

        if (SurfaceDragState.GeometryTargets is { } geometry && !geometry.TryGetTargets(out targets))
            return false;

        if (!TryBuildCurrentMouseRay(context.ViewportPos, context.ViewportSize, out var rayOrigin, out var rayDirection))
            return true;

        bool hasWorldHit = context.Manipulation.TryResolveSurfaceHit(
            context.PrimarySnapshot,
            context.BoundsSnapshot,
            rayOrigin,
            rayDirection,
            out SceneSurfaceHit worldHit);
        if (!hasWorldHit
            && _surfaceService.TryResolveWorldHit(rayOrigin, rayDirection, out worldHit))
        {
            hasWorldHit = true;
        }

        float maxDistance = hasWorldHit ? worldHit.Distance : float.PositiveInfinity;

        if (!targets.IsDefault && SceneGeometryRaycaster.TryRaycastNearest(targets.AsSpan(),
                new(rayOrigin, rayDirection), maxDistance, out var geometryHit))
            hit = geometryHit;
        else if (SurfaceDragState.ExcludedBoundsIds is { } excluded && SceneBoundsRaycaster.TryRaycastNearest(
                context.BoundsSnapshots, excluded, rayOrigin, rayDirection, out var boundsHit, maxDistance))
            hit = boundsHit;
        else if (hasWorldHit)
            hit = worldHit;

        return true;
    }
}
