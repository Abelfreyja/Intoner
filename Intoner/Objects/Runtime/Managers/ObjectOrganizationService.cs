using Intoner.Objects.Collections;
using Intoner.Objects.Models;
using Intoner.Objects.Utils;
using Intoner.Scene;
using Microsoft.Extensions.Logging;

namespace Intoner.Objects.Runtime;

/// <summary> combines the changes made by one editor command </summary>
internal sealed class SceneEdit(IReadOnlyList<SceneLayoutChange> layoutChanges)
{
    public IReadOnlyList<SceneLayoutChange> LayoutChanges { get; } = layoutChanges;
    public IReadOnlyList<SceneItemSnapshotChange> ItemChanges { get; init; } = [];

    public static SceneEdit Place(SceneContentState state, Guid? layoutId, ObjectSceneContent content)
    {
        var current = state[layoutId];
        var merged = current;
        foreach (var section in SceneContentSection.LayoutEntries)
            merged = section.Append(merged, content);

        var after = ReferenceEquals(current, merged) ? state : state.WithOwner(layoutId, merged);
        return new(SceneLayoutChange.Between(state, after))
        {
            ItemChanges = content.Objects.Concat<SceneItemSnapshot>(content.Groups)
                .Select(static item => new SceneItemSnapshotChange(null, item)).ToArray(),
        };
    }

    public static SceneEdit RenameFolder(SceneContentState state, Guid? layoutId, string source, string destination)
        => MoveFolderContents(state, layoutId, source, path => ObjectFolderUtility.RebaseFolderPath(path, source, destination));

    public static SceneEdit DissolveFolder(SceneContentState state, Guid? layoutId, string folder, IReadOnlyDictionary<string, string> pathMap)
        => MoveFolderContents(state, layoutId, folder, path => ObjectFolderUtility.ApplyFolderPathMap(path, pathMap),
            path => !string.Equals(path, folder, StringComparison.OrdinalIgnoreCase));

    private static SceneEdit MoveFolderContents(SceneContentState state, Guid? layoutId, string folder,
        Func<string, string> transform, Func<string, bool>? includeColor = null)
    {
        var items = state.GetFolderItems(layoutId, folder);
        var after = ObjectFolderEdits.TransformFolderPaths(state, layoutId, transform, includeColor);
        return new(SceneLayoutChange.Between(state, after))
        {
            ItemChanges = items.Select(item => new SceneItemSnapshotChange(item, item with { FolderPath = transform(item.FolderPath) }))
                .Where(static change => change.HasChange).ToArray(),
        };
    }
}

/// <summary> applies scene organization and collection changes as one transaction </summary>
internal interface IObjectOrganizationService
{
    /// <summary> creates a history action for the affected layouts and items </summary>
    ISceneHistoryAction CreateHistoryAction(string title, SceneHistoryKind kind, IReadOnlyList<SceneLayoutChange> layoutChanges,
        SceneItemHistoryChange? items = null);

    /// <summary> applies item and owner changes together </summary>
    SceneMutationStatus ApplySceneEdit(SceneEdit change, out IReadOnlyList<SceneItemSnapshotChange> appliedChanges);

    /// <summary> assigns one collection to the supplied objects </summary>
    SceneMutationStatus AssignCollection(
        string collectionId,
        IReadOnlyList<ObjectSnapshot> snapshots,
        out IReadOnlyList<SceneItemSnapshotChange> appliedChanges);

    /// <summary> unassigns and deletes one collection </summary>
    SceneMutationStatus DeleteCollection(string collectionId);
}

internal sealed class ObjectOrganizationService : IObjectOrganizationService
{
    private readonly ILogger<ObjectOrganizationService> _logger;
    private readonly Lock                               _stateLock;
    private readonly ISceneItemService                  _sceneItems;
    private readonly IObjectPersistenceState            _persistence;
    private readonly IObjectCollectionManager           _collections;

    public ObjectOrganizationService(
        ILogger<ObjectOrganizationService> logger,
        ObjectStateLock stateLock,
        ISceneItemService sceneItems,
        IObjectPersistenceState persistence,
        IObjectCollectionManager collections)
    {
        _logger      = logger;
        _stateLock   = stateLock.Value;
        _sceneItems  = sceneItems;
        _persistence = persistence;
        _collections = collections;
    }

