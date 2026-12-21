using Intoner.Objects.Api;
using Intoner.Objects.Library;
using Intoner.Objects.Models;
using Intoner.Objects.Runtime;
using Intoner.Objects.UI.Services;
using Intoner.Objects.Utils;
using Intoner.Scene;
using Microsoft.Extensions.Logging;
using System.Collections.Immutable;
using ObjectPasteDestination = Intoner.Objects.Api.ObjectPasteDestination;

namespace Intoner.Objects.UI;

internal sealed partial class SceneEditorCommands
{
    private readonly IObjectSceneView             _sceneView;
    private readonly IObjectFolderService         _objectFolderService;
    private readonly IObjectLibrary               _objectLibrary;
    private readonly IObjectClipboardService      _objectClipboard;
    private readonly IHistoryCoordinator          _historyCoordinator;
    private readonly IScenePlacementService       _scenePlacementService;
    private readonly ISceneLocationService        _sceneLocationService;
    private readonly EditorInteraction            _interaction;
    private readonly ILogger<SceneEditorCommands> _logger;

    public SceneEditorCommands(
        IObjectSceneView sceneView,
        IObjectFolderService objectFolderService,
        IObjectClipboardService objectClipboard,
        IHistoryCoordinator historyCoordinator,
        IScenePlacementService scenePlacementService,
        ISceneLocationService sceneLocationService,
        EditorInteraction interaction,
        ILogger<SceneEditorCommands> logger,
        IObjectLibrary objectLibrary)
    {
        _sceneView                 = sceneView;
        _objectFolderService       = objectFolderService;
        _objectLibrary             = objectLibrary;
        _objectClipboard           = objectClipboard;
        _historyCoordinator        = historyCoordinator;
        _scenePlacementService     = scenePlacementService;
        _sceneLocationService      = sceneLocationService;
        _interaction               = interaction;
        _logger                    = logger;
    }

    internal bool CopyPlacedFolder(Guid? layoutId, string folderPath, bool cut)
    {
        _interaction.CommitPendingHistory();
        SceneContentState before = _sceneView.CaptureContent([layoutId], includeItems: true);
        var items = before.GetFolderItems(layoutId, folderPath);

        if (!before.ContainsOwner(layoutId)
            || cut && ObjectFolderUtility.EnvironmentsInFolder(before[layoutId].Environments, folderPath).Any(static preset => preset.Locked)
            || !_objectClipboard.CopyFolder(layoutId, folderPath, items, before))
        {
            return false;
        }

        if (!cut)
            return true;

        SceneContentState after = ObjectFolderEdits.RemoveFolderSubtree(before, layoutId, folderPath);
        SceneEdit change = new(SceneLayoutChange.Between(before, after))
        {
            ItemChanges = items.Select(static item => new SceneItemSnapshotChange(item, null)).ToArray(),
        };
        return _historyCoordinator.TryApplySceneEdit(SceneHistoryKind.Remove, "Cut Folder", change, SceneSelectionSnapshot.Empty);
    }

    internal bool PasteObjectsFromClipboard(ObjectPasteDestination destination)
        => PasteObjectsFromClipboard(_sceneView.GetCreationLayoutId(), destination);

    internal bool PasteObjectsFromClipboard(Guid? layoutId, ObjectPasteDestination destination)
    {
        _historyCoordinator.CommitPendingInspectorEdits();
        SceneContentState before = _sceneView.CaptureContent([layoutId]);
        if (!TryReadClipboardImport(layoutId, destination, out ObjectTransferImport import))
        {
            return false;
        }

        return PlaceContent(layoutId, before, import, SceneHistoryKind.Import, ResolvePasteHistoryTitle(import, destination));
    }

    private bool PlaceContent(Guid? layoutId, SceneContentState before, ObjectSceneContent content,
        SceneHistoryKind kind, string title)
    {
        var change = SceneEdit.Place(before, layoutId, content);
        var selection = _interaction.Selection.ForPlacement(layoutId, content);
        return _historyCoordinator.TryApplySceneEdit(kind, title, change, selection);
    }

    internal bool CanPasteSceneItems => _objectClipboard.CanPasteObjects();

