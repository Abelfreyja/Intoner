using Dalamud.Plugin.Services;
using Intoner.Objects.Models;
using Intoner.Objects.Utils;
using Intoner.Utils;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Intoner.Scene;

internal enum WorldAssetPickStatus
{
    None,
    Loading,
    Unavailable,
    Hit,
}

internal readonly record struct WorldAssetPickResult(WorldAssetPickStatus Status, WorldAsset? Asset = null, SceneSurfaceHit Hit = default)
{
    public static readonly WorldAssetPickResult None = new(WorldAssetPickStatus.None);
}

internal sealed record WorldAssetPickState(bool IsPicking, WorldAssetPickResult Hover)
{
    public WorldAsset? SelectedAsset { get; init; }
    public bool HasLiveSelection { get; init; }
    public WorldAsset? LiveSelection => HasLiveSelection ? SelectedAsset : null;
    public IReadOnlyList<WorldAsset> Nearby { get; init; } = [];
    public IReadOnlyList<WorldAsset> Recent { get; init; } = [];
    public Vector3 NearbyOrigin { get; init; }
    public bool NearbyFromCamera { get; init; }
    public long SelectedInstanceId => SelectedAsset?.InstanceId ?? 0;

    public string? SelectedPath => SelectedAsset?.Path;
}

internal sealed class WorldAssetPicker(IFramework framework, IWorldAssetSource source, ISceneSelectionGeometryProvider geometry, IObjectTable objectTable)
{
    private const int RecentLimit = 32;
    private readonly List<WorldAsset> _assets = [];
    private readonly List<WorldAsset> _nearbyCapture = [];
    private float[] _nearbyDistances = [];
    private readonly List<(WorldAsset Asset, float Distance)> _candidates = [];
    private WorldAssetPickState _state = new(false, WorldAssetPickResult.None);

    public WorldAssetPickState State => Volatile.Read(ref _state);

    public void Begin()
        => FrameworkThreadUtility.Run(framework, () => Publish(State with { IsPicking = true, Hover = WorldAssetPickResult.None }));

    public void Cancel()
        => FrameworkThreadUtility.Run(framework, () => Publish(State with { IsPicking = false, Hover = WorldAssetPickResult.None }));

    public WorldAssetPickResult Update(ScenePointerRay ray)
        => FrameworkThreadUtility.Run(framework, () => UpdateCore(ray, hover: true));

    private WorldAssetPickResult SetHover(WorldAssetPickResult result)
    {
        if (State.Hover != result)
        {
            Publish(State with { Hover = result });
        }
        return result;
    }

    public WorldAssetPickResult UpdateScreen(Vector2 viewportPosition, Vector2 viewportSize, Vector2 pointerPosition)
        => FrameworkThreadUtility.Run(framework, () => UpdateScreenCore(viewportPosition, viewportSize, pointerPosition, hover: true));

    public bool ConfirmScreen(Vector2 viewportPosition, Vector2 viewportSize, Vector2 pointerPosition)
        => FrameworkThreadUtility.Run(framework, () => UpdateScreenCore(viewportPosition, viewportSize, pointerPosition, hover: false))
            .Status == WorldAssetPickStatus.Hit;

    private WorldAssetPickResult UpdateScreenCore(Vector2 viewportPosition, Vector2 viewportSize, Vector2 pointerPosition, bool hover)
    {
        if (!State.IsPicking)
        {
            return WorldAssetPickResult.None;
        }

        return SceneScreenRaycaster.TryBuildScreenRay(viewportPosition, viewportSize, pointerPosition, out Vector3 origin, out Vector3 direction)
            ? UpdateCore(new(origin, direction), hover)
            : SetHover(new(WorldAssetPickStatus.Unavailable));
    }

    public bool Confirm(ScenePointerRay ray)
        => FrameworkThreadUtility.Run(framework, () => UpdateCore(ray, hover: false)).Status == WorldAssetPickStatus.Hit;

