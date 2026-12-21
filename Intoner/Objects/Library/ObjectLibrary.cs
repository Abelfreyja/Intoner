using Intoner.Objects.Utils;

namespace Intoner.Objects.Library;

/// <summary> owns reusable object presets, folders, and prefabs </summary>
internal interface IObjectLibrary
{
    /// <summary> gets the current immutable library snapshot </summary>
    ObjectLibrarySnapshot Current { get; }

    /// <summary> adds a preset to the library </summary>
    bool TryAdd(string name, ObjectLibraryPreset preset, Guid? folderId, out ObjectLibraryEntry entry);

    /// <summary> adds a preset and its new folder in one change </summary>
    bool TryAddToNewFolder(
        string entryName,
        ObjectLibraryPreset preset,
        string folderName,
        Guid? parentFolderId,
        out ObjectLibraryEntry entry,
        out ObjectLibraryFolder folder);

    /// <summary> renames a library entry </summary>
    bool TryRenameEntry(Guid entryId, string name);

    /// <summary> creates an organizational folder </summary>
    bool TryCreateFolder(string name, Guid? parentFolderId, out ObjectLibraryFolder folder);

    /// <summary> captures placed objects and environment presets as a reusable prefab </summary>
    bool TryCreatePrefab(string name, ObjectLibraryPrefabSource source, Guid? parentFolderId, out ObjectLibraryPrefab prefab);

    /// <summary> imports a complete folder or prefab hierarchy in one library change </summary>
    bool TryImport(ObjectLibraryImport import, Guid? parentFolderId, out ObjectLibraryGroup group);

    /// <summary> renames a folder or prefab </summary>
    bool TryRenameGroup(Guid groupId, string name);

    /// <summary> promotes a folder's direct contents to its parent and removes the folder </summary>
    bool TryDissolveFolder(Guid folderId);

    /// <summary> converts a prefab's members to ordinary entries in its parent and removes the prefab </summary>
    bool TryDissolvePrefab(Guid prefabId);

    /// <summary> changes a folder or prefab color </summary>
    bool TrySetGroupColor(Guid groupId, string color);

    /// <summary> moves a folder or prefab into another folder or the Library root </summary>
    bool TryMoveGroup(Guid groupId, Guid? parentFolderId);

    /// <summary> moves entries into a folder or the library root </summary>
    bool TryMoveEntries(IEnumerable<Guid> entryIds, Guid? folderId);

    /// <summary> moves entries into a new folder in one change </summary>
    bool TryMoveEntriesToNewFolder(
        IEnumerable<Guid> entryIds,
        string folderName,
        Guid? parentFolderId,
        out ObjectLibraryFolder folder);

    /// <summary> removes entries from the library </summary>
    bool TryRemoveEntries(IEnumerable<Guid> entryIds);
}

internal sealed class ObjectLibrary : IObjectLibrary, IDisposable
{
    private readonly IObjectLibraryStore _store;
    private readonly Lock _stateLock = new();
    private ObjectLibrarySnapshot _current;
    private bool _disposed;

    public ObjectLibrary(IObjectLibraryStore store)
    {
        _store = store;
        _current = ObjectLibrarySnapshot.Empty;
        _store.FilesChanged += HandleFilesChanged;
        try
        {
            lock (_stateLock)
            {
                _current = ObjectLibrarySnapshot.Create(0, store.Load());
            }
        }
        catch
        {
            _store.FilesChanged -= HandleFilesChanged;
            throw;
        }
    }

    public ObjectLibrarySnapshot Current
        => Volatile.Read(ref _current);

    public bool TryAdd(string name, ObjectLibraryPreset preset, Guid? folderId, out ObjectLibraryEntry entry)
    {
        entry = default!;
        string normalizedName = ObjectLibraryRules.NormalizeName(name);
        if (normalizedName.Length == 0
         || !ObjectLibraryRules.TryNormalizePreset(preset, out ObjectLibraryPreset? normalizedPreset))
        {
            return false;
        }

        lock (_stateLock)
        {
            ObjectLibrarySnapshot current = _current;
            if (!ObjectLibraryHierarchy.Create(current).ContainsFolder(folderId))
            {
                return false;
            }

            ObjectLibraryEntry candidate = CreateEntry(
                normalizedName,
                normalizedPreset,
                folderId,
                DateTimeOffset.UtcNow);
            if (!TryPublish([.. current.Entries, candidate], current.Folders, current.Prefabs))
            {
                return false;
            }

            entry = candidate;
            return true;
        }
    }

