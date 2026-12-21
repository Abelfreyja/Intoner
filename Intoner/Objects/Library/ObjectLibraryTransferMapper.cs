using Intoner.Objects.Api;
using Intoner.Objects.Models;
using Intoner.Objects.Utils;
using Intoner.Scene;

namespace Intoner.Objects.Library;

/// <summary> maps complete library subtrees to and from portable object transfers </summary>
internal static class ObjectLibraryTransferMapper
{
    public static bool TryCreateDocument(
        ObjectLibrarySnapshot library,
        ObjectLibraryGroup group,
        out ObjectTransferDocument document)
    {
        document = null!;
        ObjectLibraryHierarchy hierarchy = ObjectLibraryHierarchy.Create(library);
        IReadOnlyList<ObjectLibraryGroup> groups = hierarchy.GetSubtree(group.Id);
        if (groups.Count is 0 or > ObjectTransferCodec.MaximumObjectCount)
        {
            return false;
        }

        List<ObjectLibraryTransferGroup> transfers = new(groups.Count);
        HashSet<Guid> entryIds = [];
        foreach (ObjectLibraryGroup child in groups)
        {
            foreach (var member in ObjectLibraryQuery.GetDirectEntries(library, child))
            {
                if (!entryIds.Add(member.Id) || entryIds.Count > ObjectTransferCodec.MaximumObjectCount)
                    return false;
            }

            Guid? parent = child.Id == group.Id ? null : child.ParentFolderId;
            ObjectLibraryPrefab? prefab = child as ObjectLibraryPrefab;
            transfers.Add(new(child.Id, prefab is null ? ObjectLibraryTransferKind.Folder : ObjectLibraryTransferKind.Prefab,
                child.Name, parent, child.Color, prefab is null ? null : ObjectApiMapper.ToLocation(prefab.CapturedIn),
                prefab?.EntryIds ?? []));
        }

        var entries = library.Entries.Where(entry => entryIds.Contains(entry.Id)).Select(ToTransferEntry).ToArray();
        document = new ObjectTransferDocument(
            entries.Any(static entry => entry.Environment is not null)
                ? ObjectTransferKind.ObjectLibraryWithEnvironments
                : ObjectTransferKind.ObjectLibrary,
            ObjectLibrary: new ObjectLibraryTransfer(group.Id, transfers, entries));
        return true;
    }

    internal static bool TryReadLibrary(
        ObjectTransferDocument document,
        out ObjectLibraryTransfer transfer,
        out ObjectLibraryEntry[] members)
    {
        transfer = null!;
        members = [];

        if (document is not
            {
                Kind: ObjectTransferKind.ObjectLibrary or ObjectTransferKind.ObjectLibraryWithEnvironments,
                SceneObjects: null,
                ObjectLibrary: { Groups: { } groups, Entries: { } entries } candidate,
                Transform: null,
            }
            || groups.Count is 0 or > ObjectTransferCodec.MaximumObjectCount
            || entries.Count > ObjectTransferCodec.MaximumObjectCount)
        {
            return false;
        }

        HashSet<Guid> groupIds = new(groups.Count);
        HashSet<Guid> prefabMembers = new(entries.Count);
        foreach (ObjectLibraryTransferGroup? group in groups)
        {
            if (group is null
                || group.Id == Guid.Empty
                || group.Name is null
                || group.Color is null
                || group.EntryIds is null
                || !Enum.IsDefined(group.Kind)
                || !groupIds.Add(group.Id))
            {
                return false;
            }

            if (group.Kind == ObjectLibraryTransferKind.Folder)
            {
                if (group.CapturedIn is not null || group.EntryIds.Count != 0)
                    return false;
            }
            else if (group.CapturedIn is null || group.EntryIds.Count == 0 || group.EntryIds.Count > entries.Count)
                return false;

            foreach (Guid id in group.EntryIds)
                if (!prefabMembers.Add(id) || prefabMembers.Count > entries.Count)
                    return false;
        }

        if (!groupIds.Contains(candidate.RootGroupId))
            return false;

        bool hasEnvironments = false;
        DateTimeOffset createdAt = DateTimeOffset.UtcNow;
        HashSet<Guid> entryIds = new(entries.Count);
        members = new ObjectLibraryEntry[entries.Count];
        for (int i = 0; i < entries.Count; ++i)
        {
            ObjectLibraryTransferEntry? entry = entries[i];

            if (entry is null || entry.Name is null || !entryIds.Add(entry.Id))
                return false;

            bool inPrefab = prefabMembers.Remove(entry.Id);

            if (entry.FolderId.HasValue == inPrefab || entry.FolderId is Guid folder && !groupIds.Contains(folder)
                || !TryReadEntry(entry, createdAt, out members[i]))
                return false;

            hasEnvironments |= entry.Environment is not null;
        }

        if (prefabMembers.Count != 0 || hasEnvironments != (document.Kind == ObjectTransferKind.ObjectLibraryWithEnvironments))
            return false;

        transfer = candidate;
        return true;
    }

