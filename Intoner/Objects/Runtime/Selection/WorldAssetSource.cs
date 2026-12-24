using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Client.System.Resource.Handle;
using Intoner.Objects.Assets;
using Intoner.Objects.Interop;
using Intoner.Objects.Models;
using Intoner.Objects.Resources;
using Intoner.Objects.Runtime;
using Intoner.Objects.Utils;
using System.Diagnostics;
using System.Numerics;
using AxisAlignedBounds = FFXIVClientStructs.FFXIV.Common.Math.AxisAlignedBounds;
using SceneObject = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.Object;

namespace Intoner.Scene;

internal enum WorldAssetUnavailableReason
{
    None,
    UnresolvedResource,
    Animated,
}

internal sealed record WorldAsset(ObjectData Model, Matrix4x4 Transform, SceneOrientedBounds Bounds,
    WorldAssetUnavailableReason UnavailableReason = WorldAssetUnavailableReason.None)
{
    public long InstanceId { get; init; }
    public Quaternion Rotation { get; init; } = Quaternion.Identity;
    public Vector3 Scale { get; init; } = Vector3.One;
    public bool HasBounds { get; init; } = true;
    public string GeometryPath { get => field ?? Path; init; }

    public string Path => Model.RootResourcePath;
    public ObjectKind Kind => Model.Kind;

    public SceneTransform CreatePlacementTransform()
        => new() { Position = Transform.Translation, RotationDegrees = SceneTransformMath.ToRotationDegrees(Rotation), Scale = Scale };
}

internal readonly record struct WorldAssetRay(ScenePointerRay Ray, bool Hover = false)
{
    private const float OriginTolerance = 0.25f;
    private const float DirectionTolerance = 0.035f;

    public bool Covers(ScenePointerRay next)
        => Vector3.DistanceSquared(Ray.Origin, next.Origin) <= OriginTolerance * OriginTolerance
            && Vector3.DistanceSquared(Ray.Direction, next.Direction) <= DirectionTolerance * DirectionTolerance;

    public bool MayIntersect(SceneOrientedBounds bounds)
        => MayIntersect(bounds.Transform.Translation, bounds.HalfExtents.Length() * ObjectShapeMath.ResolveBoundingScale(bounds.Transform));

    public bool MayIntersect(Vector3 center, float radius)
    {
        if (Hover && radius > 0)
        {
            // at distance t the ray can move by the origin offset plus t times the direction change
            radius += OriginTolerance;
            radius += DirectionTolerance * (Vector3.Distance(Ray.Origin, center) + radius);
        }

        return SceneRaycastMath.MayIntersectSphere(Ray, center, radius);
    }
}

internal interface IWorldAssetSource
{
    /// <summary> captures ray candidates, one selected instance, or all assets when neither is supplied </summary>
    bool Capture(WorldAssetRay? ray, List<WorldAsset> assets, long selectedInstance = 0);

    void Clear();
}

internal sealed unsafe class WorldAssetSource(IObjectSceneState scene) : IWorldAssetSource
{
    private readonly record struct Resource(nint Handle, string Path, ObjectSnapshot? Owner)
    {
        public bool Matches(CachedAsset cached, ObjectKind kind)
            => cached.Asset.Kind == kind && Handle == cached.Resource.Handle
                && Owner?.Id == cached.Resource.Owner?.Id
                && string.Equals(Path, cached.Resource.Path, StringComparison.Ordinal)
                && (Owner?.Kind != kind || string.Equals(Owner.Model.RootResourcePath, cached.Asset.Path, StringComparison.Ordinal));

        public T? GetModel<T>(CachedAsset? cached) where T : ObjectData
        {
            if (cached is not null && SameModel(cached))
                return cached.Asset.Model as T;

            return Owner?.Model as T ?? cached?.Asset.Model as T;
        }

        private bool SameModel(CachedAsset cached)
            => ReferenceEquals(cached.Resource.Owner?.Model, Owner?.Model);

        public CachedAsset UpdateModel(CachedAsset cached, ObjectData model)
        {
            if (cached.Asset.Model != model)
                return new(this, cached.Asset with { Model = model }, cached.LocalCenter);

            return SameModel(cached) ? cached : new(this, cached.Asset, cached.LocalCenter);
        }

        public string ResolvePath(ObjectKind kind)
        {
            if (Owner?.Kind == kind)
                return ObjectSnapshotUtility.GetRootResourcePath(Owner);

            string path = Owner is null ? Path
                : ObjectMemoryResourcePathUtility.GetGamePathOrSelf(ObjectScopedResourcePathUtility.Strip(Path));
            return ObjectResolvedPath.FromGamePath(path).Path;
        }
    }

