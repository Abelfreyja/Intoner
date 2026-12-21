using Intoner.Displays;
using Intoner.Objects.Models;
using Intoner.Objects.Runtime;
using Intoner.Objects.Utils;
using Intoner.Scene;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Numerics;

namespace Intoner.Objects.UI.Services;

/// <summary> coordinates scene editor undo and redo recording around editor mutations </summary>
internal interface IHistoryCoordinator : IDisposable
{
    /// <summary> applies and records checked scene changes together </summary>
    bool TryApplySceneEdit(SceneHistoryKind kind, string title, SceneEdit change,
        SceneSelectionSnapshot? selectionAfter = null);
    /// <summary> centers the group pivot on its members </summary>
    bool TryCenterGroupPivot(SceneGroupSnapshot group);
    /// <summary> edits pivot position and orientation </summary>
    void ApplyInspectorGroupPivotEdit(string editId, string title, SceneGroupSnapshot group, Vector3 position, Vector3 rotationDegrees);
    /// <summary> applies a checked batch, optionally requiring the captured scene revision </summary>
    bool TryApplySceneChanges(SceneHistoryKind kind, string title, IReadOnlyList<SceneItemSnapshot> before,
        IReadOnlyList<SceneItemSnapshot> after, IReadOnlyList<Guid> selectionAfter, long? expectedPersistentRevision = null);

    /// <summary> finishes inspector edits when the current location changes, retaining history </summary>
    /// <param name="currentContext">the latest object creation context</param>
    /// <returns>true when the location context changed</returns>
    bool RefreshContext(SceneCreationContext currentContext);

    /// <summary> starts a reversible runtime preview for a selection of placed objects </summary>
    SceneEditSession? BeginInspectorPreview(IReadOnlyList<SceneItemSnapshot> snapshots, long? expectedRevision = null);

    /// <summary> registers the action that finishes the current inspector edit </summary>
    void BeginInspectorEdit(Action finish);

    /// <summary> forces any pending inspector edits to become one history step </summary>
    void CommitPendingInspectorEdits();

    /// <summary> applies one inspector edit and records it when the edit is finished </summary>
    /// <param name="editId">stable editor local id for the edited field</param>
    /// <param name="kind">main history kind for the edit</param>
    /// <param name="title">display title for the history entry</param>
    /// <param name="startSnapshot">snapshot captured before the edit started</param>
    /// <param name="nextSnapshot">latest replacement snapshot to apply</param>
    /// <param name="recordImmediately">whether the edit should record immediately instead of waiting for deactivation</param>
    void ApplyInspectorSnapshotEdit(string editId, SceneHistoryKind kind, string title, SceneItemSnapshot startSnapshot, SceneItemSnapshot? nextSnapshot, bool recordImmediately = false);

    /// <summary> tries to undo one history step </summary>
    /// <returns>true when one history step was undone</returns>
    bool TryUndo();

    /// <summary> tries to redo one history step </summary>
    /// <returns>true when one history step was redone</returns>
    bool TryRedo();

    /// <summary> tries to jump to a reachable history state index </summary>
    /// <param name="stateIndex">the target history state index</param>
    /// <returns>true when the jump succeeded</returns>
    bool TryJumpToState(int stateIndex, IReadOnlyList<SceneHistoryEntry> expectedEntries);

    /// <summary> tries to create one object and record the change </summary>
    /// <param name="title">display title for the history entry</param>
    /// <param name="kind">the object kind to create</param>
    /// <param name="overrides">optional placement overrides</param>
    /// <returns>true when the object was created and recorded</returns>
    bool TryCreateObject(string title, ObjectKind kind, ObjectPlacementOverrides? overrides);

    /// <summary> tries to assign one collection to the supplied objects and record the change </summary>
    /// <param name="title">display title for the history entry</param>
    /// <param name="collectionId">the collection id, or an empty value to unassign</param>
    /// <param name="snapshots">current object snapshots</param>
    /// <returns>true when the collection assignment succeeded and was recorded</returns>
    bool TryAssignObjectCollection(string title, string collectionId, IReadOnlyList<ObjectSnapshot> snapshots);

    /// <summary> moves the selection to the player in one history step </summary>
    /// <param name="items">the selected scene items</param>
    /// <returns>true when the move succeeded and was recorded</returns>
    bool TryMoveItemsToPlayer(IReadOnlyList<SceneItemSnapshot> items);

