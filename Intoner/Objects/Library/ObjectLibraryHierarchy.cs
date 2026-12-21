using Intoner.Objects.Utils;
using System.Runtime.CompilerServices;

namespace Intoner.Objects.Library;

/// <summary> owns hierarchy queries and sibling naming for library groups </summary>
internal sealed class ObjectLibraryHierarchy
{
    private static readonly Guid RootId = Guid.Empty;
    private static readonly ConditionalWeakTable<ObjectLibrarySnapshot, ObjectLibraryHierarchy> Snapshots = new();

    private readonly HierarchyIndex<Guid, ObjectLibraryGroup> _index;
    private readonly Dictionary<Guid, ObjectLibraryPrefab> _prefabsByEntry = [];

    private ObjectLibraryHierarchy(
        HierarchyIndex<Guid, ObjectLibraryGroup> index,
        IEnumerable<ObjectLibraryPrefab> prefabs)
    {
        _index = index;
        foreach (ObjectLibraryPrefab prefab in prefabs)
        {
            foreach (Guid entryId in prefab.EntryIds)
            {
                _prefabsByEntry.TryAdd(entryId, prefab);
            }
        }
    }

    public IReadOnlyList<ObjectLibraryGroup> Roots
        => _index.Roots;

    public IReadOnlyList<ObjectLibraryGroup> GetChildren(Guid? parentFolderId)
        => _index.GetChildren(parentFolderId ?? RootId);

    public IReadOnlyList<ObjectLibraryGroup> GetSubtree(Guid groupId)
        => _index.GetSubtree(groupId);

    public bool IsDescendantOf(Guid candidateId, Guid ancestorId)
        => _index.IsDescendantOf(candidateId, ancestorId);

    public bool TryGetGroup(Guid groupId, out ObjectLibraryGroup group)
        => _index.TryGetNode(groupId, out group!);

    public bool IsPrefabMember(Guid entryId)
        => _prefabsByEntry.ContainsKey(entryId);

    public ObjectLibraryGroup? GetEntryGroup(ObjectLibraryEntry entry)
    {
        if (_prefabsByEntry.TryGetValue(entry.Id, out ObjectLibraryPrefab? prefab))
        {
            return prefab;
        }

        return entry.FolderId is { } folderId && TryGetGroup(folderId, out ObjectLibraryGroup folder) ? folder : null;
    }

    public string GetGroupPath(ObjectLibraryGroup group)
    {
        List<string> segments = [];
        ObjectLibraryGroup current = group;
        while (true)
        {
            segments.Add(current.Name);

            if (current.ParentFolderId is not { } parentId || !TryGetGroup(parentId, out current))
            {
                break;
            }
        }

        segments.Reverse();
        return string.Join(" / ", segments);
    }

    public bool ContainsFolder(Guid? folderId)
        => folderId is null || TryGetGroup(folderId.Value, out ObjectLibraryGroup group) && group is ObjectLibraryFolder;

    public bool CanAddGroup(Guid? parentFolderId, string name)
        => ContainsFolder(parentFolderId) && !ContainsSiblingName(parentFolderId, name);

    public HashSet<string> GetSiblingNames(Guid? parentFolderId, Guid? excludedGroupId = null)
        => GetChildren(parentFolderId).Where(group => group.Id != excludedGroupId)
            .Select(static group => group.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public bool ContainsSiblingName(Guid? parentFolderId, string name, Guid? excludedGroupId = null)
        => GetChildren(parentFolderId).Any(group => group.Id != excludedGroupId
            && ObjectLibraryRules.NamesMatch(group.Name, name));

    public static bool TryIndex(IEnumerable<ObjectLibraryGroup> groups, out HierarchyIndex<Guid, ObjectLibraryGroup> index,
        out IReadOnlySet<Guid> invalidIds)
        => HierarchyIndex<Guid, ObjectLibraryGroup>.TryCreate(groups, static group => group.Id,
            static group => group.ParentFolderId ?? RootId, RootId, null, out index, out invalidIds);

    public static bool TryCreate(
        IReadOnlyList<ObjectLibraryFolder> folders,
        IReadOnlyList<ObjectLibraryPrefab> prefabs,
        out ObjectLibraryHierarchy hierarchy)
    {
        hierarchy = null!;
        ObjectLibraryGroup[] groups = [.. folders, .. prefabs];

        if (!TryIndex(groups, out var index, out _))
            return false;

        // only folders can own other groups
        foreach (ObjectLibraryGroup group in groups)
        {
            if (group.ParentFolderId is { } id && (!index.TryGetNode(id, out var parent) || parent is not ObjectLibraryFolder))
                return false;
        }

        hierarchy = new ObjectLibraryHierarchy(index, prefabs);
        return true;
    }

    public static ObjectLibraryHierarchy Create(ObjectLibrarySnapshot library)
        => Snapshots.GetValue(library, static snapshot => TryCreate(snapshot.Folders, snapshot.Prefabs, out var hierarchy)
            ? hierarchy
            : throw new InvalidOperationException("Object Library content does not form a valid hierarchy"));
}
