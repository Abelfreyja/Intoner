using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Group;
using Intoner.Objects.Resources;
using System.Text;

namespace Intoner.Objects.Interop
{
    /// <summary> owns one native furniture root </summary>
    internal sealed unsafe class FurnitureNativeInstance : ObjectCollisionOwner
    {
        private ResourceBindings? _resources;
        private nint _address;
        private LayoutManager* _layout;
        private uint _instanceKey;
        internal string RootPath { get; private set; } = string.Empty;
        internal ObjectSoundState Sound { get; } = new();
        internal FurnitureWallpaper Wallpaper;
        internal volatile bool EmoteTargetsDirty;

        internal FurnitureNativeInstance(CameraCollisionService collision, bool visible, bool cameraCollision)
            : base(collision, true, visible, cameraCollision)
        { }

        public SharedGroupLayoutInstance* Instance
        {
            get => (SharedGroupLayoutInstance*)Volatile.Read(ref _address);
            internal set => Volatile.Write(ref _address, (nint)value);
        }

        internal void Reserve(LayoutManager* layout, uint key)
        {
            _layout = layout;
            Volatile.Write(ref _instanceKey, key);
        }

        internal bool Owns(ILayoutInstance* instance)
        {
            uint key = Volatile.Read(ref _instanceKey);
            if (key == 0 || _layout == null || instance == null || instance->Layout != _layout || instance->Id.InstanceKey != key)
            {
                return false;
            }

            return instance->NestingLevel == 0
                ? instance->Id.Type == InstanceType.SharedGroup
                : instance->NestingLevel is >= 1 and <= 4;
        }

        internal bool OwnsRoot(SharedGroupLayoutInstance* instance)
            => Owns((ILayoutInstance*)instance) && instance->NestingLevel == 0;

        public void SetParticipation(bool visible, bool cameraCollision)
            => Collision.SetParticipation(this, visible, cameraCollision);

        public void SetSoundEnabled(bool enabled)
        {
            if (Sound.Enabled == enabled)
            {
                return;
            }

            Sound.Enabled = enabled;
            ObjectLayoutInterop.ApplyInstanceSound((ILayoutInstance*)Instance, enabled);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Collision.DestroyRoot(this);
            }
        }

        internal uint ReleaseKey()
            => Interlocked.Exchange(ref _instanceKey, 0);

        internal void BindResources(ObjectResourceTracker tracker, ObjectResourceScope rootScope)
        {
            RootPath = rootScope.ResolvedPath;
            if (rootScope.HasCollection)
                _resources = new(tracker, rootScope);
        }

        internal bool UpdateResources()
        {
            if (_resources is not { } resources)
                return false;

            lock (resources)
            {
                SharedGroupLayoutInstance* instance = Instance;
                return instance != null && resources.Update(instance);
            }
        }

        internal bool TryDetach(ILayoutInstance* instance)
        {
            nint address = (nint)instance;
            return address != 0 && address == Volatile.Read(ref _address)
                && Interlocked.CompareExchange(ref _address, 0, address) == address;
        }

        internal SharedGroupLayoutInstance* TakeInstance()
        {
            var instance = (SharedGroupLayoutInstance*)Interlocked.Exchange(ref _address, 0);
            if (instance != null)
                ClearResources();

            return instance;
        }

        internal void ClearResources()
        {
            if (Interlocked.Exchange(ref _resources, null) is not { } resources)
                return;

            lock (resources)
                resources.Clear();
        }

        private sealed class ResourceBindings(ObjectResourceTracker tracker, ObjectResourceScope rootScope)
        {
            private ObjectResourceRegistration _instance = new();
            private ObjectResourceRegistration _handle = new();
            private ObjectResourceScope _scope;
            private byte[] _primaryPath = [];

            internal bool Update(SharedGroupLayoutInstance* instance)
            {
                ReadOnlySpan<byte> path = instance->GetPrimaryPath().AsSpan();
                bool changed = !_scope.HasCollection || !path.SequenceEqual(_primaryPath);
                if (changed)
                {
                    _scope = path.IsEmpty ? rootScope : new(rootScope.ResourceCollectionId, Encoding.UTF8.GetString(path));
                    _primaryPath = path.ToArray();
                }

                if (changed || _instance.Address != (nint)instance)
                    _instance.UpdateRootInstance(tracker, (nint)instance, _scope);

                nint handle = (nint)instance->ResourceHandle;
                if (changed || _handle.Address != handle)
                    _handle.UpdateRootHandle(tracker, handle, _scope);

                return changed;
            }

            internal void Clear()
            {
                _instance.Clear(tracker);
                _handle.Clear(tracker);
            }
        }
    }
}
