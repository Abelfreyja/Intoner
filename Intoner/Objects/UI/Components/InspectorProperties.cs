using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Intoner.Objects.Collections;
using Intoner.Objects.Models;
using Intoner.Objects.UI.Services;
using Intoner.Objects.Utils;
using Intoner.Scene;

namespace Intoner.Objects.UI.Components;

internal sealed class InspectorProperties(
    ObjectDestinationMenu destinations,
    IObjectCollectionManager collections,
    SceneEditorCommands commands,
    IHistoryCoordinator history)
{
    private readonly SelectionTextInput<ObjectSceneItemSnapshot> _input = new();

    public void Reset() => _input.Reset();

    public void Draw(ObjectSceneItemSnapshot snapshot, InspectorMultiSelection? selected)
    {
        using var table = EditorPropertyTable.Begin("commonInspector");
        if (!table)
            return;

        if (selected is not null)
        {
            var roots = selected.Transforms.Roots;
            EditorPropertyTable.NextRow("Name");
            if (_input.Draw("Name", roots.Items, static item => item.Name, 128) is { } name
                && (selected.Pivots is null || !string.IsNullOrWhiteSpace(name)))
                roots.Apply("Rename Items", item => item with { Name = name }, SceneHistoryKind.Organization);
        }
        else
        {
            string name = snapshot.Name;

            if (EditorPropertyTable.InputText("commonName", "Name", ref name, 128)
                && (snapshot is not SceneGroupSnapshot || !string.IsNullOrWhiteSpace(name)))
                Record("CommonName", SceneHistoryKind.Organization, $"Rename {ItemTypeName(snapshot)}", snapshot with { Name = name }, immediate: false);
        }

        DrawOrganizationRows(snapshot, selected);

        if (selected is not null)
        {
            var affected = selected.Transforms.Affected;
            SelectionPropertyRows<ObjectSceneItemSnapshot>.Toggle("Visible", affected, static item => item.Visible,
                value => commands.TrySetSceneItemsVisibleWithHistory(affected.Items, value));
            SelectionPropertyRows<ObjectSceneItemSnapshot>.Toggle("Locked", affected, static item => item.Locked,
                value => commands.TrySetSceneItemsLockedWithHistory(affected.Items, value));
            return;
        }

        bool visible = snapshot.Visible;

        if (EditorPropertyTable.Checkbox("commonVisible", "Visible", ref visible))
        {
            if (snapshot is ObjectSnapshot { GroupId: not null })
                commands.TrySetSceneItemsVisibleWithHistory([snapshot], visible);
            else
                Record("CommonVisible", SceneHistoryKind.Visibility, $"Set {ItemTypeName(snapshot)} Visibility", snapshot with { Visible = visible });
        }

        bool locked = snapshot.Locked;

        if (EditorPropertyTable.Checkbox("commonLocked", "Locked", ref locked))
            Record("CommonLocked", SceneHistoryKind.Organization, $"{(locked ? "Lock" : "Unlock")} {ItemTypeName(snapshot)}", snapshot with { Locked = locked });

        void Record(string id, SceneHistoryKind kind, string title, ObjectSceneItemSnapshot updated, bool immediate = true)
            => history.ApplyInspectorSnapshotEdit(id, kind, title, snapshot, updated, recordImmediately: immediate);
    }

    private static string ItemTypeName(ObjectSceneItemSnapshot snapshot)
        => snapshot is SceneGroupSnapshot ? "Group" : "Object";

    private void DrawOrganizationRows(ObjectSceneItemSnapshot snapshot, InspectorMultiSelection? selected)
    {
        var targets = selected?.Transforms;
        var roots = targets?.Roots;

        if (roots is not null)
            snapshot = roots.Items[0];

        bool sameLayout = roots is null || roots.TryGet(static item => item.LayoutId, out _);
        float pickerWidth = EditorIconButton.MeasureCompactEdge();

        DrawDestinationRow(folderOnly: false);
        string label = sameLayout ? destinations.GetLayoutName(snapshot.LayoutId) ?? "Missing layout" : EditorPropertyTable.MixedValue;
        ImGui.AlignTextToFramePadding();
        EditorTextUtility.DrawClippedText(label);

        DrawDestinationRow(folderOnly: true);

        if (roots is not null)
        {
            if (_input.Draw("Folder", roots.Items, static item => item.FolderPath, 256, StringComparer.OrdinalIgnoreCase) is { } folder)
                ApplyFolder(folder);
        }
        else
        {
            string folder = snapshot.FolderPath;

            if (EditorFieldFrame.FinishInput(ImGui.InputTextWithHint("##commonFolderPath", FolderSelectionMenu.RootLabel, ref folder, 256)))
                SetSingleFolder(folder, immediate: false);
        }

        if ((selected?.Objects?.Items[0] ?? snapshot as ObjectSnapshot) is { } obj)
            DrawCollection(obj, selected);

        void DrawDestinationRow(bool folderOnly)
        {
            EditorPropertyTable.NextRow(folderOnly ? "Folder" : "Layout", pickerWidth, () =>
            {
                var (buttonId, popupId, icon, tooltip) = folderOnly
                    ? ("commonFolderPicker", "commonFolderChoices", FontAwesomeIcon.FolderOpen, "Choose Folder")
                    : ("commonLayoutPicker", "commonLayoutChoices", FontAwesomeIcon.LayerGroup, "Choose Layout and Folder");
                bool open = EditorIconButton.DrawCompact(buttonId, icon, tooltip, ThemeColors.AccentPrimary);
                using var popup = EditorContextMenu.BeginDropdownForLastItem(popupId, open);

                if (!popup)
                    return;

                if (folderOnly)
                {
                    destinations.DrawFolders(roots?.Items ?? [snapshot], ApplyFolder);
                }
                else
                {
                    destinations.Draw(snapshot.LayoutId, sameLayout ? CommonFolder() : null, MoveToDestination);
                }
            });
        }

        string? CommonFolder() => roots is null ? snapshot.FolderPath : ObjectDestinationMenu.CommonFolder(roots.Items, static item => item.FolderPath);

        void ApplyFolder(string folder)
        {
            if (targets is null)
                SetSingleFolder(folder, immediate: true);
            else
                commands.TrySetObjectFolderWithHistory(targets.Affected.Items, folder);
        }

        void SetSingleFolder(string folder, bool immediate)
            => history.ApplyInspectorSnapshotEdit("CommonFolderPath", SceneHistoryKind.Organization,
                $"Set {ItemTypeName(snapshot)} Folder", snapshot, ObjectOrganizationUtility.WithDestination(snapshot, snapshot.LayoutId, folder),
                recordImmediately: immediate);

        void MoveToDestination(Guid? layout, string folder)
        {
            if (targets is null)
                history.ApplyInspectorSnapshotEdit("CommonDestination", SceneHistoryKind.Organization, $"Move {ItemTypeName(snapshot)}",
                    snapshot, ObjectOrganizationUtility.WithDestination(snapshot, layout, folder), recordImmediately: true);
            else
                commands.TrySetObjectDestinationWithHistory(targets.Affected.Items, layout, folder);
        }
    }

    private void DrawCollection(ObjectSnapshot snapshot, InspectorMultiSelection? multi)
    {
        var selection = multi?.Objects;
        int count = multi?.Transforms.Roots.Items.Count ?? 1;
        static string CollectionId(ObjectSnapshot item) => ObjectCollectionKeyUtility.NormalizeCollectionId(item.CollectionId);

        string? currentId;
        if (selection is null)
            currentId = CollectionId(snapshot);
        else
            currentId = selection.TryGet(CollectionId, out string sharedId) ? sharedId : null;

        string? currentName = currentId is { Length: > 0 } ? collections.GetCollectionName(currentId) : null;
        string? previewLabel = currentId switch
        {
            null => null,
            "" => "<none>",
            _ => currentName ?? $"<missing: {currentId}>",
        };
        EditorPropertyTable.NextRow(selection is not null && selection.Items.Count < count
            ? new EditorPropertyLabel("Collection", selection.Items, count) : "Collection");
        using var combo = EditorFieldFrame.Combo("##commonCollection", previewLabel);
        if (!combo)
        {
            return;
        }

        if (currentId is { Length: > 0 } && currentName is null)
        {
            using (ImRaii.Disabled())
            {
                ImGui.Selectable($"{previewLabel}##missingObjectCollection", true);
            }

            ImGui.SetItemDefaultFocus();
            ImGui.Separator();
        }

        bool noCollectionSelected = currentId is "";
        if (ImGui.Selectable("<none>##objectCollectionNone", noCollectionSelected))
        {
            ApplyCollection(string.Empty);
        }

        if (noCollectionSelected)
        {
            ImGui.SetItemDefaultFocus();
        }

        foreach ((string collectionId, string name) in collections.GetCollectionNames())
        {
            bool selected = currentId is not null && ObjectCollectionKeyUtility.Matches(collectionId, currentId);

            if (ImGui.Selectable($"{name}##objectCollectionOption:{collectionId}", selected))
            {
                ApplyCollection(collectionId);
            }

            if (ImGui.IsItemHovered())
            {
                IntonerTooltip.DrawText(collectionId);
            }

            if (selected)
            {
                ImGui.SetItemDefaultFocus();
            }
        }

        void ApplyCollection(string collectionId)
        {
            string normalized = ObjectCollectionKeyUtility.NormalizeCollectionId(collectionId);

            if (currentId is not null && ObjectCollectionKeyUtility.Matches(currentId, normalized))
                return;

            if (selection is not null)
                commands.ApplyObjectCollectionToSelectedObjects(normalized, selection.Items);
            else
                history.ApplyInspectorSnapshotEdit("CommonCollection", SceneHistoryKind.Appearance,
                    normalized.Length == 0 ? "Clear Object Collection" : "Set Object Collection", snapshot,
                    snapshot with { CollectionId = normalized }, recordImmediately: true);
        }
    }
}
