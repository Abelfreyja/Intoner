using Dalamud.Plugin.Services;
using Intoner.Objects.Models;
using Intoner.Objects.Resources;
using Intoner.Scene;
using Intoner.Utils;
using System.Collections.Immutable;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Runtime;

/// <summary> active scene reload result </summary>
/// <param name="LoadedAll">true when every desired object and resource update was applied</param>
/// <param name="CanApply">true when the current location can receive scene objects</param>
/// <param name="NeedsRetry">true when the next framework update should retry the refresh</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct SceneReloadResult(bool LoadedAll, bool CanApply, bool NeedsRetry)
{
    public static SceneReloadResult InvalidLocation { get; } = new(false, false, false);

    public static SceneReloadResult LoadedLocation(bool loadedAll, bool needsRetry)
        => new(loadedAll, true, needsRetry);

    /// <summary> reconciliation finished with no refresh pending </summary>
    public bool IsApplied
        => CanApply && !NeedsRetry;
}

/// <summary>
/// Owns the active object scene, including reload flow, framework updates, and bounds publication.
/// </summary>
internal interface IObjectScene
{
    /// <summary>raised after a deferred scene refresh finishes reconciling desired state</summary>
    event Action SceneRefreshed;

    /// <summary>
    /// Gets the currently active object snapshots.
    /// </summary>
    /// <returns>The active object snapshots.</returns>
    IReadOnlyList<ObjectSnapshot> GetObjectSnapshots();

    /// <summary>
    /// Gets the current bounds snapshots for active scene objects.
    /// </summary>
    /// <returns>The active object bounds snapshots.</returns>
    IReadOnlyList<ObjectBoundsSnapshot> GetBoundsSnapshots();

    /// <summary>
    /// Gets the current location scope used for active scene loading and runtime state resolution.
    /// </summary>
    /// <returns>The current location scope.</returns>
    SceneLocationScope GetCurrentLocationScope();

    /// <summary>
    /// Gets the runtime state snapshots for the given composed scene snapshots.
    /// </summary>
    /// <param name="sceneSnapshots">The composed scene snapshots to resolve.</param>
    /// <returns>The runtime state snapshots for the scene.</returns>
    IReadOnlyList<ObjectRuntimeStateSnapshot> GetRuntimeStateSnapshots(IReadOnlyList<ObjectSnapshot> sceneSnapshots);

    /// <summary>
    /// Tries to resolve one active scene object snapshot.
    /// </summary>
    /// <param name="id">The object id.</param>
    /// <param name="snapshot">The resolved active snapshot when found.</param>
    /// <returns>true when the object is active in the scene.</returns>
    bool TryGetObjectSnapshot(Guid id, out ObjectSnapshot snapshot);

    /// <summary>
    /// Tries to resolve one runtime state snapshot from the given composed scene snapshots.
    /// </summary>
    /// <param name="id">The object id.</param>
    /// <param name="sceneSnapshots">The composed scene snapshots to search.</param>
    /// <param name="snapshot">The resolved runtime state snapshot when found.</param>
    /// <returns>true when the scene contains that object.</returns>
    bool TryGetRuntimeStateSnapshot(Guid id, IReadOnlyList<ObjectSnapshot> sceneSnapshots, out ObjectRuntimeStateSnapshot snapshot);

    /// <summary>
    /// Marks that the active scene should be refreshed on the next framework update.
    /// </summary>
    void MarkNeedsRefresh();

    /// <summary> schedules a resource refresh for objects using this collection </summary>
    void HandleCollectionChanged(string collectionId);

    /// <summary>
    /// Checks whether temporary scene mutations can be applied immediately.
    /// </summary>
    /// <returns>true when the scene is loaded and ready for immediate runtime mutation.</returns>
    bool ShouldApplyChangesNow();

    /// <summary>
    /// Reloads the active scene for the current location scope.
    /// </summary>
    /// <returns>the scene reload result.</returns>
    SceneReloadResult ReloadForCurrentLocation();

    /// <summary>
    /// Runs one framework update step for the active scene.
    /// </summary>
    void FrameworkUpdate();

    /// <summary>
    /// Handles the start of a zone transition for the active scene.
    /// </summary>
    void HandleZoneSwitchStart();

    /// <summary>
    /// Handles the end of a zone transition for the active scene.
    /// </summary>
    void HandleZoneSwitchEnd();

    /// <summary>
    /// Handles logout for the active scene.
    /// </summary>
    void HandleLogout();
}

