using Intoner.Logging;
using Intoner.Objects.Models;
using Intoner.Objects.Resources;
using Intoner.Objects.Runtime;
using Intoner.Objects.Utils;
using Intoner.Utils;
using Microsoft.Extensions.Logging;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Collections;

/// <summary> owns object collections, persistence, and runtime materialization </summary>
internal interface IObjectCollectionManager : IAsyncDisposable
{
    /// <summary> raised when collections or runtime state change </summary>
    event Action? CollectionsChanged;

    /// <summary> gets a snapshot of all object collections and their runtime state </summary>
    /// <returns>the current collection snapshots</returns>
    IReadOnlyList<ObjectCollectionSnapshot> GetCollections();

    /// <summary> tries to resolve one object collection snapshot </summary>
    /// <param name="collectionId">the collection id</param>
    /// <param name="snapshot">the collection snapshot when found</param>
    /// <returns>true when the collection exists</returns>
    bool TryGetCollection(string collectionId, out ObjectCollectionSnapshot snapshot);

    /// <summary> gets collection ids and names in display order </summary>
    IReadOnlyList<(string Id, string Name)> GetCollectionNames();

    /// <summary> gets the collection name, or null if the id is missing </summary>
    string? GetCollectionName(string collectionId);

    /// <summary> creates one new object collection </summary>
    /// <param name="name">the collection display name</param>
    /// <param name="snapshot">the created collection snapshot</param>
    /// <returns>true when the collection was created</returns>
    bool TryCreateCollection(string name, out ObjectCollectionSnapshot snapshot);

    /// <summary> replaces one object collection record and refreshes runtime materialization when already in use </summary>
    /// <param name="record">the complete collection record</param>
    /// <param name="snapshot">the updated collection snapshot</param>
    /// <returns>true when the collection exists and the replacement record is valid</returns>
    bool TryUpdateCollection(ObjectCollection record, out ObjectCollectionSnapshot snapshot);

    /// <summary> deletes one object collection and removes its resolved runtime data </summary>
    /// <param name="collectionId">the collection id</param>
    /// <returns>true when a collection was deleted</returns>
    /// <exception cref="IOException"> collection or layout storage could not be restored after a failed write </exception>
    bool TryDeleteCollection(string collectionId);

    /// <summary> ensures one object collection is materialized for current runtime usage </summary>
    /// <param name="collectionId">the collection id</param>
    /// <param name="forceResolve">when true, resolves again even if the current materialization is still current</param>
    /// <returns>the current materialization state after requesting the collection</returns>
    ObjectCollectionMaterializationState EnsureCollectionMaterialized(string collectionId, bool forceResolve = false);

    /// <summary> includes a pending object edit before runtime usage changes </summary>
    ObjectCollectionMaterializationState EnsureCollectionMaterialized(ObjectSnapshot snapshot, bool forceResolve = false);

    /// <summary> releases removed objects before resolving each affected collection once </summary>
    void ReleaseCollectionUsage(IReadOnlyList<ObjectSnapshot> removed);

    /// <summary> refreshes tracked runtime collection usage after one object mutation succeeds </summary>
    /// <param name="previousSnapshot">the previous active snapshot when one existed</param>
    /// <param name="nextSnapshot">the next active snapshot when one exists now</param>
    void RefreshCollectionUsage(ObjectSnapshot? previousSnapshot, ObjectSnapshot? nextSnapshot);
}

internal sealed class ObjectCollectionManager : IObjectCollectionManager
{
    private sealed class CollectionState
    {
        public required ObjectCollection Record { get; set; }
        public ObjectCollectionResolveState ResolveState { get; set; } = ObjectCollectionResolveState.Inactive;
        public string StatusText { get; set; } = IdleStatusText;
        public IReadOnlyList<string> Warnings { get; set; } = [];
        public bool KeepingLastGoodSnapshot { get; set; }
        public int RedirectCount { get; set; }
        public long MaterializationGeneration { get; set; } = 1;
        public CollectionUsage Usage { get; } = new();
        public long InvalidationVersion { get; set; } = 1;
        public CollectionMaterializationStamp CurrentMaterialization { get; set; } = CollectionMaterializationStamp.Empty;
        public CollectionMaterializationStamp PendingMaterialization { get; set; } = CollectionMaterializationStamp.Empty;
        public bool ForceNextRuntimeRefresh { get; set; }
        public CancellationTokenSource? ResolveCancellation { get; set; }
        public bool IsResolving => ResolveState == ObjectCollectionResolveState.Resolving && ResolveCancellation is { IsCancellationRequested: false };
    }