    internal bool CopySelection(IReadOnlyList<SceneItemSnapshot> items, bool cut)
    {
        if (items.Count == 0 && _interaction.Selection.Environments.Count > 0)
            return cut ? RemoveSelectedEnvironments(cut: true) : CopyEnvironments();

        return _objectClipboard.CopyObjects(items) && (!cut || _historyCoordinator.TryRemoveSceneItems(items));
    }

    internal bool CopyEnvironments(SceneEnvironmentEdit? lockedRow = null)
        => CopyEnvironmentEntries(PrepareEnvironmentAction(lockedRow));

    internal ImmutableArray<SceneEnvironmentEdit> PrepareEnvironmentAction(SceneEnvironmentEdit? lockedRow = null)
    {
        _interaction.CommitPendingHistory();
        return lockedRow is { } row ? [row] : _interaction.Selection.Environments.Resolve(_sceneView).Entries;
    }

    internal bool RemoveSelectedEnvironments(bool cut = false)
    {
        var targets = CaptureEnvironmentSelection(out var before);
        if (targets.IsEmpty || cut && !CopyEnvironmentEntries(targets))
            return false;

        var after = before.RemoveEnvironments(targets);
        string title = ResolveEnvironmentActionTitle(cut ? "Cut" : "Delete", targets.Length);

        return _historyCoordinator.TryApplySceneEdit(SceneHistoryKind.Remove, title, new(SceneLayoutChange.Between(before, after)), SceneSelectionSnapshot.Empty);
    }

    private bool CopyEnvironmentEntries(IReadOnlyList<SceneEnvironmentEdit> targets)
        => targets.Count > 0 && _objectClipboard.CopyEnvironments(targets.Select(static edit => edit.Before).ToArray());

    internal bool DuplicateEnvironments(SceneEnvironmentEdit? lockedRow = null)
    {
        var targets = CaptureEnvironmentSelection(out var before, lockedRow);
        if (targets.IsEmpty)
            return false;

        var after = before.DuplicateEnvironments(targets, out var copies);
        string title = ResolveEnvironmentActionTitle("Duplicate", copies.Length);
        var selectionAfter = lockedRow.HasValue ? null : SceneSelectionSnapshot.ForEnvironments(copies);
        return _historyCoordinator.TryApplySceneEdit(SceneHistoryKind.Create, title, new(SceneLayoutChange.Between(before, after)), selectionAfter);
    }

    internal bool MoveSelectedEnvironments(Guid? destination, string folder)
    {
        var targets = CaptureEnvironmentSelection(out var before, lockedRow: null, destination);
        if (targets.IsEmpty || !before.ContainsOwner(destination))
            return false;

        var (after, ids) = before.MoveEnvironments(targets, destination, folder);
        var selection = SceneSelectionSnapshot.ForEnvironments(ids.Select(id => (destination, id)));
        string title = ResolveEnvironmentActionTitle("Move", targets.Length);
        return _historyCoordinator.TryApplySceneEdit(SceneHistoryKind.Organization, title, new(SceneLayoutChange.Between(before, after)), selection);
    }

    private ImmutableArray<SceneEnvironmentEdit> CaptureEnvironmentSelection(out SceneContentState state,
        SceneEnvironmentEdit? lockedRow = null, params Guid?[] destinations)
    {
        _interaction.CommitPendingHistory();
        if (lockedRow is { } row)
        {
            state = _sceneView.CaptureContent([row.LayoutId]);
            return state[row.LayoutId].Environments.Contains(row.Before) ? [row] : [];
        }

        var rows = _interaction.Selection.Environments.Ids;
        var captured = _sceneView.CaptureContent(rows.Select(static row => row.LayoutId).Concat(destinations));
        state = captured;
        var selection = new EnvironmentSelection(rows, owner => captured[owner].Environments);
        return selection.Complete.Entries;
    }

    private static string ResolveEnvironmentActionTitle(string action, int count)
        => $"{action} {(count == 1 ? "Environment" : "Environments")}";

    private bool TryReadClipboardImport(Guid? layoutId, ObjectPasteDestination destination, out ObjectTransferImport import)
        => _objectClipboard.TryPasteObjects(_sceneView.GetCurrentLocationContext(), layoutId,
            _sceneView.GetDestinationFolders(layoutId), destination, out import);

