using Intoner.Objects.Models;
using Intoner.Objects.Resources;
using System.Collections.Immutable;

namespace Intoner.Objects.Utils;

internal static class ObjectSnapshotUtility
{
    public static bool TryFindObject(IReadOnlyList<ObjectSnapshot> objects, Guid id, out ObjectSnapshot snapshot)
    {
        for (int i = 0; i < objects.Count; ++i)
        {
            ObjectSnapshot candidate = objects[i];
            if (candidate.Id == id)
            {
                snapshot = candidate;
                return true;
            }
        }

        snapshot = null!;
        return false;
    }

    /// <summary> assigns layout ownership to objects or groups in their original order </summary>
    public static ImmutableArray<T> AssignLayout<T>(IEnumerable<T> items, Guid? layoutId) where T : ObjectSceneItemSnapshot
        => items.Select(item => item.LayoutId == layoutId ? item : item with { LayoutId = layoutId }).ToImmutableArray();

    /// <summary> copies objects and groups together, detaching membership and attachments outside the copied set </summary>
    public static bool TryCopyWithNewIds(
        IReadOnlyList<ObjectSnapshot> snapshots,
        IReadOnlyList<SceneGroupSnapshot> groups,
        out List<ObjectSnapshot> copies,
        out List<SceneGroupSnapshot> groupCopies)
    {
        copies = [];
        groupCopies = [];
        Dictionary<Guid, Guid> groupIds = new(groups.Count);
        foreach (Guid id in groups.Select(static group => group.Id))
        {
            if (id == Guid.Empty || !groupIds.TryAdd(id, Guid.NewGuid()))
                return false;
        }
        Dictionary<Guid, Guid> copiedIds = new(snapshots.Count);
        foreach (Guid id in snapshots.Select(static snapshot => snapshot.Id))
        {
            if (id == Guid.Empty || groupIds.ContainsKey(id) || !copiedIds.TryAdd(id, Guid.NewGuid()))
            {
                return false;
            }
        }

        copies = new List<ObjectSnapshot>(snapshots.Count);
        foreach (ObjectSnapshot snapshot in snapshots)
        {
            ObjectData model = snapshot.Model;

            if (model is FurnitureModel { AttachmentParentId: { } parentId } furniture)
            {
                model = RemapFurnitureAttachment(furniture, parentId, copiedIds);
            }

            copies.Add(snapshot with
            {
                Id = copiedIds[snapshot.Id], Model = model,
                GroupId = snapshot.GroupId is Guid groupId && groupIds.TryGetValue(groupId, out Guid copiedGroupId) ? copiedGroupId : null,
            });
        }

        groupCopies = groups.Select(group => group with { Id = groupIds[group.Id] }).ToList();

        return true;
    }

    public static FurnitureModel RemapFurnitureAttachment(
        FurnitureModel model, Guid? sourceParentId, IReadOnlyDictionary<Guid, Guid> copiedIds)
    {
        Guid? parentId = sourceParentId is { } sourceId && copiedIds.TryGetValue(sourceId, out Guid copiedParentId)
            ? copiedParentId : null;
        return model.AttachmentParentId == parentId ? model : model with { AttachmentParentId = parentId };
    }

    public static bool IsCollectionOnlyChange(ObjectSnapshot previousSnapshot, ObjectSnapshot nextSnapshot)
        => !string.Equals(previousSnapshot.CollectionId, nextSnapshot.CollectionId, StringComparison.OrdinalIgnoreCase)
            && previousSnapshot with { CollectionId = nextSnapshot.CollectionId } == nextSnapshot;

    public static ObjectSnapshot ApplyPatch(ObjectSnapshot snapshot, ObjectSnapshotPatch patch)
    {
        if (!patch.HasChanges)
        {
            return snapshot;
        }

        return snapshot with
        {
            Name = patch.Name ?? snapshot.Name,
            FolderPath = patch.FolderPath ?? snapshot.FolderPath,
            Locked = patch.Locked ?? snapshot.Locked,
            Visible = patch.Visible ?? snapshot.Visible,
            Transform = patch.Transform ?? snapshot.Transform,
            Model = patch.Model?.Apply(snapshot.Model) ?? snapshot.Model,
        };
    }

    public static string GetAssetName(ObjectSnapshot snapshot)
        => snapshot.Model is LightModel ? "light" : Path.GetFileName(snapshot.Model?.RootResourcePath) ?? snapshot.Kind.ToString();

    public static string GetRootResourcePath(ObjectSnapshot snapshot)
        => GetRootResourcePath(snapshot.Model);

    public static string GetRootResourcePath(ObjectData model)
        => ObjectResolvedPath.FromGamePath(model?.RootResourcePath ?? string.Empty).Path;
}