    private readonly record struct UsageKey(ObjectResourceRoots Roots, ObjectKind Kind, uint Wallpaper)
    {
        public static UsageKey From(ObjectSnapshot snapshot)
            => new(ObjectResourceRoots.FromModel(snapshot.Model), snapshot.Kind, (snapshot.Model as FurnitureModel)?.MaterialItem?.ItemId ?? 0);
    }

    private readonly record struct CollectionMaterializationStamp(
        HashSet<UsageKey> Signature,
        long MaterializationGeneration,
        long InvalidationVersion)
    {
        public static CollectionMaterializationStamp Empty { get; } = new([], 0, 0);

        public bool MatchesUsage(CollectionMaterializationStamp other)
            => MaterializationGeneration == other.MaterializationGeneration
                && (Signature == other.Signature || Signature.SetEquals(other.Signature));

        public bool Matches(CollectionMaterializationStamp other)
            => InvalidationVersion == other.InvalidationVersion && MatchesUsage(other);
    }

    private const string IdleStatusText = "collection is idle until assigned to an object";

    private readonly ObjectCollectionStore _store;
    private readonly IObjectCollectionResolver _resolver;
    private readonly IObjectResolvedCollectionStore _resolvedCollectionStore;
    private readonly IObjectModDataSource _modDataSource;
    private readonly IObjectLayoutManager _layoutManager;
    private readonly IObjectPersistenceState _persistenceState;
    private readonly IObjectRevisionTracker _revisionTracker;
    private readonly ILogger<ObjectCollectionManager> _logger;
    private readonly Lock _stateLock;
    private readonly Dictionary<string, CollectionState> _collections = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<CancellationTokenSource, Task> _resolveTasks = [];
    private readonly DisposalState _disposeState = new();

    private sealed class CollectionUsage
    {
        private sealed class Resource(UsageKey key)
        {
            public UsageKey Key { get; } = key;
            public int Owners;
        }

        private readonly Dictionary<Guid, (ObjectSnapshot Item, Resource Resource)> _owners = [];
        private readonly Dictionary<UsageKey, Resource> _resources = [];
        private HashSet<UsageKey>? _signature;

        public int Count => _owners.Count;
        public HashSet<UsageKey> Signature => _signature ??= [.. _resources.Keys];

        public HashSet<UsageKey> Including(ObjectSnapshot? edit)
        {
            if (edit is null)
                return Signature;

            _owners.TryGetValue(edit.Id, out var owner);
            if (ReferenceEquals(owner.Item, edit))
                return Signature;

            var key = UsageKey.From(edit);
            if (owner.Resource?.Key == key)
                return Signature;

            if (owner.Resource is not { Owners: 1 } && _resources.ContainsKey(key))
                return Signature;

            HashSet<UsageKey> result = new(Signature);
            if (owner.Resource is { Owners: 1 })
                result.Remove(owner.Resource.Key);

            result.Add(key);
            return result;
        }

        public ObjectSnapshot[] Capture(ObjectSnapshot? edit)
        {
            var owners = _owners.Values.AsEnumerable();
            if (edit != null)
            {
                var key = UsageKey.From(edit);
                owners = owners.Where(owner => owner.Item.Id != edit.Id && owner.Resource.Key != key);
            }

            if (_resources.Count < _owners.Count)
                owners = owners.DistinctBy(static owner => owner.Resource).Take(_resources.Count);

            var items = owners.Select(static owner => owner.Item);
            if (edit != null)
                items = items.Append(edit);

            return items.OrderBy(static item => item.Id).ToArray();
        }

