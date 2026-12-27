namespace Intoner.Objects.Interop
{
    internal abstract class ObjectCollisionOwner(CameraCollisionService collision, bool isolated, bool visible, bool cameraCollision) : IDisposable
    {
        protected CameraCollisionService Collision { get; } = collision;

        public bool IsIsolated { get; } = isolated;
        internal bool Visible { get; set; } = visible;
        internal bool CameraCollision { get; set; } = cameraCollision;
        internal Dictionary<nint, ulong>? ColliderLayers { get; set; }

        public void Dispose()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
        }

        protected abstract void Dispose(bool disposing);
    }
}
