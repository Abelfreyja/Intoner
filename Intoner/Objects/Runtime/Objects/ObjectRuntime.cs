using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using Intoner.Objects.Interop;
using Intoner.Objects.Models;
using Intoner.Objects.Resources;
using Intoner.Objects.Utils;
using Intoner.Scene;
using Intoner.Utils;
using Microsoft.Extensions.Logging;
using System.Numerics;
using System.Runtime.InteropServices;
using AxisAlignedBounds = FFXIVClientStructs.FFXIV.Common.Math.AxisAlignedBounds;
using OrientedBounds = FFXIVClientStructs.FFXIV.Common.Math.OrientedBounds;

namespace Intoner.Objects.Runtime;

/// <summary>
/// Describes the outcome of applying one sanitized snapshot to an active object runtime.
/// </summary>
internal enum ObjectRuntimeUpdateResult
{
    /// <summary>
    /// The snapshot was applied in place.
    /// </summary>
    Applied,

    /// <summary>
    /// The snapshot is valid, but this object runtime must be recreated to apply it.
    /// </summary>
    RequiresRecreate,

    /// <summary>
    /// The snapshot was rejected and should not be recreated automatically.
    /// </summary>
    Rejected,
}

/// <summary>
/// Describes the world bounds, oriented bounds, and placement clearance available for one object.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct ObjectRuntimeBounds(AxisAlignedBounds? World, OrientedBounds? Oriented,
    ObjectPlacementClearance? Clearance = null)
{
    public ObjectBoundsSnapshot? ToSnapshot(ObjectSnapshot item, ObjectPlacementSurfaceSupport support, ObjectBoundsSnapshot? previous)
    {
        if (World == null && Oriented == null && Clearance == null && item.Kind != ObjectKind.Light)
        {
            return null;
        }

        AxisAlignedBounds? world = World;
        SceneOrientedBounds? local = null;

        if (Oriented is { } oriented)
        {
            local = new SceneOrientedBounds(oriented.Transform, oriented.HalfExtents);
            world ??= ObjectShapeMath.CreateAxisAlignedBounds(oriented.Transform, oriented.HalfExtents);
        }

        Vector3 min = world.HasValue ? world.Value.Min : item.Transform.Position;
        Vector3 max = world.HasValue ? world.Value.Max : item.Transform.Position;

        if (previous != null && previous.Id == item.Id && previous.Kind == item.Kind
            && string.Equals(previous.Name, item.Name, StringComparison.Ordinal)
            && previous.Min == min && previous.Max == max && previous.OrientedBounds == local
            && previous.PlacementClearance == Clearance && previous.PlacementSurfaceSupport == support)
        {
            return previous;
        }

        return new ObjectBoundsSnapshot(item, min, max, local, Clearance, support);
    }
}

/// <summary>
/// Represents one active object instance in the game scene.
/// </summary>
internal interface IObjectRuntime : ISceneSelectableRuntime, IDisposable
{
    /// <summary>
    /// Gets the object kind handled by this object runtime.
    /// </summary>
    ObjectKind Kind { get; }

    /// <summary>
    /// Gets the current sanitized snapshot applied to this object runtime.
    /// </summary>
    new ObjectSnapshot Snapshot { get; }

    /// <summary>
    /// Gets the revisions in use, or null while collection resources are pending.
    /// </summary>
    ObjectResourceRevision? ResourceRevision { get; }

    /// <summary>
    /// Gets the current native address for this object runtime.
    /// </summary>
    nint Address { get; }

    /// <summary> Adds owned graphics addresses on the framework thread. </summary>
    void AppendGraphicsObjects(HashSet<nint> graphics);

    /// <summary>
    /// Gets whether the object runtime needs framework updates.
    /// </summary>
    bool NeedsFrameworkUpdates { get; }

    /// <summary>
    /// Runs one framework update step.
    /// </summary>
    void FrameworkUpdate();

    /// <summary>
    /// Resolves the world bounds, oriented bounds, and placement clearance for one scene update.
    /// </summary>
    /// <returns>The available bounds and clearance, with null for any missing values.</returns>
    ObjectRuntimeBounds GetBounds();