        public bool Set(ObjectSnapshot item)
        {
            bool tracked = _owners.TryGetValue(item.Id, out var owner);

            if (ReferenceEquals(owner.Item, item))
                return false;

            var key = UsageKey.From(item);

            if (tracked && owner.Resource.Key == key)
            {
                _owners[item.Id] = (item, owner.Resource);
                return false;
            }

            bool changed = tracked && Release(owner.Resource);
            ref var resource = ref CollectionsMarshal.GetValueRefOrAddDefault(_resources, key, out _);
            resource ??= new(key);
            _owners[item.Id] = (item, resource);

            if (++resource.Owners > 1)
                return changed;

            _signature = null;
            return true;
        }

        public bool Remove(Guid id)
            => _owners.Remove(id, out var owner) && Release(owner.Resource);

        private bool Release(Resource resource)
        {
            if (--resource.Owners > 0)
                return false;

            _resources.Remove(resource.Key);
            _signature = null;
            return true;
        }
    }

    private sealed record ResolveRequest(string CollectionId, ObjectSnapshot[] Snapshots, HashSet<UsageKey> Tracked,
        CollectionMaterializationStamp Stamp, CancellationTokenSource Cancellation)
    {
        public bool IsCurrent(CollectionState state)
            => ReferenceEquals(state.ResolveCancellation, Cancellation)
                && state.MaterializationGeneration == Stamp.MaterializationGeneration
                && state.InvalidationVersion == Stamp.InvalidationVersion
                && (state.Usage.Signature == Tracked || state.Usage.Signature.SetEquals(Stamp.Signature));
    }

    public ObjectCollectionManager(
        ILogger<ObjectCollectionManager> logger,
        ObjectStateLock stateLock,
        ObjectCollectionStore store,
        IObjectCollectionResolver resolver,
        IObjectResolvedCollectionStore resolvedCollectionStore,
        IObjectModDataSource modDataSource,
        IObjectLayoutManager layoutManager,
        IObjectPersistenceState persistenceState,
        IObjectRevisionTracker revisionTracker)
    {
        _logger = logger;
        _stateLock = stateLock.Value;
        _store = store;
        _resolver = resolver;
        _resolvedCollectionStore = resolvedCollectionStore;
        _modDataSource = modDataSource;
        _layoutManager = layoutManager;
        _persistenceState = persistenceState;
        _revisionTracker = revisionTracker;

        foreach (var record in store.Load())
            _collections.Add(record.CollectionId, new CollectionState { Record = record });

        _modDataSource.StateChanged += HandleModDataChange;
    }

    public event Action? CollectionsChanged;

    public IReadOnlyList<ObjectCollectionSnapshot> GetCollections()
        => ReadCollections(CreateSnapshot);

    public IReadOnlyList<(string Id, string Name)> GetCollectionNames()
        => ReadCollections(static state => (state.Record.CollectionId, state.Record.Name));

    private IReadOnlyList<T> ReadCollections<T>(Func<CollectionState, T> read)
    {
        if (IsDisposing)
        {
            return [];
        }

        lock (_stateLock)
        {
            return _collections.Values
                .OrderBy(static state => state.Record, ObjectCollection.NameOrder)
                .Select(read)
                .ToList();
        }
    }

    public bool TryGetCollection(string collectionId, out ObjectCollectionSnapshot snapshot)
    {
        snapshot = ReadCollection(collectionId, CreateSnapshot)!;
        return snapshot is not null;
    }

    public string? GetCollectionName(string collectionId)
        => ReadCollection(collectionId, static state => state.Record.Name);

    private T? ReadCollection<T>(string collectionId, Func<CollectionState, T> read) where T : class
    {
        if (IsDisposing)
            return null;

        lock (_stateLock)
        {
            return _collections.TryGetValue(ObjectCollectionKeyUtility.NormalizeCollectionId(collectionId), out CollectionState? state)
                ? read(state) : null;
        }
    }

