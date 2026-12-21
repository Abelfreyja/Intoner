using Intoner.Objects.Interop;
using Intoner.Objects.Models;
using Intoner.Objects.UI;
using Intoner.Objects.Utils;
using Intoner.Scene;
using System.Numerics;

namespace Intoner.Objects.Runtime;

/// <summary>
/// Describes supported object kinds and sanitizes object snapshots.
/// </summary>
internal interface IObjectKindService
{
    /// <summary>
    /// Gets the supported object kinds and their current create availability.
    /// </summary>
    /// <returns>The current object kind metadata.</returns>
    IReadOnlyList<ObjectKindInfo> GetKindInfos();

    /// <summary>
    /// Checks whether the given object kind can currently be created.
    /// </summary>
    /// <param name="kind">The object kind to check.</param>
    /// <returns>True when the kind can currently be created.</returns>
    bool CanCreate(ObjectKind kind);

    /// <summary>
    /// Creates a default snapshot for the given object kind.
    /// </summary>
    /// <param name="kind">The object kind to create.</param>
    /// <param name="transform">The initial object transform.</param>
    /// <param name="name">The initial object name.</param>
    /// <returns>The default snapshot for the requested kind.</returns>
    ObjectSnapshot CreateDefaultSnapshot(ObjectKind kind, SceneTransform transform, string name);

    /// <summary>
    /// Sanitizes one snapshot according to its object kind.
    /// </summary>
    /// <param name="snapshot">The snapshot to sanitize.</param>
    /// <param name="sanitizedSnapshot">The sanitized snapshot when successful.</param>
    /// <returns>True when the snapshot kind, values, and resource path are valid.</returns>
    bool TrySanitizeSnapshot(ObjectSnapshot snapshot, out ObjectSnapshot sanitizedSnapshot);
}

internal sealed class ObjectKindService : IObjectKindService
{
    private static readonly ObjectData[] Defaults = [new LightModel(), new BgObjectModel(), new FurnitureModel(), new VfxModel()];

    private readonly ISceneLocationService _locationService;
    private readonly CameraCollisionService _cameraCollision;
    private readonly FurnitureEmoteGuard _emoteGuard;

    private IReadOnlyList<ObjectKindInfo> _kindInfos = [];

    public ObjectKindService(CameraCollisionService cameraCollision, FurnitureEmoteGuard emoteGuard,
        ISceneLocationService locationService)
    {
        _cameraCollision = cameraCollision;
        _locationService = locationService;
        _emoteGuard = emoteGuard;
    }

    public IReadOnlyList<ObjectKindInfo> GetKindInfos()
    {
        var current = _kindInfos;
        ObjectKindInfo[]? updated = null;
        for (int i = 0; i < Defaults.Length; ++i)
        {
            var model = Defaults[i];
            bool available = IsAvailable(model);

            if (i < current.Count && current[i].CanCreate == available)
                continue;

            updated ??= current.Count == 0 ? new ObjectKindInfo[Defaults.Length] : current.ToArray();
            updated[i] = new() { Kind = model.Kind, DisplayName = model.Kind.GetDisplayName(), CanCreate = available };
        }

        if (updated is null)
            return current;

        return _kindInfos = Array.AsReadOnly(updated);
    }

    public bool CanCreate(ObjectKind kind)
        => GetDefault(kind) is { } model && IsAvailable(model);

    private bool IsAvailable(ObjectData model)
        => model is not FurnitureModel || _cameraCollision.IsFurnitureAvailable && _emoteGuard.IsAvailable;

    private static ObjectData? GetDefault(ObjectKind kind)
    {
        foreach (var model in Defaults)
        {
            if (model.Kind == kind)
                return model;
        }

        return null;
    }

    public ObjectSnapshot CreateDefaultSnapshot(ObjectKind kind, SceneTransform transform, string name)
        => new()
        {
            Id = Guid.NewGuid(),
            Name = TextUtility.TrimOrFallback(name, kind.ToString()),
            Transform = transform with { Scale = Vector3.One },
            Model = GetDefault(kind) ?? throw new InvalidOperationException($"unsupported object kind {kind}"),
            CreatedAtUtc = DateTime.UtcNow,
        };

    public bool TrySanitizeSnapshot(ObjectSnapshot snapshot, out ObjectSnapshot sanitizedSnapshot)
    {
        sanitizedSnapshot = null!;

        if (!_locationService.IsValidWorldSelection(snapshot.CreatedIn.Worlds)
         || snapshot.CreatedIn.HasLocation && !snapshot.CreatedIn.IsAssigned
         || snapshot.Transform is not { } transform || !transform.IsFinite()
         || snapshot.Model?.Sanitize()?.NormalizeRootResourcePath() is not { } model)
            return false;

        if (model is not LightModel)
        {
            Vector3 scale = Vector3.Max(transform.Scale, new Vector3(SceneTransformMath.MinimumScale));

            if (scale != transform.Scale)
                transform = transform with { Scale = scale };
        }

        sanitizedSnapshot = snapshot with
        {
            Model = model,
            Transform = transform,
            Name = TextUtility.TrimOrFallback(snapshot.Name, snapshot.Kind.GetDisplayName()),
            FolderPath = ObjectFolderUtility.SanitizeFolderPath(snapshot.FolderPath),
            CollectionId = ObjectCollectionKeyUtility.NormalizeCollectionId(snapshot.CollectionId),
        };
        return true;
    }
}
