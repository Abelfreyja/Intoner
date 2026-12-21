using Intoner.Objects.Library;
using Intoner.Objects.Models;
using Intoner.Objects.Utils;
using Intoner.Scene;
using System.Collections.Immutable;

namespace Intoner.Objects.UI;

internal enum PrefabPlacementContainer
{
    Group,
    Folder,
}

internal sealed partial class SceneEditorCommands
{
    internal bool TryGetPrefabSaveContext(int memberCount, out SceneCreationContext context)
    {
        context = _sceneView.GetCurrentLocationContext();
        return memberCount > 0 && context.IsAssigned;
    }

    internal bool TrySavePlacedGroupToLibrary(Guid groupId, string name, SceneCreationContext expectedContext)
    {
        SceneCreationContext context = _sceneView.GetCurrentLocationContext();
        SceneGroupSnapshot? group = _sceneView.GetPlacedGroups().FirstOrDefault(snapshot => snapshot.Id == groupId);

        if (!context.HasSameLocation(expectedContext) || group is null)
        {
            return false;
        }

        var members = _sceneView.GetPlacedObjectSnapshots().Where(snapshot => snapshot.GroupId == groupId).ToArray();
        return TrySavePrefab(name, new(context, members));
    }

    internal bool TrySavePlacedFolderToLibrary(Guid? layoutId, string folderPath, string name, SceneCreationContext expectedContext)
    {
        SceneCreationContext context = _sceneView.GetCurrentLocationContext();

        if (!context.HasSameLocation(expectedContext))
        {
            return false;
        }

        string path = ObjectFolderUtility.SanitizeFolderPath(folderPath);
        var objects = _sceneView.GetPlacedObjectSnapshots()
            .Where(item => item.LayoutId == layoutId && ObjectFolderUtility.IsSameOrDescendant(item.FolderPath, path))
            .ToArray();

        return TrySavePrefab(name, new(context, objects)
        {
            Environments = ObjectFolderUtility.EnvironmentsInFolder(_sceneView.GetPlacedEnvironments(layoutId), path).ToImmutableArray(),
            Color = ObjectFolderUtility.GetFolderColorValue(_objectFolderService.GetExplicitFolders(layoutId), path),
        });
    }

    private bool TrySavePrefab(string name, ObjectLibraryPrefabSource source)
        => !source.IsEmpty && _objectLibrary.TryCreatePrefab(name, source, parentFolderId: null, out _);

    internal bool TryPlaceEnvironment(SceneEnvironment environment, (Guid? LayoutId, string FolderPath) destination)
    {
        SceneCreationContext context = _sceneView.GetCurrentLocationContext();

        if (!context.IsAssigned)
            return false;

        _interaction.CommitPendingHistory();
        var before = _sceneView.CaptureContent([destination.LayoutId]);
        ObjectSceneContent content = new() { Environments = [environment.CopyTo(context, destination.FolderPath)] };
        return PlaceContent(destination.LayoutId, before, content, SceneHistoryKind.Create, $"Place {environment.Name}");
    }

    internal bool TryPlacePrefab(string name, ObjectLibraryPrefabSource source,
        (Guid? LayoutId, string FolderPath) destination, PrefabPlacementContainer container)
    {
        SceneCreationContext context = _sceneView.GetCurrentLocationContext();
        var objects = source.Objects;

        if (!Enum.IsDefined(container) || source.IsEmpty || objects.Count > 0 && !CanGroupItems(objects)
            || source.Environments.Count > 0 && (container == PrefabPlacementContainer.Group || !context.IsAssigned))
            return false;

        _interaction.CommitPendingHistory();

        if (container == PrefabPlacementContainer.Group)
        {
            SceneGroupSnapshot group = CreateGroup(destination.LayoutId, destination.FolderPath, context, objects, name);
            IReadOnlyList<SceneItemSnapshot> after = [.. objects.Select(snapshot =>
                ObjectOrganizationUtility.WithGroup(snapshot, group) with { LayoutId = destination.LayoutId, CreatedIn = context }), group];
            return _historyCoordinator.TryApplySceneChanges(SceneHistoryKind.Create, $"Place {group.Name}", [], after, [group.Id]);
        }

        SceneContentState before = _sceneView.CaptureContent([destination.LayoutId]);
        string folderName = ObjectFolderUtility.SanitizeFolderPath(name);

        if (folderName.Length == 0)
            folderName = "Prefab";

        string folderPath = ObjectFolderUtility.ResolveAvailableFolderPath(
            ObjectFolderUtility.CombineFolderPath(destination.FolderPath, folderName),
            _sceneView.GetDestinationFolders(destination.LayoutId));
        ObjectSceneContent content = new()
        {
            Folders = [new(folderPath, source.Color)],
            Objects = objects.Select(snapshot => snapshot with
                { LayoutId = destination.LayoutId, FolderPath = folderPath, CreatedIn = context }).ToImmutableArray(),
            Environments = source.Environments.Select(preset => preset.CopyTo(context, folderPath)).ToImmutableArray(),
        };
        return PlaceContent(destination.LayoutId, before, content, SceneHistoryKind.Create, $"Place {name}");
    }
}