    /// <summary> changes each selected object's location in one history step </summary>
    /// <param name="snapshots">the object snapshots shown by the location editor</param>
    /// <param name="changes">the change for each original location</param>
    /// <returns>true when the location changes succeeded and were recorded</returns>
    bool TryChangeObjectLocations(IReadOnlyList<ObjectSceneItemSnapshot> snapshots, IReadOnlyDictionary<SceneCreationContext, SceneLocationChange> changes);

    /// <summary> tries to apply one selected scene item update batch and record the change </summary>
    /// <param name="kind">main history kind for the update</param>
    /// <param name="title">display title for the history entry</param>
    /// <param name="selectedSnapshots">current selected snapshots</param>
    /// <param name="updateFactory">builds the next snapshot for each selected item</param>
    /// <returns>true when the batch update succeeded and was recorded</returns>
    bool TryApplySceneItemUpdate<T>(SceneHistoryKind kind, string title, IReadOnlyList<T> selectedSnapshots, Func<T, T> updateFactory) where T : SceneItemSnapshot;

    /// <summary> tries to duplicate multiple selected scene items and record the change </summary>
    /// <param name="selectedSnapshots">the selected snapshots to duplicate</param>
    /// <returns>true when the duplicate batch succeeded and was recorded</returns>
    bool TryDuplicateSceneItems(IReadOnlyList<SceneItemSnapshot> selectedSnapshots);

    /// <summary> tries to remove multiple selected scene items and record the change </summary>
    /// <param name="selectedSnapshots">the selected snapshots to remove</param>
    /// <returns>true when the remove batch succeeded and was recorded</returns>
    bool TryRemoveSceneItems(IReadOnlyList<SceneItemSnapshot> selectedSnapshots);

    /// <summary> clears the confirmed placed objects, groups, and unlocked environments in one history step </summary>
    /// <param name="targets">the snapshots and revisions shown in the clear confirmation</param>
    /// <returns>true when the clear succeeded and was recorded</returns>
    bool TryClearPlacedObjects(PlacedObjectsClearTargets targets);

    /// <summary> commits and records a completed scene preview together </summary>
    bool TryCommitSceneEdit(SceneEditSession edit, SceneHistoryKind kind, string title,
        IReadOnlyList<SceneItemSnapshot> beforeSnapshots, IReadOnlyList<SceneItemSnapshot> afterSnapshots,
        IReadOnlyList<Guid>? selectionAfterApply, IReadOnlyList<Guid>? selectionAfterRevert);

    /// <summary> creates a display and records its placement </summary>
    bool TryCreateDisplay(SceneTransform transform);
}

internal sealed class PlacedObjectsClearTargets
{
    public PlacedObjectsClearTargets(
        long persistentRevision,
        long storedRevision,
        IReadOnlyList<ObjectSceneItemSnapshot> items,
        SceneContentState? organization = null)
    {
        PersistentRevision = persistentRevision;
        StoredRevision = storedRevision;
        Items = items;
        ObjectCount = items.Count(static item => item is ObjectSnapshot);
        List<SceneLayoutChange> changes = [];
        organization ??= SceneContentState.Empty;

        foreach (Guid? owner in organization.GetOwners())
        {
            var entries = organization[owner].Environments;
            ImmutableArray<SceneEnvironment> locked = entries.RemoveAll(static entry => !entry.Locked);
            LockedEnvironmentCount += locked.Length;

            if (locked.Length == entries.Length)
                continue;

            EnvironmentCount += entries.Length - locked.Length;
            changes.Add(SceneEnvironmentChanges.Between(owner, entries, locked));
        }

        LayoutChanges = changes;
    }

    public long PersistentRevision { get; }
    public long StoredRevision { get; }
    public IReadOnlyList<ObjectSceneItemSnapshot> Items { get; }
    public IReadOnlyList<SceneLayoutChange> LayoutChanges { get; }
    public int EnvironmentCount { get; }
    public int ObjectCount { get; }
    public int GroupCount => Items.Count - ObjectCount;
    public int LockedEnvironmentCount { get; }
    public bool CanClear => Items.Count > 0 || LayoutChanges.Count > 0;
}

