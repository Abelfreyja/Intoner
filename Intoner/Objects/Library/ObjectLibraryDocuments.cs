using Intoner.Objects.Api;
using Intoner.Scene;
using Intoner.Services.Serialization;
using System.Text.Json;

namespace Intoner.Objects.Library;

/// <summary> owns the object library document format and mapping </summary>
internal static class ObjectLibraryDocuments
{
    private const int FileVersion = 1;
    private const int PrefabFileVersion = 2;
    private const int EnvironmentFileVersion = 2;
    private const int EnvironmentPrefabVersion = 3;

    private static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();
    private static readonly JsonSerializerOptions LegacyJsonOptions = LegacySceneLocationConverter.CreateJsonOptions(JsonOptions);

    public static ObjectLibraryStateDocument EmptyState { get; } = new()
    {
        Version = FileVersion,
        Entries = [],
        Folders = [],
    };

    public static ObjectLibraryStateDocument? DeserializeState(string json)
    {
        ObjectLibraryStateDocument? document = JsonSerializer.Deserialize<ObjectLibraryStateDocument>(json, JsonOptions);
        return document is not null && document.Version == StateVersion(document.Entries) ? document : null;
    }

    public static ObjectLibraryPrefabDocument? DeserializePrefab(string json)
    {
        using JsonDocument root = JsonDocumentUtility.Parse(json);

        if (root.RootElement.ValueKind != JsonValueKind.Object
            || !root.RootElement.TryGetPropertyIgnoreCase("version", out JsonElement property)
            || property.ValueKind != JsonValueKind.Number || !property.TryGetInt32(out int version)
            || version is not (1 or PrefabFileVersion or EnvironmentPrefabVersion))
        {
            return null;
        }

        JsonSerializerOptions options = version == 1 ? LegacyJsonOptions : JsonOptions;
        ObjectLibraryPrefabDocument? document = root.RootElement.Deserialize<ObjectLibraryPrefabDocument>(options);
        if (document is null || (version == EnvironmentPrefabVersion) != HasEnvironments(document.Entries))
            return null;

        return version == 1 ? document with { Version = PrefabFileVersion } : document;
    }

    public static string Serialize(ObjectLibraryStateDocument document)
        => JsonSerializer.Serialize(document, JsonOptions);

    public static string Serialize(ObjectLibraryPrefabDocument document)
        => JsonSerializer.Serialize(document, JsonOptions);

    private static bool HasEnvironments(IReadOnlyList<ObjectLibraryEntry> entries)
        => entries.Any(static entry => entry?.Environment is not null);

    private static int StateVersion(IReadOnlyList<ObjectLibraryEntry> entries)
        => HasEnvironments(entries) ? EnvironmentFileVersion : FileVersion;

    private static ObjectLibraryStateDocument CreateState(
        IEnumerable<ObjectLibraryEntry> entries,
        IReadOnlyList<ObjectLibraryFolder> folders,
        IEnumerable<ObjectLibraryPrefab> prefabs)
    {
        HashSet<Guid> prefabEntryIds = prefabs.SelectMany(static prefab => prefab.EntryIds).ToHashSet();
        var standalone = entries.Where(entry => !prefabEntryIds.Contains(entry.Id)).ToArray();
        return new ObjectLibraryStateDocument
        {
            Version = StateVersion(standalone),
            Entries = standalone,
            Folders = folders.ToArray(),
        };
    }

    public static ObjectLibraryPrefabDocument CreatePrefab(
        ObjectLibraryPrefab prefab,
        IReadOnlyDictionary<Guid, ObjectLibraryEntry> entries)
    {
        var members = prefab.EntryIds.Select(id => entries[id]).ToArray();
        return new()
        {
            Version = HasEnvironments(members) ? EnvironmentPrefabVersion : PrefabFileVersion,
            Id = prefab.Id,
            Name = prefab.Name,
            ParentFolderId = prefab.ParentFolderId,
            Color = prefab.Color,
            CreatedAtUtc = prefab.CreatedAtUtc,
            CapturedIn = prefab.CapturedIn,
            Entries = members,
        };
    }