internal sealed class ObjectScene : IObjectScene, IDisposable
{
    private static readonly ImmutableHashSet<string> NoCollections = ImmutableHashSet.Create<string>(StringComparer.OrdinalIgnoreCase);

    private readonly IFramework                     _framework;
    private readonly IObjectSceneSnapshotResolver   _snapshotResolver;
    private readonly IObjectSceneState              _sceneState;
    private readonly IObjectSceneMutationService    _sceneMutations;
    private readonly IObjectRuntimeFactory          _runtimeFactory;
    private readonly ISceneLocationService          _locationService;
    private readonly IObjectResolvedCollectionStore _collectionStore;
    private readonly ObjectFrameworkDiagnostics     _frameworkDiagnostics;
    private readonly List<ObjectBoundsSnapshot> _boundsBuffer = [];
    private HashSet<Guid>? _resourceRetries;
    private ImmutableHashSet<string> _changedCollections = NoCollections;
    private long? _blockedFurnitureSlotReleaseRevision;

    public event Action? SceneRefreshed;

    public ObjectScene(
        IFramework framework,
        IObjectSceneSnapshotResolver snapshotResolver,
        IObjectSceneState sceneState,
        IObjectSceneMutationService sceneMutations,
        IObjectRuntimeFactory runtimeFactory,
        ISceneLocationService locationService,
        IObjectResolvedCollectionStore collectionStore,
        ObjectFrameworkDiagnostics frameworkDiagnostics)
    {
        _framework = framework;
        _snapshotResolver = snapshotResolver;
        _sceneState = sceneState;
        _sceneMutations = sceneMutations;
        _runtimeFactory = runtimeFactory;
        _locationService = locationService;
        _collectionStore = collectionStore;
        _frameworkDiagnostics = frameworkDiagnostics;

        _locationService.LocationInvalidated += HandleLocationInvalidated;
    }

    public IReadOnlyList<ObjectSnapshot> GetObjectSnapshots()
        => _sceneState.GetObjectSnapshots();

    public IReadOnlyList<ObjectBoundsSnapshot> GetBoundsSnapshots()
        => _sceneState.GetBoundsSnapshots();

    public SceneLocationScope GetCurrentLocationScope()
        => _locationService.GetCurrentLocationScope();

    public IReadOnlyList<ObjectRuntimeStateSnapshot> GetRuntimeStateSnapshots(IReadOnlyList<ObjectSnapshot> sceneSnapshots)
    {
        var currentLocation = GetCurrentLocationScope();
        var activeObjectIds = _sceneState.GetActiveObjectIds();
        var runtimeFailureCodes = _sceneState.GetRuntimeFailureCodes();

        var runtimeSnapshots = new List<ObjectRuntimeStateSnapshot>(sceneSnapshots.Count);
        foreach (var snapshot in sceneSnapshots)
        {
            runtimeSnapshots.Add(CreateRuntimeStateSnapshot(
                snapshot,
                activeObjectIds.Contains(snapshot.Id),
                runtimeFailureCodes.GetValueOrDefault(snapshot.Id),
                currentLocation));
        }

        return runtimeSnapshots;
    }

    public bool TryGetObjectSnapshot(Guid id, out ObjectSnapshot snapshot)
        => _sceneState.TryGetObjectSnapshot(id, out snapshot);

    public bool TryGetRuntimeStateSnapshot(Guid id, IReadOnlyList<ObjectSnapshot> sceneSnapshots, out ObjectRuntimeStateSnapshot snapshot)
    {
        if (_sceneState.TryGetEntry(id, out _))
        {
            _sceneState.TryGetRuntimeFailureCode(id, out string? failureCode);
            snapshot = CreateActiveRuntimeStateSnapshot(id, failureCode);
            return true;
        }

        return TryCreateInactiveRuntimeStateSnapshot(
            id,
            sceneSnapshots,
            GetCurrentLocationScope(),
            out snapshot);
    }

    public void MarkNeedsRefresh()
        => _sceneState.MarkNeedsRefresh();

    public bool ShouldApplyChangesNow()
    {
        var refreshState = _sceneState.GetRefreshState();
        return !refreshState.IsZoning && GetCurrentLocationScope().IsValid;
    }

    public void Dispose()
    {
        _locationService.LocationInvalidated -= HandleLocationInvalidated;
        FrameworkThreadUtility.RunDuringShutdown(_framework, () =>
            ClearScene(FrameworkUnloadUtility.IsGameFrameworkDestroying() ? [] : _sceneState.RemoveAllEntries()));
    }

