using Dalamud.Plugin.Services;
using Intoner.Objects.Interop;
using Intoner.Objects.Models;
using Intoner.Objects.Resources;
using Intoner.Scene;
using Microsoft.Extensions.Logging;
using DrawObject = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.DrawObject;
using SceneBgObject = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.BgObject;

namespace Intoner.Objects.Runtime;

internal sealed unsafe class BgObjectRuntime : DrawObjectRuntime
{
    private SceneBgObject* _bgObject;
    private readonly BgObjectSceneInterop  _bgObjects;
    private readonly BgCollisionInstance   _collision;
    private readonly IObjectResourceLoader _resourceLoader;
    private readonly string                _collectionId;
    private BgColliderDefinition? _requestedColliderDefinition;
    private DeferredVisualState<BgObjectModel> _visualState;
    private readonly ObjectResourceTracker _resourceTracker;
    private readonly ObjectResourceScope   _resource;
    private ObjectResourceRegistration _rootHandleRegistration = new();
    private BgObjectSceneInterop.ModelLoadState? _lastModelLoadState;
    private NativeBoundsInput _boundsInput = new();
    private ObjectRuntimeBounds _bounds;

    public override ObjectKind Kind
        => ObjectKind.BgObject;

    public override bool NeedsFrameworkUpdates
        => true;

    protected override DrawObject* DrawObjectPointer => (DrawObject*)_bgObject;

    internal BgObjectRuntime(
        IFramework framework,
        ILogger logger,
        ObjectSnapshot snapshot,
        SceneBgObject* bgObject,
        BgObjectSceneInterop bgObjects,
        ObjectResourceTracker resourceTracker,
        ObjectResourceScope resource,
        IObjectResourceLoader resourceLoader,
        CameraCollisionService cameraCollision,
        long? collisionRevision)
        : base(framework, logger, snapshot)
    {
        _bgObject        = bgObject;
        _bgObjects       = bgObjects;
        _resourceTracker = resourceTracker;
        _resource        = resource;
        _resourceLoader  = resourceLoader;
        _collectionId    = snapshot.CollectionId;

        BgObjectModel model = (BgObjectModel)snapshot.Model;
        _requestedColliderDefinition = model.ColliderDefinition;
        _collision = cameraCollision.CreateBg(model, collisionRevision.HasValue ? model.ColliderDefinition : null, snapshot.Transform, snapshot.Visible);
        _visualState = new(ApplyRuntimeStateUnsafe, static (model, previous) => model.NeedsVisualState(previous), TryApplyVisualStateUnsafe);
    }

    internal override void Initialize()
    {
        LogModelLoadState();
        UpdateRegisteredRootHandle();
    }

    protected override void FrameworkUpdateUnsafe()
    {
        if (_bgObject == null)
        {
            return;
        }

        LogModelLoadState();
        _visualState.Replay(Snapshot);
        UpdateRegisteredRootHandle();
    }

    protected override ObjectRuntimeUpdateResult ValidateSnapshotUpdate(ObjectSnapshot snapshot)
    {
        var bgObjectModel = (BgObjectModel)snapshot.Model;

        if (_bgObject == null)
        {
            return ObjectRuntimeUpdateResult.RequiresRecreate;
        }

        if (string.IsNullOrWhiteSpace(bgObjectModel.ModelPath))
        {
            Logger.LogDebug("skipping bgobject update because model path is empty");
            return ObjectRuntimeUpdateResult.Rejected;
        }

        return NeedsModelReload(snapshot, Snapshot)
            ? ObjectRuntimeUpdateResult.RequiresRecreate
            : ObjectRuntimeUpdateResult.Applied;
    }

    protected override ObjectRuntimeUpdateResult ApplySnapshotUnsafe(ObjectSnapshot snapshot, ObjectSnapshot previousSnapshot)
    {
        if (!TryUpdateCollision(snapshot))
        {
            return ObjectRuntimeUpdateResult.Rejected;
        }

        _visualState.Apply(snapshot, previousSnapshot);
        UpdateRegisteredRootHandle();
        return ObjectRuntimeUpdateResult.Applied;
    }

    protected override ObjectRuntimeUpdateResult RefreshResourcesUnsafe(ObjectSnapshot snapshot)
    {
        using ObjectResourceLoadScopeToken scope = _resourceLoader.EnterRootLoadScope(snapshot.CollectionId);
        ObjectResourceRevision? revision = ObjectResourceRoots.FromModel(snapshot.Model).GetLoadedRevision(
            snapshot.CollectionId, scope.Collection, out _);

        if (!string.Equals(_collectionId, snapshot.CollectionId, StringComparison.OrdinalIgnoreCase)
         || _resource.HasCollection != (scope.Collection is { Redirects.Count: > 0 })
         || ResourceRevision is not { } loaded || revision is not { } current || current.Primary != loaded.Primary)
        {
            return ObjectRuntimeUpdateResult.RequiresRecreate;
        }

        BgObjectModel model = (BgObjectModel)snapshot.Model;
        BgColliderDefinition? definition = current.Collision.HasValue ? model.ColliderDefinition : null;

        if (!_collision.TryApply(model, definition, snapshot.Transform, snapshot.Visible, replace: true))
        {
            return ObjectRuntimeUpdateResult.Rejected;
        }

        _requestedColliderDefinition = model.ColliderDefinition;
        ResourceRevision = current;
        return ObjectRuntimeUpdateResult.Applied;
    }