internal sealed class HistoryCoordinator : IHistoryCoordinator
{
    private sealed class PendingInspectorEdit(
        string editId,
        string title,
        SceneHistoryKind kind,
        Guid itemId,
        IReadOnlyList<SceneItemSnapshot> startSnapshots,
        SceneSelectionSnapshot selection,
        bool editGroupPivot,
        IReadOnlyList<SceneItemSnapshot> storedItems)
    {
        public string EditId { get; } = editId;
        public string Title { get; } = title;
        public SceneHistoryKind Kind { get; } = kind;
        public Guid ItemId { get; } = itemId;
        public IReadOnlyList<SceneItemSnapshot> StartSnapshots { get; } = startSnapshots;
        public IReadOnlyList<SceneItemSnapshot> LatestSnapshots { get; set; } = startSnapshots;
        public SceneSelectionSnapshot Selection { get; } = selection;
        public bool EditGroupPivot { get; } = editGroupPivot;
        public IReadOnlyList<SceneItemSnapshot> StoredItems { get; } = storedItems;
        public long HistoryRevision { get; set; }
    }

    private readonly Lock                       _stateLock;
    private readonly ISceneHistoryManager       _historyManager;
    private readonly IObjectMutationService     _mutationService;
    private readonly IObjectOrganizationService _organizationService;
    private readonly IObjectSceneView           _sceneView;
    private readonly ISceneItemService          _sceneItemService;
    private readonly IDisplayService            _displayService;
    private readonly IScenePlacementService     _placementService;
    private readonly EditorSelectionService     _selection;

    private PendingInspectorEdit? _pendingInspectorEdit;
    private Action? _finishInspectorPreview;

    private SceneCreationContext? _currentContext;

    public HistoryCoordinator(
        ISceneHistoryManager historyManager,
        IObjectMutationService mutationService,
        IObjectOrganizationService organizationService,
        IObjectSceneView sceneView,
        ISceneItemService sceneItemService,
        IDisplayService displayService,
        IScenePlacementService placementService,
        ObjectStateLock stateLock,
        EditorSelectionService selection)
    {
        _stateLock           = stateLock.Value;
        _historyManager      = historyManager;
        _mutationService     = mutationService;
        _organizationService = organizationService;
        _sceneView           = sceneView;
        _sceneItemService    = sceneItemService;
        _displayService      = displayService;
        _placementService    = placementService;
        _selection           = selection;

        _historyManager.ActionApplied += HandleHistoryActionApplied;
        _historyManager.ActionReverted += HandleHistoryActionReverted;
    }

    public bool RefreshContext(SceneCreationContext currentContext)
    {
        using Lock.Scope scope = _stateLock.EnterScope();
        ArgumentNullException.ThrowIfNull(currentContext);

        if (Equals(_currentContext, currentContext))
        {
            return false;
        }

        CommitPendingInspectorEdits();
        _currentContext = currentContext;
        return true;
    }

    public SceneEditSession? BeginInspectorPreview(IReadOnlyList<SceneItemSnapshot> snapshots, long? expectedRevision = null)
    {
        using Lock.Scope scope = _stateLock.EnterScope();
        CommitPendingInspectorEdits();
        if (expectedRevision.HasValue && expectedRevision != _sceneItemService.GetRevisions().Persistent)
            return null;

        var edit = _sceneItemService.BeginEdit(snapshots);
        if (edit is not null)
            _finishInspectorPreview = edit.Dispose;
        return edit;
    }

    public void BeginInspectorEdit(Action finish)
    {
        using Lock.Scope scope = _stateLock.EnterScope();
        CommitPendingInspectorEdits();
        _finishInspectorPreview = finish;
    }

    public void CommitPendingInspectorEdits()
    {
        using Lock.Scope scope = _stateLock.EnterScope();
        FinishInspectorPreview();

        if (_pendingInspectorEdit is not { } edit)
        {
            return;
        }

        _pendingInspectorEdit = null;
        RecordItemHistory(edit.Kind, CaptureItemHistory(edit.Title, edit.StartSnapshots, edit.LatestSnapshots, edit.StoredItems),
            edit.Selection, edit.Selection);
    }

    public void ApplyInspectorSnapshotEdit(string editId, SceneHistoryKind kind, string title, SceneItemSnapshot startSnapshot, SceneItemSnapshot? nextSnapshot, bool recordImmediately = false)
        => ApplyInspectorSnapshotEdit(editId, kind, title, startSnapshot, nextSnapshot, recordImmediately, false);