    public SceneReloadResult ReloadForCurrentLocation()
        => FrameworkThreadUtility.Run(_framework, ReloadForCurrentLocationInternal);

    public void FrameworkUpdate()
    {
        using (_frameworkDiagnostics.Measure(ObjectFrameworkStage.SceneRefresh))
        {
            RefreshObjectsForCurrentLocation();
        }

        IReadOnlyList<ObjectSceneEntry> entries = _sceneState.GetEntriesSnapshot();
        _frameworkDiagnostics.Count(ObjectFrameworkCounter.ActiveObjects, entries.Count);
        using (_frameworkDiagnostics.Measure(ObjectFrameworkStage.RuntimeUpdates))
        {
            ProcessFrameworkUpdates(entries);
        }
        using (_frameworkDiagnostics.Measure(ObjectFrameworkStage.BoundsPublication))
        {
            PublishBounds(entries);
        }
    }

    public void HandleZoneSwitchStart()
    {
        _sceneState.BeginZoning();
        ClearScene(_sceneState.RemoveAllEntries());
        SceneRefreshed?.Invoke();
    }

    public void HandleZoneSwitchEnd()
        => _sceneState.EndZoning();

    public void HandleLogout()
        => HandleZoneSwitchStart();

    public void HandleCollectionChanged(string collectionId)
    {
        if (!_sceneState.GetRefreshState().HasLoadedLocation)
            _sceneState.MarkNeedsRefresh();
        else
            ImmutableInterlocked.Update(ref _changedCollections, static (ids, id) => ids.Add(id), collectionId);
    }

    private void RefreshObjectsForCurrentLocation()
    {
        var collections = Volatile.Read(ref _changedCollections);
        if (!collections.IsEmpty)
            collections = Interlocked.Exchange(ref _changedCollections, NoCollections);

        var changes = _resourceRetries;
        _resourceRetries = null;
        var refreshState = _sceneState.GetRefreshState();

        if (!ShouldReloadForCurrentLocation(refreshState, out var currentLocation))
        {
            if (refreshState.IsZoning || !refreshState.HasLoadedLocation || refreshState.NeedsRefresh)
                return;

            if (!collections.IsEmpty)
                CollectChanges(collections, changes ??= []);

            if (changes is { Count: > 0 })
                RefreshPlacements(changes);

            return;
        }

        SceneReloadResult result = ReloadForCurrentLocationInternal(currentLocation, refreshState.Revision);
        if (result.IsApplied)
        {
            SceneRefreshed?.Invoke();
        }
    }

    private void CollectChanges(ImmutableHashSet<string> collections, HashSet<Guid> affected)
    {
        foreach (var entry in _sceneState.GetEntriesSnapshot())
        {
            var snapshot = entry.Snapshot;
            if (collections.Contains(snapshot.CollectionId))
                affected.Add(snapshot.Id);
        }

        foreach (var id in _sceneState.GetRuntimeFailureCodes().Keys)
            if (_snapshotResolver.TryGetSceneSnapshot(id, out var item) && collections.Contains(item.CollectionId))
                affected.Add(id);
    }

    private void RefreshPlacements(IReadOnlySet<Guid> changes)
    {
        long slotRevision = _runtimeFactory.FurnitureSlotReleaseRevision;
        foreach (Guid id in changes)
        {
            bool active = _sceneState.TryGetEntry(id, out var entry);

            if (_sceneState.TryGetRuntimeFailureCode(id, out _)
             && (!active || !_snapshotResolver.TryGetSceneSnapshot(id, out var saved) || saved != entry.Snapshot))
            {
                _sceneState.MarkNeedsRefresh();
                return;
            }

            if (active && !TryRefreshResources(entry) && ShouldRetry(id, slotRevision))
                (_resourceRetries ??= []).Add(id);
        }
    }

    private SceneReloadResult ReloadForCurrentLocationInternal()
    {
        long refreshRevision = _sceneState.GetRefreshState().Revision;
        SceneReloadResult result = ReloadForCurrentLocationInternal(_locationService.GetCurrentLocationScope(), refreshRevision);
        PublishBounds(_sceneState.GetEntriesSnapshot());
        return result;
    }

