using Intoner.Objects.Models;
using Intoner.Objects.Utils;
using Intoner.Scene;
using System.Collections.Immutable;

namespace Intoner.Objects.Runtime;

/// <summary> captures and replays stored workspace changes for layout history </summary>
internal interface IObjectWorkspaceHistoryReplay
{
    /// <summary> gets content and dependency versions for cached validation </summary>
    ObjectWorkspaceHistoryVersion GetVersion();

    /// <summary> captures saved owners, standalone content and workspace selection </summary>
    ObjectWorkspaceHistoryState CaptureState();

    /// <summary> checks a recorded change without changing saved state </summary>
    SceneHistoryResult Check(ObjectWorkspaceHistoryChange change);

    /// <summary> replays the change and retains the highest observed layout revisions </summary>
    SceneHistoryResult Apply(ObjectWorkspaceHistoryChange change, Dictionary<Guid, long> revisionFloors);
}

internal sealed class ObjectWorkspaceHistoryReplay : IObjectWorkspaceHistoryReplay
{
    private readonly Lock                    _stateLock;
    private readonly IObjectLayoutManager    _layoutManager;
    private readonly IObjectPersistenceState _persistenceState;
    private readonly IObjectIdentityService  _objectIdentityService;
    private readonly IObjectRevisionTracker  _revisionTracker;
    private readonly IObjectSceneState       _sceneState;

    public ObjectWorkspaceHistoryReplay(
        ObjectStateLock stateLock,
        IObjectLayoutManager layoutManager,
        IObjectPersistenceState persistenceState,
        IObjectIdentityService objectIdentityService,
        IObjectRevisionTracker revisionTracker,
        IObjectSceneState sceneState)
    {
        _stateLock             = stateLock.Value;
        _layoutManager         = layoutManager;
        _persistenceState      = persistenceState;
        _objectIdentityService = objectIdentityService;
        _revisionTracker       = revisionTracker;
        _sceneState            = sceneState;
    }

    public ObjectWorkspaceHistoryVersion GetVersion()
    {
        lock (_stateLock)
        {
            return new ObjectWorkspaceHistoryVersion(unchecked(_revisionTracker.GetPersistentSceneRevision() + _revisionTracker.GetSavedLayoutsRevision()), _objectIdentityService.Revision);
        }
    }

    public ObjectWorkspaceHistoryState CaptureState()
    {
        lock (_stateLock)
        {
            return new ObjectWorkspaceHistoryState(_layoutManager.GetLayouts().ToImmutableArray(),
                _persistenceState.CaptureStandaloneContent(),
                _layoutManager.GetEnabledLayouts().Select(static layout => layout.Id).ToImmutableArray(),
                _layoutManager.GetCreationLayoutId());
        }
    }

    public SceneHistoryResult Check(ObjectWorkspaceHistoryChange change)
    {
        lock (_stateLock)
        {
            return PrepareHistoryChange(change, CaptureState(), null, out _);
        }
    }

    public SceneHistoryResult Apply(ObjectWorkspaceHistoryChange change, Dictionary<Guid, long> revisionFloors)
    {
        lock (_stateLock)
        {
            ObjectWorkspaceHistoryState current = CaptureState();
            TrackRevisions(current.Layouts, revisionFloors);
            SceneHistoryResult validation = PrepareHistoryChange(change, current, revisionFloors, out ObjectWorkspaceHistoryState? prepared);

            if (!validation.IsSuccess)
            {
                return validation;
            }

            ObjectWorkspaceHistoryState next = prepared!;
            PersistentMutationStatus status = _layoutManager.ReplaceStoredLayouts(next.Layouts, next.EnabledLayoutIds, next.CreationLayoutId);

            if (status != PersistentMutationStatus.Success)
            {
                return status == PersistentMutationStatus.RecoveryRequired
                    ? SceneHistoryResult.RecoveryRequired("Layout storage could not be restored after a failed history operation.")
                    : SceneHistoryResult.Failed("The layout change could not be saved.");
            }

            if (change.Standalone.HasChange)
                _persistenceState.RestoreStandaloneContent(next.Standalone, change.Standalone.ItemsChanged);

            TrackRevisions(next.Layouts, revisionFloors);
            bool currentChanged = change.SelectionChanged || change.Standalone.HasChange
                || change.Layouts.Any(transition => transition.Content.HasChange
                    && (current.EnabledLayoutIds.Contains(transition.Id) || next.EnabledLayoutIds.Contains(transition.Id)));

            if (currentChanged)
            {
                _revisionTracker.Increment(persistentChanged: true);
                _sceneState.MarkNeedsRefresh();
            }

            return SceneHistoryResult.Success;
        }
    }

    private SceneHistoryResult PrepareHistoryChange(ObjectWorkspaceHistoryChange change, ObjectWorkspaceHistoryState current,
        IReadOnlyDictionary<Guid, long>? revisionFloors, out ObjectWorkspaceHistoryState? prepared)
    {
        var validation = change.Resolve(current, revisionFloors, out prepared);

        if (!validation.IsSuccess)
            return validation;

        var standalone = prepared!.Standalone;
        var nextLayouts = prepared.Layouts;

        if (!SceneGroupUtility.TryValidateOwner(null, standalone.Objects, standalone.Groups, out _)
            || nextLayouts.Any(layout => !SceneGroupUtility.TryValidateOwner(layout.Id, layout.Objects, layout.Groups, out _)))
        {
            return SceneHistoryResult.Failed("The recorded layout ownership or group membership is invalid.");
        }

        ObjectSnapshot[] allObjects = [.. standalone.Objects, .. nextLayouts.SelectMany(static layout => layout.Objects)];
        SceneGroupSnapshot[] allGroups = [.. standalone.Groups, .. nextLayouts.SelectMany(static layout => layout.Groups)];

        if (!_objectIdentityService.TryValidatePersistentSceneReplacement(allObjects,
                current.Layouts.Select(static layout => layout.Id).ToHashSet(), out _, allGroups))
        {
            return SceneHistoryResult.Conflict("An object identity is now owned by another source.");
        }

        return SceneHistoryResult.Success;
    }

    private static void TrackRevisions(IReadOnlyList<ObjectLayoutSnapshot> layouts, Dictionary<Guid, long> revisionFloors)
    {
        if (revisionFloors.Count == 0)
        {
            return;
        }

        foreach (ObjectLayoutSnapshot layout in layouts)
        {
            if (revisionFloors.TryGetValue(layout.Id, out long previous))
            {
                revisionFloors[layout.Id] = Math.Max(previous, layout.Revision);
            }
        }
    }
}
