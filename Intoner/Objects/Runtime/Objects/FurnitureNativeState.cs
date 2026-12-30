using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Group;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Layer;
using Intoner.Objects.Interop;
using Intoner.Objects.Models;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AxisAlignedBounds = FFXIVClientStructs.FFXIV.Common.Math.AxisAlignedBounds;
using OrientedBounds = FFXIVClientStructs.FFXIV.Common.Math.OrientedBounds;
using SceneBgObject = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.BgObject;

namespace Intoner.Objects.Runtime;

internal sealed unsafe class FurnitureNativeState(FurnitureNativeInstance native, ObjectFrameworkDiagnostics diagnostics)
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
    private EmittingParts? _emittingParts;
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

    public void Observe(bool ready, MaterialEmission emission)
    {
        SharedGroupLayoutInstance* instance = native.Instance;
        EmittingParts? parts = null;
        if (ready && (!emission.IsDefault || _emittingParts != null) && native.OwnsRoot(instance))
        {
            parts = _emittingParts ??= new();
            parts.Begin(emission);
        }

        bool wasReady = _meshesReady;
        _count = 0;
        _meshesReady = true;
        _hasLights = false;
        _hasDynamicGraphics = false;
        MembershipChanged = false;
        VisualsChanged = false;
        HasActiveColliders = false;

        bool geometryChanged = instance != null && ObserveInstance((ILayoutInstance*)instance, 0, ready && diagnostics.IsCapturing, parts);
        if (parts != null && !parts.End())
            _emittingParts = null;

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

    public ObjectRuntimeBounds GetBounds()
    {
        SharedGroupLayoutInstance* instance = native.Instance;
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

    private bool ObserveInstance(ILayoutInstance* instance, nint parent, bool inspectColliders, EmittingParts? parts)
    {
        if (inspectColliders && !HasActiveColliders)
        {
            HasActiveColliders = IsColliderActive(instance);
        }

        InstanceType type = instance->Id.Type;
        ref NativeBoundsInput geometry = ref ObserveNode(instance, parent, type);

        if (type == InstanceType.BgPart)
        {
            var graphics = ((BgPartsLayoutInstance*)instance)->GraphicsObject;
            bool loaded = geometry.TryObserve(graphics, out NativeBoundsChange change);
            if (!loaded)
            {
                _meshesReady = false;
                diagnostics.Count(ObjectFrameworkCounter.FurniturePendingMeshes);
            }

            if (parts != null && graphics != null && native.Owns(instance))
                parts.Observe((nint)instance, graphics, loaded);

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

            changed |= ObserveInstance(child.Value->Instance, (nint)instance, inspectColliders, parts);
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

    private sealed class EmittingParts
    {
        private readonly Dictionary<(nint Part, nint Graphics), (BgObjectSceneInterop.EmissionState State, int Frame)> _parts = [];
        private MaterialEmission _settings;
        private int _frame;
        private int _active;

        public void Begin(MaterialEmission settings)
        {
            _settings = settings;
            _active = 0;
            ++_frame;
        }

        public void Observe(nint part, SceneBgObject* graphics, bool hasBounds)
        {
            ref var entry = ref CollectionsMarshal.GetValueRefOrAddDefault(_parts, (part, (nint)graphics), out bool existing);
            if (existing && entry.Frame == _frame)
                return;

            entry.Frame = _frame;
            if (hasBounds || BgObjectSceneInterop.IsModelLoaded(graphics))
                entry.State.Update(graphics, _settings);

            if (entry.State.Active)
                ++_active;
        }

        public bool End()
        {
            if (_active != _parts.Count)
            {
                foreach (var (key, entry) in _parts)
                {
                    if (entry.Frame != _frame || !entry.State.Active)
                        _parts.Remove(key);
                }
            }

            return !_settings.IsDefault || _parts.Count != 0;
        }
    }
}