    private WorldAssetPickResult UpdateCore(ScenePointerRay ray, bool hover)
    {
        if (!State.IsPicking)
            return WorldAssetPickResult.None;

        if (!NumericsUtility.IsFinite(ray.Origin) || !NumericsUtility.TryNormalize(ray.Direction, out var direction))
            return SetHover(WorldAssetPickResult.None);

        ray = ray with { Direction = direction };
        if (!Capture(new WorldAssetRay(ray, hover), State.LiveSelection?.InstanceId ?? 0))
            return SetHover(new(WorldAssetPickStatus.Unavailable));

        _candidates.Clear();
        foreach (WorldAsset asset in _assets)
        {
            if (asset.HasBounds && SceneBoundsRaycaster.TryIntersectOrientedBoundsNormalized(ray, asset.Bounds, out float distance))
                _candidates.Add((asset, distance));
        }

        _assets.Clear();
        _candidates.Sort(static (left, right) => left.Distance.CompareTo(right.Distance));
        WorldAssetPickResult result = PickNearest(ray);
        _candidates.Clear();
        if (hover || result is not { Status: WorldAssetPickStatus.Hit, Asset: { } picked })
            return SetHover(result);

        if (!State.IsPicking)
            return WorldAssetPickResult.None;

        SelectCore(picked, picked);
        return result;
    }

    private WorldAssetPickResult PickNearest(ScenePointerRay ray)
    {
        WorldAssetPickResult result = WorldAssetPickResult.None;
        float hitDistance = float.PositiveInfinity;
        WorldAsset? pending = null;

        foreach ((WorldAsset asset, float distance) in _candidates)
        {
            if (distance >= hitDistance)
            {
                break;
            }

            if (asset.UnavailableReason != WorldAssetUnavailableReason.None || asset.Kind == ObjectKind.Vfx)
            {
                if (pending is not null)
                    break;

                return asset.UnavailableReason != WorldAssetUnavailableReason.None
                    ? new(WorldAssetPickStatus.Unavailable, asset)
                    : new(WorldAssetPickStatus.Hit, asset,
                        new SceneSurfaceHit(ray.Origin + ray.Direction * distance, -ray.Direction, Distance: distance));
            }

            if (pending is not null && string.Equals(asset.GeometryPath, pending.GeometryPath, StringComparison.OrdinalIgnoreCase))
                continue;

            SceneGeometryAvailability availability = geometry.RequestRaycastGeometry(asset.GeometryPath, out SceneSelectionGeometry triangles);
            if (pending is not null)
                break;

            if (availability == SceneGeometryAvailability.Loading)
            {
                pending = asset;
                continue;
            }

            if (availability == SceneGeometryAvailability.Unavailable)
                return new(WorldAssetPickStatus.Unavailable, asset);

            if (SceneGeometryRaycaster.TryCreateTarget(triangles, asset.Transform, out SceneGeometryRaycastTarget target)
                && SceneGeometryRaycaster.TryRaycastNormalized(target, ray, hitDistance, out SceneSurfaceHit hit))
            {
                hitDistance = hit.Distance;
                result = new(WorldAssetPickStatus.Hit, asset, hit);
            }
        }

        return pending is null ? result : new(WorldAssetPickStatus.Loading, pending);
    }

    public void RefreshNearby()
        => FrameworkThreadUtility.Run(framework, () => RefreshNearbyCore(State.NearbyFromCamera));

    public void ToggleNearbyOrigin()
        => FrameworkThreadUtility.Run(framework, () => RefreshNearbyCore(!State.NearbyFromCamera));

    private void RefreshNearbyCore(bool fromCamera)
    {
        Vector3? origin;
        if (fromCamera)
        {
            origin = SceneViewportProjection.TryGetEditorCameraPosition(out Vector3 cameraPosition) ? cameraPosition : null;
        }
        else
        {
            origin = objectTable.LocalPlayer?.Position;
        }

        if (origin is not { } referencePoint || !NumericsUtility.IsFinite(referencePoint) || !Capture(null))
        {
            _nearbyCapture.Clear();
            Publish(State with { Nearby = [], NearbyFromCamera = fromCamera });
            return;
        }

        _assets.RemoveAll(static asset => asset.UnavailableReason != WorldAssetUnavailableReason.None);
        WorldAssetPickState state = State;
        bool sameAssets = CollectionsMarshal.AsSpan(_nearbyCapture)
            .SequenceEqual<WorldAsset>(CollectionsMarshal.AsSpan(_assets), ReferenceEqualityComparer.Instance);
        if (!sameAssets)
        {
            _nearbyCapture.Clear();
            _nearbyCapture.AddRange(_assets);
        }

        bool moved = state.NearbyOrigin != referencePoint;
        if (!sameAssets || moved || state.NearbyFromCamera != fromCamera)
        {
            Publish(state with
            {
                Nearby = sameAssets && (!moved || IsDistanceOrdered(state.Nearby, referencePoint))
                    ? state.Nearby : SortNearby(referencePoint),
                NearbyOrigin = referencePoint,
                NearbyFromCamera = fromCamera,
            });
        }

        _assets.Clear();
    }