    /// <summary>
    /// Attempts to apply the given sanitized snapshot to this object runtime.
    /// </summary>
    /// <param name="snapshot">The sanitized snapshot to apply.</param>
    /// <returns>
    /// The update result. 'Applied' means the object runtime updated in place, 'RequiresRecreate' means the manager should recreate it,
    /// and 'Rejected' means the snapshot should not be recreated automatically.
    /// </returns>
    ObjectRuntimeUpdateResult TryUpdate(ObjectSnapshot snapshot);

    /// <summary>
    /// Applies a collection id only snapshot change while resource materialization is still pending.
    /// </summary>
    /// <param name="snapshot">the sanitized snapshot with the pending collection id</param>
    /// <returns>the update result</returns>
    ObjectRuntimeUpdateResult TryUpdateCollectionAssignment(ObjectSnapshot snapshot);

    /// <summary>
    /// Attempts to reload collection backed resources without changing the stored object snapshot.
    /// </summary>
    /// <param name="snapshot">the desired active snapshot</param>
    /// <returns>the refresh result</returns>
    ObjectRuntimeUpdateResult TryRefreshResources(ObjectSnapshot snapshot);

    /// <summary>
    /// gets native placement surfaces exposed by this object runtime
    /// </summary>
    ObjectPlacementSurfaceSupport PlacementSurfaceSupport { get; }

    /// <summary> checks a live collider against this runtime on the framework thread </summary>
    /// <param name="colliderAddress"> the collider returned by the current native query </param>
    /// <returns> true when this runtime owns the collider </returns>
    bool ContainsCollider(nint colliderAddress);
}

internal struct DeferredVisualState<TModel>(
    Action<ObjectSnapshot> applyRuntimeState,
    Func<TModel, TModel, bool> needsVisualState,
    Func<TModel, bool> tryApplyVisualState) where TModel : ObjectData
{
    private bool _runtimeStateApplied;
    public bool NeedsReplay { get; private set; }

    public void RequestReplay()
        => NeedsReplay = true;

    public void Apply(ObjectSnapshot snapshot, ObjectSnapshot previous)
    {
        if (_runtimeStateApplied && !NeedsReplay && snapshot.Transform == previous.Transform
            && snapshot.Visible == previous.Visible && snapshot.Model == previous.Model)
            return;

        applyRuntimeState(snapshot);
        _runtimeStateApplied = true;
        TModel model = (TModel)snapshot.Model;

        if (NeedsReplay || needsVisualState(model, (TModel)previous.Model))
            NeedsReplay = !tryApplyVisualState(model);
    }

    public void Replay(ObjectSnapshot snapshot)
    {
        if (NeedsReplay)
            Apply(snapshot, snapshot);
    }
}

internal abstract class ObjectRuntime : IObjectRuntime
{
    protected const byte DestroyFlagsFree = 1;

    private int _disposed;

    protected IFramework Framework { get; }
    protected ILogger Logger { get; }

    public ObjectSnapshot Snapshot { get; protected set; }
    public ObjectResourceRevision? ResourceRevision { get; internal set; }
    SceneItemSnapshot ISceneItemRuntime.Snapshot => Snapshot;

    public abstract ObjectKind Kind { get; }
    public virtual bool NeedsFrameworkUpdates => false;
    public virtual ObjectPlacementSurfaceSupport PlacementSurfaceSupport => ObjectPlacementSurfaceSupport.None;
    public virtual bool ContainsCollider(nint colliderAddress) => false;
    public abstract nint Address { get; }

    protected ObjectRuntime(IFramework framework, ILogger logger, ObjectSnapshot snapshot)
    {
        Framework = framework;
        Logger = logger;
        Snapshot = snapshot;
    }

    internal virtual void Initialize()
    {
    }

    public ObjectRuntimeUpdateResult TryUpdate(ObjectSnapshot snapshot)
        => RunOnFrameworkThread(() => TryUpdateUnsafe(snapshot));

    public ObjectRuntimeUpdateResult TryUpdateCollectionAssignment(ObjectSnapshot snapshot)
        => RunOnFrameworkThread(() => TryUpdateCollectionAssignmentUnsafe(snapshot));

    public ObjectRuntimeUpdateResult TryRefreshResources(ObjectSnapshot snapshot)
        => RunOnFrameworkThread(() => RefreshResourcesUnsafe(snapshot));