    public void ApplyInspectorGroupPivotEdit(string editId, string title, SceneGroupSnapshot group, Vector3 position, Vector3 rotationDegrees)
    {
        using Lock.Scope scope = _stateLock.EnterScope();
        if (group.Locked || !NumericsUtility.IsFinite(position) || !NumericsUtility.IsFinite(rotationDegrees))
            return;
        ApplyInspectorSnapshotEdit(editId, SceneHistoryKind.Transform, title, group,
            group with { Transform = group.Transform with { Position = position, RotationDegrees = rotationDegrees } }, false, true);
    }

    private void ApplyInspectorSnapshotEdit(string editId, SceneHistoryKind kind, string title, SceneItemSnapshot startSnapshot,
        SceneItemSnapshot? nextSnapshot, bool recordImmediately, bool editGroupPivot)
    {
        using Lock.Scope scope = _stateLock.EnterScope();
        if (_pendingInspectorEdit is not null
            && (!string.Equals(_pendingInspectorEdit.EditId, editId, StringComparison.Ordinal)
                || _pendingInspectorEdit.ItemId != startSnapshot.Id
                || _pendingInspectorEdit.EditGroupPivot != editGroupPivot))
        {
            CommitPendingInspectorEdits();
        }

        if (_pendingInspectorEdit is { } pending && pending.HistoryRevision != _sceneItemService.GetHistoryRevision())
        {
            SceneItemHistoryChange change = CaptureItemHistory(pending.Title, pending.StartSnapshots, pending.LatestSnapshots, pending.StoredItems);

            if (!change.HasChanges || !change.Validate(apply: false).IsSuccess)
            {
                CommitPendingInspectorEdits();
            }
        }

        if (nextSnapshot is not null && !Equals(startSnapshot, nextSnapshot))
        {
            long? expectedRevision = startSnapshot is SceneGroupSnapshot
                ? _sceneItemService.GetRevisions().Persistent
                : null;

            if (!TryResolveItemChanges(startSnapshot, nextSnapshot, out IReadOnlyList<SceneItemSnapshot> before,
                    out IReadOnlyList<SceneItemSnapshot> after, editGroupPivot))
            {
                return;
            }

            IReadOnlyList<SceneItemSnapshot> storedItems = _pendingInspectorEdit?.StoredItems ?? _sceneItemService.GetStoredItems().ToArray();

            if (!TryApplySnapshotChanges(before, after, out IReadOnlyList<SceneItemSnapshot> applied, expectedRevision))
            {
                return;
            }

            long historyRevision = _sceneItemService.GetHistoryRevision();

            if (_pendingInspectorEdit is null)
            {
                _pendingInspectorEdit = new PendingInspectorEdit(
                    editId,
                    title,
                    kind,
                    startSnapshot.Id,
                    before,
                    _selection.Capture(),
                    editGroupPivot,
                    storedItems);
            }

            _pendingInspectorEdit.LatestSnapshots = applied;
            _pendingInspectorEdit.HistoryRevision = historyRevision;
        }

        if (recordImmediately)
        {
            CommitPendingInspectorEdits();
        }
    }

    public bool TryUndo()
        => TryReplayHistory(_historyManager.Undo);

    public bool TryRedo()
        => TryReplayHistory(_historyManager.Redo);

    public bool TryJumpToState(int stateIndex, IReadOnlyList<SceneHistoryEntry> expectedEntries)
        => TryReplayHistory(() => _historyManager.TryJumpToState(stateIndex, expectedEntries));

    public bool TryCreateObject(string title, ObjectKind kind, ObjectPlacementOverrides? overrides)
    {
        using Lock.Scope scope = _stateLock.EnterScope();
        CommitPendingInspectorEdits();
        var selectionBefore = _selection.Capture();
        var createdId = _mutationService.CreateObjectAtPlayer(kind, out var createdSnapshot, overrides);
        if (!createdId.HasValue)
        {
            return false;
        }

        return TryRecordCompletedAction(SceneHistoryKind.Create, title, [], [createdSnapshot], SceneSelectionSnapshot.ForItems([createdId.Value]), selectionBefore);
    }

    public bool TryAssignObjectCollection(string title, string collectionId, IReadOnlyList<ObjectSnapshot> snapshots)
    {
        using Lock.Scope scope = _stateLock.EnterScope();
        CommitPendingInspectorEdits();
        if (!_organizationService.AssignCollection(collectionId, snapshots, out var changes).IsApplied() || changes.Count == 0)
            return false;

        var selection = _selection.Capture();
        SceneItemHistoryChange items = new(_sceneItemService, title, changes, [], _sceneItemService.GetStoredItems());
        return RecordItemHistory(SceneHistoryKind.Organization, items, selection, selection);
    }