    public bool TryAddToNewFolder(
        string entryName,
        ObjectLibraryPreset preset,
        string folderName,
        Guid? parentFolderId,
        out ObjectLibraryEntry entry,
        out ObjectLibraryFolder folder)
    {
        entry = default!;
        folder = default!;
        string normalizedEntryName = ObjectLibraryRules.NormalizeName(entryName);
        string normalizedFolderName = ObjectLibraryRules.NormalizeName(folderName);
        if (normalizedEntryName.Length == 0
         || normalizedFolderName.Length == 0
         || !ObjectLibraryRules.TryNormalizePreset(preset, out ObjectLibraryPreset? normalizedPreset))
        {
            return false;
        }

        lock (_stateLock)
        {
            ObjectLibrarySnapshot current = _current;

            if (!ObjectLibraryHierarchy.Create(current).CanAddGroup(parentFolderId, normalizedFolderName))
            {
                return false;
            }

            DateTimeOffset createdAt = DateTimeOffset.UtcNow;
            ObjectLibraryFolder folderCandidate = CreateFolder(normalizedFolderName, parentFolderId, createdAt);
            ObjectLibraryEntry entryCandidate = CreateEntry(
                normalizedEntryName,
                normalizedPreset,
                folderCandidate.Id,
                createdAt);
            if (!TryPublish(
                    [.. current.Entries, entryCandidate],
                    [.. current.Folders, folderCandidate],
                    current.Prefabs))
            {
                return false;
            }

            entry = entryCandidate;
            folder = folderCandidate;
            return true;
        }
    }

    public bool TryRenameEntry(Guid entryId, string name)
    {
        string normalizedName = ObjectLibraryRules.NormalizeName(name);
        if (normalizedName.Length == 0)
        {
            return false;
        }

        lock (_stateLock)
        {
            ObjectLibrarySnapshot current = _current;
            int entryIndex = IndexOfEntry(current.Entries, entryId);
            if (entryIndex < 0 || ObjectLibraryRules.NamesMatch(current.Entries[entryIndex].Name, normalizedName))
            {
                return false;
            }

            ObjectLibraryEntry[] entries = current.Entries.ToArray();
            ObjectLibraryEntry entry = entries[entryIndex];
            entries[entryIndex] = entry with
            {
                Name = normalizedName,
                Environment = entry.Environment is { } environment ? environment with { Name = normalizedName } : null,
            };
            return TryPublish(entries, current.Folders, current.Prefabs);
        }
    }

    public bool TryCreateFolder(string name, Guid? parentFolderId, out ObjectLibraryFolder folder)
    {
        folder = default!;
        string normalizedName = ObjectLibraryRules.NormalizeName(name);
        if (normalizedName.Length == 0)
        {
            return false;
        }

        lock (_stateLock)
        {
            ObjectLibrarySnapshot current = _current;

            if (!ObjectLibraryHierarchy.Create(current).CanAddGroup(parentFolderId, normalizedName))
            {
                return false;
            }

            ObjectLibraryFolder candidate = CreateFolder(normalizedName, parentFolderId, DateTimeOffset.UtcNow);
            if (!TryPublish(current.Entries, [.. current.Folders, candidate], current.Prefabs))
            {
                return false;
            }

            folder = candidate;
            return true;
        }
    }

    public bool TryCreatePrefab(string name, ObjectLibraryPrefabSource source, Guid? parentFolderId, out ObjectLibraryPrefab prefab)
    {
        prefab = default!;
        if (!ObjectLibraryPrefabFactory.TryCreate(name, source, out ObjectLibraryPrefab candidate, out ObjectLibraryEntry[] entries))
            return false;

        lock (_stateLock)
        {
            ObjectLibrarySnapshot current = _current;

            if (!ObjectLibraryHierarchy.Create(current).CanAddGroup(parentFolderId, candidate.Name))
            {
                return false;
            }

            candidate = candidate with { ParentFolderId = parentFolderId };

            if (!TryPublish(
                    [.. current.Entries, .. entries],
                    current.Folders,
                    [.. current.Prefabs, candidate]))
            {
                return false;
            }

            prefab = candidate;
            return true;
        }
    }

