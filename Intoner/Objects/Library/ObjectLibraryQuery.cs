using System.Collections.Frozen;
using System.Runtime.CompilerServices;

namespace Intoner.Objects.Library;

/// <summary> provides read-only queries over an object library snapshot </summary>
internal static class ObjectLibraryQuery
{
    private static readonly ConditionalWeakTable<ObjectLibrarySnapshot, Dictionary<Guid, ObjectLibraryEntry>> EntriesById = new();
    private static readonly ConditionalWeakTable<ObjectLibrarySnapshot, Dictionary<Guid, IReadOnlyList<ObjectLibraryEntry>>> EntriesByGroup = new();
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
            hash.Add(preset.Model.RootResourcePath, StringComparer.OrdinalIgnoreCase);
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
        => library.Entries.Where(static entry => entry.Preset is not null).GroupBy(static entry => entry.Preset!, comparer)
            .ToFrozenDictionary(static entries => entries.Key,
                static entries => (IReadOnlyList<ObjectLibraryEntry>)Array.AsReadOnly(entries.ToArray()),
                comparer);

    public static ObjectLibraryEntry? FindEntry(ObjectLibrarySnapshot library, Guid entryId)
        => GetEntriesById(library).GetValueOrDefault(entryId);

    private static Dictionary<Guid, ObjectLibraryEntry> GetEntriesById(ObjectLibrarySnapshot library)
        => EntriesById.GetValue(library, static snapshot => snapshot.Entries.ToDictionary(static entry => entry.Id));

    public static IReadOnlyList<ObjectLibraryEntry> GetDirectEntries(ObjectLibrarySnapshot library, ObjectLibraryGroup? group)
        => EntriesByGroup.GetValue(library, IndexGroupEntries).GetValueOrDefault(group?.Id ?? Guid.Empty) ?? [];

    private static Dictionary<Guid, IReadOnlyList<ObjectLibraryEntry>> IndexGroupEntries(ObjectLibrarySnapshot library)
    {
        ObjectLibraryHierarchy hierarchy = ObjectLibraryHierarchy.Create(library);
        Dictionary<Guid, IReadOnlyList<ObjectLibraryEntry>> members = library.Entries
            .Where(entry => !hierarchy.IsPrefabMember(entry.Id))
            .GroupBy(static entry => entry.FolderId ?? Guid.Empty)
            .ToDictionary(static group => group.Key, static group => (IReadOnlyList<ObjectLibraryEntry>)group.OrderBy(static entry => entry.CreatedAtUtc).ToArray());

        if (library.Prefabs.Count > 0)
        {
            Dictionary<Guid, ObjectLibraryEntry> byId = GetEntriesById(library);
            foreach (ObjectLibraryPrefab prefab in library.Prefabs)
                members.Add(prefab.Id, prefab.EntryIds.Select(byId.GetValueOrDefault).OfType<ObjectLibraryEntry>().ToArray());
        }

        return members;
    }

    public static IReadOnlyList<ObjectLibraryEntry> GetGroupEntries(ObjectLibrarySnapshot library, ObjectLibraryGroup group)
    {
        ObjectLibraryHierarchy hierarchy = ObjectLibraryHierarchy.Create(library);
        return hierarchy.GetChildren(group.Id).Count == 0
            ? GetDirectEntries(library, group)
            : hierarchy.GetSubtree(group.Id).SelectMany(child => GetDirectEntries(library, child)).ToArray();
    }

    public readonly record struct EntrySelection(bool CanManage, bool HasCommonFolder, Guid? FolderId)
    {
        public bool IsInFolder(Guid? folderId) => HasCommonFolder && FolderId == folderId;
    }

    public static EntrySelection GetSelection(ObjectLibrarySnapshot library, IReadOnlyCollection<Guid> ids)
    {
        if (ids.Count == 0)
            return default;

        ObjectLibraryHierarchy hierarchy = ObjectLibraryHierarchy.Create(library);
        var entries = GetEntriesById(library);
        ObjectLibraryEntry? first = null;
        bool common = true;
        foreach (Guid id in ids)
        {
            if (hierarchy.IsPrefabMember(id) || !entries.TryGetValue(id, out ObjectLibraryEntry? entry))
                return default;

            first ??= entry;
            if (first.FolderId != entry.FolderId)
                common = false;
        }

        return new(true, common, common ? first?.FolderId : null);
    }
}