    public bool TryMoveItemsToPlayer(IReadOnlyList<SceneItemSnapshot> items)
    {
        using Lock.Scope scope = _stateLock.EnterScope();
        CommitPendingInspectorEdits();
        if (items.Count == 0 || !_sceneItemService.TryResolvePlacedItems(items, out var current)
            || SceneSelectionTransformMath.HasLockedItems(current) || !_placementService.TryResolveFromPlayer(out SceneTransform placement))
            return false;

        SceneItemSnapshot? single = current.Count == 1 ? current[0] : SceneGroupUtility.ResolveSelectedGroup(current);
        if (single is not null)
            return TryApplySceneItemUpdate(SceneHistoryKind.Move, "Move Item To Player", [single],
                item => item with { Transform = item.Transform with { Position = placement.Position, RotationDegrees = placement.RotationDegrees } });

        Vector3 pivot = SceneSelectionTransformMath.ResolveSelectionPivotPosition(current, new SceneItemBoundsLookup(_sceneItemService.GetBoundsSnapshots()));
        Vector3 offset = placement.Position - pivot;
        return TryApplySceneItemUpdate(SceneHistoryKind.Move, "Move Selection To Player", current,
            item => item with { Transform = item.Transform with { Position = item.Transform.Position + offset } });
    }

    public bool TryCenterGroupPivot(SceneGroupSnapshot group)
    {
        using Lock.Scope scope = _stateLock.EnterScope();
        if (group.Locked)
            return false;
        CommitPendingInspectorEdits();
        long revision = _sceneItemService.GetRevisions().Persistent;
        IReadOnlyList<ObjectSnapshot> members = _sceneView.GetPlacedObjectSnapshots().Where(snapshot => snapshot.GroupId == group.Id).ToArray();
        if (members.Count == 0)
            return false;
        Vector3 position = SceneSelectionTransformMath.ResolveSelectionPivotPosition(members, new SceneItemBoundsLookup(_sceneView.GetObjectBoundsSnapshots()));
        return TryApplySceneChanges(SceneHistoryKind.Transform, "Center Group Pivot", [group],
            [group with { Transform = group.Transform with { Position = position } }], [group.Id], revision);
    }

    private bool TryResolveItemChanges(SceneItemSnapshot start, SceneItemSnapshot next,
        out IReadOnlyList<SceneItemSnapshot> before, out IReadOnlyList<SceneItemSnapshot> after, bool editGroupPivot = false,
        ILookup<Guid?, ObjectSnapshot>? groupMembers = null)
    {
        before = [];
        after = [];
        if (start is not SceneGroupSnapshot group || next is not SceneGroupSnapshot requested)
        {
            before = [start];
            after = [next];
            return true;
        }

        IReadOnlyList<ObjectSnapshot> members = [];
        if (!editGroupPivot)
            members = groupMembers is null
                ? _sceneView.GetPlacedObjectSnapshots().Where(snapshot => snapshot.GroupId == group.Id).ToArray()
                : groupMembers[group.Id].ToArray();
        IReadOnlySet<Guid> scalableMembers = FrozenSet<Guid>.Empty;
        if (!editGroupPivot && group.Transform.Scale != requested.Transform.Scale)
        {
            HashSet<Guid> scalable = [];
            foreach (ObjectSnapshot member in members)
            {
                if (!_sceneItemService.TryGetManipulation(member, out SceneItemManipulationPolicy policy))
                    return false;
                if (policy.Describe(member).SupportsScale)
                    scalable.Add(member.Id);
            }
            scalableMembers = scalable;
        }

        return SceneGroupUtility.TryPlanChange(group, requested, members, scalableMembers, editGroupPivot, out before, out after);
    }

    public bool TryChangeObjectLocations(IReadOnlyList<ObjectSceneItemSnapshot> snapshots, IReadOnlyDictionary<SceneCreationContext, SceneLocationChange> changes)
    {
        if (snapshots.Any(snapshot => !snapshot.CreatedIn.IsAssigned || !changes.ContainsKey(snapshot.CreatedIn)))
        {
            return false;
        }

        var groups = snapshots.OfType<SceneGroupSnapshot>().Select(static group => group.Id).ToHashSet();
        return TryApplySceneItemUpdate(SceneHistoryKind.Organization, "Change Location", snapshots, snapshot =>
        {
            SceneCreationContext location = changes[snapshot.CreatedIn].Apply(snapshot.CreatedIn);

            if (location == snapshot.CreatedIn)
            {
                return snapshot;
            }

            return snapshot is ObjectSnapshot { GroupId: Guid id } member && !groups.Contains(id) && !location.HasSameLocation(snapshot.CreatedIn)
                ? member with { CreatedIn = location, GroupId = null }
                : snapshot with { CreatedIn = location };
        });
    }