    public void FrameworkUpdate()
        => FrameworkUpdateUnsafe();

    public abstract void AppendSelectionDraws(SceneSelectionCollector collector);

    public abstract void AppendGraphicsObjects(HashSet<nint> graphics);

    public abstract ObjectRuntimeBounds GetBounds();

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!disposing || Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (FrameworkThreadUtility.TryRun(Framework, () =>
            {
                using ObjectResourceLog.WriteScope logWrites = ObjectResourceLog.DeferWrites();
                DisposeUnsafe();
            }))
        {
            return;
        }

        Logger.LogWarning(
            "framework is unloading, skipping object runtime destroy for {Kind} 0x{Address:X}",
            Kind,
            (ulong)Address);
    }

    protected virtual ObjectRuntimeUpdateResult ValidateSnapshotUpdate(ObjectSnapshot snapshot)
        => ObjectRuntimeUpdateResult.Applied;

    protected virtual ObjectRuntimeUpdateResult RefreshResourcesUnsafe(ObjectSnapshot snapshot)
        => ObjectRuntimeUpdateResult.Rejected;

    protected abstract ObjectRuntimeUpdateResult ApplySnapshotUnsafe(ObjectSnapshot snapshot, ObjectSnapshot previousSnapshot);

    protected virtual void FrameworkUpdateUnsafe()
    {
    }

    protected abstract void DisposeUnsafe();

    protected T RunOnFrameworkThread<T>(Func<T> func)
        => FrameworkThreadUtility.Run(Framework, func);

    protected void RunOnFrameworkThread(Action action)
        => FrameworkThreadUtility.Run(Framework, action);

    protected static Quaternion CreateRotation(Vector3 rotationDegrees)
        => SceneTransformMath.CreateRotationQuaternion(rotationDegrees);

    private ObjectRuntimeUpdateResult TryUpdateUnsafe(ObjectSnapshot snapshot)
    {
        var validationResult = ValidateSnapshotUpdate(snapshot);
        if (validationResult != ObjectRuntimeUpdateResult.Applied)
        {
            return validationResult;
        }

        var previousSnapshot = Snapshot;
        var applyResult = ApplySnapshotUnsafe(snapshot, previousSnapshot);
        if (applyResult != ObjectRuntimeUpdateResult.Applied)
        {
            return applyResult;
        }

        Snapshot = snapshot;
        return ObjectRuntimeUpdateResult.Applied;
    }

    private ObjectRuntimeUpdateResult TryUpdateCollectionAssignmentUnsafe(ObjectSnapshot snapshot)
    {
        if (!ObjectSnapshotUtility.IsCollectionOnlyChange(Snapshot, snapshot))
        {
            return ObjectRuntimeUpdateResult.Rejected;
        }

        Snapshot = snapshot;
        return ObjectRuntimeUpdateResult.Applied;
    }
}

internal abstract unsafe class DrawObjectRuntime : ObjectRuntime
{
    internal static void DestroyNative(DrawObject* drawObject)
    {
        drawObject->CleanupRender();
        drawObject->Dtor(DestroyFlagsFree);
    }

    protected abstract DrawObject* DrawObjectPointer { get; }

    public override nint Address => (nint)DrawObjectPointer;

    public override void AppendGraphicsObjects(HashSet<nint> graphics)
    {
        nint address = Address;

        if (address != 0)
        {
            graphics.Add(address);
        }
    }

    protected DrawObjectRuntime(IFramework framework, ILogger logger, ObjectSnapshot snapshot)
        : base(framework, logger, snapshot)
    {
    }

    public override ObjectRuntimeBounds GetBounds()
        => ReadBounds(default);

    protected ObjectRuntimeBounds ReadBounds(in ObjectRuntimeBounds cached)
    {
        DrawObject* draw = DrawObjectPointer;
        AxisAlignedBounds? world = cached.World;
        OrientedBounds? oriented = cached.Oriented;
        if (!world.HasValue && ObjectSceneInterop.TryGetDrawObjectBounds(draw, out var axisBounds))
        {
            world = axisBounds;
        }

        if (!oriented.HasValue && ObjectSceneInterop.TryGetDrawObjectOrientedBounds(draw, out var localBounds))
        {
            oriented = localBounds;
        }

        return new ObjectRuntimeBounds(world, oriented);
    }
}
