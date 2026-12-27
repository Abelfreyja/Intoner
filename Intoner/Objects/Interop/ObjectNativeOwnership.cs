using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using Intoner.Objects.Resources;
using Intoner.Services.Interop;
using System.Collections.Concurrent;

namespace Intoner.Objects.Interop
{
    internal sealed unsafe class ObjectNativeOwnership(ISigScanner sigScanner) : IDisposable
    {
        private readonly Lock _lock = new();
        private readonly HashSet<ObjectCollisionOwner> _owners = [];
        private readonly Dictionary<nint, FurnitureNativeInstance> _instances = [];
        private readonly Dictionary<nint, ObjectCollisionOwner> _colliders = [];
        private readonly ConcurrentDictionary<nint, ObjectSoundState> _vfxListeners = new();
        private readonly HashSet<nint> _creators = [];
        private readonly ThreadLocal<ObjectCollisionOwner?> _current = new();
        private int _cameraColliders;

        public ObjectCollisionOwner? CurrentOwner => _current.Value;
        public bool HasCameraColliders => Volatile.Read(ref _cameraColliders) > 0;

        public void RegisterOwner(ObjectCollisionOwner owner)
        {
            lock (_lock)
            {
                _owners.Add(owner);
            }
        }

        public bool ContainsOwner(ObjectCollisionOwner owner)
        {
            lock (_lock)
            {
                return _owners.Contains(owner);
            }
        }

        public bool RemoveOwner(ObjectCollisionOwner owner)
        {
            lock (_lock)
            {
                return _owners.Remove(owner);
            }
        }

        public ObjectCollisionOwner[] GetOwners()
        {
            lock (_lock)
            {
                return _owners.ToArray();
            }
        }

        public void SetCreators(ReadOnlySpan<nint> primaryCreators, nint secondaryCreator)
        {
            foreach (nint creator in primaryCreators)
            {
                _creators.Add(creator);
            }

            _creators.Add(secondaryCreator);
        }

        public Scope EnterCreation(ObjectCollisionOwner root)
            => new(this, root.IsIsolated ? root : null);

        public Scope EnterInstance(ILayoutInstance* instance)
            => new(this, GetFurnitureOwner(instance));

        public void Register(ILayoutInstance* instance)
        {
            FurnitureNativeInstance? root = _current.Value as FurnitureNativeInstance;
            SetFurnitureOwner(instance, root is not null && root.Owns(instance) && BelongsToFurniture(instance) ? root : null);
        }

        private FurnitureNativeInstance? SetFurnitureOwner(ILayoutInstance* instance, FurnitureNativeInstance? owner)
        {
            FurnitureNativeInstance? previous;
            lock (_lock)
            {
                if (owner == null && _instances.Count == 0)
                    return null;

                _instances.Remove((nint)instance, out previous);
                if (owner != null)
                    _instances.Add((nint)instance, owner);

                if (previous == null || previous == owner || !previous.TryDetach(instance))
                    return previous;
            }

            // release collection leases outside the ownership lock
            using var writes = ObjectResourceLog.DeferNativeWrites();
            previous.ClearResources();

            return previous;
        }

        private bool BelongsToFurniture(ILayoutInstance* instance)
        {
            if (ObjectLayoutInterop.IsSharedGroup(instance->Id.Type)
                || instance->Id.Type is InstanceType.BgPart or InstanceType.Light or InstanceType.Vfx or InstanceType.Sound or InstanceType.EnvSpace or InstanceType.EnvLocation)
            {
                return true;
            }

            return HasColliderCreator(instance->VirtualTable)
                || HasColliderCreator(NativeAddressResolver.ReadVirtualTable(sigScanner, instance->VirtualTable));
        }

        private bool HasColliderCreator(ILayoutInstance.ILayoutInstanceVirtualTable* table)
            => table != null && (_creators.Contains((nint)table->CreatePrimary) || _creators.Contains((nint)table->CreateSecondary));

        public bool Contains(ILayoutInstance* instance, FurnitureNativeInstance root)
            => GetFurnitureOwner(instance) == root;

