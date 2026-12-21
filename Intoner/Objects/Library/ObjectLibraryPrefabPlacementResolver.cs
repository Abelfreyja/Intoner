using Intoner.Objects.Models;
using Intoner.Objects.Utils;
using Intoner.Scene;
using System.Numerics;

namespace Intoner.Objects.Library;

internal static class ObjectLibraryPrefabPlacementResolver
{
    public static bool CanResolve(IReadOnlyList<ObjectLibraryEntry> entries)
        => entries.Count == 0 || TryOrder(entries, out _);

    public static bool TryResolve(
        IReadOnlyList<ObjectLibraryEntry> entries,
        Vector3? targetAnchor,
        out IReadOnlyList<ObjectSnapshot> placements)
    {
        placements = [];
        if (entries.Count == 0)
            return true;

        if (!TryOrder(entries, out IReadOnlyList<ObjectLibraryEntry> ordered))
        {
            return false;
        }

        if (ordered.Count == 0)
            return true;

        Vector3 anchor = targetAnchor.HasValue ? GetAnchor(ordered) : default;
        Dictionary<Guid, Guid> objectIds = new(ordered.Count);
        List<ObjectSnapshot> resolved = new(ordered.Count);
        foreach (ObjectLibraryEntry entry in ordered)
        {
            ObjectLibraryPreset preset = entry.Preset!;
            SceneTransform transform = entry.WorldTransform!;
            if (targetAnchor is { } target)
            {
                Vector3 position = transform.Position;
                transform = transform with
                {
                    Position = new Vector3(
                        (float)(target.X + ((double)position.X - anchor.X)),
                        (float)(target.Y + ((double)position.Y - anchor.Y)),
                        (float)(target.Z + ((double)position.Z - anchor.Z))),
                };
            }

            if (!NumericsUtility.IsFinite(transform.Position))
            {
                return false;
            }

            Guid id = Guid.NewGuid();
            objectIds.Add(entry.Id, id);
            resolved.Add(new ObjectSnapshot
            {
                Id = id,
                Name = entry.Name,
                Visible = preset.Visible,
                Transform = transform,
                Model = preset.Model is FurnitureModel furniture
                    ? ObjectSnapshotUtility.RemapFurnitureAttachment(furniture, entry.AttachmentParentEntryId, objectIds)
                    : preset.Model,
            });
        }

        placements = resolved;
        return true;
    }

    private static Vector3 GetAnchor(IReadOnlyList<ObjectLibraryEntry> ordered)
    {
        Vector3 minimum = ordered[0].WorldTransform!.Position;
        Vector3 maximum = minimum;
        for (int index = 1; index < ordered.Count; ++index)
        {
            Vector3 position = ordered[index].WorldTransform!.Position;
            minimum = Vector3.Min(minimum, position);
            maximum = Vector3.Max(maximum, position);
        }

        return new Vector3(
            minimum.X * 0.5f + maximum.X * 0.5f,
            minimum.Y,
            minimum.Z * 0.5f + maximum.Z * 0.5f);
    }

    private static bool TryOrder(
        IReadOnlyList<ObjectLibraryEntry> entries,
        out IReadOnlyList<ObjectLibraryEntry> ordered)
    {
        ordered = [];
        HashSet<Guid> ids = new(entries.Count);
        List<ObjectLibraryEntry> result = new(entries.Count);
        Dictionary<Guid, List<ObjectLibraryEntry>> childrenByParent = [];
        foreach (ObjectLibraryEntry entry in entries)
        {
            if (entry.Environment is not null)
                continue;

            if (entry.Id == Guid.Empty || entry.Preset is null || entry.WorldTransform is null || !ids.Add(entry.Id))
                return false;

            if (entry.AttachmentParentEntryId is not { } parentId)
            {
                result.Add(entry);
                continue;
            }

            if (!childrenByParent.TryGetValue(parentId, out List<ObjectLibraryEntry>? children))
            {
                children = [];
                childrenByParent.Add(parentId, children);
            }

            children.Add(entry);
        }

        for (int index = 0; index < result.Count; ++index)
        {
            if (childrenByParent.TryGetValue(result[index].Id, out List<ObjectLibraryEntry>? children))
                result.AddRange(children);
        }

        if (result.Count != ids.Count)
            return false;

        ordered = result;
        return true;
    }
}
