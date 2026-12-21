using Intoner.Objects.Models;
using Intoner.Scene;
using System.Collections.Immutable;

namespace Intoner.Objects.Runtime;

/// <summary>
/// Provides read only object queries across multiple states.
/// </summary>
internal interface IObjectSceneView
{
    /// <summary> captures the requested layouts or the active workspace </summary>
    /// <param name="owners">A null entry selects unassigned.</param>
    /// <param name="includeItems">Include object and group snapshots for commands working on folder contents.</param>
    SceneContentState CaptureContent(IEnumerable<Guid?>? owners = null, bool includeItems = false);

    /// <summary>
    /// Gets the currently active object snapshots.
    /// </summary>
    /// <returns>The active object snapshots.</returns>
    IReadOnlyList<ObjectSnapshot> GetObjectSnapshots();

    /// <summary>
    /// Gets all persisted local object snapshots.
    /// </summary>
    /// <returns>The persisted local object snapshots.</returns>
    IReadOnlyList<ObjectSnapshot> GetPlacedObjectSnapshots();

    /// <summary>
    /// Gets flat editing groups owned by the current persistent workspace.
    /// </summary>
    IReadOnlyList<SceneGroupSnapshot> GetPlacedGroups();

    /// <summary>
    /// Gets explicit folders and folders used by placed objects, groups, or environments.
    /// </summary>
    /// <param name="layoutId">Enabled layout id, or null for standalone folders.</param>
    /// <returns>The ordered folder paths for this owner.</returns>
    IReadOnlyList<string> GetPlacedFolders(Guid? layoutId);

    /// <summary>
    /// Gets the available destination folders, including those in a disabled layout.
    /// </summary>
    /// <param name="layoutId">Saved layout id, or null for standalone folders.</param>
    /// <returns>The ordered folder paths for this owner.</returns>
    IReadOnlyList<string> GetDestinationFolders(Guid? layoutId);

    /// <summary>
    /// Gets the destination for new objects, or null for standalone storage.
    /// </summary>
    Guid? GetCreationLayoutId();

    /// <summary>
    /// Gets persisted standalone objects that are not part of a layout.
    /// </summary>
    /// <returns>The standalone object snapshots.</returns>
    IReadOnlyList<ObjectSnapshot> GetStandaloneObjectSnapshots();

    /// <summary>
    /// Gets the environments in one enabled layout or standalone storage.
    /// </summary>
    /// <param name="layoutId">Enabled layout id, or null for standalone environments.</param>
    /// <returns>The stored environments, or an empty list for a disabled or missing layout.</returns>
    ImmutableArray<SceneEnvironment> GetPlacedEnvironments(Guid? layoutId);

    /// <summary>
    /// Gets the current bounds snapshots for active objects.
    /// </summary>
    /// <returns>The active object bounds snapshots.</returns>
    IReadOnlyList<ObjectBoundsSnapshot> GetObjectBoundsSnapshots();

    /// <summary>
    /// Gets the runtime state snapshots for the composed object scene.
    /// </summary>
    /// <returns>The runtime state snapshots.</returns>
    IReadOnlyList<ObjectRuntimeStateSnapshot> GetRuntimeStateSnapshots();

    /// <summary>
    /// Gets the current creation context for new local objects.
    /// </summary>
    /// <returns>The current object creation context.</returns>
    SceneCreationContext GetCurrentLocationContext();

    /// <summary>
    /// Gets the full composed-scene revision.
    /// </summary>
    /// <returns>The current scene revision.</returns>
    long GetSceneRevision();

    /// <summary>
    /// Gets the persistent scene revision for standalone objects and enabled layouts.
    /// </summary>
    /// <returns>The current persistent scene revision.</returns>
    long GetPersistentSceneRevision();

    /// <summary>
    /// Checks whether any persisted local objects or layouts exist.
    /// </summary>
    /// <returns>true when any persisted local object state exists.</returns>
    bool HasPersistedObjects();

    /// <summary>
    /// Tries to resolve one persisted local object snapshot.
    /// </summary>
    /// <param name="id">The object id.</param>
    /// <param name="snapshot">The resolved persisted object snapshot when found.</param>
    /// <returns>true when the object exists in persisted local state.</returns>
    bool TryGetPersistedObjectSnapshot(Guid id, out ObjectSnapshot snapshot);

    /// <summary>
    /// Tries to resolve one object from the current persistent scene.
    /// </summary>
    /// <param name="id">The object id.</param>
    /// <param name="snapshot"> the resolved standalone or enabled layout snapshot when found </param>
    /// <returns>true when the current persistent scene contains the object.</returns>
    bool TryGetPersistentSceneObjectSnapshot(Guid id, out ObjectSnapshot snapshot);