    public bool TryCreateCollection(string name, out ObjectCollectionSnapshot snapshot)
    {
        if (IsDisposing)
        {
            snapshot = default!;
            return false;
        }

        string normalizedName = TextUtility.TrimOrEmpty(name);
        if (normalizedName.Length == 0)
        {
            snapshot = default!;
            return false;
        }

        string collectionId = $"object-collection-{Guid.NewGuid():N}";
        lock (_stateLock)
        {
            ObjectCollection record = new()
            {
                CollectionId = collectionId,
                Name = normalizedName,
            };
            CollectionState state = new() { Record = record };
            if (IsDisposing || !_store.TrySave(_collections.Values.Select(static current => current.Record).Append(record)))
            {
                snapshot = default!;
                return false;
            }

            _collections.Add(collectionId, state);
            snapshot = CreateSnapshot(state);
        }

        RaiseCollectionsChanged();
        return true;
    }

    public bool TryUpdateCollection(ObjectCollection record, out ObjectCollectionSnapshot snapshot)
    {
        if (IsDisposing || !ObjectCollection.TryNormalize(record, out var normalizedRecord))
        {
            snapshot = default!;
            return false;
        }

        string collectionId = normalizedRecord.CollectionId;
        bool shouldMaterialize;
        lock (_stateLock)
        {
            if (IsDisposing || !_collections.TryGetValue(collectionId, out CollectionState? state))
            {
                snapshot = default!;
                return false;
            }

            bool materializationChanged = !state.Record.HasSameEntries(normalizedRecord);
            if (!materializationChanged
                && string.Equals(state.Record.Name, normalizedRecord.Name, StringComparison.Ordinal))
            {
                snapshot = CreateSnapshot(state);
                return true;
            }

            if (!_store.TrySave(_collections.Values.Select(current => ReferenceEquals(current, state)
                    ? normalizedRecord
                    : current.Record)))
            {
                snapshot = default!;
                return false;
            }

            ObjectCollection previousRecord = state.Record;
            long previousMaterializationGeneration = state.MaterializationGeneration;
            state.Record = normalizedRecord;
            if (materializationChanged)
            {
                checked
                {
                    state.MaterializationGeneration++;
                }
            }

            PersistentMutationStatus revisionStatus = AdvanceDependentRevisions(
                new HashSet<string>(StringComparer.OrdinalIgnoreCase) { collectionId });
            if (revisionStatus != PersistentMutationStatus.Success)
            {
                state.Record = previousRecord;
                state.MaterializationGeneration = previousMaterializationGeneration;
                bool restored = _store.TrySave(_collections.Values.Select(static current => current.Record));
                if (!restored)
                {
                    state.Record = normalizedRecord;
                    state.MaterializationGeneration = materializationChanged
                        ? checked(previousMaterializationGeneration + 1)
                        : previousMaterializationGeneration;
                }

                if (!restored || revisionStatus == PersistentMutationStatus.RecoveryRequired)
                {
                    _logger.LogCritical(
                        "object collection {CollectionId} dependency revision update failed and storage recovery is required",
                        collectionId);
                }

                snapshot = default!;
                return false;
            }

            bool hasTrackedUsage = state.Usage.Count > 0;
            shouldMaterialize = materializationChanged && hasTrackedUsage;
            if (!hasTrackedUsage)
            {
                ResetRuntimeStateLocked(state);

                if (materializationChanged)
                {
                    _resolvedCollectionStore.RemoveCollection(collectionId);
                }
            }

            snapshot = CreateSnapshot(state);
        }

        RaiseCollectionsChanged();
        if (shouldMaterialize)
        {
            EnsureCollectionMaterialized(collectionId);
        }

        return true;
    }