    public bool TryImport(ObjectLibraryImport import, Guid? parentFolderId, out ObjectLibraryGroup group)
    {
        ArgumentNullException.ThrowIfNull(import);
        group = null!;
        ObjectLibraryContent source = import.Content;

        if (!ObjectLibraryHierarchy.TryCreate(source.Folders, source.Prefabs, out var imported)
            || imported.Roots.Count != 1 || imported.Roots[0].Id != import.RootGroupId)
        {
            return false;
        }

        lock (_stateLock)
        {
            ObjectLibrarySnapshot current = _current;
            ObjectLibraryHierarchy hierarchy = ObjectLibraryHierarchy.Create(current);

            if (!hierarchy.ContainsFolder(parentFolderId))
                return false;

            string name = ObjectLibraryRules.ResolveAvailableGroupName(imported.Roots[0].Name, hierarchy.GetSiblingNames(parentFolderId));

            if (name.Length == 0)
                return false;

            ObjectLibraryContent content = ObjectLibraryRules.Normalize(
                current.Entries.Concat(source.Entries),
                current.Folders.Concat(source.Folders.Select(folder => folder.Id == import.RootGroupId
                    ? folder with { Name = name, ParentFolderId = parentFolderId } : folder)),
                current.Prefabs.Concat(source.Prefabs.Select(prefab => prefab.Id == import.RootGroupId
                    ? prefab with { Name = name, ParentFolderId = parentFolderId } : prefab)));

            ObjectLibraryGroup? root = content.Folders.Cast<ObjectLibraryGroup>().Concat(content.Prefabs)
                .FirstOrDefault(item => item.Id == import.RootGroupId);

            // normalization can drop duplicate ids, so check the result before saving the import
            if (content.Entries.Length != current.Entries.Count + source.Entries.Length
                || content.Folders.Length != current.Folders.Count + source.Folders.Length
                || content.Prefabs.Length != current.Prefabs.Count + source.Prefabs.Length
                || root is null || !TryPublish(content))
            {
                return false;
            }

            group = root;
            return true;
        }
    }

    public bool TryRenameGroup(Guid groupId, string name)
    {
        string normalized = ObjectLibraryRules.NormalizeName(name);

        if (normalized.Length == 0)
            return false;

        lock (_stateLock)
        {
            ObjectLibraryHierarchy hierarchy = ObjectLibraryHierarchy.Create(_current);
            return hierarchy.TryGetGroup(groupId, out ObjectLibraryGroup group)
                && !ObjectLibraryRules.NamesMatch(group.Name, normalized)
                && !hierarchy.ContainsSiblingName(group.ParentFolderId, normalized, groupId)
                && TryPublishGroup(group with { Name = normalized });
        }
    }

    public bool TryDissolveFolder(Guid folderId)
    {
        lock (_stateLock)
        {
            ObjectLibrarySnapshot current = _current;
            ObjectLibraryHierarchy hierarchy = ObjectLibraryHierarchy.Create(current);

            if (!hierarchy.TryGetGroup(folderId, out ObjectLibraryGroup folder) || folder is not ObjectLibraryFolder)
                return false;

            HashSet<string> siblingNames = hierarchy.GetSiblingNames(folder.ParentFolderId, folderId);
            Dictionary<Guid, string> promotedNames = [];
            foreach (ObjectLibraryGroup child in hierarchy.GetChildren(folderId))
            {
                string name = ObjectLibraryRules.ResolveAvailableGroupName(child.Name, siblingNames);
                if (name.Length == 0)
                {
                    return false;
                }

                promotedNames.Add(child.Id, name);
                _ = siblingNames.Add(name);
            }

            ObjectLibraryEntry[] entries = current.Entries
                .Select(entry => entry.FolderId == folderId
                    ? ObjectLibraryRules.MoveEntry(entry, folder.ParentFolderId)
                    : entry)
                .ToArray();
            ObjectLibraryFolder[] folders = current.Folders
                .Where(folder => folder.Id != folderId)
                .Select(candidate => candidate.ParentFolderId == folderId
                    ? candidate with
                    {
                        Name = promotedNames[candidate.Id],
                        ParentFolderId = folder.ParentFolderId,
                    }
                    : candidate)
                .ToArray();
            ObjectLibraryPrefab[] prefabs = current.Prefabs
                .Select(prefab => prefab.ParentFolderId == folderId
                    ? prefab with
                    {
                        Name = promotedNames[prefab.Id],
                        ParentFolderId = folder.ParentFolderId,
                    }
                    : prefab)
                .ToArray();
            return TryPublish(entries, folders, prefabs);
        }
    }