    public static bool TryPrepareImport(ObjectTransferDocument document, out ObjectLibraryImport import)
    {
        import = null!;

        if (!TryReadLibrary(document, out ObjectLibraryTransfer source, out ObjectLibraryEntry[] entries))
        {
            return false;
        }

        if (!HierarchyIndex<Guid, ObjectLibraryTransferGroup>.TryCreate(
                source.Groups,
                static group => group.Id,
                static group => group.ParentFolderId ?? Guid.Empty,
                Guid.Empty,
                comparer: null,
                out HierarchyIndex<Guid, ObjectLibraryTransferGroup> hierarchy,
                out _)
         || hierarchy.Roots.Count != 1
         || hierarchy.Roots[0].Id != source.RootGroupId
         || hierarchy.Roots[0].ParentFolderId.HasValue)
        {
            return false;
        }

        Dictionary<Guid, Guid> groupIds = source.Groups.ToDictionary(static group => group.Id, static _ => Guid.NewGuid());
        Dictionary<Guid, Guid> entryIds = source.Entries.ToDictionary(static entry => entry.Id, static _ => Guid.NewGuid());
        DateTimeOffset createdAt = DateTimeOffset.UtcNow;
        List<ObjectLibraryFolder> folders = [];
        List<ObjectLibraryPrefab> prefabs = [];
        foreach (ObjectLibraryTransferGroup group in source.Groups)
        {
            string name = ObjectLibraryRules.NormalizeName(group.Name);
            Guid? parentFolderId = null;

            if (group.ParentFolderId is { } parentId)
            {
                if (!hierarchy.TryGetNode(parentId, out ObjectLibraryTransferGroup parent)
                    || parent.Kind != ObjectLibraryTransferKind.Folder)
                {
                    return false;
                }

                parentFolderId = groupIds[parentId];
            }

            if (name.Length == 0)
                return false;

            string color = ObjectFolderUtility.SanitizeFolderColorValue(group.Color);

            if (group.Kind == ObjectLibraryTransferKind.Folder)
            {
                folders.Add(new ObjectLibraryFolder
                {
                    Id = groupIds[group.Id],
                    Name = name,
                    ParentFolderId = parentFolderId,
                    Color = color,
                    CreatedAtUtc = createdAt,
                });
                continue;
            }

            SceneCreationContext capturedIn = ObjectApiMapper.ToCreationContext(group.CapturedIn!);

            if (!capturedIn.IsAssigned)
                return false;

            prefabs.Add(new ObjectLibraryPrefab
            {
                Id = groupIds[group.Id],
                Name = name,
                ParentFolderId = parentFolderId,
                Color = color,
                CreatedAtUtc = createdAt,
                CapturedIn = capturedIn,
                EntryIds = group.EntryIds.Select(id => entryIds[id]).ToArray(),
            });
        }

        for (int i = 0; i < entries.Length; ++i)
        {
            ObjectLibraryEntry entry = entries[i];

            if (!TryMapReference(entry.FolderId, groupIds, out Guid? folderId)
                || !TryMapReference(entry.AttachmentParentEntryId, entryIds, out Guid? parentId))
                return false;

            Guid id = entryIds[entry.Id];
            entries[i] = entry with
            {
                Id = id,
                CreatedAtUtc = createdAt,
                FolderId = folderId,
                AttachmentParentEntryId = parentId,
                Environment = entry.Environment is { } environment ? environment with { Id = id } : null,
            };
        }

        ObjectLibraryContent content = ObjectLibraryRules.Normalize(entries, folders, prefabs);

        if (!ObjectLibraryRules.ContentEquals(content, entries, folders, prefabs))
        {
            return false;
        }

        import = new ObjectLibraryImport(content, groupIds[source.RootGroupId]);
        return true;
    }

    private static bool TryReadEntry(ObjectLibraryTransferEntry source, DateTimeOffset createdAt, out ObjectLibraryEntry entry)
    {
        entry = null!;
        ObjectLibraryPreset? preset = null;
        SceneEnvironment? environment = null;

        if (source.Environment is { } transfer)
        {
            if (source.Kind.HasValue || source.Visible.HasValue || source.Scale.HasValue || source.Model is not null
                || ObjectTransferMapper.ToSceneEnvironment(transfer) is not { } decoded)
                return false;

            environment = decoded;
        }
        else
        {
            if (source.FolderId.HasValue == (source.WorldTransform is not null)
                || source.Kind is not { } type || source.Visible is not { } visible
                || source.Scale is not { } scale || source.Model is null
                || !ObjectApiMapper.TryToObjectKind(type, out ObjectKind kind)
                || !ObjectApiMapper.TryToObjectData(kind, source.Model, out ObjectData model))
                return false;

            preset = new() { Kind = kind, Visible = visible, Scale = ObjectApiMapper.ToVector3(scale), Model = model };
        }

        return ObjectLibraryRules.TryNormalizeEntry(new()
        {
            Id = source.Id,
            Name = source.Name,
            FolderId = source.FolderId,
            AttachmentParentEntryId = source.AttachmentParentEntryId,
            CreatedAtUtc = createdAt,
            Preset = preset,
            Environment = environment,
            WorldTransform = source.WorldTransform is { } transform ? ObjectApiMapper.ToTransform(transform) : null,
        }, out entry);
    }

    private static bool TryMapReference(Guid? source, Dictionary<Guid, Guid> ids, out Guid? target)
    {
        target = null;
        if (source is null)
            return true;

        if (!ids.TryGetValue(source.Value, out Guid id))
            return false;

        target = id;
        return true;
    }

    private static ObjectLibraryTransferEntry ToTransferEntry(ObjectLibraryEntry entry)
    {
        if (entry.Environment is { } environment)
            return new(entry.Id, entry.Name, FolderId: entry.FolderId, Environment: ObjectTransferMapper.ToEnvironmentTransfer(environment));

        ObjectLibraryPreset preset = entry.Preset!;
        return new(
            entry.Id,
            entry.Name,
            ObjectApiMapper.ToWorldObjectKind(preset.Kind),
            preset.Visible,
            ObjectApiMapper.ToObjectVector3(preset.Scale),
            ObjectApiMapper.ToWorldModel(preset.Kind, preset.Model),
            entry.WorldTransform is { } transform ? ObjectApiMapper.ToWorldTransform(transform) : null,
            entry.AttachmentParentEntryId,
            entry.FolderId);
    }
}