    public bool TryDeleteCollection(string collectionId)
    {
        if (IsDisposing)
        {
            return false;
        }

        CollectionState? removedState;
        lock (_stateLock)
        {
            string normalizedCollectionId = ObjectCollectionKeyUtility.NormalizeCollectionId(collectionId);
            if (IsDisposing || !_collections.TryGetValue(normalizedCollectionId, out removedState)
                || !_store.TrySave(_collections
                    .Where(pair => !string.Equals(pair.Key, normalizedCollectionId, StringComparison.OrdinalIgnoreCase))
                    .Select(static pair => pair.Value.Record)))
            {
                return false;
            }

            _ = _collections.Remove(normalizedCollectionId);
            PersistentMutationStatus revisionStatus = AdvanceDependentRevisions(
                new HashSet<string>(StringComparer.OrdinalIgnoreCase) { normalizedCollectionId });
            if (revisionStatus != PersistentMutationStatus.Success)
            {
                _collections.Add(normalizedCollectionId, removedState);
                bool restored = _store.TrySave(_collections.Values.Select(static current => current.Record));
                if (!restored)
                {
                    _ = _collections.Remove(normalizedCollectionId);
                }

                if (!restored || revisionStatus == PersistentMutationStatus.RecoveryRequired)
                {
                    throw new IOException($"collection {normalizedCollectionId} deletion failed and storage could not be restored");
                }

                return false;
            }

            CancelResolveLocked(removedState.ResolveCancellation);
            _resolvedCollectionStore.RemoveCollection(removedState.Record.CollectionId);
        }

        RaiseCollectionsChanged();
        return true;
    }

    public ObjectCollectionMaterializationState EnsureCollectionMaterialized(string collectionId, bool forceResolve = false)
        => EnsureCollectionMaterialized(collectionId, null, forceResolve);

    public ObjectCollectionMaterializationState EnsureCollectionMaterialized(ObjectSnapshot snapshot, bool forceResolve = false)
        => EnsureCollectionMaterialized(snapshot.CollectionId, snapshot, forceResolve);

    private ObjectCollectionMaterializationState EnsureCollectionMaterialized(string collectionId, ObjectSnapshot? edit, bool forceResolve)
    {
        string normalizedCollectionId = ObjectCollectionKeyUtility.NormalizeCollectionId(collectionId);

        if (IsDisposing || normalizedCollectionId.Length == 0)
        {
            return ObjectCollectionMaterializationState.Current;
        }

        bool stateChanged;
        ObjectCollectionMaterializationState materializationState;
        lock (_stateLock)
        {
            if (IsDisposing || !_collections.TryGetValue(normalizedCollectionId, out CollectionState? state))
            {
                return ObjectCollectionMaterializationState.Current;
            }

            var signature = state.Usage.Including(edit);

            if (signature.Count == 0)
            {
                stateChanged = ClearMaterializationLocked(state);
                stateChanged |= _resolvedCollectionStore.RemoveCollection(normalizedCollectionId);
                materializationState = ObjectCollectionMaterializationState.Current;
            }
            else
            {
                CollectionMaterializationStamp stamp = new(signature, state.MaterializationGeneration, state.InvalidationVersion);
                bool pending = state.IsResolving;
                var existing = pending ? state.PendingMaterialization : state.CurrentMaterialization;
                stateChanged = forceResolve || !existing.Matches(stamp);
                materializationState = pending || stateChanged
                    ? ObjectCollectionMaterializationState.Pending
                    : ObjectCollectionMaterializationState.Current;

                if (stateChanged)
                {
                    state.ForceNextRuntimeRefresh |= forceResolve;
                    StartResolveLocked(state, state.Usage.Capture(edit), stamp);
                }
            }
        }

        if (stateChanged)
        {
            RaiseCollectionsChanged();
        }

        return materializationState;
    }

    private void StartResolveLocked(CollectionState state, ObjectSnapshot[] snapshots, CollectionMaterializationStamp stamp)
    {
        state.StatusText = "waiting to resolve object collection";
        state.ResolveState = ObjectCollectionResolveState.Resolving;
        state.Warnings = [];
        state.KeepingLastGoodSnapshot = false;
        CancelResolveLocked(state.ResolveCancellation);

        string id = state.Record.CollectionId;
        CancellationTokenSource cancellation = new();
        state.ResolveCancellation = cancellation;
        state.PendingMaterialization = stamp;
        var request = new ResolveRequest(id, snapshots, state.Usage.Signature, stamp, cancellation);
        _resolveTasks.Add(cancellation, Task.Run(() => ResolveCollectionAsync(request)));
    }