    /// <summary>
    /// Tries to resolve one scene object snapshot from the composed scene.
    /// </summary>
    /// <param name="id">The object id.</param>
    /// <param name="snapshot">The resolved scene object snapshot when found.</param>
    /// <returns>true when the scene contains that object.</returns>
    bool TryGetSceneObjectSnapshot(Guid id, out ObjectSnapshot snapshot);

    /// <summary>
    /// Tries to resolve one runtime state snapshot.
    /// </summary>
    /// <param name="id">The object id.</param>
    /// <param name="snapshot">The resolved runtime state snapshot when found.</param>
    /// <returns>true when the scene contains that object.</returns>
    bool TryGetRuntimeStateSnapshot(Guid id, out ObjectRuntimeStateSnapshot snapshot);
}

internal sealed class ObjectSceneView : IObjectSceneView
{
    private readonly IObjectScene                  _scene;
    private readonly IObjectSceneSnapshotResolver  _snapshotResolver;
    private readonly IObjectFolderService          _objectFolderService;
    private readonly IObjectPersistenceState       _persistenceState;
    private readonly IObjectRevisionTracker        _revisionTracker;
    private readonly ISceneLocationService         _locationService;

    public ObjectSceneView(
        IObjectScene scene,
        IObjectSceneSnapshotResolver snapshotResolver,
        IObjectFolderService objectFolderService,
        IObjectPersistenceState persistenceState,
        IObjectRevisionTracker revisionTracker,
        ISceneLocationService locationService)
    {
        _scene = scene;
        _snapshotResolver = snapshotResolver;
        _objectFolderService = objectFolderService;
        _persistenceState = persistenceState;
        _revisionTracker = revisionTracker;
        _locationService = locationService;
    }

    public SceneContentState CaptureContent(IEnumerable<Guid?>? owners = null, bool includeItems = false)
        => _persistenceState.CaptureContent(owners, includeItems);

    public IReadOnlyList<ObjectSnapshot> GetObjectSnapshots()
        => _scene.GetObjectSnapshots();

    public IReadOnlyList<SceneGroupSnapshot> GetPlacedGroups()
        => _persistenceState.GetPersistedGroups();

    public IReadOnlyList<ObjectSnapshot> GetPlacedObjectSnapshots()
        => _persistenceState.GetPersistedSnapshots();

    public IReadOnlyList<string> GetPlacedFolders(Guid? layoutId)
        => _objectFolderService.GetSceneFolders(layoutId);

    public IReadOnlyList<string> GetDestinationFolders(Guid? layoutId)
        => _objectFolderService.GetSceneFolders(layoutId, includeDisabledLayouts: true);

    public Guid? GetCreationLayoutId()
        => _persistenceState.TryGetCreationLayout(out ObjectLayoutSnapshot layout) ? layout.Id : null;

    public IReadOnlyList<ObjectSnapshot> GetStandaloneObjectSnapshots()
        => _persistenceState.GetStandaloneSnapshots();

    public ImmutableArray<SceneEnvironment> GetPlacedEnvironments(Guid? layoutId)
        => _persistenceState.GetEnvironments(layoutId);

    public IReadOnlyList<ObjectBoundsSnapshot> GetObjectBoundsSnapshots()
        => _scene.GetBoundsSnapshots();

    public IReadOnlyList<ObjectRuntimeStateSnapshot> GetRuntimeStateSnapshots()
        => _scene.GetRuntimeStateSnapshots(_snapshotResolver.GetSceneSnapshots());

    public SceneCreationContext GetCurrentLocationContext()
        => _locationService.GetCurrentCreationContext();

    public long GetSceneRevision()
        => _revisionTracker.GetSceneRevision();

    public long GetPersistentSceneRevision()
        => _revisionTracker.GetPersistentSceneRevision();

    public bool HasPersistedObjects()
        => _persistenceState.HasPersistedObjects();

    public bool TryGetPersistedObjectSnapshot(Guid id, out ObjectSnapshot snapshot)
        => _persistenceState.TryGetPersistedSnapshot(id, out snapshot);

    public bool TryGetPersistentSceneObjectSnapshot(Guid id, out ObjectSnapshot snapshot)
        => _persistenceState.TryGetCurrentPersistedSnapshot(id, out snapshot);

    public bool TryGetSceneObjectSnapshot(Guid id, out ObjectSnapshot snapshot)
    {
        if (_scene.TryGetObjectSnapshot(id, out snapshot))
        {
            return true;
        }

        return _snapshotResolver.TryGetSceneSnapshot(id, out snapshot);
    }

    public bool TryGetRuntimeStateSnapshot(Guid id, out ObjectRuntimeStateSnapshot snapshot)
        => _scene.TryGetRuntimeStateSnapshot(id, _snapshotResolver.GetSceneSnapshots(), out snapshot);
}
