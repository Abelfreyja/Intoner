using Dalamud.Plugin.Services;
using Intoner.Objects.Interop;
using Intoner.Objects.Models;
using Intoner.Objects.Resources;
using Intoner.Scene;
using Microsoft.Extensions.Logging;
using AxisAlignedBounds = FFXIVClientStructs.FFXIV.Common.Math.AxisAlignedBounds;
using DrawObject = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.DrawObject;
using OrientedBounds = FFXIVClientStructs.FFXIV.Common.Math.OrientedBounds;
using SceneBgObject = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.BgObject;

namespace Intoner.Objects.Runtime;

internal sealed unsafe class BgObjectRuntime : DrawObjectRuntime
{
    private SceneBgObject* _bgObject;
    private readonly BgCollisionInstance _collision;
    private readonly IObjectResourceLoader _resourceLoader;
    private readonly string _collectionId;
    private BgColliderDefinition? _requestedColliderDefinition;
    private DeferredVisualState _deferredVisualState;
    private readonly ObjectResourceTracker _resourceTracker;
    private readonly string _resourceCollectionId;
    private string _modelPath;
    private ObjectResourceRegistration _rootHandleRegistration = new();
    private BgObjectSceneInterop.ModelLoadState? _lastModelLoadState;
    private NativeBoundsInput _boundsInput = new();
    private AxisAlignedBounds _worldBounds;
    private OrientedBounds _orientedBounds;
    private bool _worldBoundsValid;
    private bool _orientedBoundsValid;

    public override ObjectKind Kind
        => ObjectKind.BgObject;

    public override bool NeedsFrameworkUpdates
        => true;

    public override nint Address
        => (nint)_bgObject;

    protected override DrawObject* DrawObjectPointer
        => _bgObject != null ? (DrawObject*)_bgObject : null;

    internal BgObjectRuntime(
        IFramework framework,
        ILogger logger,
        ObjectSnapshot snapshot,
        SceneBgObject* bgObject,
        ObjectResourceTracker resourceTracker,
        ObjectResolvedRootPath resource,
        IObjectResourceLoader resourceLoader,
        CameraCollisionService cameraCollision,
        long? collisionRevision)
        : base(framework, logger, snapshot)
    {
        _bgObject = bgObject;
        _resourceTracker = resourceTracker;
        _modelPath = resource.ResolvedPath;
        _resourceCollectionId = resource.ResourceCollectionId;
        _resourceLoader = resourceLoader;
        _collectionId = snapshot.CollectionId;
        BgObjectModel model = (BgObjectModel)snapshot.Model;
        _requestedColliderDefinition = model.ColliderDefinition;
        _collision = cameraCollision.CreateBg(model, collisionRevision.HasValue ? model.ColliderDefinition : null, snapshot.Transform, snapshot.Visible);
        _deferredVisualState = new DeferredVisualState();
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
        if (_deferredVisualState.NeedsReplay)
        {
            _deferredVisualState.Replay<BgObjectModel>(Snapshot, ApplyRuntimeStateUnsafe, TryApplyVisualStateUnsafe);
        }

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

        var applyResult = _deferredVisualState.Apply<BgObjectModel>(
            snapshot,
            previousSnapshot,
            ApplyRuntimeStateUnsafe,
            static (model, previousModel) => model.NeedsVisualState(previousModel),
            TryApplyVisualStateUnsafe);
        UpdateRegisteredRootHandle();
        return applyResult;
    }