    public override ObjectRuntimeBounds GetBounds()
    {
        if (!_boundsInput.TryObserve(_bgObject, out NativeBoundsChange change))
        {
            _bounds = default;
        }
        else if (change != NativeBoundsChange.None)
        {
            _bounds = base.GetBounds();
        }
        else if (!_bounds.World.HasValue || !_bounds.Oriented.HasValue)
        {
            _bounds = ReadBounds(_bounds);
        }

        return _bounds;
    }

    public override void AppendSelectionDraws(SceneSelectionCollector collector)
    {
        if (_bgObject == null
            || !Snapshot.Visible
            || !BgObjectSceneInterop.IsModelLoaded(_bgObject)
            || string.IsNullOrWhiteSpace(_resource.ResolvedPath))
        {
            return;
        }

        collector.AddModel(Snapshot, _resource.ResolvedPath, Snapshot.Transform);
    }

    protected override void DisposeUnsafe()
    {
        if (_bgObject == null)
        {
            return;
        }

        nint address = (nint)_bgObject;
        string modelPath = _resource.ResolvedPath;
        ObjectResourceLog.Write(() => Logger.LogInformation(
            "destroying bgobject 0x{Address:X} using model {ModelPath}",
            (ulong)address,
            modelPath));

        _collision.Dispose();
        _rootHandleRegistration.Clear(_resourceTracker);
        _bgObjects.Destroy(_bgObject);

        _bgObject = null;
    }

    private void ApplyRuntimeStateUnsafe(ObjectSnapshot snapshot)
        => BgObjectSceneInterop.ApplyRuntimeState(_bgObject, snapshot);

    private bool TryUpdateCollision(ObjectSnapshot snapshot)
    {
        BgObjectModel model = (BgObjectModel)snapshot.Model;
        bool resolveDefinition = model.ColliderDefinition != _requestedColliderDefinition
            || model.CameraCollision && !_collision.CameraCollision;
        using ObjectResourceLoadScopeToken scope = resolveDefinition
            ? _resourceLoader.EnterRootLoadScope(snapshot.CollectionId) : default;
        long? collisionRevision = 0;
        BgColliderDefinition? definition = _collision.Definition;

        if (resolveDefinition)
        {
            collisionRevision = snapshot.CollectionId.Length == 0 ? 0 : ObjectResourceRoots.FromModel(model).GetCollectionCollisionRevision(scope.Collection);
            definition = collisionRevision.HasValue ? model.ColliderDefinition : null;
        }

        if (!_collision.TryApply(model, definition, snapshot.Transform, snapshot.Visible))
        {
            return false;
        }

        if (resolveDefinition)
        {
            ResourceRevision = ResourceRevision is { } current ? current with { Collision = collisionRevision } : null;
            _requestedColliderDefinition = model.ColliderDefinition;
        }

        return true;
    }

    private bool TryApplyVisualStateUnsafe(BgObjectModel bgObjectModel)
    {
        LogModelLoadState();
        return BgObjectSceneInterop.TryApplyVisualState(_bgObject, bgObjectModel);
    }

    private void LogModelLoadState()
    {
        if (_bgObject == null || !Logger.IsEnabled(LogLevel.Information))
        {
            return;
        }

        BgObjectSceneInterop.ModelLoadState state = BgObjectSceneInterop.GetModelLoadState(_bgObject);
        if (_lastModelLoadState == state)
        {
            return;
        }

        _lastModelLoadState = state;
        Logger.LogInformation(
            "bgobject model state: object {ObjectId}, address 0x{Address:X}, model {ModelPath}, handle 0x{Handle:X}, "
            + "draw {DrawState}, read {ReadState}, load {LoadState}, resource lod bytes 0x{ResourceLodBytes:X8}, "
            + "lod count {LodCount}, current lod {CurrentLod}",
            Snapshot.Id, (ulong)(nint)_bgObject, _resource.ResolvedPath, (ulong)state.Handle,
            state.DrawState, state.ReadState, state.LoadState, state.ResourceLodBytes,
            state.LodCount, BgObjectSceneInterop.GetCurrentLod(_bgObject));
    }

    private static bool NeedsModelReload(ObjectSnapshot snapshot, ObjectSnapshot previousSnapshot)
    {
        var model = (BgObjectModel)snapshot.Model;
        var previousModel = (BgObjectModel)previousSnapshot.Model;
        return !string.Equals(snapshot.CollectionId, previousSnapshot.CollectionId, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(model.ModelPath, previousModel.ModelPath, StringComparison.OrdinalIgnoreCase);
    }

    private void UpdateRegisteredRootHandle()
    {
        if (_resource.HasCollection && _bgObject != null)
            _rootHandleRegistration.UpdateRootHandle(_resourceTracker, (nint)_bgObject->ModelResourceHandle, _resource);
    }
}