    public static ObjectLibraryContent CreateContent(
        ObjectLibraryStateDocument validState,
        IEnumerable<ObjectLibraryPrefabFile> prefabFiles,
        out IReadOnlyList<ObjectLibraryPrefabConflict> conflicts)
    {
        List<ObjectLibraryEntry> entries = [.. validState.Entries];
        List<ObjectLibraryPrefab> prefabs = [];
        List<ObjectLibraryPrefabConflict> rejected = [];
        HashSet<Guid> entryIds = entries.Select(static entry => entry.Id).ToHashSet();
        HashSet<Guid> folderIds = validState.Folders.Select(static folder => folder.Id).ToHashSet();
        HashSet<Guid> groupIds = new(folderIds);
        Dictionary<Guid, HashSet<string>> groupNames = ObjectLibraryRules.CreateSiblingNameSets(validState.Folders);

        foreach (ObjectLibraryPrefabFile file in prefabFiles)
        {
            ObjectLibraryPrefab prefab = file.Prefab;
            if (prefab.ParentFolderId is { } parentId && !folderIds.Contains(parentId))
            {
                continue;
            }

            ObjectLibraryEntry? duplicateEntry = file.Entries
                .FirstOrDefault(entry => entryIds.Contains(entry.Id));
            string? conflict = null;
            if (groupIds.Contains(prefab.Id))
            {
                conflict = $"group id {prefab.Id:D}";
            }
            else if (ObjectLibraryRules.GetSiblingNameSet(groupNames, prefab.ParentFolderId).Contains(prefab.Name))
            {
                conflict = $"group name '{prefab.Name}'";
            }
            else if (duplicateEntry is not null)
            {
                conflict = $"member id {duplicateEntry.Id:D}";
            }

            if (conflict is not null)
            {
                rejected.Add(new ObjectLibraryPrefabConflict(file.Path, conflict));
                continue;
            }

            _ = groupIds.Add(prefab.Id);
            _ = ObjectLibraryRules.GetSiblingNameSet(groupNames, prefab.ParentFolderId).Add(prefab.Name);
            entryIds.UnionWith(prefab.EntryIds);
            entries.AddRange(file.Entries);
            prefabs.Add(prefab);
        }

        conflicts = rejected;
        return new ObjectLibraryContent(entries.ToArray(), validState.Folders.ToArray(), prefabs.ToArray());
    }

    public static bool StateEquals(ObjectLibraryStateDocument left, ObjectLibraryStateDocument right)
        => left.Entries.SequenceEqual(right.Entries)
        && left.Folders.SequenceEqual(right.Folders);

    public static ObjectLibrarySavePlan CreateSavePlan(
        ObjectLibrarySnapshot before,
        ObjectLibraryContent after,
        string statePath,
        string prefabDirectoryPath,
        bool stateDocumentExists)
    {
        ObjectLibraryStateDocument previousState = CreateState(before.Entries, before.Folders, before.Prefabs);
        ObjectLibraryStateDocument nextState = CreateState(after.Entries, after.Folders, after.Prefabs);
        List<ObjectLibraryDocumentChange> changes = [];
        if (!stateDocumentExists || !StateEquals(previousState, nextState))
        {
            changes.Add(new ObjectLibraryDocumentChange(statePath, Serialize(nextState), Prefab: null));
        }

        Dictionary<Guid, ObjectLibraryEntry> previousEntries = before.Entries.ToDictionary(static entry => entry.Id);
        Dictionary<Guid, ObjectLibraryEntry> nextEntries = after.Entries.ToDictionary(static entry => entry.Id);
        Dictionary<Guid, ObjectLibraryPrefab> previousPrefabs = before.Prefabs.ToDictionary(static prefab => prefab.Id);
        foreach (ObjectLibraryPrefab prefab in after.Prefabs)
        {
            if (previousPrefabs.TryGetValue(prefab.Id, out ObjectLibraryPrefab? previousPrefab)
             && PrefabContentEquals(previousPrefab, prefab, previousEntries, nextEntries))
            {
                continue;
            }

            ObjectLibraryPrefabDocument document = CreatePrefab(prefab, nextEntries);
            string path = GetPrefabPath(prefabDirectoryPath, prefab.Id);
            changes.Add(new ObjectLibraryDocumentChange(path, Serialize(document), new(path, prefab, document.Entries)));
        }

        HashSet<Guid> nextPrefabIds = after.Prefabs.Select(static prefab => prefab.Id).ToHashSet();
        foreach (ObjectLibraryPrefab prefab in before.Prefabs.Where(prefab => !nextPrefabIds.Contains(prefab.Id)))
        {
            changes.Add(new ObjectLibraryDocumentChange(
                GetPrefabPath(prefabDirectoryPath, prefab.Id),
                Contents: null,
                Prefab: null));
        }

        return new ObjectLibrarySavePlan(nextState, changes);
    }