    private static string ResolvePasteHistoryTitle(
        ObjectTransferImport import,
        ObjectPasteDestination destination)
    {
        if (import.IsFolderTransfer && destination.Kind == ObjectPasteDestinationKind.KeepOrganization)
        {
            return "Paste Folder";
        }

        if (import.Environments.Length > 0 && import.Objects.Count == 0 && import.Groups.Count == 0)
            return ResolveEnvironmentActionTitle("Paste", import.Environments.Length);

        return import.Objects.Count == 1 ? "Paste Object" : "Paste Objects";
    }

    internal bool TryCreateFolderWithHistory(Guid? layoutId, string folderPath)
    {
        var sanitizedFolderPath = ObjectFolderUtility.SanitizeFolderPath(folderPath);
        if (string.IsNullOrEmpty(sanitizedFolderPath)
            || _sceneView.GetPlacedFolders(layoutId).Contains(sanitizedFolderPath, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        var beforeState = _sceneView.CaptureContent([layoutId]);
        var afterState = ObjectFolderEdits.AddFolder(beforeState, layoutId, sanitizedFolderPath);
        return _historyCoordinator.TryApplySceneEdit(SceneHistoryKind.Organization, "Create Folder", new(SceneLayoutChange.Between(beforeState, afterState)));
    }

    internal bool TryRenameFolderWithHistory(Guid? layoutId, string sourceFolderPath, string nextFolderPath)
    {
        var sanitizedSourceFolderPath = ObjectFolderUtility.SanitizeFolderPath(sourceFolderPath);
        var sanitizedNextFolderPath = ObjectFolderUtility.SanitizeFolderPath(nextFolderPath);
        if (string.IsNullOrEmpty(sanitizedSourceFolderPath)
            || string.IsNullOrEmpty(sanitizedNextFolderPath)
            || ObjectFolderUtility.IsSameOrDescendant(sanitizedNextFolderPath, sanitizedSourceFolderPath)
            || _sceneView.GetPlacedFolders(layoutId).Contains(sanitizedNextFolderPath, StringComparer.OrdinalIgnoreCase))
        {
            return false;
        }

        var before = _sceneView.CaptureContent([layoutId], includeItems: true);
        var change = SceneEdit.RenameFolder(before, layoutId, sanitizedSourceFolderPath, sanitizedNextFolderPath);
        return _historyCoordinator.TryApplySceneEdit(SceneHistoryKind.Organization, "Rename Folder", change);
    }

    internal bool TryDissolveFolderWithHistory(Guid? layoutId, string folderPath)
    {
        var sanitizedFolderPath = ObjectFolderUtility.SanitizeFolderPath(folderPath);
        if (string.IsNullOrEmpty(sanitizedFolderPath))
        {
            return false;
        }

        var before = _sceneView.CaptureContent([layoutId], includeItems: true);
        IReadOnlyDictionary<string, string> pathMap = ObjectFolderUtility.CreateDissolveFolderPathMap(
            sanitizedFolderPath,
            _sceneView.GetPlacedFolders(layoutId));
        var change = SceneEdit.DissolveFolder(before, layoutId, sanitizedFolderPath, pathMap);
        return _historyCoordinator.TryApplySceneEdit(SceneHistoryKind.Organization, "Dissolve Folder", change);
    }

    internal bool TrySetFolderColorWithHistory(Guid? layoutId, string folderPath, string colorValue)
    {
        var sanitizedFolderPath = ObjectFolderUtility.SanitizeFolderPath(folderPath);
        if (string.IsNullOrEmpty(sanitizedFolderPath))
        {
            return false;
        }

        var sanitizedColorValue = ObjectFolderUtility.SanitizeFolderColorValue(colorValue);
        var beforeState = _sceneView.CaptureContent([layoutId]);
        var afterState = ObjectFolderEdits.SetFolderColor(beforeState, layoutId, sanitizedFolderPath, sanitizedColorValue);
        var title = string.IsNullOrEmpty(sanitizedColorValue)
            ? "Clear Folder Color"
            : "Set Folder Color";
        return _historyCoordinator.TryApplySceneEdit(SceneHistoryKind.Organization, title, new(SceneLayoutChange.Between(beforeState, afterState)));
    }

    internal bool TrySetObjectDestinationWithHistory(IReadOnlyList<SceneItemSnapshot> snapshots, Guid? layoutId, string folderPath)
        => TrySetDestination(snapshots, _ => layoutId, folderPath);

    internal bool TrySetObjectFolderWithHistory(IReadOnlyList<SceneItemSnapshot> snapshots, string folder)
        => TrySetDestination(snapshots, static item => item.LayoutId, folder);

    private bool TrySetDestination(IReadOnlyList<SceneItemSnapshot> snapshots, Func<ObjectSceneItemSnapshot, Guid?> layout, string folderPath)
    {
        if (!ObjectOrganizationUtility.AreAllObjects(snapshots))
        {
            return false;
        }

        HashSet<Guid> groupIds = snapshots.OfType<SceneGroupSnapshot>().Select(static group => group.Id).ToHashSet();
        return _historyCoordinator.TryApplySceneItemUpdate(
            SceneHistoryKind.Organization,
            snapshots.Count == 1 ? "Move Object" : "Move Objects",
            snapshots,
            entry =>
            {
                var item = (ObjectSceneItemSnapshot)entry;
                return ObjectOrganizationUtility.WithDestination(item, layout(item), folderPath,
                    item is ObjectSnapshot { GroupId: Guid id } && groupIds.Contains(id));
            });
    }

    internal void AddDisplay()
    {
        if (!_scenePlacementService.TryResolveFromPlayer(out SceneTransform transform))
        {
            return;
        }

        _ = _historyCoordinator.TryCreateDisplay(transform);
    }

    internal bool TrySetSceneItemsVisibleWithHistory(IReadOnlyList<SceneItemSnapshot> snapshots, bool visible)
    {
        IReadOnlyList<SceneItemSnapshot> targets = snapshots;
        if (visible)
        {
            HashSet<Guid> memberGroups = snapshots.OfType<ObjectSnapshot>().Where(static snapshot => snapshot.GroupId.HasValue)
                .Select(static snapshot => snapshot.GroupId!.Value).ToHashSet();
            HashSet<Guid> selectedIds = snapshots.Select(static snapshot => snapshot.Id).ToHashSet();
            targets = [.. snapshots, .. _sceneView.GetPlacedGroups().Where(group => !group.Visible
                && memberGroups.Contains(group.Id) && !selectedIds.Contains(group.Id))];
        }
        return _historyCoordinator.TryApplySceneItemUpdate(
            SceneHistoryKind.Visibility,
            ResolveSceneItemActionTitle(visible ? "Show" : "Hide", snapshots.Count),
            targets,
            item => item with { Visible = visible });
    }

    internal bool TrySetSceneItemsLockedWithHistory(IReadOnlyList<SceneItemSnapshot> snapshots, bool locked)
        => _historyCoordinator.TryApplySceneItemUpdate(
            SceneHistoryKind.Organization,
            ResolveSceneItemActionTitle(locked ? "Lock" : "Unlock", snapshots.Count),
            snapshots,
            item => item with { Locked = locked });

    internal static string ResolveSceneItemActionTitle(string action, int itemCount)
        => $"{action} {(itemCount == 1 ? "Item" : "Items")}";

    internal void ApplyObjectCollectionToSelectedObjects(string collectionId, IReadOnlyList<ObjectSnapshot> selectedSnapshots)
    {
        string title = ObjectCollectionKeyUtility.NormalizeCollectionId(collectionId).Length == 0
            ? "Remove From Collections"
            : "Assign Collection";
        if (!_historyCoordinator.TryAssignObjectCollection(title, collectionId, selectedSnapshots))
        {
            _logger.LogWarning("could not update the selected object collection assignments");
        }
    }

    internal void UnassignObjectCollections(IReadOnlyList<ObjectSnapshot> snapshots)
        => ApplyObjectCollectionToSelectedObjects(string.Empty, snapshots);

    internal static bool HasObjectCollectionAssignmentChange(IReadOnlyList<ObjectSnapshot> snapshots, string collectionId)
        => snapshots.Any(snapshot => !ObjectCollectionKeyUtility.Matches(snapshot.CollectionId, collectionId));

    internal static bool HasAnyObjectCollectionAssignment(IReadOnlyList<ObjectSnapshot> snapshots)
        => snapshots.Any(static snapshot => !string.IsNullOrWhiteSpace(snapshot.CollectionId));
}
