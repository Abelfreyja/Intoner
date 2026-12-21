using Intoner.Objects.Models;
using Intoner.Objects.Utils;
using Intoner.Scene;
using System.Collections.Immutable;

namespace Intoner.Objects.Runtime;

/// <summary> owns staged persistent content while the caller holds the object state lock </summary>
internal interface IObjectPersistenceBatch : IDisposable
{
    /// <summary> object and group ids across all owners, including pending changes </summary>
    IEnumerable<Guid> ItemIds { get; }

    /// <summary> saved layouts replaced by this commit, as they were before the edit </summary>
    IReadOnlyList<ObjectLayoutSnapshot> ChangedLayouts { get; }

    /// <summary> whether the batch changed standalone contents </summary>
    bool StandaloneChanged { get; }

    /// <summary> writes each affected layout once, then publishes standalone objects, groups, folders, and environments together </summary>
    /// <param name="edits"> layout edits to commit with the items </param>
    /// <returns> success, storage failure after rollback, or recovery required if file rollback failed </returns>
    PersistentMutationStatus Commit(SceneLayoutEdits? edits = null);

    /// <summary> restores captured owner contents after a committed batch cannot finish its runtime changes </summary>
    PersistentMutationStatus RestoreCommitted();
}

internal sealed partial class ObjectPersistenceState
{
    private readonly Dictionary<Guid, SceneGroupSnapshot> _standaloneGroups = [];
    private PersistenceBatch? _batch;

    public IObjectPersistenceBatch BeginBatch()
    {
        if (_batch is not null)
        {
            throw new InvalidOperationException("object persistence batches cannot be nested");
        }

        return _batch = new(this);
    }

    public IReadOnlyList<SceneGroupSnapshot> GetPersistedGroups()
    {
        lock (_stateLock)
        {
            return _batch is not null
                ? _batch.Groups.Values.Where(group => !group.LayoutId.HasValue || _layoutManager.IsLayoutEnabled(group.LayoutId.Value)).ToArray()
                : _standaloneGroups.Values.Concat(_layoutManager.GetEnabledLayouts().SelectMany(static layout => layout.Groups)).ToArray();
        }
    }

    public IReadOnlyList<SceneGroupSnapshot> GetPersistedGroups(Guid? layoutId)
    {
        lock (_stateLock)
        {
            if (!IsCurrentOwner(layoutId))
            {
                return [];
            }

            if (_batch is not null)
            {
                return _batch.Groups.Values.Where(group => group.LayoutId == layoutId).ToArray();
            }

            if (!layoutId.HasValue)
            {
                return GetStandaloneGroups();
            }

            return _layoutManager.TryGetLayout(layoutId.Value, out ObjectLayoutSnapshot layout) ? layout.Groups : [];
        }
    }

    public IReadOnlyList<SceneGroupSnapshot> GetStandaloneGroups()
    {
        lock (_stateLock)
            return _batch is null ? _standaloneGroups.Values.ToArray()
                : _batch.Groups.Values.Where(static group => !group.LayoutId.HasValue).ToArray();
    }

    public IReadOnlyList<ObjectLayoutSnapshot> GetStoredLayouts()
    {
        lock (_stateLock)
        {
            IReadOnlyList<ObjectLayoutSnapshot> layouts = _layoutManager.GetLayouts();
            return _batch?.BuildLayoutSnapshots(layouts) ?? layouts;
        }
    }

    public bool TryApplyGroupChanges(IReadOnlyList<SceneItemSnapshotChange> changes)
    {
        if (_batch is null)
        {
            throw new InvalidOperationException("group changes require an object persistence batch");
        }

        return _batch.ApplyGroups(changes);
    }

    public SceneLayoutChange? FindConflict(SceneLayoutEdits edits)
    {
        lock (_stateLock)
            return ResolveChanges(edits, null);
    }

    private SceneLayoutChange? ResolveChanges(SceneLayoutEdits edits, Dictionary<Guid, ObjectSceneContent>? updates)
    {
        for (int i = 0; i < edits.Changes.Count; ++i)
        {
            var change = edits.Changes[i];
            Guid id = change.LayoutId.GetValueOrDefault();

            if (change.LayoutId == Guid.Empty)
                return change;

            var current = updates?.GetValueOrDefault(id) ?? GetStoredContent(change.LayoutId);

            if (current is null || change.Resolve(current, edits.Forward, validateOnly: updates is null) is not { } next)
                return change;

            if (updates is not null)
                updates[id] = next;
        }

        return null;
    }

