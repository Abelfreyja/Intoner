using Intoner.Objects.Utils;
using System.Collections.Frozen;
using System.Runtime.CompilerServices;

namespace Intoner.Objects.Library;

/// <summary> provides read-only queries over an object library snapshot </summary>
internal static class ObjectLibraryQuery
{
    private static readonly ConditionalWeakTable<ObjectLibrarySnapshot, ExactPresetIndex> ExactPresets = new();
    private static readonly ConditionalWeakTable<ObjectLibrarySnapshot, FrozenDictionary<ObjectLibraryPreset, IReadOnlyList<ObjectLibraryEntry>>> Sources = new();

    private sealed class SourceComparer : IEqualityComparer<ObjectLibraryPreset>
    {
        public static readonly SourceComparer Instance = new();

        public bool Equals(ObjectLibraryPreset? left, ObjectLibraryPreset? right)
            => ReferenceEquals(left, right) || left is not null && right is not null && ObjectLibraryRules.HasSameSource(left, right);

        public int GetHashCode(ObjectLibraryPreset preset)
        {
            HashCode hash = new();
            hash.Add(preset.Kind);
            hash.Add(ObjectSnapshotUtility.GetDeclaredRootResourcePath(preset.Model), StringComparer.OrdinalIgnoreCase);
            return hash.ToHashCode();
        }
    }

    private sealed record PresetMatches(ObjectLibraryPreset Preset, IReadOnlyList<ObjectLibraryEntry> Entries);

    private sealed class ExactPresetIndex(ObjectLibrarySnapshot library)
    {
        private readonly FrozenDictionary<ObjectLibraryPreset, IReadOnlyList<ObjectLibraryEntry>> _entries = IndexPresets(library);
        private PresetMatches? _lastNormalizedMatches;

        public IReadOnlyList<ObjectLibraryEntry> Find(ObjectLibraryPreset preset)
        {
            if (Volatile.Read(ref _lastNormalizedMatches) is { } previous && previous.Preset == preset)
            {
                return previous.Entries;
            }

            _ = ObjectLibraryRules.TryNormalizePreset(preset, out ObjectLibraryPreset? normalized);
            IReadOnlyList<ObjectLibraryEntry> matches = normalized is not null
                ? _entries.GetValueOrDefault(normalized) ?? []
                : [];

            if (!ReferenceEquals(preset, normalized))
            {
                Volatile.Write(ref _lastNormalizedMatches, new PresetMatches(preset, matches));
            }

            return matches;
        }
    }

    public static IReadOnlyList<ObjectLibraryEntry> FindEntries(
        ObjectLibrarySnapshot library,
        ObjectLibraryPreset? preset)
        => preset is null || library.Entries.Count == 0
            ? [] : ExactPresets.GetValue(library, static snapshot => new(snapshot)).Find(preset);

    public static IReadOnlyList<ObjectLibraryEntry> FindEntriesBySource(
        ObjectLibrarySnapshot library,
        ObjectLibraryPreset preset)
    {
        if (library.Entries.Count == 0 || !ObjectLibraryRules.TryNormalizePreset(preset, out ObjectLibraryPreset? normalizedPreset))
        {
            return [];
        }

        return Sources.GetValue(library, static snapshot => IndexPresets(snapshot, SourceComparer.Instance))
            .GetValueOrDefault(normalizedPreset) ?? [];
    }

    private static FrozenDictionary<ObjectLibraryPreset, IReadOnlyList<ObjectLibraryEntry>> IndexPresets(
        ObjectLibrarySnapshot library,
        IEqualityComparer<ObjectLibraryPreset>? comparer = null)
        => library.Entries.GroupBy(static entry => entry.Preset, comparer)
            .ToFrozenDictionary(static entries => entries.Key,
                static entries => (IReadOnlyList<ObjectLibraryEntry>)Array.AsReadOnly(entries.ToArray()),
                comparer);

    public static ObjectLibraryEntry? FindEntry(ObjectLibrarySnapshot library, Guid entryId)
        => library.Entries.FirstOrDefault(candidate => candidate.Id == entryId);

    public static ObjectLibraryPrefab? FindPrefab(ObjectLibrarySnapshot library, Guid prefabId)
        => library.Prefabs.FirstOrDefault(candidate => candidate.Id == prefabId);

    public static IReadOnlyList<ObjectLibraryEntry> GetPrefabEntries(
        ObjectLibrarySnapshot library,
        ObjectLibraryPrefab prefab)
    {
        Dictionary<Guid, ObjectLibraryEntry> entries = library.Entries.ToDictionary(static entry => entry.Id);
        return GetPrefabEntries(prefab, entries);
    }

    public static IReadOnlyList<ObjectLibraryEntry> GetPrefabEntries(
        ObjectLibraryPrefab prefab,
        IReadOnlyDictionary<Guid, ObjectLibraryEntry> entries)
        => prefab.EntryIds
            .Where(entries.ContainsKey)
            .Select(id => entries[id])
            .ToArray();

    public static bool ContainsPrefabEntries(ObjectLibrarySnapshot library, IReadOnlySet<Guid> entryIds)
        => entryIds.Count > 0
        && library.Prefabs.Any(prefab => prefab.EntryIds.Any(entryIds.Contains));

    public static bool ContainsGroupName(
        ObjectLibrarySnapshot library,
        string name,
        Guid? parentFolderId,
        Guid? excludedGroupId = null)
        => ObjectLibraryHierarchy.Create(library).ContainsSiblingName(parentFolderId, name, excludedGroupId);

    public static IReadOnlyList<ObjectLibraryEntry> GetGroupEntries(
        ObjectLibrarySnapshot library,
        ObjectLibraryGroup group,
        bool includeDescendants)
    {
        ObjectLibraryHierarchy hierarchy = ObjectLibraryHierarchy.Create(library);
        HashSet<Guid> groupIds = includeDescendants
            ? hierarchy.GetSubtree(group.Id).Select(static item => item.Id).ToHashSet()
            : [group.Id];
        return library.Entries
            .Where(entry => hierarchy.GetEntryGroup(entry) is { } parent && groupIds.Contains(parent.Id))
            .ToArray();
    }

    public static bool ContainsAllEntries(ObjectLibrarySnapshot library, IReadOnlySet<Guid> entryIds)
    {
        if (entryIds.Count == 0)
        {
            return false;
        }

        int found = 0;
        foreach (ObjectLibraryEntry entry in library.Entries)
        {
            if (entryIds.Contains(entry.Id) && ++found == entryIds.Count)
            {
                return true;
            }
        }

        return false;
    }

    public static bool TryResolveCommonFolder(
        ObjectLibrarySnapshot library,
        IEnumerable<Guid> entryIds,
        out Guid? folderId)
    {
        HashSet<Guid> unresolved = entryIds.ToHashSet();
        folderId = null;
        if (unresolved.Count == 0
         || ContainsPrefabEntries(library, unresolved))
        {
            return false;
        }

        bool found = false;
        foreach (ObjectLibraryEntry entry in library.Entries)
        {
            if (!unresolved.Remove(entry.Id))
            {
                continue;
            }

            if (!found)
            {
                folderId = entry.FolderId;
                found = true;
            }
            else if (folderId != entry.FolderId)
            {
                folderId = null;
                return false;
            }

            if (unresolved.Count == 0)
            {
                return true;
            }
        }

        folderId = null;
        return false;
    }
}
