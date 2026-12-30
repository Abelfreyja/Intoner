using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Group;
using Intoner.Objects.Catalog;
using Intoner.Objects.Interop;
using Intoner.Objects.Models;
using Intoner.Objects.Resources;
using Intoner.Scene;
using Microsoft.Extensions.Logging;

namespace Intoner.Objects.Runtime;

internal sealed unsafe class FurnitureObjectRuntime : ObjectRuntime
{
    private readonly FurnitureEmoteGuard        _emoteGuard;
    private readonly FurnitureNativeInstance    _native;
    private readonly ObjectFrameworkDiagnostics _frameworkDiagnostics;
    private readonly ObjectLayoutService        _layouts;
    private readonly FurnitureMaterialService   _materials;

    private SharedGroupLayoutInstance* Instance => _native.Instance;
    private DeferredVisualState<FurnitureModel> _visualState;
    private readonly FurnitureNativeState _nativeState;
    private FurnitureDyeState _dye;
    private bool _visualChildReady;
    private bool _refreshRuntime = true;

    private bool AppearancePending => _dye != FurnitureDyeState.Applied || _native.Wallpaper.NeedsApply;
    private bool NeedsReplay => _visualState.NeedsReplay || AppearancePending;

    public override ObjectKind Kind
        => ObjectKind.Furniture;

    public override bool NeedsFrameworkUpdates
        => true;

    public override ObjectPlacementSurfaceSupport PlacementSurfaceSupport
        => ObjectLayoutInterop.GetSharedGroupPlacementSurfaceSupport(Instance);

    public override nint Address => (nint)Instance;

    internal FurnitureObjectRuntime(
        IFramework framework,
        ILogger logger,
        ObjectSnapshot snapshot,
        FurnitureNativeInstance native,
        FurnitureEmoteGuard emoteGuard,
        ObjectFrameworkDiagnostics frameworkDiagnostics,
        ObjectLayoutService layouts,
        FurnitureMaterialService materials)
        : base(framework, logger, snapshot)
    {
        _native               = native;
        _layouts              = layouts;
        _materials            = materials;
        _emoteGuard           = emoteGuard;
        _frameworkDiagnostics = frameworkDiagnostics;

        _nativeState = new FurnitureNativeState(native, frameworkDiagnostics);
        _visualState = new(ApplyRuntimeStateUnsafe, static (model, previous) => model.NeedsDrawUpdate(previous),
            model => FurnitureSceneInterop.TryApplyDrawState(Instance, model));
        _visualState.RequestReplay();
    }

    internal override void Initialize()
    {
        UpdateResources();
        RefreshCreatedVisualState();
    }

    protected override void FrameworkUpdateUnsafe()
    {
        if (Instance == null)
        {
            return;
        }

        _frameworkDiagnostics.Count(ObjectFrameworkCounter.FurnitureObjects);
        bool childReady;
        using (_frameworkDiagnostics.Measure(ObjectFrameworkStage.FurnitureReadiness))
        {
            childReady = ObjectLayoutInterop.IsPrimaryLoaded(Instance);
        }
        using (_frameworkDiagnostics.Measure(ObjectFrameworkStage.FurnitureObservation))
        {
            RefreshNativeState(childReady);
        }
        _frameworkDiagnostics.Count(ObjectFrameworkCounter.FurnitureNodes, _nativeState.Instances.Count);
        _frameworkDiagnostics.Count(ObjectFrameworkCounter.FurnitureNotReady, childReady ? 0 : 1);
        _frameworkDiagnostics.Count(ObjectFrameworkCounter.FurnitureActiveColliders, _nativeState.HasActiveColliders ? 1 : 0);
        using (_frameworkDiagnostics.Measure(ObjectFrameworkStage.FurnitureVisuals))
        {
            RefreshVisualChildStateUnsafe(childReady);

            if (childReady && NeedsReplay)
            {
                _frameworkDiagnostics.Count(ObjectFrameworkCounter.FurnitureReplayAttempts);
                _visualState.Replay(Snapshot);
                ApplyPendingAppearance((FurnitureModel)Snapshot.Model);
            }
        }
        _frameworkDiagnostics.Count(ObjectFrameworkCounter.FurnitureReplayPending, NeedsReplay ? 1 : 0);
        using (_frameworkDiagnostics.Measure(ObjectFrameworkStage.FurnitureResources))
        {
            UpdateResources();
        }
    }

    public override ObjectRuntimeBounds GetBounds()
        => _nativeState.GetBounds();

    public override bool ContainsCollider(nint colliderAddress)
        => ObjectLayoutInterop.SharedGroupContainsCollider(Address, colliderAddress);

    public override void AppendGraphicsObjects(HashSet<nint> graphics)
        => ObjectLayoutInterop.AppendGraphicsObjects((ILayoutInstance*)Instance, graphics);

    public override void AppendSelectionDraws(SceneSelectionCollector collector)
    {
        if (Instance == null || !Snapshot.Visible)
        {
            return;
        }

        FurnitureSceneInterop.AppendSelectionDraws(Instance, Snapshot, collector);
    }