        public FurnitureNativeInstance? GetFurnitureOwner(ILayoutInstance* instance)
        {
            lock (_lock)
            {
                return Match(instance, _instances.GetValueOrDefault((nint)instance));
            }
        }

        public Scope EnterDeinit(ILayoutInstance* instance)
        {
            FurnitureNativeInstance? previous = SetFurnitureOwner(instance, null);
            return new Scope(this, Match(instance, previous));
        }

        private static FurnitureNativeInstance? Match(ILayoutInstance* instance, FurnitureNativeInstance? root)
            => root is not null && root.Owns(instance) ? root : null;

        public void RegisterVfxListener(nint listener, ObjectSoundState? sound)
        {
            if (sound is null)
            {
                RemoveVfxListener(listener);
                return;
            }

            _vfxListeners[listener] = sound;
        }

        public ObjectSoundState? GetVfxOwner(nint listener)
            => _vfxListeners.TryGetValue(listener, out ObjectSoundState? sound) ? sound : null;

        public void RemoveVfxListener(nint listener)
            => _vfxListeners.TryRemove(listener, out _);

        public bool IsHidden(ILayoutInstance* instance)
            => GetFurnitureOwner(instance) is { Visible: false };

        public void RegisterCollider(Collider* collider, ulong layerMask)
        {
            ObjectCollisionOwner? root = _current.Value;
            if (collider == null || root is null)
            {
                return;
            }

            lock (_lock)
            {
                nint address = (nint)collider;
                RemoveColliderCore(address, root);
                _colliders.Add(address, root);
                (root.ColliderLayers ??= []).Add(address, layerMask);

                if (Participates(root, layerMask))
                {
                    ++_cameraColliders;
                }

                collider->LayerMask = root.Visible && root.CameraCollision ? layerMask : 0;
            }
        }

        public void RemoveCollider(Collider* collider)
        {
            lock (_lock)
            {
                RemoveColliderCore((nint)collider);
            }
        }

        public void SetParticipation(ObjectCollisionOwner root, bool visible, bool cameraCollision)
        {
            lock (_lock)
            {
                bool wasEnabled = root.Visible && root.CameraCollision;
                bool enabled = visible && cameraCollision;
                root.Visible = visible;
                root.CameraCollision = cameraCollision;

                if (root.ColliderLayers is not { } layers)
                {
                    return;
                }

                foreach ((nint address, ulong layerMask) in layers)
                {
                    if (wasEnabled != enabled && (layerMask & ObjectCollisionScene.CameraLayer) != 0)
                    {
                        _cameraColliders += enabled ? 1 : -1;
                    }

                    ((Collider*)address)->LayerMask = enabled ? layerMask : 0;
                }
            }
        }

        private void RemoveColliderCore(nint address, ObjectCollisionOwner? nextOwner = null)
        {
            if (_colliders.Remove(address, out ObjectCollisionOwner? root))
            {
                if (root is BgCollisionInstance bg && bg != nextOwner)
                {
                    bg.Detach(address);
                }

                root.ColliderLayers!.Remove(address, out ulong layerMask);

                if (Participates(root, layerMask))
                {
                    --_cameraColliders;
                }
            }
        }

        private static bool Participates(ObjectCollisionOwner root, ulong layerMask)
            => root.Visible && root.CameraCollision && (layerMask & ObjectCollisionScene.CameraLayer) != 0;

        public void Dispose()
        {
            _current.Dispose();
            _owners.Clear();
            _instances.Clear();
            _vfxListeners.Clear();
            _colliders.Clear();
            _creators.Clear();
            _cameraColliders = 0;
        }

        public readonly struct Scope : IDisposable
        {
            private readonly ObjectNativeOwnership? _owner;
            private readonly ObjectCollisionOwner? _previous;

            internal Scope(ObjectNativeOwnership owner, ObjectCollisionOwner? root)
            {
                _owner = owner;
                _previous = owner._current.Value;
                owner._current.Value = root;
            }

            public void Dispose()
            {
                if (_owner is not null)
                {
                    _owner._current.Value = _previous;
                }
            }
        }
    }
}