    public bool TryApplySceneItemUpdate<T>(
        SceneHistoryKind kind,
        string title,
        IReadOnlyList<T> selectedSnapshots,
        Func<T, T> updateFactory) where T : SceneItemSnapshot
    {
        using Lock.Scope scope = _stateLock.EnterScope();
        if (selectedSnapshots.Count == 0)
        {
            return false;
        }

        CommitPendingInspectorEdits();
        var beforeSnapshots = new List<SceneItemSnapshot>(selectedSnapshots.Count);
        var requestedSnapshots = new List<SceneItemSnapshot>(selectedSnapshots.Count);
        List<SceneItemSnapshot>? unchanged = null;
        HashSet<Guid> transformedGroups = kind is SceneHistoryKind.Transform or SceneHistoryKind.Move
            ? selectedSnapshots.OfType<SceneGroupSnapshot>().Select(static group => group.Id).ToHashSet()
            : [];
        long? expectedRevision = transformedGroups.Count > 0 ? _sceneItemService.GetRevisions().Persistent : null;
        ILookup<Guid?, ObjectSnapshot>? groupMembers = null;
        foreach (T snapshot in selectedSnapshots)
        {
            if (snapshot is ObjectSnapshot { GroupId: { } groupId } && transformedGroups.Contains(groupId))
                continue;
            SceneItemSnapshot nextSnapshot = updateFactory(snapshot);
            if (Equals(snapshot, nextSnapshot))
            {
                (unchanged ??= []).Add(snapshot);
                continue;
            }

            if (snapshot is SceneGroupSnapshot && transformedGroups.Contains(snapshot.Id))
            {
                groupMembers ??= _sceneView.GetPlacedObjectSnapshots()
                    .Where(member => member.GroupId is Guid id && transformedGroups.Contains(id))
                    .ToLookup(static member => member.GroupId);
                if (!TryResolveItemChanges(snapshot, nextSnapshot, out IReadOnlyList<SceneItemSnapshot> before,
                        out IReadOnlyList<SceneItemSnapshot> after, groupMembers: groupMembers))
                    return false;
                beforeSnapshots.AddRange(before);
                requestedSnapshots.AddRange(after);
            }
            else
            {
                beforeSnapshots.Add(snapshot);
                requestedSnapshots.Add(nextSnapshot);
            }
        }

        var selection = _selection.Capture();
        return TryApplySnapshotChanges(beforeSnapshots, requestedSnapshots, out var applied, expectedRevision, unchanged)
            && TryRecordCompletedAction(kind, title, beforeSnapshots, applied, selection, selection);
    }

    public bool TryDuplicateSceneItems(IReadOnlyList<SceneItemSnapshot> selectedSnapshots)
    {
        using Lock.Scope scope = _stateLock.EnterScope();
        if (selectedSnapshots.Count == 0)
        {
            return false;
        }

        CommitPendingInspectorEdits();
        var selectionBefore = _selection.Capture();
        if (!_sceneItemService.DuplicateMany(
                selectedSnapshots,
                out IReadOnlyList<SceneItemSnapshot> duplicateSnapshots).IsApplied()
            || duplicateSnapshots.Count == 0)
        {
            return false;
        }

        var selectionAfterApply = SceneSelectionSnapshot.ForItems(duplicateSnapshots.Select(static snapshot => snapshot.Id));
        return TryRecordCompletedAction(
            SceneHistoryKind.Create,
            duplicateSnapshots.Count == 1 ? "Duplicate Item" : "Duplicate Items",
            [],
            duplicateSnapshots,
            selectionAfterApply,
            selectionBefore);
    }

