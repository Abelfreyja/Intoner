using Intoner.Objects.Models;
using Intoner.Objects.Utils;
using Intoner.Scene;
using System.Collections.Immutable;

namespace Intoner.Objects.Runtime;

/// <summary>
/// Reads explicit and implicit folders for standalone objects and saved layouts
/// </summary>
internal interface IObjectFolderService
{
    /// <summary>
    /// Gets the explicit folders for one owner
    /// </summary>
    /// <param name="layoutId">Saved layout owner, or null for standalone folders.</param>
    /// <returns>The owner's folders, including empty folders.</returns>
    IReadOnlyList<ObjectFolderSnapshot> GetExplicitFolders(Guid? layoutId);

    /// <summary>
    /// Gets explicit folders and folders used by objects, groups, or environments for one owner
    /// </summary>
    /// <param name="layoutId">Saved layout owner, or null for standalone folders.</param>
    /// <param name="includeDisabledLayouts">Whether to include the saved contents of a disabled layout.</param>
    /// <returns>The ordered folder paths for the selected owner.</returns>
    IReadOnlyList<string> GetSceneFolders(Guid? layoutId, bool includeDisabledLayouts = false);
}

internal sealed class ObjectFolderService : IObjectFolderService
{
    private readonly Lock                    _stateLock;
    private readonly IObjectLayoutManager    _layoutManager;
    private readonly IObjectPersistenceState _persistence;

    public ObjectFolderService(
        ObjectStateLock stateLock,
        IObjectLayoutManager layoutManager,
        IObjectPersistenceState persistence)
    {
        _stateLock     = stateLock.Value;
        _layoutManager = layoutManager;
        _persistence   = persistence;
    }

    public IReadOnlyList<string> GetSceneFolders(Guid? layoutId, bool includeDisabledLayouts = false)
    {
        IReadOnlyList<ObjectFolderSnapshot> folders;
        ImmutableArray<SceneEnvironment> environments;
        IEnumerable<ObjectSceneItemSnapshot> ownerItems;

        lock (_stateLock)
        {
            ObjectLayoutSnapshot? layout = null;
            bool enabled = _persistence.IsCurrentOwner(layoutId);
            if ((!enabled && !includeDisabledLayouts) || (layoutId is Guid id && !_layoutManager.TryGetLayout(id, out layout)))
                return [];

            folders = layout?.Folders ?? _persistence.StandaloneFolders;
            environments = layout?.Environments ?? _persistence.StandaloneEnvironments;
            ownerItems = layout is not null && !enabled
                ? layout.Objects.Concat<ObjectSceneItemSnapshot>(layout.Groups)
                : _persistence.GetPersistedSnapshots(layoutId).Concat<ObjectSceneItemSnapshot>(_persistence.GetPersistedGroups(layoutId));
        }

        return ObjectFolderUtility.ExpandFolders(folders.Select(static folder => folder.Path)
            .Concat(ObjectFolderUtility.GetFolderPaths(ownerItems, environments)));
    }

    public IReadOnlyList<ObjectFolderSnapshot> GetExplicitFolders(Guid? layoutId)
    {
        lock (_stateLock)
        {
            if (!layoutId.HasValue)
            {
                return _persistence.StandaloneFolders;
            }

            return _layoutManager.IsLayoutEnabled(layoutId.Value)
                && _layoutManager.TryGetLayout(layoutId.Value, out ObjectLayoutSnapshot layout)
                    ? layout.Folders
                    : [];
        }
    }
}