    public PersistentMutationStatus SaveChanges(SceneLayoutEdits edits)
    {
        lock (_stateLock)
        {
            using var batch = BeginBatch();
            PersistentMutationStatus status = batch.Commit(edits);

            if (status != PersistentMutationStatus.Success)
                return status;

            if (batch.StandaloneChanged || batch.ChangedLayouts.Any(layout => _layoutManager.IsLayoutEnabled(layout.Id)))
                _revisionTracker.Increment(persistentChanged: true);

            return status;
        }
    }

    private sealed class PersistenceBatch : IObjectPersistenceBatch
    {
        private readonly ObjectPersistenceState _owner;
        private readonly HashSet<Guid> _layoutIds = [];
        private bool _standaloneChanged;
        private bool _committed;
        private bool _commitStarted;
        private bool _disposed;
        private ObjectSnapshot[] _previousStandaloneObjects = [];
        private SceneGroupSnapshot[] _previousStandaloneGroups = [];
        private readonly List<ObjectLayoutSnapshot> _previousLayouts = [];
        private ObjectSceneContent? _previousStandalone;
        private IReadOnlyList<ObjectLayoutSnapshot>? _layouts;

        public PersistenceBatch(ObjectPersistenceState owner)
            => _owner = owner;

        public IEnumerable<Guid> ItemIds => Objects.Keys.Concat(Groups.Keys);
        public IReadOnlyList<ObjectLayoutSnapshot> ChangedLayouts => _previousLayouts;
        public bool StandaloneChanged => _standaloneChanged || _previousStandalone is not null;

        private IReadOnlyList<ObjectLayoutSnapshot> Layouts => _layouts ??= _owner._layoutManager.GetLayouts();

        public Dictionary<Guid, ObjectSnapshot> Objects
        {
            get => field ??= _owner._standaloneSnapshots.Values
                .Concat(Layouts.SelectMany(static layout => layout.Objects)).ToDictionary(static snapshot => snapshot.Id);
        }

        public Dictionary<Guid, SceneGroupSnapshot> Groups
        {
            get => field ??= _owner._standaloneGroups.Values
                .Concat(Layouts.SelectMany(static layout => layout.Groups)).ToDictionary(static group => group.Id);
        }

        public IReadOnlyList<ObjectLayoutSnapshot> BuildLayoutSnapshots(IReadOnlyList<ObjectLayoutSnapshot> layouts)
        {
            if (_layoutIds.Count == 0)
            {
                return layouts;
            }

            var objects = GroupByOwner(Objects.Values);
            var groups = GroupByOwner(Groups.Values);
            return layouts.Select(layout => _layoutIds.Contains(layout.Id)
                ? layout with { Objects = objects[layout.Id].ToImmutableArray(), Groups = groups[layout.Id].ToImmutableArray() }
                : layout).ToArray();
        }

        public PersistentMutationStatus Upsert(IReadOnlyList<ObjectSnapshot> snapshots)
        {
            HashSet<Guid> ids = [];
            foreach (ObjectSnapshot snapshot in snapshots)
            {
                if (snapshot.Id == Guid.Empty || !ids.Add(snapshot.Id) || !_owner.HasStoredOwner(snapshot.LayoutId))
                {
                    return PersistentMutationStatus.InvalidRequest;
                }
            }

            foreach (ObjectSnapshot snapshot in snapshots)
            {
                if (Objects.TryGetValue(snapshot.Id, out ObjectSnapshot? previous))
                {
                    Touch(previous.LayoutId);
                }
                Objects[snapshot.Id] = snapshot;
                Touch(snapshot.LayoutId);
            }
            return PersistentMutationStatus.Success;
        }

        public bool Remove(Guid id)
        {
            if (!Objects.Remove(id, out ObjectSnapshot? snapshot))
            {
                return false;
            }
            Touch(snapshot.LayoutId);
            return true;
        }

        public bool ApplyGroups(IReadOnlyList<SceneItemSnapshotChange> changes)
        {
            HashSet<Guid> ids = [];
            foreach (SceneItemSnapshotChange change in changes)
            {
                if (!change.TryGetSnapshots(out SceneGroupSnapshot? before, out SceneGroupSnapshot? after))
                {
                    return false;
                }
                Guid id = (after ?? before)!.Id;
                if (id == Guid.Empty || !ids.Add(id)
                    || (before is null ? Groups.ContainsKey(id) : Groups.GetValueOrDefault(id) != before))
                {
                    return false;
                }
                if (after is not null && !_owner.HasStoredOwner(after.LayoutId))
                {
                    return false;
                }
            }

            foreach (SceneItemSnapshotChange change in changes)
            {
                if (change.Before is SceneGroupSnapshot before)
                    Touch(before.LayoutId);
                if (change.After is SceneGroupSnapshot after)
                {
                    Groups[after.Id] = after;
                    Touch(after.LayoutId);
                }
                else
                {
                    Groups.Remove(change.Before!.Id);
                }
            }
            return true;
        }