    protected override ObjectRuntimeUpdateResult ApplySnapshotUnsafe(ObjectSnapshot snapshot, ObjectSnapshot previousSnapshot)
    {
        var previousModel = (FurnitureModel)previousSnapshot.Model;
        var furnitureModel = (FurnitureModel)snapshot.Model;

        if (string.IsNullOrWhiteSpace(furnitureModel.SharedGroupPath))
        {
            Logger.LogDebug("skipping furniture update because shared group path is empty");
            return ObjectRuntimeUpdateResult.Rejected;
        }

        if (Instance == null
            || !string.Equals(previousSnapshot.CollectionId, snapshot.CollectionId, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(previousModel.SharedGroupPath, furnitureModel.SharedGroupPath, StringComparison.OrdinalIgnoreCase)
            || furnitureModel.RequiresRecreateToClearColor(previousModel))
        {
            return ObjectRuntimeUpdateResult.RequiresRecreate;
        }

        if (furnitureModel.MaterialItem?.ItemId != previousModel.MaterialItem?.ItemId)
        {
            if (!_materials.TryResolve(furnitureModel, out FurnitureMaterialOption? material)
                || material is not null && !_layouts.CanSetMaterial)
            {
                return ObjectRuntimeUpdateResult.Rejected;
            }

            _native.Wallpaper.Variant = material?.Variant ?? 0;
        }

        if (!furnitureModel.Color.HasSameDye(previousModel.Color))
        {
            _dye = FurnitureDyeState.Pending;
        }

        _visualState.Apply(snapshot, previousSnapshot);
        ApplyPendingAppearance(furnitureModel);
        UpdateResources();
        return ObjectRuntimeUpdateResult.Applied;
    }

    protected override ObjectRuntimeUpdateResult RefreshResourcesUnsafe(ObjectSnapshot snapshot)
        => ObjectRuntimeUpdateResult.RequiresRecreate;

    protected override void DisposeUnsafe()
    {
        nint address = (nint)Instance;
        string sharedGroupPath = _native.RootPath;
        ObjectResourceLog.Write(() => Logger.LogInformation(
            "destroying furniture shared group 0x{Address:X} for path {SharedGroupPath}",
            (ulong)address,
            sharedGroupPath));

        _emoteGuard.UnregisterInstanceTree(_native);
        _nativeState.InvalidateBounds();
        _native.Dispose();
        _visualChildReady = false;
    }

    private void ApplyRuntimeStateUnsafe(ObjectSnapshot snapshot)
    {
        FurnitureModel previous = (FurnitureModel)Snapshot.Model;
        FurnitureModel current = (FurnitureModel)snapshot.Model;

        if (!_refreshRuntime && snapshot.Transform == Snapshot.Transform && snapshot.Visible == Snapshot.Visible
            && current.CameraCollision == previous.CameraCollision && current.SoundEnabled == previous.SoundEnabled)
        {
            return;
        }

        _nativeState.InvalidateBounds();
        _visualChildReady = FurnitureSceneInterop.ApplyRuntimeState(_native, snapshot);
        _refreshRuntime = false;
    }

    internal void RefreshCreatedVisualState()
    {
        if (Instance == null)
        {
            return;
        }

        _visualChildReady = ObjectLayoutInterop.IsPrimaryLoaded(Instance);
        RefreshNativeState(_visualChildReady);
        _nativeState.InvalidateBounds();
        FurnitureSceneInterop.RefreshVisualState(_native);
    }

    private void ApplyPendingAppearance(FurnitureModel model)
    {
        if (!AppearancePending || _visualState.NeedsReplay || !_visualChildReady)
        {
            return;
        }

        SharedGroupLayoutInstance* instance = Instance;

        if (!_native.OwnsRoot(instance) || !ObjectLayoutInterop.IsPrimaryLoaded(instance) || instance->Instances.Instances.Count == 0)
        {
            return;
        }

        if (_dye != FurnitureDyeState.Applied)
        {
            _dye = FurnitureSceneInterop.ApplyDye(instance, model.Color, _dye);
        }

        if (_dye == FurnitureDyeState.Applied && _native.Wallpaper.NeedsApply)
        {
            _layouts.ApplyWallpaper(_native);
        }
    }

    private void RefreshNativeState(bool childReady)
    {
        _nativeState.Observe(childReady, ((FurnitureModel)Snapshot.Model).Emission);
        if (_nativeState.MembershipChanged || _native.EmoteTargetsDirty)
        {
            _emoteGuard.RegisterInstanceTree(_native, _nativeState.Instances);
        }
    }

    private void RefreshVisualChildStateUnsafe(bool childReady)
    {
        if (!Snapshot.Visible)
        {
            ObjectLayoutInterop.ApplySharedGroupVisibility(Instance, false);
        }

        if (_nativeState.VisualsChanged || childReady != _visualChildReady)
        {
            _native.Wallpaper.Invalidate();
            _refreshRuntime = true;
            _dye = FurnitureDyeState.Pending;
            _visualState.RequestReplay();
        }

        _visualChildReady = childReady;
    }

    private void UpdateResources()
    {
        if (_native.UpdateResources())
            _frameworkDiagnostics.Count(ObjectFrameworkCounter.FurnitureResourceChanges);
    }
}