    public void RefreshCollectionUsage(ObjectSnapshot? previousSnapshot, ObjectSnapshot? nextSnapshot)
    {
        if (previousSnapshot?.CollectionId.Length is not > 0 && nextSnapshot?.CollectionId.Length is not > 0)
            return;

        if (previousSnapshot != null && nextSnapshot != null && previousSnapshot.Id == nextSnapshot.Id
            && ObjectCollectionKeyUtility.Matches(previousSnapshot.CollectionId, nextSnapshot.CollectionId))
            previousSnapshot = null;

        string? removed;
        string? added;
        lock (_stateLock)
        {
            if (IsDisposing)
                return;

            removed = previousSnapshot == null ? null : UpdateTrackedUsageLocked(previousSnapshot, remove: true);
            added = nextSnapshot == null ? null : UpdateTrackedUsageLocked(nextSnapshot, remove: false);
        }

        if (removed != null && !string.Equals(removed, added, StringComparison.Ordinal))
            EnsureCollectionMaterialized(removed);
        if (added != null)
            EnsureCollectionMaterialized(added);
    }

    public void ReleaseCollectionUsage(IReadOnlyList<ObjectSnapshot> removed)
    {
        HashSet<string>? affected = null;
        lock (_stateLock)
        {
            if (IsDisposing)
                return;

            for (int i = 0; i < removed.Count; ++i)
                if (UpdateTrackedUsageLocked(removed[i], remove: true) is { } id)
                    (affected ??= new(StringComparer.OrdinalIgnoreCase)).Add(id);
        }

        if (affected != null)
            foreach (string id in affected)
                EnsureCollectionMaterialized(id);
    }

    public async ValueTask DisposeAsync()
    {
        if (!_disposeState.TryBeginDispose())
        {
            return;
        }

        _modDataSource.StateChanged -= HandleModDataChange;

        try
        {
            await StopResolveTasksAsync().ConfigureAwait(false);
        }
        finally
        {
            lock (_stateLock)
            {
                foreach (string collectionId in _collections.Keys)
                {
                    _resolvedCollectionStore.RemoveCollection(collectionId);
                }
            }
        }
    }

    private Task StopResolveTasksAsync()
    {
        lock (_stateLock)
        {
            Task completion = Task.WhenAll(_resolveTasks.Values);
            // shutdown prevents new tasks, and completions can remove keys during enumeration
            foreach (CancellationTokenSource cancellation in _resolveTasks.Keys)
                CancelResolveLocked(cancellation);

            return completion;
        }
    }

    private void CancelResolveLocked(CancellationTokenSource? cancellation)
    {
        try
        {
            cancellation?.Cancel();
        }
        catch (AggregateException ex)
        {
            _logger.LogWarning(ex, "object collection resolve cancellation failed");
        }
    }

    private bool IsDisposing
        => _disposeState.IsDisposing;

    private static void ResetRuntimeStateLocked(CollectionState state)
    {
        state.ResolveState = ObjectCollectionResolveState.Inactive;
        state.StatusText = IdleStatusText;
        state.Warnings = [];
        state.KeepingLastGoodSnapshot = false;
        state.RedirectCount = 0;
        state.CurrentMaterialization = CollectionMaterializationStamp.Empty;
        state.PendingMaterialization = CollectionMaterializationStamp.Empty;
        state.ForceNextRuntimeRefresh = false;
    }

    private bool ClearMaterializationLocked(CollectionState state)
    {
        bool changed = state.PendingMaterialization != CollectionMaterializationStamp.Empty
            || state.CurrentMaterialization != CollectionMaterializationStamp.Empty;
        CancelResolveLocked(state.ResolveCancellation);
        state.ResolveCancellation = null;
        ResetRuntimeStateLocked(state);
        return changed;
    }

    private string? UpdateTrackedUsageLocked(ObjectSnapshot snapshot, bool remove)
    {
        var id = snapshot.CollectionId.AsSpan().Trim();

        if (id.IsEmpty || !_collections.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(id, out var state))
            return null;

        bool changed = remove ? state.Usage.Remove(snapshot.Id) : state.Usage.Set(snapshot);
        return changed ? state.Record.CollectionId : null;
    }