    private SceneReloadResult ReloadForCurrentLocationInternal(SceneLocationScope currentLocation, long refreshRevision)
    {
        if (!currentLocation.IsValid)
        {
            return ClearSceneForInvalidLocation();
        }

        var desiredRequests = _snapshotResolver.GetLoadRequests(currentLocation);
        SceneReloadResult loadResult = ReconcileEntries(desiredRequests);

        bool needsRetry = _sceneState.CompleteRefresh(currentLocation, refreshRevision, loadResult.NeedsRetry);
        return loadResult with { NeedsRetry = needsRetry };
    }

    private static void ProcessFrameworkUpdates(IReadOnlyList<ObjectSceneEntry> entries)
    {
        for (int index = 0; index < entries.Count; ++index)
        {
            IObjectRuntime runtime = entries[index].Runtime;
            if (!runtime.NeedsFrameworkUpdates)
            {
                continue;
            }

            runtime.FrameworkUpdate();
        }
    }

    private void PublishBounds(IReadOnlyList<ObjectSceneEntry> entries)
    {
        IReadOnlyList<ObjectBoundsSnapshot> previousBounds = _sceneState.GetBoundsSnapshots();
        _boundsBuffer.Clear();
        int count = 0;
        for (int index = 0; index < entries.Count; ++index)
        {
            ObjectBoundsSnapshot? previous = count < previousBounds.Count ? previousBounds[count] : null;
            IObjectRuntime runtime = entries[index].Runtime;
            ObjectBoundsSnapshot? snapshot = runtime.GetBounds().ToSnapshot(runtime.Snapshot, runtime.PlacementSurfaceSupport, previous);

            if (snapshot == null)
            {
                continue;
            }

            // reuse the published bounds until a snapshot changes
            if (_boundsBuffer.Count != 0 || !ReferenceEquals(snapshot, previous))
            {
                CopyUnchangedPrefix();
                _boundsBuffer.Add(snapshot);
            }

            ++count;
        }

        if (_boundsBuffer.Count == 0 && count == previousBounds.Count)
        {
            return;
        }

        CopyUnchangedPrefix();
        _sceneState.SetBoundsSnapshots(_boundsBuffer);

        void CopyUnchangedPrefix()
        {
            while (_boundsBuffer.Count < count)
            {
                _boundsBuffer.Add(previousBounds[_boundsBuffer.Count]);
            }
        }
    }

    private bool ShouldReloadForCurrentLocation(ObjectSceneRefreshState refreshState, out SceneLocationScope currentLocation)
    {
        currentLocation = default;
        if (refreshState.IsZoning)
        {
            return false;
        }

        bool furnitureSlotReleased = _blockedFurnitureSlotReleaseRevision is { } revision
            && revision != _runtimeFactory.FurnitureSlotReleaseRevision;

        if (refreshState.HasLoadedLocation && !refreshState.NeedsRefresh && !furnitureSlotReleased)
        {
            return false;
        }

        if (!HasSceneLoadState(refreshState))
        {
            return false;
        }

        currentLocation = _locationService.GetCurrentLocationScope();
        return currentLocation.IsValid;
    }

    private bool HasSceneLoadState(ObjectSceneRefreshState refreshState)
        => refreshState.NeedsRefresh
            || refreshState.HasLoadedLocation
            || _snapshotResolver.HasAnyLoadState();

    private void HandleLocationInvalidated()
        => _sceneState.MarkNeedsRefresh();

    private SceneReloadResult ClearSceneForInvalidLocation()
    {
        ClearScene(_sceneState.RemoveAllEntries());
        _sceneState.ClearLoadedLocation(needsRefresh: false);
        return SceneReloadResult.InvalidLocation;
    }

    private SceneReloadResult ReconcileEntries(IReadOnlyList<ObjectSceneLoadRequest> desiredRequests)
    {
        HashSet<Guid> desiredIds = desiredRequests.Select(static request => request.Snapshot.Id).ToHashSet();
        _sceneMutations.DestroyEntries(_sceneState.RemoveAllEntries(desiredIds));
        long furnitureSlotReleaseRevision = _runtimeFactory.FurnitureSlotReleaseRevision;
        _blockedFurnitureSlotReleaseRevision = null;
        bool loadedAll = true;
        bool needsRetry = false;

        foreach (ObjectSceneLoadRequest request in desiredRequests)
        {
            if (TryReconcileEntry(request))
            {
                continue;
            }

            loadedAll = false;
            needsRetry |= ShouldRetry(request.Snapshot.Id, furnitureSlotReleaseRevision);
        }

        return SceneReloadResult.LoadedLocation(loadedAll, needsRetry);
    }