    public bool TryApplySceneChanges(SceneHistoryKind kind, string title, IReadOnlyList<SceneItemSnapshot> before,
        IReadOnlyList<SceneItemSnapshot> after, IReadOnlyList<Guid> selectionAfter, long? expectedPersistentRevision = null)
    {
        using Lock.Scope scope = _stateLock.EnterScope();
        CommitPendingInspectorEdits();
        var selectionBefore = _selection.Capture();
        var next = SceneSelectionSnapshot.ForItems(selectionAfter);
        return TryApplySnapshotChanges(before, after, out IReadOnlyList<SceneItemSnapshot> applied, expectedPersistentRevision)
            && TryRecordCompletedAction(kind, title, before, applied, next, selectionBefore);
    }

    private bool TryApplySnapshotChanges(IReadOnlyList<SceneItemSnapshot> before,
        IReadOnlyList<SceneItemSnapshot> after, out IReadOnlyList<SceneItemSnapshot> applied, long? expectedPersistentRevision = null,
        List<SceneItemSnapshot>? unchanged = null)
    {
        unchanged ??= [];
        IReadOnlyList<SceneItemSnapshotChange> changes = SceneItemHistoryChanges.Build(before, after, unchanged);
        IReadOnlyList<SceneItemSnapshot> resolved = [];
        bool succeeded = changes.Count > 0
            && _sceneItemService.ApplyChanges(changes, unchanged, ResolveApplied, expectedPersistentRevision).IsApplied();
        applied = succeeded ? resolved : [];
        return succeeded;

        bool ResolveApplied()
            => _sceneItemService.TryResolvePlacedItems(after, out resolved);
    }

    public bool TryRemoveSceneItems(IReadOnlyList<SceneItemSnapshot> selectedSnapshots)
        => TryApplySceneChanges(SceneHistoryKind.Remove, selectedSnapshots.Count == 1 ? "Remove Item" : "Remove Items",
            selectedSnapshots, [], []);

    public bool TryClearPlacedObjects(PlacedObjectsClearTargets targets)
    {
        using Lock.Scope scope = _stateLock.EnterScope();
        CommitPendingInspectorEdits();

        if (!targets.CanClear || _sceneItemService.GetRevisions().Persistent != targets.PersistentRevision
            || _sceneItemService.GetStoredRevision() != targets.StoredRevision)
        {
            return false;
        }

        const string title = "Clear Placed Objects";
        var selection = _selection.Capture();

        if (targets.LayoutChanges.Count == 0)
        {
            return TryApplySnapshotChanges(targets.Items, [], out IReadOnlyList<SceneItemSnapshot> applied, targets.PersistentRevision)
                && TryRecordCompletedAction(SceneHistoryKind.Clear, title, targets.Items, applied, selection, selection);
        }

        var items = targets.Items.Count == 0 ? null : CaptureItemHistory(title, targets.Items, []);
        var action = _organizationService.CreateHistoryAction(title, SceneHistoryKind.Clear, targets.LayoutChanges, items);
        var clear = new SelectionHistoryAction(action, selection, selection);
        return items is null ? _historyManager.Apply(clear) : TryReplayHistory(() => _historyManager.Apply(clear));
    }

    public bool TryApplySceneEdit(SceneHistoryKind kind, string title, SceneEdit change,
        SceneSelectionSnapshot? selectionAfter = null)
    {
        using Lock.Scope scope = _stateLock.EnterScope();

        if (change.LayoutChanges.Count == 0 && change.ItemChanges.Count == 0)
            return false;

        CommitPendingInspectorEdits();
        var selectionBefore = selectionAfter is null ? null : _selection.Capture();

        if (change.ItemChanges.Count == 0)
        {
            var edit = _organizationService.CreateHistoryAction(title, kind, change.LayoutChanges);
            return _historyManager.Apply(SelectionHistoryAction.Attach(edit, selectionAfter, selectionBefore));
        }

        var stored = _sceneItemService.GetStoredItems();

        if (!_organizationService.ApplySceneEdit(change, out var applied).IsApplied())
            return false;

        var items = new SceneItemHistoryChange(_sceneItemService, title, applied, [], stored);

        var action = _organizationService.CreateHistoryAction(title, kind, change.LayoutChanges, items);
        RecordCompletedAction(action, selectionAfter, selectionBefore);
        return true;
    }

    private SceneItemHistoryChange CaptureItemHistory(string title, IReadOnlyList<SceneItemSnapshot> before,
        IReadOnlyList<SceneItemSnapshot> after, IReadOnlyList<SceneItemSnapshot>? stored = null)
    {
        List<SceneItemSnapshot> unchanged = [];
        IReadOnlyList<SceneItemSnapshotChange> changes = SceneItemHistoryChanges.Build(before, after, unchanged);

        if (stored is null && (changes.Count > 0 || unchanged.Count > 0))
            stored = _sceneItemService.GetStoredItems();

        return new(_sceneItemService, title, changes, unchanged, stored ?? []);
    }