        public PersistentMutationStatus Commit(SceneLayoutEdits? edits = null)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_committed)
                throw new InvalidOperationException("object persistence batch was already committed");

            Dictionary<Guid, ObjectSceneContent>? content = edits.HasValue ? new(edits.Value.Changes.Count) : null;

            if (edits is { } pending && _owner.ResolveChanges(pending, content) is not null)
                return PersistentMutationStatus.Conflict;

            bool itemsChanged = _layoutIds.Count > 0 || _standaloneChanged;
            var objects = itemsChanged ? GroupByOwner(Objects.Values) : null;
            var groups = itemsChanged ? GroupByOwner(Groups.Values) : null;
            var owners = content is null ? _layoutIds : _layoutIds.Union(content.Keys.Where(static id => id != Guid.Empty));
            List<ObjectLayoutContentUpdate> updates = new(_layoutIds.Count);
            foreach (Guid id in owners)
            {
                if (!_owner._layoutManager.TryGetLayout(id, out var layout))
                    return PersistentMutationStatus.NotFound;

                var update = content?.GetValueOrDefault(id) ?? layout;
                var ownerObjects = layout.Objects;
                var ownerGroups = layout.Groups;

                if (_layoutIds.Contains(id))
                {
                    ownerObjects = objects![id].ToArray();
                    ownerGroups = groups![id].ToArray();

                    if (!SceneGroupUtility.TryValidateOwner(id, ownerObjects, ownerGroups, out _))
                        return PersistentMutationStatus.InvalidRequest;
                }
                else if (ReferenceEquals(layout, update))
                    continue;

                _previousLayouts.Add(layout);
                updates.Add(new(id, ownerObjects, update.Folders) { Groups = ownerGroups, Environments = update.Environments });
            }

            var standaloneObjects = _standaloneChanged ? objects![null].ToArray() : [];
            var standaloneGroups = _standaloneChanged ? groups![null].ToArray() : [];
            if (_standaloneChanged)
            {
                if (!SceneGroupUtility.TryValidateOwner(null, standaloneObjects, standaloneGroups, out _))
                    return PersistentMutationStatus.InvalidRequest;

                _previousStandaloneObjects = _owner._standaloneSnapshots.Values.ToArray();
                _previousStandaloneGroups = _owner._standaloneGroups.Values.ToArray();
            }

            var standalone = content?.GetValueOrDefault(Guid.Empty);

            if (standalone is not null)
            {
                var previous = _owner._standalone;

                if (!ReferenceEquals(previous.Folders, standalone.Folders))
                    standalone = standalone with { Folders = ObjectFolderUtility.OrderFolderEntries(standalone.Folders) };

                if (previous.Environments != standalone.Environments)
                {
                    if (!SceneEnvironment.TryNormalizeEntries(standalone.Environments, out var entries))
                        return PersistentMutationStatus.InvalidRequest;

                    if (entries != standalone.Environments)
                        standalone = standalone with { Environments = entries };
                }

                _previousStandalone = previous;
            }

            _commitStarted = true;
            PersistentMutationStatus status = _owner._layoutManager.ReplaceLayoutContents(updates);
            if (status != PersistentMutationStatus.Success)
                return status;

            if (_standaloneChanged)
                _owner.ReplaceStandaloneContent(standaloneObjects, standaloneGroups);

            if (standalone is not null)
                _owner._standalone = standalone;

            _committed = true;
            return PersistentMutationStatus.Success;
        }

        public PersistentMutationStatus RestoreCommitted()
        {
            if (!_commitStarted)
                return PersistentMutationStatus.Success;
            try
            {
                return _owner._layoutManager.RestoreLayouts(_previousLayouts) == PersistentMutationStatus.Success
                    ? PersistentMutationStatus.Success : PersistentMutationStatus.RecoveryRequired;
            }
            finally
            {
                if (_standaloneChanged)
                    _owner.ReplaceStandaloneContent(_previousStandaloneObjects, _previousStandaloneGroups);

                if (_previousStandalone is not null)
                    _owner._standalone = _previousStandalone;

                _committed = false;
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _owner._batch = null;
        }

        private ILookup<Guid?, T> GroupByOwner<T>(IEnumerable<T> items) where T : ObjectSceneItemSnapshot
            => items.Where(item => item.LayoutId is Guid id ? _layoutIds.Contains(id) : _standaloneChanged)
                .ToLookup(static item => item.LayoutId);

        private void Touch(Guid? layoutId)
        {
            if (layoutId is Guid id)
                _layoutIds.Add(id);
            else
                _standaloneChanged = true;
        }
    }
}