    private sealed record CachedAsset(Resource Resource, WorldAsset Asset, Vector3 LocalCenter)
    {
        public int Index { get; set; }

        public bool MatchesTransform(SceneObject* node)
            => Asset.Transform.Translation == (Vector3)node->Position && Asset.Rotation == (Quaternion)node->Rotation
                && Asset.Scale == (Vector3)node->Scale;
    }

    private sealed class AssetCache
    {
        private readonly Dictionary<nint, CachedAsset> _assets = [];
        private readonly List<(nint Address, CachedAsset? Cached)> _order = [];
        private int _count;
        private int _remaining;

        public void Begin()
        {
            _count = 0;
            _remaining = _assets.Count;
        }

        public CachedAsset? Find(nint address, bool fullScan)
        {
            if (!fullScan)
                return _assets.GetValueOrDefault(address);

            int index = _count++;
            CachedAsset? cached = index < _order.Count && _order[index].Address == address
                ? _order[index].Cached : Lookup(address, index);
            if (cached is not null)
                --_remaining;

            return cached;
        }

        private CachedAsset? Lookup(nint address, int index)
        {
            CachedAsset? cached = _assets.GetValueOrDefault(address);
            if (cached is not null)
                cached.Index = index;

            if (index == _order.Count)
                _order.Add((address, cached));
            else
                _order[index] = (address, cached);

            return cached;
        }

        public void Store(nint address, CachedAsset? previous, CachedAsset current)
        {
            current.Index = previous?.Index ?? _count - 1;
            _assets[address] = current;
            _order[current.Index] = (address, current);
        }

        public void Finish()
        {
            if (_count < _order.Count)
                _order.RemoveRange(_count, _order.Count - _count);

            if (_remaining == 0)
                return;

            foreach ((nint address, CachedAsset cached) in _assets)
            {
                if (cached.Index >= _count || _order[cached.Index].Address != address)
                    _assets.Remove(address);
            }
        }

        public void Clear()
        {
            _assets.Clear();
            _order.Clear();
        }
    }

    private readonly AssetCache _cache = new();
    private readonly List<(WorldAsset Asset, Vector3 Min, Vector3 Max)> _hoverAssets = [];
    private (long Refresh, long Active, long Selection) _hoverKey;
    private WorldAssetRay _hoverRay;
    private long _hoverTimestamp;
    private nint _activeLayout;
    private long _nextInstanceId;
    private readonly HashSet<nint> _excludedGraphics = [];
    private readonly HashSet<nint> _entryGraphics = [];
    private readonly Dictionary<nint, ObjectSnapshot> _localGraphics = [];
    private readonly Dictionary<nint, (string Path, bool Owned)> _resourcePaths = [];