    private static bool IsDistanceOrdered(IReadOnlyList<WorldAsset> assets, Vector3 origin)
    {
        float previous = 0;
        for (int i = 0; i < assets.Count; ++i)
        {
            float distance = Vector3.DistanceSquared(assets[i].Transform.Translation, origin);
            if (distance < previous)
                return false;
            previous = distance;
        }

        return true;
    }

    private WorldAsset[] SortNearby(Vector3 origin)
    {
        WorldAsset[] nearby = _assets.ToArray();
        if (_nearbyDistances.Length < nearby.Length)
            _nearbyDistances = new float[_assets.Capacity];

        for (int i = 0; i < nearby.Length; ++i)
            _nearbyDistances[i] = Vector3.DistanceSquared(nearby[i].Transform.Translation, origin);

        Array.Sort(_nearbyDistances, nearby, 0, nearby.Length);
        return nearby;
    }

    public void Select(WorldAsset asset)
        => FrameworkThreadUtility.Run(framework, () =>
        {
            _assets.Clear();
            WorldAsset? current = source.Capture(null, _assets, asset.InstanceId) ? FindInstance(asset.InstanceId) : null;
            SelectCore(asset, current is { UnavailableReason: WorldAssetUnavailableReason.None } ? current : null);
            _assets.Clear();
        });

    private void SelectCore(WorldAsset picked, WorldAsset? current)
    {
        List<WorldAsset> recent = new(State.Recent);
        recent.RemoveAll(entry => entry.InstanceId == picked.InstanceId);
        recent.Insert(0, current ?? picked);
        if (recent.Count > RecentLimit)
        {
            recent.RemoveAt(RecentLimit);
        }

        Publish(State with
        {
            IsPicking = false, Hover = WorldAssetPickResult.None,
            SelectedAsset = current ?? picked, HasLiveSelection = current is not null,
            Recent = recent.ToArray(),
        });
    }

    public void RefreshSelection()
    {
        if (State.LiveSelection is not null)
        {
            FrameworkThreadUtility.Run(framework, RefreshSelectionCore);
        }
    }

    private void RefreshSelectionCore()
    {
        if (State.LiveSelection is { } selected)
        {
            Capture(null, selected.InstanceId);
            _assets.Clear();
        }
    }

    private bool Capture(WorldAssetRay? ray, long selectedInstance = 0)
    {
        _assets.Clear();
        bool available = source.Capture(ray, _assets, selectedInstance);
        if (!available)
            _assets.Clear();

        if (State.LiveSelection is { } selected)
        {
            WorldAsset? current = FindInstance(selected.InstanceId);
            if (!ReferenceEquals(current, selected))
                Publish(State with { SelectedAsset = current ?? selected, HasLiveSelection = current is not null });
        }

        return available;
    }

    private WorldAsset? FindInstance(long instanceId)
    {
        foreach (WorldAsset asset in _assets)
        {
            if (asset.InstanceId == instanceId)
                return asset;
        }

        return null;
    }

    public void ClearScene()
        => FrameworkThreadUtility.Run(framework, () =>
        {
            source.Clear();
            _nearbyCapture.Clear();
            Publish(State with { IsPicking = false, Hover = WorldAssetPickResult.None, HasLiveSelection = false, Nearby = [] });
        });

    private void Publish(WorldAssetPickState state)
        => Volatile.Write(ref _state, state);
}
