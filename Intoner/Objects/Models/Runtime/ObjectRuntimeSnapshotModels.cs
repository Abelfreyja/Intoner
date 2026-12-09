using Intoner.Scene;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Models;

internal sealed record ObjectBoundsSnapshot : SceneItemBoundsSnapshot
{
    public ObjectBoundsSnapshot(ObjectSnapshot item, Vector3 min, Vector3 max, SceneOrientedBounds? localBounds,
        ObjectPlacementClearance? clearance, ObjectPlacementSurfaceSupport surfaceSupport)
        : base(item.Id, ResolveCategory(item.Kind), min, max, localBounds, item.Kind is ObjectKind.BgObject or ObjectKind.Furniture)
    {
        Name = item.Name;
        Kind = item.Kind;
        PlacementClearance = clearance;
        PlacementSurfaceSupport = surfaceSupport;
    }

    public string Name { get; }
    public ObjectKind Kind { get; }
    public ObjectPlacementClearance? PlacementClearance { get; }
    public ObjectPlacementSurfaceSupport PlacementSurfaceSupport { get; }

    public static ObjectBoundsSnapshot ReuseOrCreate(ObjectBoundsSnapshot? previous, ObjectSnapshot item, Vector3 min, Vector3 max,
        SceneOrientedBounds? localBounds, ObjectPlacementClearance? clearance, ObjectPlacementSurfaceSupport surfaceSupport)
        => previous is not null && previous.Id == item.Id && string.Equals(previous.Name, item.Name, StringComparison.Ordinal) && previous.Kind == item.Kind
            && previous.Min == min && previous.Max == max && previous.OrientedBounds == localBounds
            && previous.PlacementClearance == clearance && previous.PlacementSurfaceSupport == surfaceSupport
                ? previous : new(item, min, max, localBounds, clearance, surfaceSupport);

    private static SceneBoundsCategory ResolveCategory(ObjectKind kind)
        => kind switch
        {
            ObjectKind.BgObject => SceneBoundsCategory.BgObject,
            ObjectKind.Furniture => SceneBoundsCategory.Furniture,
            ObjectKind.Vfx => SceneBoundsCategory.Vfx,
            ObjectKind.Light => SceneBoundsCategory.Light,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
}

[StructLayout(LayoutKind.Auto)]
internal readonly record struct ObjectPlacementClearance(
    float Radius,
    float SnapAboveSurface,
    float SnapBelowSurface)
{
    public static bool TryCreate(float radius, out ObjectPlacementClearance clearance)
    {
        if (!IsValidRange(radius))
        {
            clearance = default;
            return false;
        }

        clearance = new ObjectPlacementClearance(radius, radius, radius);
        return true;
    }

    public bool IsValid
        => IsValidRange(Radius)
        && IsValidRange(SnapAboveSurface)
        && IsValidRange(SnapBelowSurface);

    private static bool IsValidRange(float value)
        => float.IsFinite(value) && value >= 0f;
}

[Flags]
internal enum ObjectPlacementSurfaceSupport
{
    None = 0,
    Tabletop = 1 << 0,
    Wall = 1 << 1,
}

internal enum ObjectSceneSourceKind
{
    Standalone = 1,
    PersistentLayout = 2,
    TemporaryLayout = 3,
}

internal enum ObjectSceneLifetimeKind
{
    LocalPersistent = 1,
    RuntimeOnly = 2,
}

[StructLayout(LayoutKind.Auto)]
internal readonly record struct ObjectSceneSource(
    ObjectSceneSourceKind Kind,
    Guid? LayoutId,
    string SourceKey)
{
    public static ObjectSceneSource CreateStandalone(Guid? layoutId = null)
        => new(ObjectSceneSourceKind.Standalone, layoutId, string.Empty);

    public static ObjectSceneSource CreatePersistentLayout(Guid layoutId)
        => new(ObjectSceneSourceKind.PersistentLayout, layoutId, layoutId.ToString("D"));

    public static ObjectSceneSource CreateTemporaryLayout(string sourceKey)
        => new(ObjectSceneSourceKind.TemporaryLayout, null, sourceKey);

    public ObjectSceneLifetimeKind Lifetime
        => Kind switch
        {
            ObjectSceneSourceKind.Standalone => ObjectSceneLifetimeKind.LocalPersistent,
            ObjectSceneSourceKind.PersistentLayout => ObjectSceneLifetimeKind.LocalPersistent,
            ObjectSceneSourceKind.TemporaryLayout => ObjectSceneLifetimeKind.RuntimeOnly,
            _ => ObjectSceneLifetimeKind.RuntimeOnly,
        };

    public bool IsLocalPersistent
        => Lifetime == ObjectSceneLifetimeKind.LocalPersistent;

    public bool IsRuntimeOnly
        => Lifetime == ObjectSceneLifetimeKind.RuntimeOnly;
}

internal enum ObjectRuntimeStateKind
{
    Active = 1,
    Inactive = 2,
    LocationMismatch = 3,
    LoadFailed = 4,
}

internal sealed record ObjectRuntimeStateSnapshot(
    Guid Id,
    ObjectRuntimeStateKind State,
    string? FailureCode);