    public ISceneHistoryAction CreateHistoryAction(string title, SceneHistoryKind kind, IReadOnlyList<SceneLayoutChange> layoutChanges,
        SceneItemHistoryChange? items = null)
        => layoutChanges.Count == 0 && items is not null
            ? new SceneItemHistoryAction(kind, items)
            : new SceneEditHistoryAction(_persistence, layoutChanges, title, kind) { Items = items };

    public SceneMutationStatus ApplySceneEdit(SceneEdit change, out IReadOnlyList<SceneItemSnapshotChange> appliedChanges)
    {
        lock (_stateLock)
        {
            appliedChanges = [];

            if (!AreValidItemChanges(change.ItemChanges))
                return SceneMutationStatus.Rejected;

            IReadOnlyList<SceneItemSnapshotChange> resolved = [];
            SceneMutationStatus status;
            SceneLayoutEdits edits = new(change.LayoutChanges);

            if (change.LayoutChanges.Count == 0)
                status = _sceneItems.ApplyChanges(change.ItemChanges, [], Resolve);
            else if (_persistence.FindConflict(edits) is null)
                status = _sceneItems.ApplyChanges<ObjectSceneDomain>(change.ItemChanges, Commit);
            else
                return SceneMutationStatus.Rejected;

            if (status.IsApplied())
                appliedChanges = resolved;

            return status;

            bool Resolve()
            {
                try
                {
                    return TryResolveAppliedChanges(change.ItemChanges, out resolved);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "could not resolve applied objects after folder change");
                    return false;
                }
            }

            SceneMutationStatus Commit(ObjectSceneDomain? owner, IReadOnlyList<SceneItemSnapshotChange> items)
            {
                if (owner is null || items.Count == 0)
                {
                    if (!Resolve())
                        return SceneMutationStatus.Rejected;

                    return _persistence.SaveChanges(edits) switch
                    {
                        PersistentMutationStatus.Success => SceneMutationStatus.Applied,
                        PersistentMutationStatus.RecoveryRequired => SceneMutationStatus.RecoveryRequired,
                        _ => SceneMutationStatus.Rejected,
                    };
                }

                SceneMutationStatus result = owner.ApplySceneEdit(items, edits);

                if (!result.IsApplied() || Resolve())
                    return result;

                return owner.ApplySceneEdit(SceneItemHistoryChanges.Reverse(items), edits.Reverse()).IsFullyApplied()
                    ? SceneMutationStatus.Rejected : SceneMutationStatus.RecoveryRequired;
            }
        }
    }

    public SceneMutationStatus AssignCollection(
        string collectionId,
        IReadOnlyList<ObjectSnapshot> snapshots,
        out IReadOnlyList<SceneItemSnapshotChange> appliedChanges)
    {
        lock (_stateLock)
        {
            appliedChanges = [];
            string normalizedCollectionId = ObjectCollectionKeyUtility.NormalizeCollectionId(collectionId);
            if (normalizedCollectionId.Length > 0
                && !_collections.TryGetCollection(normalizedCollectionId, out _))
            {
                return SceneMutationStatus.Rejected;
            }

            var changes = snapshots
                .Where(snapshot => !ObjectCollectionKeyUtility.Matches(snapshot.CollectionId, normalizedCollectionId))
                .Select(snapshot => new SceneItemSnapshotChange(snapshot, snapshot with { CollectionId = normalizedCollectionId }))
                .ToList();

            if (changes.Count == 0)
                return SceneMutationStatus.Applied;

            IReadOnlyList<SceneItemSnapshotChange> resolved = [];
            SceneMutationStatus status = _sceneItems.ApplyChanges(changes, [], () => TryResolveAppliedChanges(changes, out resolved));

            if (status.IsApplied())
                appliedChanges = resolved;

            return status;
        }
    }

    private bool TryResolveAppliedChanges(IReadOnlyList<SceneItemSnapshotChange> changes, out IReadOnlyList<SceneItemSnapshotChange> resolved)
    {
        resolved = [];
        IReadOnlyDictionary<Guid, SceneItemSnapshot>? current = null;
        SceneItemSnapshotChange[]? updated = null;
        for (int i = 0; i < changes.Count; ++i)
        {
            if (changes[i].After is not { } requested)
                continue;

            current ??= _sceneItems.GetPlacedItemsById();

            if (!current.TryGetValue(requested.Id, out var saved) || saved.GetType() != requested.GetType() || saved == changes[i].Before)
                return false;

            if (saved != requested)
            {
                updated ??= changes.ToArray();
                updated[i] = changes[i] with { After = saved };
            }
        }

        resolved = updated ?? changes;
        return true;
    }

    public SceneMutationStatus DeleteCollection(string collectionId)
    {
        SceneHistoryResult result;
        lock (_stateLock)
        {
            string normalizedCollectionId = ObjectCollectionKeyUtility.NormalizeCollectionId(collectionId);
            if (!_collections.TryGetCollection(normalizedCollectionId, out _))
            {
                return SceneMutationStatus.Rejected;
            }

            List<SceneItemSnapshotChange> changes = _sceneItems.GetStoredItems().OfType<ObjectSnapshot>()
                .Where(snapshot => ObjectCollectionKeyUtility.Matches(snapshot.CollectionId, normalizedCollectionId))
                .Select(static snapshot => new SceneItemSnapshotChange(snapshot, snapshot with { CollectionId = string.Empty }))
                .ToList();

            result = _sceneItems.ApplyStoredChanges(changes, SceneItemHistoryDependencies.Empty,
                () => _collections.TryDeleteCollection(normalizedCollectionId));
        }

        if (result.IsSuccess)
        {
            _sceneItems.ReconcileStoredChanges();
            return SceneMutationStatus.Applied;
        }

        return result.Outcome == SceneHistoryOutcome.RecoveryRequired
            ? SceneMutationStatus.RecoveryRequired : SceneMutationStatus.Rejected;
    }

    private static bool AreValidItemChanges(IReadOnlyList<SceneItemSnapshotChange> changes)
    {
        HashSet<Guid> ids = new(changes.Count);
        foreach (var change in changes)
        {
            var item = change.After ?? change.Before;

            if (item is null || item.Id == Guid.Empty || !ids.Add(item.Id) || !change.HasChange)
                return false;
        }

        return true;
    }
}

