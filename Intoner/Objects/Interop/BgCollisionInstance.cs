using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using Intoner.Objects.Models;
using Intoner.Scene;

namespace Intoner.Objects.Interop
{
    /// <summary> owns the current authored collider for one standalone bgobject </summary>
    internal sealed unsafe class BgCollisionInstance(CameraCollisionService collision, bool isolated, bool visible, bool cameraCollision)
        : ObjectCollisionOwner(collision, isolated, visible, cameraCollision)
    {
        private nint _address;
        private bool _resourceAvailable;

        internal Collider* Instance
        {
            get => (Collider*)Volatile.Read(ref _address);
            set => Volatile.Write(ref _address, (nint)value);
        }

        internal BgColliderDefinition? Definition { get; private set; }
        internal volatile SceneTransform? Transform;

        public bool NeedsBinding(ObjectSnapshot snapshot)
        {
            BgObjectModel model = (BgObjectModel)snapshot.Model;
            if (Definition != model.CameraCollider)
                return true;

            return model.UsesCameraCollision && (!CameraCollision
                || _resourceAvailable && Instance == null && Transform != snapshot.Transform);
        }

        public bool TryUpdate(ObjectSnapshot snapshot)
            => Collision.TryApplyBg(this, snapshot, _resourceAvailable, replace: false);

        public bool TryBind(ObjectSnapshot snapshot, bool resourceAvailable)
        {
            if (!Collision.TryApplyBg(this, snapshot, resourceAvailable, replace: true))
                return false;

            Definition = ((BgObjectModel)snapshot.Model).CameraCollider;
            _resourceAvailable = resourceAvailable;
            return true;
        }

        internal void Detach(nint address)
        {
            if (Interlocked.CompareExchange(ref _address, 0, address) == address)
                Transform = null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                Collision.DestroyBg(this);
        }

        internal Collider* TakeInstance()
            => (Collider*)Interlocked.Exchange(ref _address, 0);
    }
}