    private void HandleModDataChange(ObjectModDataChange invalidation)
    {
        if (IsDisposing)
        {
            return;
        }

        List<string> affectedCollectionIds = [];
        List<string> trackedCollectionIds = [];
        lock (_stateLock)
        {
            if (IsDisposing)
                return;

            bool forceRuntimeRefresh = invalidation.Kind == ObjectModDataChangeKind.ModContentChanged;
            foreach ((string collectionId, CollectionState state) in _collections)
            {
                if (!InvalidationTouchesCollection(invalidation, state.Record))
                {
                    continue;
                }

                affectedCollectionIds.Add(collectionId);
                if (state.Usage.Count == 0)
                {
                    continue;
                }

                checked
                {
                    state.InvalidationVersion++;
                }

                if (forceRuntimeRefresh)
                {
                    state.ForceNextRuntimeRefresh = true;
                }

                trackedCollectionIds.Add(collectionId);
            }

            if (affectedCollectionIds.Count > 0)
            {
                PersistentMutationStatus revisionStatus = AdvanceDependentRevisions(
                    affectedCollectionIds.ToHashSet(StringComparer.OrdinalIgnoreCase));
                if (revisionStatus != PersistentMutationStatus.Success)
                {
                    _logger.LogError(
                        "could not advance layout revisions after {ChangeKind} object mod data change: {Status}",
                        invalidation.Kind,
                        revisionStatus);
                }
            }
        }

        foreach (string collectionId in trackedCollectionIds)
        {
            EnsureCollectionMaterialized(collectionId);
        }
    }

    private async Task ResolveCollectionAsync(ResolveRequest request)
    {
        string collectionId = request.CollectionId;
        var resolveCancellation = request.Cancellation;
        try
        {
            ObjectCollection record;
            lock (_stateLock)
            {
                if (IsDisposing
                    || !_collections.TryGetValue(collectionId, out CollectionState? state)
                    || !ReferenceEquals(state.ResolveCancellation, resolveCancellation))
                {
                    return;
                }

                record = state.Record.DeepCopy();
            }

            ObjectCollectionResolveResult result = await _resolver.ResolveAsync(
                record, request.Snapshots, resolveCancellation.Token).ConfigureAwait(false);
            if (TryApplyResolveResult(request, result))
            {
                DiagnosticLog.Write(() => _logger.LogInformation(
                    "object collection {CollectionId} resolve result {ResolveState} with {RedirectCount} redirects for {UsageCount} distinct resource requests: {StatusText}",
                    collectionId, result.ResolveState, result.Redirects.Count, request.Snapshots.Length, result.StatusText));
                RaiseCollectionsChanged();
            }
        }
        catch (OperationCanceledException) when (resolveCancellation.IsCancellationRequested)
        {
            // ignore replaced resolve requests
        }
        catch (Exception ex)
        {
            ObjectCollectionResolveResult failure = ObjectCollectionResolveResult.Failed(
                $"object collection resolve failed: {ex.Message}");

            if (TryApplyResolveResult(request, failure))
            {
                DiagnosticLog.Write(() => _logger.LogWarning(ex, "object collection {CollectionId} resolve task failed", collectionId));
                RaiseCollectionsChanged();
            }
        }
        finally
        {
            DisposeResolveCancellation(collectionId, resolveCancellation);
        }
    }

