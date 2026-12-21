using Intoner.Objects.Assets;
using Intoner.Objects.Models;
using Intoner.Objects.Utils;
using Intoner.Scene;
using System.Diagnostics.CodeAnalysis;

namespace Intoner.Objects.Library;

internal static class ObjectLibraryRules
{
    public const int MaximumNameLength = 96;

    public static string NormalizeName(string? name)
    {
        string normalized = TextUtility.TrimOrEmpty(name);
        return normalized.Length <= MaximumNameLength
            ? normalized
            : normalized[..MaximumNameLength].TrimEnd();
    }

    public static bool NamesMatch(string left, string right)
        => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    public static string ResolveAvailableGroupName(
        string preferredName,
        IReadOnlySet<string> unavailableNames)
        => TextUtility.ResolveAvailableName(NormalizeName(preferredName), unavailableNames, MaximumNameLength);

    public static bool TryNormalizePreset(
        ObjectLibraryPreset? preset,
        [NotNullWhen(true)] out ObjectLibraryPreset? normalizedPreset)
    {
        if (preset is null || !NumericsUtility.IsFinite(preset.Scale))
        {
            normalizedPreset = null;
            return false;
        }

        if (preset.Model is not { } model || model.Kind != preset.Kind
         || model.NormalizeRootResourcePath() is not { } normalizedModel
         || normalizedModel is not LightModel && normalizedModel.RootResourcePath.Length == 0
         || normalizedModel is BgObjectModel { ColliderDefinition: { } definition } bg
            && !BgColliderDefinitionUtility.IsValid(definition, bg.ModelPath))
        {
            normalizedPreset = null;
            return false;
        }

        if (normalizedModel is FurnitureModel { AttachmentParentId: not null } furniture)
            normalizedModel = furniture with { AttachmentParentId = null };

        normalizedPreset = ReferenceEquals(preset.Model, normalizedModel) ? preset : preset with { Model = normalizedModel };
        return true;
    }

    public static bool HasSameSource(ObjectLibraryPreset left, ObjectLibraryPreset right)
        => left.Kind == right.Kind && left.Model is not null && right.Model is not null
        && left.Model.Kind == right.Model.Kind
        && string.Equals(left.Model.RootResourcePath, right.Model.RootResourcePath, StringComparison.OrdinalIgnoreCase)
        && (left.Model, right.Model) switch
        {
            (BgObjectModel a, BgObjectModel b) => a.ColliderDefinition == b.ColliderDefinition,
            (FurnitureModel a, FurnitureModel b) => a.HousingRowId == b.HousingRowId && a.ItemRowId == b.ItemRowId,
            (LightModel a, LightModel b) => a.LightType == b.LightType,
            _ => true,
        };

    public static ObjectLibraryEntry MoveEntry(ObjectLibraryEntry entry, Guid? folderId)
        => entry.FolderId == folderId && entry.WorldTransform is null && entry.AttachmentParentEntryId is null
            ? entry
            : entry with { FolderId = folderId, WorldTransform = null, AttachmentParentEntryId = null };

    public static ObjectLibraryContent Normalize(
        IEnumerable<ObjectLibraryEntry> entries,
        IEnumerable<ObjectLibraryFolder> folders,
        IEnumerable<ObjectLibraryPrefab> prefabs)
    {
        ObjectLibraryFolder[] normalizedFolders = NormalizeFolders(folders);
        ObjectLibraryEntry[] normalizedEntries = NormalizeEntries(entries);
        Dictionary<Guid, int> entryIndices = normalizedEntries
            .Select(static (entry, index) => (entry.Id, Index: index))
            .ToDictionary(static entry => entry.Id, static entry => entry.Index);
        HashSet<Guid> assignedEntryIds = [];
        HashSet<Guid> folderIds = normalizedFolders.Select(static folder => folder.Id).ToHashSet();
        HashSet<Guid> groupIds = new(folderIds);
        Dictionary<Guid, HashSet<string>> groupNames = CreateSiblingNameSets(normalizedFolders);
        List<ObjectLibraryPrefab> normalizedPrefabs = [];

        foreach (ObjectLibraryPrefab prefab in prefabs)
        {
            Guid[] memberIds = prefab.EntryIds.Distinct().ToArray();
            if (groupIds.Contains(prefab.Id) || memberIds.Any(id => !entryIndices.ContainsKey(id) || assignedEntryIds.Contains(id)))
                continue;

            ObjectLibraryEntry[] members = memberIds.Select(id => normalizedEntries[entryIndices[id]]).ToArray();
            if (!TryNormalizePrefab(prefab, members, out ObjectLibraryPrefab normalized)
                || normalized.ParentFolderId is { } parent && !folderIds.Contains(parent)
                || !GetSiblingNameSet(groupNames, normalized.ParentFolderId).Add(normalized.Name))
            {
                continue;
            }

            for (int index = 0; index < members.Length; ++index)
            {
                normalizedEntries[entryIndices[members[index].Id]] = members[index];
                _ = assignedEntryIds.Add(members[index].Id);
            }

            _ = groupIds.Add(prefab.Id);
            normalizedPrefabs.Add(normalized);
        }

        for (int index = 0; index < normalizedEntries.Length; ++index)
        {
            ObjectLibraryEntry entry = normalizedEntries[index];
            if (assignedEntryIds.Contains(entry.Id))
            {
                continue;
            }

            Guid? folderId = entry.FolderId is { } candidate && folderIds.Contains(candidate)
                ? candidate
                : null;
            normalizedEntries[index] = MoveEntry(entry, folderId);
        }

        return new ObjectLibraryContent(normalizedEntries, normalizedFolders, normalizedPrefabs.ToArray());
    }