    public bool TryDissolvePrefab(Guid prefabId)
    {
        lock (_stateLock)
        {
            ObjectLibrarySnapshot current = _current;
            if (!ObjectLibraryHierarchy.Create(current).TryGetGroup(prefabId, out ObjectLibraryGroup group)
                || group is not ObjectLibraryPrefab prefab)
            {
                return false;
            }

            ObjectLibraryEntry[] entries = MoveEntries(current, prefab.EntryIds.ToHashSet(), prefab.ParentFolderId);
            ObjectLibraryPrefab[] prefabs = current.Prefabs.Where(candidate => candidate.Id != prefabId).ToArray();
            return TryPublish(entries, current.Folders, prefabs);
        }
    }

    public bool TrySetGroupColor(Guid groupId, string color)
    {
        string normalized = ObjectFolderUtility.SanitizeFolderColorValue(color);
        lock (_stateLock)
        {
            return ObjectLibraryHierarchy.Create(_current).TryGetGroup(groupId, out ObjectLibraryGroup group)
                && !string.Equals(group.Color, normalized, StringComparison.OrdinalIgnoreCase)
                && TryPublishGroup(group with { Color = normalized });
        }
    }

    public bool TryMoveGroup(Guid groupId, Guid? parentFolderId)
    {
        lock (_stateLock)
        {
            ObjectLibrarySnapshot current = _current;
            ObjectLibraryHierarchy hierarchy = ObjectLibraryHierarchy.Create(current);
            if (!hierarchy.TryGetGroup(groupId, out ObjectLibraryGroup group)
             || group.ParentFolderId == parentFolderId
             || !hierarchy.ContainsFolder(parentFolderId)
             || parentFolderId == groupId
             || parentFolderId is { } parentId && hierarchy.IsDescendantOf(parentId, groupId)
             || hierarchy.ContainsSiblingName(parentFolderId, group.Name, groupId))
            {
                return false;
            }

            return TryPublishGroup(group with { ParentFolderId = parentFolderId });
        }
    }

    public bool TryMoveEntries(IEnumerable<Guid> entryIds, Guid? folderId)
    {
        HashSet<Guid> ids = entryIds.ToHashSet();
        lock (_stateLock)
        {
            ObjectLibrarySnapshot current = _current;
            var selection = ObjectLibraryQuery.GetSelection(current, ids);
            return selection.CanManage && !selection.IsInFolder(folderId)
                && ObjectLibraryHierarchy.Create(current).ContainsFolder(folderId)
                && TryPublish(MoveEntries(current, ids, folderId), current.Folders, current.Prefabs);
        }
    }

    private static ObjectLibraryEntry[] MoveEntries(ObjectLibrarySnapshot library, HashSet<Guid> ids, Guid? folderId)
        => library.Entries.Select(entry => ids.Contains(entry.Id) ? ObjectLibraryRules.MoveEntry(entry, folderId) : entry).ToArray();