    public bool Capture(WorldAssetRay? ray, List<WorldAsset> assets, long selectedInstance = 0)
    {
        ObjectSceneRefreshState refresh = scene.GetRefreshState();
        if (refresh.IsZoning)
        {
            Clear();
            return false;
        }

        World* world = World.Instance();
        LayoutWorld* layouts = LayoutWorld.Instance();

        if (world == null || layouts == null || layouts->ActiveLayout == null || layouts->ActiveLayout->InitState != 7)
        {
            Clear();
            return false;
        }

        if (_activeLayout != (nint)layouts->ActiveLayout)
        {
            Clear();
            _activeLayout = (nint)layouts->ActiveLayout;
        }

        WorldAssetRay query = ray.GetValueOrDefault();
        var key = query.Hover ? (refresh.Revision, scene.GetActiveRevision(), selectedInstance) : default;
        bool reuse = query.Hover && _hoverRay.Hover && _hoverKey == key && _hoverRay.Covers(query.Ray)
            && Stopwatch.GetElapsedTime(_hoverTimestamp) < TimeSpan.FromMilliseconds(100);
        if (!reuse)
        {
            ClearCapture();
            RefreshOwners();
            _cache.Begin();
            CaptureChildren((SceneObject*)world, ray, selectedInstance, assets);
            if (ray.HasValue || selectedInstance == 0)
                _cache.Finish();

            if (!query.Hover)
                return true;

            _hoverRay = query;
            _hoverKey = key;
            _hoverTimestamp = Stopwatch.GetTimestamp();
        }

        foreach ((WorldAsset asset, Vector3 min, Vector3 max) in _hoverAssets)
        {
            if (asset.InstanceId == selectedInstance || SceneRaycastMath.TryIntersectBounds(query.Ray, min, max, float.PositiveInfinity, out _))
                assets.Add(asset);
        }

        return true;
    }

    private void RefreshOwners()
    {
        IReadOnlyList<ObjectSceneEntry> entries = scene.GetEntriesSnapshot();
        for (int index = 0; index < entries.Count; ++index)
        {
            ObjectSceneEntry entry = entries[index];
            if (entry.Source.IsRuntimeOnly)
            {
                entry.Runtime.AppendGraphicsObjects(_excludedGraphics);
                continue;
            }

            _entryGraphics.Clear();
            entry.Runtime.AppendGraphicsObjects(_entryGraphics);
            foreach (nint address in _entryGraphics)
            {
                _localGraphics[address] = entry.Snapshot;
            }
        }
    }

    private void CacheHoverAsset(WorldAsset asset)
    {
        AxisAlignedBounds bounds = ObjectShapeMath.CreateAxisAlignedBounds(asset.Bounds.Transform, asset.Bounds.HalfExtents);
        Vector3 min = bounds.Min;
        Vector3 max = bounds.Max;
        Vector3 padding = (Vector3.One + Vector3.Max(Vector3.Abs(min), Vector3.Abs(max))) * NumericsUtility.ScalarEpsilon;
        _hoverAssets.Add((asset, min - padding, max + padding));
    }

    public void Clear()
    {
        _cache.Clear();
        _activeLayout = 0;
        ClearCapture();
    }

    private void ClearCapture()
    {
        _hoverRay = default;
        _hoverAssets.Clear();
        _excludedGraphics.Clear();
        _entryGraphics.Clear();
        _localGraphics.Clear();
        _resourcePaths.Clear();
    }

    private bool CaptureChildren(SceneObject* parent, WorldAssetRay? ray, long selectedInstance, List<WorldAsset> assets)
    {
        bool fullScan = ray.HasValue || selectedInstance == 0;
        foreach (SceneObject* child in parent->ChildObjects)
        {
            nint address = (nint)child;
            if (_excludedGraphics.Count != 0 && _excludedGraphics.Contains(address))
                continue;

            CachedAsset? cached = _cache.Find(address, fullScan);
            bool selected = selectedInstance != 0 && cached?.Asset.InstanceId == selectedInstance;
            if (fullScan || selected)
            {
                WorldAssetRay? filter = selected ? null : ray;
                CachedAsset? current = child->GetObjectType() switch
                {
                    ObjectType.BgObject => CaptureBgObject((BgObject*)child, filter, cached),
                    ObjectType.VfxObject => CaptureVfx((VfxObject*)child, filter, cached),
                    _ => null,
                };

                if (current is not null)
                {
                    if (!ReferenceEquals(current, cached))
                        _cache.Store(address, cached, current);

                    if (ray is { Hover: true })
                        CacheHoverAsset(current.Asset);
                    else
                        assets.Add(current.Asset);
                }

                if (!fullScan)
                    return true;
            }

            if (child->ChildObject != null && CaptureChildren(child, ray, selectedInstance, assets))
                return true;
        }

        return false;
    }

