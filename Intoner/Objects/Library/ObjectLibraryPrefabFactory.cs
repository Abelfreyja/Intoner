using Intoner.Objects.Models;
using Intoner.Objects.Utils;
using Intoner.Scene;
using System.Collections.Immutable;

namespace Intoner.Objects.Library;

/// <summary> scene contents captured together from one group or folder </summary>
internal readonly record struct ObjectLibraryPrefabSource(SceneCreationContext Location, IReadOnlyList<ObjectSnapshot> Objects)
{
    public IReadOnlyList<SceneEnvironment> Environments { get; init; } = [];
    public string Color { get; init; } = string.Empty;
    public bool IsEmpty => Objects.Count == 0 && Environments.Count == 0;
}

/// <summary> creates reusable prefabs from placed objects and environment presets </summary>
internal static class ObjectLibraryPrefabFactory
{
    public static bool TryCreate(string name, ObjectLibraryPrefabSource source,
        out ObjectLibraryPrefab prefab, out ObjectLibraryEntry[] entries)
    {
        prefab = default!;
        entries = [];
        string normalizedName = ObjectLibraryRules.NormalizeName(name);
        if (normalizedName.Length == 0 || source.Location is not { IsAssigned: true }
            || source.Objects is null || source.Environments is null || source.IsEmpty
            || !SceneEnvironment.TryNormalizeEntries(source.Environments.ToImmutableArray(), out var normalizedEnvironments))
        {
            return false;
        }

        var snapshots = source.Objects;
        Dictionary<Guid, Guid> entryIds = new(snapshots.Count);
        for (int index = 0; index < snapshots.Count; ++index)
        {
            ObjectSnapshot snapshot = snapshots[index];
            if (snapshot.Id == Guid.Empty || !entryIds.TryAdd(snapshot.Id, Guid.NewGuid()))
            {
                return false;
            }
        }

        DateTimeOffset createdAt = DateTimeOffset.UtcNow;
        entries = new ObjectLibraryEntry[snapshots.Count + normalizedEnvironments.Length];
        for (int index = 0; index < snapshots.Count; ++index)
        {
            ObjectSnapshot snapshot = snapshots[index];
            ObjectLibraryEntry member = new()
            {
                Id = entryIds[snapshot.Id],
                Name = snapshot.Name,
                CreatedAtUtc = createdAt,
                Preset = new() { Kind = snapshot.Kind, Visible = snapshot.Visible, Scale = snapshot.Transform.Scale, Model = snapshot.Model },
                WorldTransform = snapshot.Transform,
                AttachmentParentEntryId = snapshot.Model is FurnitureModel { AttachmentParentId: { } parentId }
                    && entryIds.TryGetValue(parentId, out Guid mappedId) ? mappedId : null,
            };
            if (!ObjectLibraryRules.TryNormalizeEntry(member, out entries[index]))
            {
                entries = [];
                return false;
            }
        }

        for (int index = 0; index < normalizedEnvironments.Length; ++index)
            entries[snapshots.Count + index] = ObjectLibraryEntry.FromEnvironment(normalizedEnvironments[index], createdAt);

        if (!ObjectLibraryPrefabPlacementResolver.CanResolve(entries))
        {
            entries = [];
            return false;
        }

        prefab = new ObjectLibraryPrefab
        {
            Id = Guid.NewGuid(),
            Name = normalizedName,
            Color = ObjectFolderUtility.SanitizeFolderColorValue(source.Color),
            CreatedAtUtc = createdAt,
            CapturedIn = source.Location,
            EntryIds = entries.Select(static entry => entry.Id).ToArray(),
        };
        return true;
    }
}
