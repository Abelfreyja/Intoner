using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Group;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Layer;
using Intoner.Objects.Interop;
using Intoner.Objects.Models;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AxisAlignedBounds = FFXIVClientStructs.FFXIV.Common.Math.AxisAlignedBounds;
using OrientedBounds = FFXIVClientStructs.FFXIV.Common.Math.OrientedBounds;

namespace Intoner.Objects.Runtime;

internal sealed unsafe class FurnitureNativeState(ObjectFrameworkDiagnostics diagnostics)
{
    [StructLayout(LayoutKind.Auto)]
    private struct BoundsInput
    {
        public nint Parent;
        public InstanceType Type;
        public NativeBoundsInput Geometry;
    }

    private readonly List<nint> _instances = [];
    private readonly List<BoundsInput> _boundsInputs = [];
    private int _count;
    private bool _meshesReady;
    private bool _hasLights;
    private bool _hasDynamicGraphics;
    private AxisAlignedBounds? _meshBounds;
    private AxisAlignedBounds? _worldBounds;
    private OrientedBounds? _orientedBounds;
    private ObjectPlacementClearance? _clearance;

    private bool CanReuseWorldBounds => _meshesReady && !_hasLights && !_hasDynamicGraphics;

    public IReadOnlyList<nint> Instances => _instances;
    public bool MembershipChanged { get; private set; }
    public bool VisualsChanged { get; private set; }
    public bool HasActiveColliders { get; private set; }

    public void Observe(SharedGroupLayoutInstance* instance, bool inspectColliders)
    {
        bool wasReady = _meshesReady;
        _count = 0;
        _meshesReady = true;
        _hasLights = false;
        _hasDynamicGraphics = false;
        MembershipChanged = false;
        VisualsChanged = false;
        HasActiveColliders = false;

        bool geometryChanged = instance != null && ObserveInstance((ILayoutInstance*)instance, 0, inspectColliders && diagnostics.IsCapturing);

        if (_count < _instances.Count)
        {
            _instances.RemoveRange(_count, _instances.Count - _count);
            _boundsInputs.RemoveRange(_count, _boundsInputs.Count - _count);
            MembershipChanged = true;
            VisualsChanged = true;
        }

        if (wasReady != _meshesReady || VisualsChanged || geometryChanged)
        {
            InvalidateBounds();
        }
    }

    public void InvalidateBounds()
    {
        _meshBounds = null;
        _worldBounds = null;
        _orientedBounds = null;
        _clearance = null;
    }

    public ObjectRuntimeBounds GetBounds(SharedGroupLayoutInstance* instance)
    {
        if (instance == null)
        {
            return default;
        }

        SharedGroupBoundsQuery query = new(instance);
        OrientedBounds? oriented = _orientedBounds ?? ReadOrientedBounds(ref query);
        AxisAlignedBounds? world = _worldBounds ?? ReadWorldBounds(ref query);
        return new ObjectRuntimeBounds(world, oriented, _clearance ?? ReadClearance(ref query));
    }

    private AxisAlignedBounds? ReadWorldBounds(ref SharedGroupBoundsQuery query)
    {
        diagnostics.Count(ObjectFrameworkCounter.FurnitureWorldBoundsQueries);
        if (!query.TryGetWorldBounds(out var bounds))
        {
            return null;
        }

        if (CanReuseWorldBounds)
        {
            _worldBounds = bounds;
        }

        return bounds;
    }

    private OrientedBounds? ReadOrientedBounds(ref SharedGroupBoundsQuery query)
    {
        diagnostics.Count(ObjectFrameworkCounter.FurnitureOrientedBoundsQueries);
        bool cached = _meshBounds.HasValue;
        bool available = query.TryGetOrientedBounds(ref _meshBounds, out var bounds);
        if (cached && _meshBounds.HasValue)
        {
            diagnostics.Count(ObjectFrameworkCounter.FurnitureMeshBoundsReuses);
        }
        else if (cached)
        {
            _meshesReady = false;
            InvalidateBounds();
        }

        if (!available)
        {
            _meshBounds = null;
            return null;
        }

        if (_meshesReady && !_hasDynamicGraphics && _meshBounds.HasValue)
        {
            _orientedBounds = bounds;
        }

        return bounds;
    }

    private ObjectPlacementClearance? ReadClearance(ref SharedGroupBoundsQuery query)
    {
        diagnostics.Count(ObjectFrameworkCounter.FurnitureClearanceQueries);
        if (!query.TryGetPlacementClearance(out var clearance, out InstanceType source))
        {
            return null;
        }

        bool cacheable = source switch
        {
            InstanceType.SphereCastRange => false,
            InstanceType.BgPart => _meshesReady,
            _ => CanReuseWorldBounds,
        };
        if (cacheable)
        {
            _clearance = clearance;
        }

        return clearance;
    }

    private bool ObserveInstance(ILayoutInstance* instance, nint parent, bool inspectColliders)
    {
        if (inspectColliders && !HasActiveColliders)
        {
            HasActiveColliders = IsColliderActive(instance);
        }

        InstanceType type = instance->Id.Type;
        ref NativeBoundsInput geometry = ref ObserveNode(instance, parent, type);

        if (type == InstanceType.BgPart)
        {
            if (!geometry.TryObserve(((BgPartsLayoutInstance*)instance)->GraphicsObject, out NativeBoundsChange change))
            {
                _meshesReady = false;
                diagnostics.Count(ObjectFrameworkCounter.FurniturePendingMeshes);
            }

            VisualsChanged |= change == NativeBoundsChange.Resource;
            return change != NativeBoundsChange.None;
        }

        if (!ObjectLayoutInterop.IsSharedGroup(type))
        {
            if (type == InstanceType.Light)
            {
                _hasLights = true;
                diagnostics.Count(ObjectFrameworkCounter.FurnitureLightNodes);
            }
            else if (SharedGroupBoundsQuery.IsDynamicLeaf(type))
            {
                _hasDynamicGraphics = true;
                diagnostics.Count(type == InstanceType.Vfx ? ObjectFrameworkCounter.FurnitureVfxNodes : ObjectFrameworkCounter.FurnitureOtherDynamicNodes);
            }

            return false;
        }

        SharedGroupLayoutInstance* group = (SharedGroupLayoutInstance*)instance;
        bool changed = geometry.ObserveTransform(in group->Transform);

        foreach (var child in group->Instances.Instances.AsSpan())
        {
            if (child.Value == null || child.Value->Instance == null)
            {
                _meshesReady = false;
                continue;
            }

            changed |= ObserveInstance(child.Value->Instance, (nint)instance, inspectColliders);
        }

        return changed;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool IsColliderActive(ILayoutInstance* instance)
        => instance->IsColliderActive();

    private ref NativeBoundsInput ObserveNode(ILayoutInstance* instance, nint parent, InstanceType type)
    {
        int index = _count++;

        if (index == _instances.Count)
        {
            _instances.Add(0);
            _boundsInputs.Add(default);
        }

        ref BoundsInput node = ref CollectionsMarshal.AsSpan(_boundsInputs)[index];

        if (_instances[index] != (nint)instance || node.Type != type)
        {
            MembershipChanged = true;
            _instances[index] = (nint)instance;
            node.Type = type;
            node.Geometry = default;
        }
        else if (node.Parent == parent)
        {
            return ref node.Geometry;
        }

        node.Parent = parent;
        VisualsChanged = true;
        return ref node.Geometry;
    }
}