    private void ClearScene(IReadOnlyList<ObjectSceneEntry> entries)
    {
        _blockedFurnitureSlotReleaseRevision = null;
        _sceneMutations.DestroyEntries(entries);
    }

    private bool ShouldRetry(Guid id, long slotRevision)
    {
        _sceneState.TryGetRuntimeFailureCode(id, out string? failure);

        if (string.Equals(failure, ObjectRuntimeFailureCodes.FurnitureCapacityExhausted, StringComparison.Ordinal))
            _blockedFurnitureSlotReleaseRevision ??= slotRevision;

        return ObjectRuntimeFailureCodes.ShouldRetrySceneLoad(failure);
    }

    private bool TryReconcileEntry(ObjectSceneLoadRequest request)
    {
        ObjectSnapshot snapshot = request.Snapshot;

        if (!_sceneState.TryGetEntry(snapshot.Id, out ObjectSceneEntry entry))
        {
            return _sceneMutations.TryCreateActiveObject(snapshot, request.Source);
        }

        if (entry.Runtime.Kind != snapshot.Kind)
            return _sceneMutations.TryReplaceObject(snapshot, request.Source);

        if ((entry.Source != request.Source || entry.Snapshot != snapshot)
         && (!_sceneMutations.TryUpdateActiveObject(snapshot, request.Source) || !_sceneState.TryGetEntry(snapshot.Id, out entry)))
            return false;

        return TryRefreshResources(entry);
    }

    private bool TryRefreshResources(ObjectSceneEntry entry)
    {
        ObjectSnapshot snapshot = entry.Snapshot;
        ObjectResourceRoots roots = ObjectResourceRoots.FromModel(snapshot.Model);
        var revision = _collectionStore.GetCollectionRevision(snapshot.CollectionId, roots);

        if (entry.ResourceCollection.CanKeepLoadedResources(revision, roots))
        {
            _sceneState.ClearRuntimeFailure(snapshot.Id);
            return true;
        }

        switch (entry.Runtime.TryRefreshResources(snapshot))
        {
            case ObjectRuntimeUpdateResult.Applied:
                _sceneState.UpsertEntry(entry.WithResources(SceneResourceCollectionState.Current(entry.Runtime.ResourceRevision)));
                return true;
            case ObjectRuntimeUpdateResult.RequiresRecreate:
                return _sceneMutations.TryReplaceObject(snapshot, entry.Source);
            default:
                _sceneState.SetRuntimeFailure(snapshot.Id, ObjectRuntimeFailureCodes.UpdateRejected);
                return false;
        }
    }

    private bool TryCreateInactiveRuntimeStateSnapshot(
        Guid id,
        IReadOnlyList<ObjectSnapshot> sceneSnapshots,
        SceneLocationScope currentLocation,
        out ObjectRuntimeStateSnapshot snapshot)
    {
        foreach (var sceneSnapshot in sceneSnapshots)
        {
            if (sceneSnapshot.Id != id)
            {
                continue;
            }

            _sceneState.TryGetRuntimeFailureCode(id, out var failureCode);
            snapshot = CreateRuntimeStateSnapshot(
                sceneSnapshot,
                isActive: false,
                failureCode,
                currentLocation);
            return true;
        }

        snapshot = default!;
        return false;
    }

    private static ObjectRuntimeStateSnapshot CreateActiveRuntimeStateSnapshot(Guid id, string? failureCode)
        => new(
            id,
            string.IsNullOrEmpty(failureCode) ? ObjectRuntimeStateKind.Active : ObjectRuntimeStateKind.LoadFailed,
            failureCode);

    private ObjectRuntimeStateSnapshot CreateRuntimeStateSnapshot(
        ObjectSnapshot snapshot,
        bool isActive,
        string? failureCode,
        SceneLocationScope currentLocation)
    {
        if (isActive)
        {
            return CreateActiveRuntimeStateSnapshot(snapshot.Id, failureCode);
        }

        if (currentLocation.IsValid && !_locationService.MatchesLocation(snapshot.CreatedIn, currentLocation))
        {
            return new ObjectRuntimeStateSnapshot(
                snapshot.Id,
                ObjectRuntimeStateKind.LocationMismatch,
                null);
        }

        if (!string.IsNullOrEmpty(failureCode))
        {
            return new ObjectRuntimeStateSnapshot(
                snapshot.Id,
                ObjectRuntimeStateKind.LoadFailed,
                failureCode);
        }

        return new ObjectRuntimeStateSnapshot(
            snapshot.Id,
            ObjectRuntimeStateKind.Inactive,
            null);
    }
}