    public static string GetPrefabPath(string directoryPath, Guid prefabId)
        => Path.Combine(directoryPath, $"{prefabId:D}.json");

    public static bool IsValid(ObjectLibraryStateDocument document)
    {
        if (document.Entries.Any(static entry => entry is null) || document.Folders.Any(static folder => folder is null))
            return false;

        ObjectLibraryContent content = ObjectLibraryRules.Normalize(document.Entries, document.Folders, []);
        return content.Entries.SequenceEqual(document.Entries)
            && content.Folders.SequenceEqual(document.Folders);
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        JsonSerializerOptions options =
            JsonSerializerOptionsUtility.CreateStrictIndented(JsonNamingPolicy.CamelCase);
        options.IncludeFields = true;
        return options;
    }

    public static ObjectLibraryPrefabFile? ReadPrefab(string path, ObjectLibraryPrefabDocument? document)
    {
        if (document?.Entries is null || document.Entries.Any(static entry => entry is null))
            return null;

        ObjectLibraryPrefab prefab = new()
        {
            Id = document.Id,
            Name = document.Name,
            ParentFolderId = document.ParentFolderId,
            Color = document.Color,
            CreatedAtUtc = document.CreatedAtUtc,
            CapturedIn = document.CapturedIn,
            EntryIds = document.Entries.Select(static entry => entry.Id).ToArray(),
        };
        return ObjectLibraryRules.IsValidPrefab(prefab, document.Entries) ? new(path, prefab, document.Entries) : null;
    }

    private static bool PrefabContentEquals(
        ObjectLibraryPrefab left,
        ObjectLibraryPrefab right,
        IReadOnlyDictionary<Guid, ObjectLibraryEntry> leftEntries,
        IReadOnlyDictionary<Guid, ObjectLibraryEntry> rightEntries)
        => ObjectLibraryRules.PrefabEquals(left, right)
        && right.EntryIds.All(id => leftEntries.TryGetValue(id, out ObjectLibraryEntry? leftEntry)
            && rightEntries.TryGetValue(id, out ObjectLibraryEntry? rightEntry)
            && leftEntry == rightEntry);
}

internal sealed record ObjectLibraryStateDocument
{
    public required int Version { get; init; }
    public required IReadOnlyList<ObjectLibraryEntry> Entries { get; init; }
    public required IReadOnlyList<ObjectLibraryFolder> Folders { get; init; }
}

internal sealed record ObjectLibraryPrefabDocument
{
    public required int Version { get; init; }
    public required Guid Id { get; init; }
    public required string Name { get; init; }
    public Guid? ParentFolderId { get; init; }
    public string Color { get; init; } = string.Empty;
    public required DateTimeOffset CreatedAtUtc { get; init; }
    public required SceneCreationContext CapturedIn { get; init; }
    public required IReadOnlyList<ObjectLibraryEntry> Entries { get; init; }
}

internal sealed record ObjectLibraryPrefabFile(string Path, ObjectLibraryPrefab Prefab, IReadOnlyList<ObjectLibraryEntry> Entries);

internal readonly record struct ObjectLibraryPrefabConflict(
    string Path,
    string Reason);

internal sealed record ObjectLibrarySavePlan(
    ObjectLibraryStateDocument State,
    IReadOnlyList<ObjectLibraryDocumentChange> Changes);

internal sealed record ObjectLibraryDocumentChange(
    string Path,
    string? Contents,
    ObjectLibraryPrefabFile? Prefab);