    public bool TryMoveEntriesToNewFolder(
        IEnumerable<Guid> entryIds,
        string folderName,
        Guid? parentFolderId,
        out ObjectLibraryFolder folder)
    {
        folder = default!;
        HashSet<Guid> ids = entryIds.ToHashSet();
        string normalizedFolderName = ObjectLibraryRules.NormalizeName(folderName);
        if (normalizedFolderName.Length == 0)
        {
            return false;
        }

        lock (_stateLock)
        {
            ObjectLibrarySnapshot current = _current;

            if (!ObjectLibraryHierarchy.Create(current).CanAddGroup(parentFolderId, normalizedFolderName)
             || !ObjectLibraryQuery.GetSelection(current, ids).CanManage)
            {
                return false;
            }

            ObjectLibraryFolder candidate = CreateFolder(normalizedFolderName, parentFolderId, DateTimeOffset.UtcNow);
            ObjectLibraryEntry[] entries = MoveEntries(current, ids, candidate.Id);
            if (!TryPublish(entries, [.. current.Folders, candidate], current.Prefabs))
            {
                return false;
            }

            folder = candidate;
            return true;
        }
    }

    public bool TryRemoveEntries(IEnumerable<Guid> entryIds)
    {
        HashSet<Guid> ids = entryIds.ToHashSet();
        lock (_stateLock)
        {
            ObjectLibrarySnapshot current = _current;
            if (!ObjectLibraryQuery.GetSelection(current, ids).CanManage)
            {
                return false;
            }

            ObjectLibraryEntry[] entries = current.Entries
                .Where(entry => !ids.Contains(entry.Id))
                .ToArray();
            return TryPublish(entries, current.Folders, current.Prefabs);
        }
    }

    public void Dispose()
    {
        lock (_stateLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _store.FilesChanged -= HandleFilesChanged;
        }
    }

    private bool TryPublishGroup(ObjectLibraryGroup group)
    {
        ObjectLibrarySnapshot current = _current;
        return group switch
        {
            ObjectLibraryFolder folder => TryPublish(current.Entries,
                current.Folders.Select(item => item.Id == folder.Id ? folder : item).ToArray(), current.Prefabs),
            ObjectLibraryPrefab prefab => TryPublish(current.Entries, current.Folders,
                current.Prefabs.Select(item => item.Id == prefab.Id ? prefab : item).ToArray()),
            _ => false,
        };
    }

    private bool TryPublish(
        IReadOnlyList<ObjectLibraryEntry> entries,
        IReadOnlyList<ObjectLibraryFolder> folders,
        IReadOnlyList<ObjectLibraryPrefab> prefabs)
    {
        ObjectLibraryContent content = ObjectLibraryRules.Normalize(entries, folders, prefabs);
        if (content.Entries.Length != entries.Count
         || content.Folders.Length != folders.Count
         || content.Prefabs.Length != prefabs.Count)
        {
            return false;
        }

        return TryPublish(content);
    }

    private bool TryPublish(ObjectLibraryContent content)
    {
        ObjectLibrarySnapshot current = _current;

        if (!_store.TrySave(current, content))
        {
            return false;
        }

        Volatile.Write(ref _current, ObjectLibrarySnapshot.Create(current.Revision + 1, content));
        return true;
    }

    private void HandleFilesChanged()
    {
        lock (_stateLock)
        {
            if (_disposed)
            {
                return;
            }

            ObjectLibraryContent content = _store.Load();
            ObjectLibrarySnapshot current = _current;
            if (!ObjectLibraryRules.ContentEquals(current, content))
            {
                Volatile.Write(ref _current, ObjectLibrarySnapshot.Create(current.Revision + 1, content));
            }
        }
    }

    private static ObjectLibraryEntry CreateEntry(
        string name,
        ObjectLibraryPreset preset,
        Guid? folderId,
        DateTimeOffset createdAt)
        => new()
        {
            Id = Guid.NewGuid(),
            Name = name,
            FolderId = folderId,
            CreatedAtUtc = createdAt,
            Preset = preset,
        };

    private static ObjectLibraryFolder CreateFolder(
        string name,
        Guid? parentFolderId,
        DateTimeOffset createdAt)
        => new()
        {
            Id = Guid.NewGuid(),
            Name = name,
            ParentFolderId = parentFolderId,
            CreatedAtUtc = createdAt,
        };

    private static int IndexOfEntry(IReadOnlyList<ObjectLibraryEntry> entries, Guid entryId)
    {
        for (int index = 0; index < entries.Count; ++index)
        {
            if (entries[index].Id == entryId)
            {
                return index;
            }
        }

        return -1;
    }
}
