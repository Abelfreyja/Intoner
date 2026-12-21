using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Group;
using Intoner.Objects.Models;
using Intoner.Objects.Utils;
using Intoner.Services.Interop;
using Microsoft.Extensions.Logging;
using System.Runtime.InteropServices;
using SceneVfxObject = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.VfxObject;
using VfxResourceInstance = FFXIVClientStructs.FFXIV.Client.Graphics.Vfx.VfxResourceInstance;

namespace Intoner.Objects.Interop;

internal enum FurnitureCreateResult
{
    Failed,
    Created,
    CapacityExhausted,
}

internal sealed unsafe class ObjectNativeBindings
{
    public sealed class FurnitureBinding(nint createAddress, nint destroyAddress)
    {
        private const int HelperSubtype = 0x0C;
        // upper half of the furniture helper slots, outside the game's object table indices
        private const uint FirstKey = 0xFFF00000u | (HelperSubtype << 16) | 0x8000;
        private const uint LastKey = FirstKey | 0x7FFF;
        private readonly HashSet<uint> _liveKeys = [];
        private uint _nextKey = FirstKey;
        private readonly delegate* unmanaged<short, uint, Transform*, byte*, byte*, byte, uint, int, nint, nint, SharedGroupLayoutInstance*> _create
            = (delegate* unmanaged<short, uint, Transform*, byte*, byte*, byte, uint, int, nint, nint, SharedGroupLayoutInstance*>)createAddress;
        private readonly delegate* unmanaged<SharedGroupLayoutInstance**, nint, void> _destroy
            = (delegate* unmanaged<SharedGroupLayoutInstance**, nint, void>)destroyAddress;

        public bool IsAvailable => _create != null && _destroy != null;
        public long SlotReleaseRevision { get; private set; }

        public FurnitureCreateResult Create(Transform* transform, byte* path, FurnitureNativeInstance owner)
        {
            LayoutWorld* world = LayoutWorld.Addresses.Instance.Value != 0 ? LayoutWorld.Instance() : null;

            if (world == null || world->GlobalLayout == null)
            {
                return FurnitureCreateResult.Failed;
            }

            uint key = ReserveKey(world->GlobalLayout);

            if (key == 0)
            {
                return FurnitureCreateResult.CapacityExhausted;
            }

            try
            {
                owner.Reserve(world->GlobalLayout, key);
                owner.Instance = _create(-1, key, transform, path, null, 1, 0, HelperSubtype, 0, 0);
                return owner.Instance == null ? FurnitureCreateResult.Failed : FurnitureCreateResult.Created;
            }
            finally
            {
                if (owner.Instance == null)
                {
                    owner.ReleaseKey();
                    _liveKeys.Remove(key);
                }
            }
        }

        private uint ReserveKey(LayoutManager* layout)
        {
            if (_liveKeys.Count == LastKey - FirstKey + 1)
            {
                return 0;
            }

            uint first = _nextKey;
            do
            {
                uint key = _nextKey;
                _nextKey = key == LastKey ? FirstKey : key + 1;
                if (!_liveKeys.Contains(key) && !HasInstanceKey(layout, key))
                {
                    _liveKeys.Add(key);
                    return key;
                }
            }
            while (_nextKey != first);

            return 0;
        }

        private static bool HasInstanceKey(LayoutManager* layout, uint key)
        {
            foreach (var instances in layout->InstancesByType.Values)
            {
                if (instances.IsNull)
                {
                    continue;
                }

                var node = instances.Value->WithOps.Tree.FindLowerBound((ulong)key << 32).Bound;
                if (node != null && !node->_Isnil && (uint)(node->_Myval.Item1 >> 32) == key)
                {
                    return true;
                }
            }

            return false;
        }

        public void Destroy(FurnitureNativeInstance owner)
        {
            SharedGroupLayoutInstance* instance = owner.TakeInstance();
            if (owner.OwnsRoot(instance))
            {
                _destroy(&instance, 0);
            }

            if (_liveKeys.Remove(owner.ReleaseKey()))
            {
                ++SlotReleaseRevision;
            }
        }
    }