    public bool TryCreateDisplay(SceneTransform transform)
    {
        using Lock.Scope scope = _stateLock.EnterScope();
        CommitPendingInspectorEdits();
        var selectionBefore = _selection.Capture();
        return _displayService.TryCreate(new DisplaySettings(), transform, true, out DisplaySnapshot created)
            && TryRecordCompletedAction(SceneHistoryKind.Create, "Create Display", [], [created], SceneSelectionSnapshot.ForItems([created.Id]), selectionBefore);
    }

    public bool TryCommitSceneEdit(SceneEditSession edit, SceneHistoryKind kind, string title,
        IReadOnlyList<SceneItemSnapshot> beforeSnapshots, IReadOnlyList<SceneItemSnapshot> afterSnapshots,
        IReadOnlyList<Guid>? selectionAfterApply, IReadOnlyList<Guid>? selectionAfterRevert)
    {
        using Lock.Scope scope = _stateLock.EnterScope();
        if (_finishInspectorPreview == edit.Dispose)
            _finishInspectorPreview = null;

        SceneItemHistoryChange change = CaptureItemHistory(title, beforeSnapshots, afterSnapshots);
        return edit.Commit().IsApplied() && RecordItemHistory(kind, change,
            selectionAfterApply is null ? null : SceneSelectionSnapshot.ForItems(selectionAfterApply),
            selectionAfterRevert is null ? null : SceneSelectionSnapshot.ForItems(selectionAfterRevert));
    }

    private bool TryRecordCompletedAction(
        SceneHistoryKind kind,
        string title,
        IReadOnlyList<SceneItemSnapshot> beforeSnapshots,
        IReadOnlyList<SceneItemSnapshot> afterSnapshots,
        SceneSelectionSnapshot? selectionAfterApply,
        SceneSelectionSnapshot? selectionAfterRevert)
        => RecordItemHistory(kind, CaptureItemHistory(title, beforeSnapshots, afterSnapshots),
            selectionAfterApply, selectionAfterRevert);

    private bool RecordItemHistory(SceneHistoryKind kind, SceneItemHistoryChange change,
        SceneSelectionSnapshot? selectionAfterApply, SceneSelectionSnapshot? selectionAfterRevert)
    {
        if (!change.HasChanges)
        {
            return false;
        }

        RecordCompletedAction(new SceneItemHistoryAction(kind, change), selectionAfterApply, selectionAfterRevert);
        return true;
    }

    private void RecordCompletedAction(ISceneHistoryAction action,
        SceneSelectionSnapshot? selectionAfterApply, SceneSelectionSnapshot? selectionAfterRevert)
        => _historyManager.RecordCompleted(SelectionHistoryAction.Attach(action, selectionAfterApply, selectionAfterRevert));

    public void Dispose()
    {
        using Lock.Scope scope = _stateLock.EnterScope();
        _historyManager.ActionApplied -= HandleHistoryActionApplied;
        _historyManager.ActionReverted -= HandleHistoryActionReverted;
        FinishInspectorPreview();
        _pendingInspectorEdit = null;
    }

    private void FinishInspectorPreview()
    {
        var finish = _finishInspectorPreview;
        _finishInspectorPreview = null;
        finish?.Invoke();
    }

    private void HandleHistoryActionApplied(ISceneHistoryAction action)
        => ApplyHistorySelection((action as SelectionHistoryAction)?.SelectionAfterApply);

    private void HandleHistoryActionReverted(ISceneHistoryAction action)
        => ApplyHistorySelection((action as SelectionHistoryAction)?.SelectionAfterRevert);

    private void ApplyHistorySelection(SceneSelectionSnapshot? selection)
    {
        if (selection is not null)
            _selection.Apply(selection, new SelectionRestoreContext(_sceneItemService, _sceneView));
    }

    private bool TryReplayHistory(Func<bool> replay)
    {
        lock (_stateLock)
        {
            CommitPendingInspectorEdits();
            long revision = _sceneItemService.GetStoredRevision();
            bool replayed = replay();

            if (_sceneItemService.GetStoredRevision() != revision)
            {
                _sceneItemService.ReconcileStoredChanges();
            }

            return replayed;
        }
    }
}
