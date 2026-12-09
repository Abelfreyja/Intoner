using Intoner.Objects.Models;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Intoner.Scene;

internal enum SceneSelectionPrimitiveKind
{
    Box,
    Sphere,
    Cone,
}

[StructLayout(LayoutKind.Auto)]
internal readonly record struct SceneSelectionModelDraw(
    uint SelectionId,
    Guid ItemId,
    string ModelPath,
    Matrix4x4 WorldTransform);

[StructLayout(LayoutKind.Auto)]
internal readonly record struct SceneSelectionPrimitiveDraw(
    uint SelectionId,
    Guid ItemId,
    SceneSelectionPrimitiveKind PrimitiveKind,
    Matrix4x4 WorldTransform);

internal enum SceneGeometryPurpose
{
    Selection,
    SurfacePlacement,
}

internal sealed class SceneSelectionCollector(SceneGeometryPurpose purpose = SceneGeometryPurpose.Selection)
{
    public SceneGeometryPurpose Purpose { get; } = purpose;

    internal sealed class Hit(uint id, SceneItemSnapshot snapshot)
    {
        public uint Id { get; } = id;
        public SceneItemSnapshot Snapshot { get; } = snapshot;
        public HashSet<string>? ModelPaths { get; private set; }

        public void AddModelPath(string path)
            => (ModelPaths ??= new(StringComparer.OrdinalIgnoreCase)).Add(path);
    }

    private readonly Dictionary<Guid, Hit> _hitsByItem = [];
    private readonly List<Hit> _hits = [];
    private readonly List<SceneSelectionModelDraw> _modelDraws = [];
    private readonly List<SceneSelectionPrimitiveDraw> _primitiveDraws = [];

    public IReadOnlyList<SceneSelectionModelDraw> ModelDraws
        => _modelDraws;

    public IReadOnlyList<SceneSelectionPrimitiveDraw> PrimitiveDraws
        => _primitiveDraws;

    public bool HasDraws
        => _modelDraws.Count > 0 || _primitiveDraws.Count > 0;

    public static SceneSelectionCollector Capture(ISceneItemService scene, SceneGeometryPurpose purpose, IReadOnlySet<Guid>? excluded = null)
    {
        var collector = new SceneSelectionCollector(purpose);
        var placed = scene.GetPlacedItemsById();
        foreach (ISceneItemRuntime runtime in scene.GetRuntimeItems())
        {
            if (runtime is not ISceneSelectableRuntime selectable)
                continue;

            SceneItemSnapshot current = runtime.Snapshot;
            if (excluded?.Contains(current.Id) == true || !placed.TryGetValue(current.Id, out var saved))
                continue;
            if (purpose == SceneGeometryPurpose.Selection
                && (!CanPick(saved) || !ReferenceEquals(saved, current) && !CanPick(current)))
                continue;

            selectable.AppendSelectionDraws(collector);
        }
        return collector;

        bool CanPick(SceneItemSnapshot item)
            => !item.Locked && (item is not ObjectSnapshot { GroupId: Guid groupId }
                || placed.TryGetValue(groupId, out var group) && !group.Locked);
    }

    public void AddModel(SceneItemSnapshot snapshot, string modelPath, SceneTransform transform)
        => AddModel(snapshot, modelPath, SceneTransformMath.CreateWorldTransform(transform));

    public void AddModel(SceneItemSnapshot snapshot, string modelPath, Matrix4x4 worldTransform)
    {
        if (string.IsNullOrWhiteSpace(modelPath))
        {
            return;
        }

        _modelDraws.Add(new(GetSelectionId(snapshot, modelPath), snapshot.Id, modelPath, worldTransform));
    }

    public void AddPrimitive(SceneItemSnapshot snapshot, SceneSelectionPrimitiveKind primitiveKind, Matrix4x4 worldTransform)
        => _primitiveDraws.Add(new SceneSelectionPrimitiveDraw(
            GetSelectionId(snapshot),
            snapshot.Id,
            primitiveKind,
            worldTransform));

    public Hit? GetHit(uint id)
        => id > 0 && id <= _hits.Count ? _hits[(int)id - 1] : null;

    private uint GetSelectionId(SceneItemSnapshot snapshot, string? modelPath = null)
    {
        if (Purpose == SceneGeometryPurpose.SurfacePlacement)
            return 0;

        if (!_hitsByItem.TryGetValue(snapshot.Id, out var hit))
        {
            hit = new Hit((uint)_hits.Count + 1, snapshot);
            _hits.Add(hit);
            _hitsByItem.Add(snapshot.Id, hit);
        }
        if (modelPath is not null)
            hit.AddModelPath(modelPath);
        return hit.Id;
    }
}