    protected override ObjectRuntimeUpdateResult RefreshResourcesUnsafe(ObjectSnapshot snapshot)
    {
        using ObjectResourceLoadScopeToken scope = _resourceLoader.EnterRootLoadScope(snapshot.CollectionId);
        ObjectResourceRevision? revision = ObjectResourceRoots.FromModel(snapshot.Model).GetLoadedRevision(
            snapshot.CollectionId, scope.Collection, out _);

        if (!string.Equals(_collectionId, snapshot.CollectionId, StringComparison.OrdinalIgnoreCase)
         || (_resourceCollectionId.Length != 0) != (scope.Collection is { Redirects.Count: > 0 })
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

    public override (bool World, bool Oriented) GetBounds(out AxisAlignedBounds worldBounds, out OrientedBounds orientedBounds)
    {
        worldBounds = default;
        orientedBounds = default;

        if (!ObserveBoundsInput())
        {
            return (false, false);
        }

        return (TryGetCachedWorldBounds(out worldBounds), TryGetCachedOrientedBounds(out orientedBounds));
    }

    public override bool TryGetBounds(out AxisAlignedBounds bounds)
    {
        bounds = default;
        return ObserveBoundsInput() && TryGetCachedWorldBounds(out bounds);
    }

    public override bool TryGetOrientedBounds(out OrientedBounds bounds)
    {
        bounds = default;
        return ObserveBoundsInput() && TryGetCachedOrientedBounds(out bounds);
    }

    private bool TryGetCachedWorldBounds(out AxisAlignedBounds bounds)
    {
        if (!_worldBoundsValid)
        {
            _worldBoundsValid = TryGetDrawObjectBounds(DrawObjectPointer, out _worldBounds);
        }

        bounds = _worldBounds;
        return _worldBoundsValid;
    }

    private bool TryGetCachedOrientedBounds(out OrientedBounds bounds)
    {
        if (!_orientedBoundsValid)
        {
            _orientedBoundsValid = TryGetDrawObjectOrientedBounds(DrawObjectPointer, out _orientedBounds);
        }

        bounds = _orientedBounds;
        return _orientedBoundsValid;
    }

    private bool ObserveBoundsInput()
    {
        bool ready = _boundsInput.TryObserve(_bgObject, out bool changed);
        if (changed)
        {
            _worldBoundsValid = false;
            _orientedBoundsValid = false;
        }
        return ready;
    }

    public override void AppendSelectionDraws(SceneSelectionCollector collector)
    {
        if (_bgObject == null
            || !Snapshot.Visible
            || !HasLoadedGraphics()
            || string.IsNullOrWhiteSpace(_modelPath))
        {
            return;
        }

        collector.AddModel(Snapshot, _modelPath, Snapshot.Transform);
    }

    protected override void DisposeUnsafe()
    {
        if (_bgObject == null)
        {
            return;
        }

        nint address = (nint)_bgObject;
        string modelPath = _modelPath;
        ObjectResourceLog.Write(() => Logger.LogInformation(
            "destroying bgobject 0x{Address:X} using model {ModelPath}",
            (ulong)address,
            modelPath));

        _collision.Dispose();
        _rootHandleRegistration.Clear(_resourceTracker);
        BgObjectSceneInterop.Destroy(_bgObject);

        _bgObject = null;
        _modelPath = string.Empty;
        _deferredVisualState.Reset();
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
        if (_bgObject == null)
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
            Snapshot.Id, (ulong)(nint)_bgObject, _modelPath, (ulong)state.Handle,
            state.DrawState, state.ReadState, state.LoadState, state.ResourceLodBytes,
            state.LodCount, BgObjectSceneInterop.GetCurrentLod(_bgObject));
    }

    private bool HasLoadedGraphics()
        => BgObjectSceneInterop.IsModelLoaded(_bgObject);

    private static bool NeedsModelReload(ObjectSnapshot snapshot, ObjectSnapshot previousSnapshot)
    {
        var model = (BgObjectModel)snapshot.Model;
        var previousModel = (BgObjectModel)previousSnapshot.Model;
        return !string.Equals(snapshot.CollectionId, previousSnapshot.CollectionId, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(model.ModelPath, previousModel.ModelPath, StringComparison.OrdinalIgnoreCase);
    }

    private void UpdateRegisteredRootHandle()
    {
        if (_bgObject == null || _resourceCollectionId.Length == 0)
        {
            _rootHandleRegistration.Clear(_resourceTracker);
            return;
        }

        var currentRootHandle = (nint)_bgObject->ModelResourceHandle;
        _rootHandleRegistration.UpdateRootHandle(
            _resourceTracker,
            currentRootHandle,
            new ObjectResourceScope(_resourceCollectionId, _modelPath));
    }
}