    private CachedAsset? CaptureBgObject(BgObject* model, WorldAssetRay? ray, CachedAsset? cached)
    {
        AxisAlignedBounds* boundsPtr = BgObjectSceneInterop.GetModelBounds(model);

        if (boundsPtr == null || !model->IsVisible
            || !ObjectShapeMath.TryGetCenterAndHalfExtents(*boundsPtr, out var center, out var halfExtents))
            return null;

        if (ray is { } broadRay)
        {
            Quaternion rotation = model->Rotation;
            Vector3 scale = model->Scale;
            Vector3 worldCenter = Vector3.Transform(center * scale, rotation) + (Vector3)model->Position;
            float vectorLengthSquared = rotation.X * rotation.X + rotation.Y * rotation.Y + rotation.Z * rotation.Z;
            float rotationScaleSquared = MathF.Max(1f, 1f + 4f * vectorLengthSquared * (rotation.LengthSquared() - 1f));
            float radius = MathF.Sqrt((halfExtents * scale).LengthSquared() * rotationScaleSquared);
            if (!broadRay.MayIntersect(worldCenter, radius))
                return null;
        }

        return ReadBgObject(model, cached, center, halfExtents);
    }

    private CachedAsset? ReadBgObject(BgObject* model, CachedAsset? cached, Vector3 center, Vector3 halfExtents)
    {
        if (!TryReadResource((nint)model, &model->ModelResourceHandle->ResourceHandle, cached, out Resource resource))
            return null;

        Vector4 dye = Vector4.One;
        var stain = model->StainBuffer;
        if (stain != null)
        {
            dye = stain->LinearFloatColor;
            dye.W = stain->SrgbByteColor.A / 255f;
        }

        float transparency = model->GetTransparency();
        bool covered = model->IsCoveredFromRain;
        bool animated = model->LoadedAnimationData != null && model->LoadedAnimationData->RenderSkeleton != null;
        if (cached is not null && (!resource.Matches(cached, ObjectKind.BgObject)
            || animated != (cached.Asset.UnavailableReason == WorldAssetUnavailableReason.Animated)))
            cached = null;

        WorldAsset? previous = cached?.Asset;
        string path = previous?.Path ?? resource.ResolvePath(ObjectKind.BgObject);
        BgObjectModel data = resource.GetModel<BgObjectModel>(cached) ?? new BgObjectModel { ModelPath = path.Length > 0 ? path : resource.Path };
        if (data.DyeColor != dye || data.Transparency.CompareTo(transparency) != 0 || data.IsCoveredFromRain != covered)
            data = data with { DyeColor = dye, Transparency = transparency, IsCoveredFromRain = covered };

        if (cached is not null && cached.LocalCenter == center && cached.Asset.Bounds.HalfExtents == halfExtents
            && cached.MatchesTransform((SceneObject*)model))
            return resource.UpdateModel(cached, data);

        Matrix4x4 transform = CreateTransform((SceneObject*)model);
        if (!NumericsUtility.IsFinite(transform) || !Matrix4x4.Invert(transform, out var inverse) || !NumericsUtility.IsFinite(inverse))
            return null;

        SceneOrientedBounds bounds = new(Matrix4x4.CreateTranslation(center) * transform, halfExtents);
        WorldAssetUnavailableReason reason = previous?.UnavailableReason ?? (ObjectAssetPathRules.IsCatalogModelPath(path)
            ? WorldAssetUnavailableReason.None : WorldAssetUnavailableReason.UnresolvedResource);
        WorldAsset asset = new(data, transform, bounds, animated ? WorldAssetUnavailableReason.Animated : reason)
        {
            InstanceId = previous?.InstanceId ?? ++_nextInstanceId, Rotation = model->Rotation, Scale = model->Scale,
            GeometryPath = previous?.GeometryPath ?? ObjectResourcePathUtility.NormalizeTrackedPath(resource.Path),
        };
        return new(resource, asset, center);
    }