    [StructLayout(LayoutKind.Auto)]
    public readonly struct VfxBinding
    {
        private readonly nint _pauseToggleAddress;
        private readonly nint _isPausedAddress;
        private readonly nint _setSpeedAddress;

        public VfxBinding(nint pauseToggleAddress, nint isPausedAddress, nint setSpeedAddress)
        {
            _pauseToggleAddress = pauseToggleAddress;
            _isPausedAddress = isPausedAddress;
            _setSpeedAddress = setSpeedAddress;
        }

        public bool SupportsPlaybackState(float speed, bool paused)
            => (_setSpeedAddress != nint.Zero || NumericsUtility.IsNearlyEqual(speed, VfxModel.DefaultSpeed))
                && ((_pauseToggleAddress != nint.Zero && _isPausedAddress != nint.Zero) || !paused);

        public bool TryApplyPlaybackState(SceneVfxObject* vfxObject, float speed, bool paused)
        {
            if (!SupportsPlaybackState(speed, paused)
                || vfxObject == null || vfxObject->VfxResourceInstance == null)
            {
                return false;
            }

            if (_setSpeedAddress != nint.Zero)
            {
                var setSpeed = (delegate* unmanaged<SceneVfxObject*, float, void>)_setSpeedAddress;
                setSpeed(vfxObject, speed);
            }

            if (_pauseToggleAddress != nint.Zero && _isPausedAddress != nint.Zero)
            {
                var resourceInstance = vfxObject->VfxResourceInstance;
                var isPaused = (delegate* unmanaged<VfxResourceInstance*, byte>)_isPausedAddress;
                if ((isPaused(resourceInstance) != 0) != paused)
                {
                    var togglePause = (delegate* unmanaged<VfxResourceInstance*, void>)_pauseToggleAddress;
                    togglePause(resourceInstance);
                }
            }

            return true;
        }
    }

    private readonly ILogger<ObjectNativeBindings> _logger;

    public ObjectNativeBindings(ILogger<ObjectNativeBindings> logger, ISigScanner sigScanner)
    {
        _logger   = logger;
        BgObjects = new(NativeAddressResolver.TryResolveStaticPointerSlot(logger, sigScanner, IntonerSignatures.BgObjectBoundsManager));
        Furniture = CreateFurnitureBinding(sigScanner);
        Vfx       = CreateVfxBinding(sigScanner);
    }

    public BgObjectSceneInterop BgObjects { get; }
    public FurnitureBinding Furniture { get; }
    public VfxBinding Vfx { get; }

    private VfxBinding CreateVfxBinding(ISigScanner sigScanner)
    {
        nint pauseToggleAddress = NativeAddressResolver.TryResolveJmpCallTarget(
            _logger,
            sigScanner,
            IntonerSignatures.NativeVfxPauseToggle);
        nint isPausedAddress = NativeAddressResolver.TryResolveJmpCallTarget(
            _logger,
            sigScanner,
            IntonerSignatures.NativeVfxIsPaused);
        nint setSpeedAddress = NativeAddressResolver.TryScanSingleTextMatch(
            _logger,
            sigScanner,
            IntonerSignatures.NativeVfxSetSpeed.Signature,
            IntonerSignatures.NativeVfxSetSpeed.Label);

        return new VfxBinding(pauseToggleAddress, isPausedAddress, setSpeedAddress);
    }

    private FurnitureBinding CreateFurnitureBinding(ISigScanner sigScanner)
    {
        // builds the descriptor, allocates SharedGroupLayoutInstance, initializes it, then enters native create
        nint createAddress = NativeAddressResolver.TryResolveJmpCallTarget(
            _logger,
            sigScanner,
            IntonerSignatures.NativeFurnitureCreate);

        // handles helper unregister work, then calls cleanup, destructor, and free
        nint destroyAddress = NativeAddressResolver.TryResolveJmpCallTarget(
            _logger,
            sigScanner,
            IntonerSignatures.NativeFurnitureDestroy);

        return new FurnitureBinding(createAddress, destroyAddress);
    }
}