    public static bool IsValidPrefab(ObjectLibraryPrefab prefab, IReadOnlyList<ObjectLibraryEntry> entries)
    {
        ObjectLibraryEntry[] members = NormalizeEntries(entries);
        return members.Length == entries.Count
            && TryNormalizePrefab(prefab, members, out ObjectLibraryPrefab normalized)
            && members.SequenceEqual(entries)
            && PrefabEquals(normalized, prefab);
    }

    private static bool TryNormalizePrefab(ObjectLibraryPrefab prefab, ObjectLibraryEntry[] members, out ObjectLibraryPrefab normalized)
    {
        normalized = null!;
        string name = NormalizeName(prefab.Name);
        if (prefab.Id == Guid.Empty || prefab.ParentFolderId == prefab.Id || name.Length == 0
            || prefab.CreatedAtUtc == default || prefab.CapturedIn is not { IsAssigned: true }
            || members.Length == 0)
        {
            return false;
        }

        NormalizePrefabRelationships(members);
        if (!ObjectLibraryPrefabPlacementResolver.CanResolve(members))
            return false;

        normalized = prefab with
        {
            Name = name,
            ParentFolderId = NormalizeParentFolderId(prefab.ParentFolderId),
            Color = ObjectFolderUtility.SanitizeFolderColorValue(prefab.Color),
            EntryIds = members.Select(static entry => entry.Id).ToArray(),
        };
        return true;
    }

    public static bool ContentEquals(ObjectLibrarySnapshot snapshot, ObjectLibraryContent content)
        => ContentEquals(content, snapshot.Entries, snapshot.Folders, snapshot.Prefabs);

    public static bool ContentEquals(
        ObjectLibraryContent content,
        IReadOnlyList<ObjectLibraryEntry> entries,
        IReadOnlyList<ObjectLibraryFolder> folders,
        IReadOnlyList<ObjectLibraryPrefab> prefabs)
    {
        if (!content.Entries.SequenceEqual(entries)
         || !content.Folders.SequenceEqual(folders)
         || content.Prefabs.Length != prefabs.Count)
        {
            return false;
        }

        for (int index = 0; index < prefabs.Count; ++index)
        {
            if (!PrefabEquals(content.Prefabs[index], prefabs[index]))
            {
                return false;
            }
        }

        return true;
    }

    public static bool PrefabEquals(ObjectLibraryPrefab left, ObjectLibraryPrefab right)
        => left.Id == right.Id
        && string.Equals(left.Name, right.Name, StringComparison.Ordinal)
        && string.Equals(left.Color, right.Color, StringComparison.Ordinal)
        && left.ParentFolderId == right.ParentFolderId
        && left.CreatedAtUtc == right.CreatedAtUtc
        && left.CapturedIn == right.CapturedIn
        && left.EntryIds.SequenceEqual(right.EntryIds);

    private static ObjectLibraryFolder[] NormalizeFolders(IEnumerable<ObjectLibraryFolder> folders)
    {
        List<ObjectLibraryFolder> normalized = [];
        HashSet<Guid> ids = [];
        foreach (ObjectLibraryFolder folder in folders)
        {
            string name = NormalizeName(folder.Name);
            if (folder.Id == Guid.Empty
             || name.Length == 0
             || folder.CreatedAtUtc == default
             || !ids.Add(folder.Id))
            {
                continue;
            }

            normalized.Add(folder with
            {
                Name = name,
                ParentFolderId = NormalizeParentFolderId(folder.ParentFolderId),
                Color = ObjectFolderUtility.SanitizeFolderColorValue(folder.Color),
            });
        }

        RemoveInvalidHierarchyNodes(normalized);
        Dictionary<Guid, HashSet<string>> siblingNames = [];

        if (normalized.RemoveAll(folder => !GetSiblingNameSet(siblingNames, folder.ParentFolderId).Add(folder.Name)) > 0)
            RemoveInvalidHierarchyNodes(normalized);

        return normalized.ToArray();
    }