internal sealed class SceneEditHistoryAction(
    IObjectPersistenceState workspace,
    IReadOnlyList<SceneLayoutChange> layoutChanges,
    string title,
    SceneHistoryKind kind)
    : RevisionCheckedHistoryAction<long>(title, kind)
{
    internal SceneItemHistoryChange? Items { get; init; }
    protected override long Revision => Items?.HistoryRevision ?? workspace.StoredRevision;

    protected override SceneHistoryResult Check(bool apply)
    {
        if (Items?.Validate(apply) is { IsSuccess: false } failure)
            return failure;

        return CheckLayout(new(layoutChanges, apply));
    }

    protected override SceneHistoryResult ApplyCore() => Replay(apply: true);
    protected override SceneHistoryResult RevertCore() => Replay(apply: false);

    private SceneHistoryResult Replay(bool apply)
    {
        SceneLayoutEdits edits = new(layoutChanges, apply);

        if (Items is not null)
        {
            if (CheckLayout(edits) is { IsSuccess: false } conflict)
                return conflict;

            return Items.Replay<ObjectSceneDomain>(apply,
                (domain, changes) => domain?.ApplyStoredSceneEdit(changes, edits) ?? SceneMutationStatus.Rejected);
        }

        PersistentMutationStatus status = workspace.SaveChanges(edits);

        if (status == PersistentMutationStatus.Success)
            return SceneHistoryResult.Success;

        if (status == PersistentMutationStatus.Conflict)
            return SceneHistoryResult.Conflict("The layout contents changed externally or their layout was removed.").WithActionContext(Title, apply);

        if (status == PersistentMutationStatus.RecoveryRequired)
            return SceneHistoryResult.RecoveryRequired("The saved layouts could not be restored.").WithActionContext(Title, apply);

        return SceneHistoryResult.Failed("The saved change could not be applied.").WithActionContext(Title, apply);
    }

    private SceneHistoryResult CheckLayout(SceneLayoutEdits edits)
        => workspace.FindConflict(edits) is { } conflict
            ? SceneHistoryResult.Conflict(conflict.ConflictMessage).WithActionContext(Title, edits.Forward)
            : SceneHistoryResult.Success;
}
