using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Group;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Layer;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Node;
using Intoner.Objects.Models;
using Intoner.Objects.Utils;
using System.Numerics;
using AxisAlignedBounds = FFXIVClientStructs.FFXIV.Common.Math.AxisAlignedBounds;
using DrawObject = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.DrawObject;
using ObjectType = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.ObjectType;
using OrientedBounds = FFXIVClientStructs.FFXIV.Common.Math.OrientedBounds;
using SceneBgObject = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.BgObject;
using SceneObject = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.Object;

namespace Intoner.Objects.Interop;

internal unsafe ref struct SharedGroupBoundsQuery(SharedGroupLayoutInstance* root)
{
    private bool? _canReadRoot;

    public bool TryGetWorldBounds(out AxisAlignedBounds bounds)
    {
        bounds = default;
        ILayoutInstance* instance = (ILayoutInstance*)root;

        if (instance == null || instance->VirtualTable == null
            || instance->VirtualTable->GetAxisAlignedBoundsImpl == null || !CanReadRoot())
            return false;

        AxisAlignedBounds result = default;

        if (instance->GetAxisAlignedBoundsImpl(&result) == null || !ObjectShapeMath.IsValidBounds(result))
            return false;

        bounds = result;
        return true;
    }

    public bool TryGetOrientedBounds(ref AxisAlignedBounds? meshBounds, out OrientedBounds bounds)
    {
        bounds = default;

        if (root == null)
        {
            return false;
        }

        Matrix4x4 rootTransform = ObjectShapeMath.CreateRigidTransform(root->Transform.Translation, root->Transform.Rotation);

        if (!Matrix4x4.Invert(rootTransform, out Matrix4x4 inverseRootTransform))
        {
            return false;
        }

        ChildBounds query = new(inverseRootTransform, meshBounds);
        _canReadRoot = query.Visit(&root->Instances, collect: true);

        if (meshBounds.HasValue && !query.MeshBounds.HasValue)
        {
            query = new ChildBounds(inverseRootTransform, null);
            _canReadRoot = query.Visit(&root->Instances, collect: true);
        }

        meshBounds = query.MeshBounds;

        if (query.CombinedBounds is not { } local)
        {
            return false;
        }

        rootTransform.Translation = Vector3.Transform(local.Center, rootTransform);
        OrientedBounds result = new()
        {
            Transform = rootTransform,
            HalfExtents = local.HalfExtents,
        };

        if (!ObjectShapeMath.IsValidBounds(result))
        {
            return false;
        }

        bounds = result;
        return true;
    }

    public bool TryGetPlacementClearance(out ObjectPlacementClearance clearance, out InstanceType source)
    {
        clearance = default;
        source = default;

        if (root == null)
        {
            return false;
        }

        ILayoutInstance* target = ResolvePlacementInstance();
        source = target->Id.Type;

        if (target == (ILayoutInstance*)root && !CanReadRoot())
            return false;

        if (source == InstanceType.BgPart && _canReadRoot != true && !CanQueryMesh((BgPartsLayoutInstance*)target, out _))
            return false;

        if (target->VirtualTable == null || target->VirtualTable->GetOrientedBoundsImpl == null)
            return false;

        OrientedBounds bounds = default;
        return target->GetOrientedBoundsImpl(&bounds) != null
            && ObjectPlacementClearance.TryCreate(MathF.Min(bounds.HalfExtents.X, bounds.HalfExtents.Z), out clearance);
    }

    private bool CanReadRoot()
    {
        if (_canReadRoot is { } safe)
            return safe;

        ChildBounds query = default;
        safe = query.Visit(&root->Instances, collect: false);
        _canReadRoot = safe;
        return safe;
    }

    private ILayoutInstance* ResolvePlacementInstance()
    {
        ILayoutInstance* firstMesh = null;

        foreach (var child in root->Instances.Instances.AsSpan())
        {
            if (child.Value == null || child.Value->Instance == null)
            {
                continue;
            }

            ILayoutInstance* candidate = child.Value->Instance;

            if (candidate->Id.Type == InstanceType.SphereCastRange)
            {
                return candidate;
            }

            if (firstMesh == null && candidate->Id.Type == InstanceType.BgPart)
            {
                firstMesh = candidate;
            }
        }

        return firstMesh != null ? firstMesh : (ILayoutInstance*)root;
    }

    private static bool CanQueryMesh(BgPartsLayoutInstance* mesh, out bool ready)
    {
        SceneBgObject* graphics = mesh->GraphicsObject;
        ready = BgObjectSceneInterop.GetModelBounds(graphics) != null;
        return ready || !ObjectSceneInterop.IsDrawObjectLoaded((DrawObject*)graphics);
    }

    private struct ChildBounds(Matrix4x4 inverseRoot, AxisAlignedBounds? cachedMeshes)
    {
        private readonly bool _reuseMeshes = cachedMeshes.HasValue;
        private AxisAlignedBounds? _meshes = cachedMeshes;
        private AxisAlignedBounds? _live;
        private bool _missingMesh;

        public readonly AxisAlignedBounds? MeshBounds => _missingMesh ? null : _meshes;
        public readonly AxisAlignedBounds? CombinedBounds
            => _meshes is { } meshes && _live is { } live ? Union(meshes, live) : _meshes ?? _live;

        public bool Visit(ChildNodeContainer* container, bool collect)
        {
            bool safe = true;

            foreach (var child in container->Instances.AsSpan())
            {
                if (!collect && !safe)
                {
                    return false;
                }

                if (child.Value == null || child.Value->Instance == null)
                {
                    safe = false;
                    _missingMesh = true;
                    continue;
                }

                ILayoutInstance* instance = child.Value->Instance;
                InstanceType type = instance->Id.Type;

                if (type == InstanceType.BgPart)
                {
                    BgPartsLayoutInstance* mesh = (BgPartsLayoutInstance*)instance;
                    safe &= CanQueryMesh(mesh, out bool ready);

                    if (collect)
                    {
                        _missingMesh |= !ready || (!_reuseMeshes && !Include((DrawObject*)mesh->GraphicsObject, ref _meshes));
                    }

                    continue;
                }

                if (ObjectLayoutInterop.IsSharedGroup(type))
                {
                    safe &= Visit(&((SharedGroupLayoutInstance*)instance)->Instances, collect);
                }
                else if (collect && IsDynamicLeaf(type))
                {
                    SceneObject* primary = instance->GetGraphics();
                    IncludeLive(primary);
                    SceneObject* secondary = instance->GetGraphics2();

                    if (secondary != null && secondary != primary)
                    {
                        IncludeLive(secondary);
                    }
                }
            }

            return safe;
        }

        private void IncludeLive(SceneObject* graphics)
        {
            if (graphics == null)
            {
                return;
            }

            ObjectType type = graphics->GetObjectType();

            if (!ObjectSceneInterop.IsDrawObject(type)
                || (type == ObjectType.BgObject && BgObjectSceneInterop.GetModelBounds((SceneBgObject*)graphics) == null))
            {
                return;
            }

            Include((DrawObject*)graphics, ref _live);
        }

        private readonly bool Include(DrawObject* drawObject, ref AxisAlignedBounds? aggregate)
        {
            if (!ObjectSceneInterop.TryGetDrawObjectOrientedBounds(drawObject, out var bounds))
            {
                return false;
            }

            Matrix4x4 transform = bounds.Transform;
            // for bounds we use the first three columns only
            transform.M14 = transform.M24 = transform.M34 = 0f;
            transform.M44 = 1f;
            AxisAlignedBounds local = ObjectShapeMath.CreateAxisAlignedBounds(transform * inverseRoot, bounds.HalfExtents);
            aggregate = aggregate is { } previous ? Union(previous, local) : local;
            return true;
        }

        private static AxisAlignedBounds Union(AxisAlignedBounds a, AxisAlignedBounds b)
            => new() { Min = Vector3.Min(a.Min, b.Min), Max = Vector3.Max(a.Max, b.Max) };
    }

    internal static bool IsDynamicLeaf(InstanceType type)
        => type is not (InstanceType.Light or InstanceType.Sound or InstanceType.TargetMarker
            or InstanceType.ChairMarker or InstanceType.SphereCastRange);
}
