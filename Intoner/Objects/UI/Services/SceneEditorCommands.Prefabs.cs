using Intoner.Objects.Models;
using Intoner.Objects.Utils;
using Intoner.Scene;

namespace Intoner.Objects.UI;

internal enum PrefabPlacementContainer
{
    Group,
    Folder,
}

internal sealed partial class SceneEditorCommands
{
    internal bool TryGetPrefabSaveContext(int objectCount, out SceneCreationContext context)
    {
        context = _sceneView.GetCurrentLocationContext();
        return objectCount > 0 && context.IsAssigned;
    }

    internal bool TrySavePlacedGroupToLibrary(Guid groupId, string name, SceneCreationContext expectedContext)
    {
        SceneCreationContext context = _sceneView.GetCurrentLocationContext();
        SceneGroupSnapshot? group = _sceneView.GetPlacedGroups().FirstOrDefault(snapshot => snapshot.Id == groupId);

        if (!context.HasSameLocation(expectedContext) || group is null)
        {
            return false;
        }

        ObjectSnapshot[] members = _sceneView.GetPlacedObjectSnapshots().Where(snapshot => snapshot.GroupId == groupId).ToArray();
        return members.Length > 0 && _objectLibrary.TryCreatePrefab(name, string.Empty, context, members, parentFolderId: null, out _);
    }

    internal bool TrySavePlacedFolderToLibrary(Guid? layoutId, string folderPath, string name, SceneCreationContext expectedContext)
    {
        SceneCreationContext context = _sceneView.GetCurrentLocationContext();

        if (!context.HasSameLocation(expectedContext))
        {
            return false;
        }

        string normalizedFolderPath = ObjectFolderUtility.SanitizeFolderPath(folderPath);
        IReadOnlyList<ObjectSnapshot> snapshots = _sceneView.GetPlacedObjectSnapshots()
            .Where(snapshot => snapshot.LayoutId == layoutId && ObjectFolderUtility.IsSameOrDescendant(snapshot.FolderPath, normalizedFolderPath))
            .ToArray();

        if (snapshots.Count == 0)
        {
            return false;
        }

        ObjectFolderSceneState folderState = _objectFolderService.CaptureSceneState();
        IReadOnlyList<ObjectFolderSnapshot> folders = ObjectFolderSceneStateUtility.GetFolders(folderState, layoutId);
        string color = folders.FirstOrDefault(folder => string.Equals(
            folder.Path, normalizedFolderPath, StringComparison.OrdinalIgnoreCase))?.Color ?? string.Empty;
        return _objectLibrary.TryCreatePrefab(
            name,
            color,
            context,
            snapshots,
            parentFolderId: null,
            out _);
    }

    internal bool TryPlacePrefab(string name, IReadOnlyList<ObjectSnapshot> objects,
        PrefabPlacementContainer container, string folderColor = "")
    {
        if (!CanGroupItems(objects) || !Enum.IsDefined(container))
            return false;

        ObjectSnapshot first = objects[0];
        SceneCreationContext context = _sceneView.GetCurrentLocationContext();
        _interaction.CommitPendingHistory();
        if (container == PrefabPlacementContainer.Group)
        {
            SceneGroupSnapshot group = CreateGroup(first.LayoutId, first.FolderPath, context, objects, name);
            IReadOnlyList<SceneItemSnapshot> after = [.. objects.Select(snapshot =>
                ObjectOrganizationUtility.WithGroup(snapshot, group) with { CreatedIn = context }), group];
            return _historyCoordinator.TryApplySceneChanges(SceneHistoryKind.Create, $"Place {group.Name}", [], after, [group.Id]);
        }

        ObjectFolderSceneState beforeFolders = _objectFolderService.CaptureSceneState();
        string folderName = ObjectFolderUtility.SanitizeFolderPath(name);
        if (folderName.Length == 0)
            folderName = "Prefab";
        string folderPath = ObjectFolderUtility.ResolveAvailableFolderPath(
            ObjectFolderUtility.CombineFolderPath(first.FolderPath, folderName),
            _sceneView.GetPlacedFolders(first.LayoutId).Concat(
                ObjectFolderSceneStateUtility.GetFolders(beforeFolders, first.LayoutId).Select(static folder => folder.Path)));
        ObjectFolderSceneState afterFolders = ObjectFolderSceneStateUtility.AddFolders(
            beforeFolders, first.LayoutId, [new ObjectFolderSnapshot(folderPath, folderColor)]);
        ObjectSnapshot[] members = objects.Select(snapshot => snapshot with
            { FolderPath = folderPath, CreatedIn = context }).ToArray();

        return _historyCoordinator.TryApplyFolderChange(SceneHistoryKind.Create, $"Place {name}", [], members, beforeFolders, afterFolders,
            members.Select(static snapshot => snapshot.Id).ToArray(), _interaction.CaptureSelection());
    }
}