    private CachedAsset? CaptureVfx(VfxObject* vfx, WorldAssetRay? ray, CachedAsset? cached)
    {
        ApricotResourceHandle* handle = ObjectSceneInterop.GetVfxResourceHandle(vfx);
        if (!ObjectSceneInterop.IsDrawObjectLoaded((DrawObject*)vfx) || !vfx->IsVisible
            || handle == null || handle->ReadState != 2 || handle->LoadState != 7)
        {
            return null;
        }

        bool hasBounds = ObjectSceneInterop.TryGetDrawObjectOrientedBounds((DrawObject*)vfx, out var nativeBounds);
        SceneOrientedBounds bounds = hasBounds ? new(nativeBounds.Transform, nativeBounds.HalfExtents) : default;
        if (ray is { } pointer && (!hasBounds || !pointer.MayIntersect(bounds)))
            return null;

        return ReadVfx(vfx, handle, cached, hasBounds ? bounds : null);
    }

    private CachedAsset? ReadVfx(VfxObject* vfx, ApricotResourceHandle* handle, CachedAsset? cached,
        in SceneOrientedBounds? capturedBounds)
    {
        SceneOrientedBounds bounds = capturedBounds.GetValueOrDefault();
        if (!NumericsUtility.IsFinite((Vector4)vfx->Color) || !float.IsFinite(vfx->Speed))
            return null;

        if (!TryReadResource((nint)vfx, (ResourceHandle*)handle, cached, out Resource resource))
            return null;

        if (cached is not null && !resource.Matches(cached, ObjectKind.Vfx))
            cached = null;

        WorldAsset? previous = cached?.Asset;
        string path = previous?.Path ?? resource.ResolvePath(ObjectKind.Vfx);
        VfxModel data = resource.GetModel<VfxModel>(cached) ?? new VfxModel { VfxPath = path };
        if (data.Color != (Vector4)vfx->Color || data.Speed.CompareTo(vfx->Speed) != 0)
            data = data with { Color = vfx->Color, Speed = vfx->Speed };

        if (cached is not null && cached.Asset.HasBounds == capturedBounds.HasValue && cached.Asset.Bounds == bounds
            && cached.MatchesTransform((SceneObject*)vfx))
            return resource.UpdateModel(cached, data);

        Matrix4x4 transform = CreateTransform((SceneObject*)vfx);
        if (!NumericsUtility.IsFinite(transform))
            return null;

        WorldAsset asset = new(data, transform, bounds, GameAssetPathRules.IsFileKind(path, GameAssetFileKind.Avfx)
            ? WorldAssetUnavailableReason.None : WorldAssetUnavailableReason.UnresolvedResource)
        {
            InstanceId = previous?.InstanceId ?? ++_nextInstanceId,
            Rotation = vfx->Rotation, Scale = vfx->Scale, HasBounds = capturedBounds.HasValue,
        };
        return new(resource, asset, default);
    }

    private static Matrix4x4 CreateTransform(SceneObject* node)
        => Matrix4x4.CreateScale(node->Scale) * Matrix4x4.CreateFromQuaternion(node->Rotation) * Matrix4x4.CreateTranslation(node->Position);

    private bool TryReadResource(nint address, ResourceHandle* handle, CachedAsset? cached, out Resource resource)
    {
        if (!_resourcePaths.TryGetValue((nint)handle, out var entry))
        {
            ObjectResourcePathEncoding.TryReadHandlePath(handle, out string path, cached?.Resource.Path);
            entry = (path, ObjectResourcePathUtility.IsOwnedResourcePath(path));
            _resourcePaths.Add((nint)handle, entry);
        }

        _localGraphics.TryGetValue(address, out ObjectSnapshot? owner);
        resource = new((nint)handle, entry.Path, owner);
        return owner is not null || !entry.Owned;
    }
}