    private static void RemoveInvalidHierarchyNodes(List<ObjectLibraryFolder> folders)
    {
        if (folders.Count > 0 && !ObjectLibraryHierarchy.TryIndex(folders, out _, out var invalidIds))
        {
            folders.RemoveAll(folder => invalidIds.Contains(folder.Id));
        }
    }

    public static Dictionary<Guid, HashSet<string>> CreateSiblingNameSets(
        IEnumerable<ObjectLibraryGroup> groups)
    {
        Dictionary<Guid, HashSet<string>> names = [];
        foreach (ObjectLibraryGroup group in groups)
        {
            _ = GetSiblingNameSet(names, group.ParentFolderId).Add(group.Name);
        }

        return names;
    }

    public static HashSet<string> GetSiblingNameSet(
        IDictionary<Guid, HashSet<string>> names,
        Guid? parentFolderId)
    {
        Guid parentId = parentFolderId ?? Guid.Empty;
        if (!names.TryGetValue(parentId, out HashSet<string>? siblings))
        {
            siblings = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            names.Add(parentId, siblings);
        }

        return siblings;
    }

    private static Guid? NormalizeParentFolderId(Guid? folderId)
        => folderId is { } value && value != Guid.Empty ? value : null;

    private static ObjectLibraryEntry[] NormalizeEntries(IEnumerable<ObjectLibraryEntry> entries)
    {
        List<ObjectLibraryEntry> normalized = [];
        HashSet<Guid> ids = [];
        foreach (ObjectLibraryEntry entry in entries)
        {
            if (ids.Add(entry.Id) && TryNormalizeEntry(entry, out ObjectLibraryEntry member))
                normalized.Add(member);
        }

        return normalized.ToArray();
    }

    public static bool TryNormalizeEntry(ObjectLibraryEntry entry, out ObjectLibraryEntry normalized)
    {
        normalized = entry;
        if (entry.Id == Guid.Empty || entry.CreatedAtUtc == default)
            return false;

        if (entry.Environment is { } environment)
        {
            if (entry.Preset is not null || entry.WorldTransform is not null || entry.AttachmentParentEntryId.HasValue
                || environment.Id != entry.Id || !string.Equals(environment.Name, entry.Name, StringComparison.Ordinal)
                || !environment.TryNormalize(out var preset))
                return false;

            if (!ReferenceEquals(environment, preset))
                normalized = entry with { Name = preset.Name, Environment = preset };

            return true;
        }

        string name = NormalizeName(entry.Name);
        if (name.Length == 0 || !TryNormalizePreset(entry.Preset, out ObjectLibraryPreset? normalizedPreset))
            return false;

        SceneTransform? transform = entry.WorldTransform;
        if (transform is not null)
        {
            if (!NumericsUtility.IsFinite(transform.Position) || !NumericsUtility.IsFinite(transform.RotationDegrees))
                return false;

            if (transform.Scale != normalizedPreset.Scale)
                transform = transform with { Scale = normalizedPreset.Scale };
        }

        if (!string.Equals(name, entry.Name, StringComparison.Ordinal)
            || !ReferenceEquals(normalizedPreset, entry.Preset) || !ReferenceEquals(transform, entry.WorldTransform))
            normalized = entry with { Name = name, Preset = normalizedPreset, WorldTransform = transform };

        return true;
    }

    private static void NormalizePrefabRelationships(ObjectLibraryEntry[] entries)
    {
        HashSet<Guid>? furniture = null;
        for (int index = 0; index < entries.Length; ++index)
        {
            ObjectLibraryEntry entry = entries[index];
            Guid? parent = entry.AttachmentParentEntryId;
            if (parent is { } parentId)
            {
                furniture ??= entries.Where(static member => member.Preset?.Model is FurnitureModel)
                    .Select(static member => member.Id).ToHashSet();
                if (parentId == entry.Id || !furniture.Contains(entry.Id) || !furniture.Contains(parentId))
                    parent = null;
            }

            if (entry.FolderId.HasValue || entry.AttachmentParentEntryId != parent)
                entries[index] = entry with { FolderId = null, AttachmentParentEntryId = parent };
        }
    }
}