    private bool TryApplyResolveResult(ResolveRequest request, ObjectCollectionResolveResult resolveResult)
    {
        lock (_stateLock)
        {
            if (IsDisposing || request.Cancellation.IsCancellationRequested
                || !_collections.TryGetValue(request.CollectionId, out var state) || !request.IsCurrent(state))
                return false;

            var materializationStamp = request.Stamp;
            ObjectCollectionResolveData? retainedSnapshot = null;
            bool keepLastGoodSnapshot = resolveResult.KeepLastGoodSnapshot
                && state.CurrentMaterialization.MatchesUsage(materializationStamp)
                && _resolvedCollectionStore.TryGetCollection(state.Record.CollectionId, out retainedSnapshot);

            state.CurrentMaterialization = materializationStamp;
            state.PendingMaterialization = CollectionMaterializationStamp.Empty;
            bool forceRuntimeRefresh = state.ForceNextRuntimeRefresh;
            state.ForceNextRuntimeRefresh = false;
            state.ResolveState = resolveResult.ResolveState;
            state.StatusText = resolveResult.StatusText;
            state.Warnings = resolveResult.Warnings;
            state.KeepingLastGoodSnapshot = keepLastGoodSnapshot;
            state.RedirectCount = keepLastGoodSnapshot ? retainedSnapshot!.Redirects.Count : resolveResult.Redirects.Count;
            IReadOnlyList<ObjectPathRedirection> runtimeRedirects = resolveResult.ResolveState == ObjectCollectionResolveState.Ready
                ? resolveResult.Redirects
                : [];
            IReadOnlyList<CollectionResourceView> runtimeResourceViews = resolveResult.ResourceViews;

            if (keepLastGoodSnapshot && forceRuntimeRefresh)
            {
                runtimeRedirects = ObjectPathRedirectionUtility.CreateStableList(retainedSnapshot!.Redirects.Select(static pair =>
                    new ObjectPathRedirection(pair.Key, pair.Value)));
                List<CollectionResourceView> retainedViews = new(retainedSnapshot.ResourceRevisions.Count);

                foreach (CollectionResourceRevision view in retainedSnapshot.ResourceRevisions.Values)
                {
                    retainedViews.Add(new CollectionResourceView(view.RootPath,
                        ObjectPathRedirectionUtility.CreateStableList(view.Redirects.Select(static pair =>
                            new ObjectPathRedirection(pair.Key, pair.Value)))));
                }

                runtimeResourceViews = retainedViews;
            }

            if (!keepLastGoodSnapshot || forceRuntimeRefresh)
            {
                _resolvedCollectionStore.RegisterCollection(
                    state.Record.CollectionId,
                    runtimeRedirects,
                    forceRefresh: forceRuntimeRefresh,
                    resourceViews: runtimeResourceViews);
            }

            return true;
        }
    }

    private void DisposeResolveCancellation(string collectionId, CancellationTokenSource resolveCancellation)
    {
        lock (_stateLock)
        {
            if (_collections.TryGetValue(collectionId, out CollectionState? state)
             && ReferenceEquals(state.ResolveCancellation, resolveCancellation))
            {
                state.ResolveCancellation = null;
            }

            _resolveTasks.Remove(resolveCancellation);
            resolveCancellation.Dispose();
        }
    }

    private PersistentMutationStatus AdvanceDependentRevisions(IReadOnlySet<string> collectionIds)
    {
        bool standaloneAffected = _persistenceState.GetStandaloneSnapshots().Any(snapshot => collectionIds.Contains(
            ObjectCollectionKeyUtility.NormalizeCollectionId(snapshot.CollectionId)));
        PersistentMutationStatus status = _layoutManager.AdvanceCollectionDependencyRevisions(
            collectionIds,
            out bool enabledLayoutAffected);
        if (status == PersistentMutationStatus.Success && (standaloneAffected || enabledLayoutAffected))
        {
            _revisionTracker.Increment(persistentChanged: true);
        }

        return status;
    }

    private static ObjectCollectionSnapshot CreateSnapshot(CollectionState state)
        => new()
        {
            Record = state.Record.DeepCopy(),
            ResolveState = state.ResolveState,
            StatusText = state.StatusText,
            Warnings = state.Warnings.ToList(),
            KeepingLastGoodSnapshot = state.KeepingLastGoodSnapshot,
            RedirectCount = state.RedirectCount,
        };

    private void RaiseCollectionsChanged()
    {
        if (IsDisposing)
        {
            return;
        }

        try
        {
            CollectionsChanged?.Invoke();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "object collection change handler failed");
        }
    }

    private static bool InvalidationTouchesCollection(ObjectModDataChange invalidation, ObjectCollection record)
    {
        foreach (ObjectCollectionModSettings entry in record.Entries)
        {
            if (!entry.Enabled)
            {
                continue;
            }

            string normalizedModDirectory = ObjectCollectionKeyUtility.NormalizeModDirectory(entry.ModDirectory);
            if (normalizedModDirectory.Length > 0
             && (invalidation.AffectsAllCollections
                 || invalidation.AffectedModDirectories.Contains(normalizedModDirectory)))
            {
                return true;
            }
        }

        return false;
    }
}
