using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Plugin.Services;
using Intoner.Displays;
using Intoner.Objects.Collections;
using Intoner.Objects.Models;
using Intoner.Objects.Runtime;
using Intoner.Objects.UI.Components;
using Intoner.Objects.UI.Services;
using Intoner.Objects.Utils;
using Intoner.Scene;
using Intoner.Services.Configuration;
using Intoner.Services.Gpu;
using System.Numerics;
using System.Text.Json;

namespace Intoner.Objects.UI;

internal sealed partial class SceneItemInspector
{
    private readonly IObjectSceneView             _sceneView;
    private readonly ISceneInputService           _sceneInputService;
    private readonly ISceneLocationService        _sceneLocationService;
    private readonly IHistoryCoordinator          _historyCoordinator;
    private readonly IObjectLayoutManager         _layoutManager;
    private readonly PlacementFixExecutor         _placementFixExecutor;
    private readonly IObjectCollectionManager     _objectCollectionManager;
    private readonly IIntonerConfigurationService _configurationService;
    private readonly WindowsCaptureTargetService  _captureTargetService;
    private readonly EditorInteraction            _interaction;
    private readonly EditorSceneState             _sceneState;
    private readonly SceneEditorCommands          _sceneCommands;
    private readonly EditorOverlayLayer           _editorOverlayLayer;
    private readonly SceneTransformEditor         _transformEditor;
    private readonly InspectorModelEditor         _models;
    private readonly SceneItemControls            _sceneItems;
    private readonly ISharedImmediateTexture      _mixedInputPattern;

    private readonly SelectionPropertyRows<ObjectSceneItemSnapshot> _selectionRows = new();
    private readonly InspectorSections _singleSections = new();
    private readonly InspectorSections _multiSections = new();
    private InspectorMetadata? _inspectorMetadata;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        IncludeFields = true,
    };

    public SceneItemInspector(
        IObjectSceneView sceneView,
        ISceneInputService sceneInputService,
        ISceneLocationService sceneLocationService,
        IHistoryCoordinator historyCoordinator,
        IObjectLayoutManager layoutManager,
        PlacementFixExecutor placementFixExecutor,
        IObjectCollectionManager objectCollectionManager,
        IIntonerConfigurationService configurationService,
        WindowsCaptureTargetService captureTargetService,
        EditorInteraction interaction,
        EditorSceneState sceneState,
        SceneEditorCommands sceneCommands,
        EditorOverlayLayer editorOverlayLayer,
        SceneTransformEditor transformEditor,
        InspectorModelEditor models,
        SceneItemControls sceneItems,
        ITextureProvider textures)
    {
        _mixedInputPattern       = textures.GetFromManifestResource(typeof(SceneItemInspector).Assembly, "pixel.png");
        _sceneView               = sceneView;
        _sceneInputService       = sceneInputService;
        _sceneLocationService    = sceneLocationService;
        _historyCoordinator      = historyCoordinator;
        _layoutManager           = layoutManager;
        _placementFixExecutor    = placementFixExecutor;
        _objectCollectionManager = objectCollectionManager;
        _configurationService    = configurationService;
        _captureTargetService    = captureTargetService;
        _interaction             = interaction;
        _sceneState              = sceneState;
        _sceneCommands           = sceneCommands;
        _editorOverlayLayer      = editorOverlayLayer;
        _transformEditor         = transformEditor;
        _models                  = models;
        _sceneItems              = sceneItems;
    }

    internal sealed record InspectorMetadata(
        ObjectKind? Kind,
        bool Active,
        DateTime CreatedAtUtc,
        SceneCreationContext Location,
        EditorBadge[] Details,
        EditorBadge[] LocationBadges);

    private void DrawInspectorMetadata(ObjectSceneItemSnapshot snapshot, bool selectedActive)
    {
        EditorTextUtility.DrawClippedText(snapshot.Name);
        InspectorMetadata metadata = ResolveInspectorMetadata(snapshot, selectedActive);
        EditorBadgeRenderer.DrawInline(metadata.Details, wrap: true);
        DrawLocationBadges(metadata.LocationBadges);
    }

    private void DrawLocationBadges(EditorBadge[] badges)
    {
        bool canEdit = _locationsAssigned && _sceneLocationService.PublicWorlds.Count > 0;
        EditorBadge editBadge = EditorBadge.IconOnly(
            FontAwesomeIcon.Pen,
            "Edit location",
            canEdit
                ? "Change world or housing address."
                : "Select items with a known world and territory to edit location.",
            canEdit ? ThemeColors.AccentPrimary : ThemeColors.TextDisabled);
        if (EditorBadgeRenderer.DrawInline(
                badges,
                wrap: true,
                action: new EditorBadgeRenderer.InlineAction("editObjectLocation", editBadge, canEdit)))
        {
            OpenInspectorLocationDialog();
        }
    }

    private InspectorMetadata ResolveInspectorMetadata(ObjectSceneItemSnapshot snapshot, bool selectedActive)
    {
        ObjectKind? kind = (snapshot as ObjectSnapshot)?.Kind;
        if (_inspectorMetadata is { } cached
            && cached.Kind == kind
            && cached.Active == selectedActive
            && cached.CreatedAtUtc == snapshot.CreatedAtUtc
            && cached.Location == snapshot.CreatedIn)
        {
            return cached;
        }

        SceneCreationContext location = snapshot.CreatedIn;
        _inspectorMetadata = new InspectorMetadata(
            kind,
            selectedActive,
            snapshot.CreatedAtUtc,
            location,
            [
                SceneItemPresentation.KindBadge(kind),
                EditorBadge.Label(
                    selectedActive ? "Active" : "Inactive",
                    FontAwesomeIcon.Running,
                    selectedActive ? ThemeColors.AccentGreen : ThemeColors.TextDisabled),
                EditorBadge.Label(
                    $"Created {EditorTimestampFormatter.FormatCompact(snapshot.CreatedAtUtc)}",
                    FontAwesomeIcon.Clock,
                    tooltip: $"Created {EditorTimestampFormatter.FormatFull(snapshot.CreatedAtUtc)}"),
            ],
            SceneItemPresentation.BuildLocationBadges([location], _sceneLocationService));
        return _inspectorMetadata;
    }

    private void OpenInspectorLocationDialog()
    {
        _historyCoordinator.CommitPendingInspectorEdits();
        IReadOnlyList<SceneItemSnapshot> selected = _sceneState.ResolveSelectedCurrentItems();
        ObjectSceneItemSnapshot[] snapshots = selected.OfType<ObjectSceneItemSnapshot>().ToArray();

        if (snapshots.Length == 0 || snapshots.Length != selected.Count
            || snapshots.Any(static item => !item.CreatedIn.IsAssigned))
        {
            return;
        }

        SceneLocationEditor edit = new(_sceneLocationService, snapshots.Select(static item => item.CreatedIn).ToArray());
        _interaction.OpenDialog(EditorDialog.Request.Form(
            "object-location",
            "Edit Location",
            "Apply",
            new EditorDialog.FormContent(
                edit.Draw,
                _ => edit.RowCount * MathF.Truncate(ImGui.GetFrameHeight() + EditorLayout.Scaled(6f)),
                () => edit.CanApply),
            () => edit.TryGetChanges(out IReadOnlyDictionary<SceneCreationContext, SceneLocationChange> changes)
               && _historyCoordinator.TryChangeObjectLocations(snapshots, changes)) with
            {
                Detail = _interaction.Selection.Count == 1 ? snapshots[^1].Name : $"{_interaction.Selection.Count} selected",
                FailureMessage = "The location could not be saved. Close and reopen this editor to try again.",
            });
    }

    internal void DrawInspectorPanel(EditorSceneState.EditorSceneData scene)
    {
        SceneItemSnapshot? selectedItem = _interaction.Selection.PrimaryItemId is { } itemId
            ? scene.FindCurrentItem(itemId)
            : null;
        _editorOverlayLayer.DrawChildPanel(
            "##objectInspectorPanel",
            Vector2.Zero,
            false,
            ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse,
            () =>
            {
                RefreshInspectorSelection(scene);

                if (selectedItem is DisplaySnapshot selectedDisplay)
                {
                    DrawDisplayInspectorHero(selectedDisplay);
                    DrawDisplayInspectorDetails(selectedDisplay);
                    return;
                }

                bool groupsOnly = _multiSelection?.GroupsOnly ?? selectedItem is SceneGroupSnapshot;
                using var accent = ImRaii.PushColor(ImGuiCol.CheckMark, EditorColors.GroupAccent, groupsOnly);
                bool active = selectedItem is not null && scene.ActiveItemLookup.ContainsKey(selectedItem.Id);
                DrawInspectorHero(selectedItem);
                EditorCard.DrawRemainingSpaceScrollCard("inspector-details", "##inspectorDetailsScroll", _editorOverlayLayer, height =>
                {
                    if (selectedItem is ObjectSceneItemSnapshot snapshot)
                        DrawInspectorSelectedContent(snapshot, active, scene);
                    else
                        EditorEmptyState.Draw("Select an object to inspect and edit it.", height);
                });
            });

        _selectionRows.Axes.EndFrame();
    }

    private void DrawInspectorHero(SceneItemSnapshot? selected)
    {
        EditorHeroCard.Status? placementStatus = null;
        PlacementFixProposal? placementFix = null;
        if (_multiSelection is null && TryResolveHousingPlacementEvaluation(selected as ObjectSnapshot, out PlacementEvaluation resolvedPlacementEvaluation))
        {
            placementFix = ResolveHousingPlacementHeroFix(resolvedPlacementEvaluation);
            placementStatus = CreateHousingPlacementHeroStatus(resolvedPlacementEvaluation, placementFix);
        }

        bool statusActionClicked = EditorHeroCard.Draw(
            "inspector-hero",
            new EditorHeroCard.Content(
                FontAwesomeIcon.SlidersH,
                "Edit Selected",
                ResolveInspectorHeroSubtitle(selected),
                ThemeColors.AccentPrimary,
                placementStatus),
            _sceneItems.GetSelectedObjectActions(selected));

        if (selected is not ObjectSnapshot selectedObject || !statusActionClicked || !placementFix.HasValue)
        {
            return;
        }

        _ = TryApplyPlacementFix(selectedObject, placementFix.Value);
    }

    private string ResolveInspectorHeroSubtitle(SceneItemSnapshot? selected)
    {
        if (selected is null)
        {
            return "No selection";
        }

        if (_interaction.Selection.Count == 1)
        {
            return $"{(selected is ObjectSnapshot snapshot ? snapshot.Kind.GetDisplayName() : "Group")} | {selected.Name}";
        }

        return _multiSelection is null ? $"{_interaction.Selection.Count} selected | primary {selected.Name}" : $"{_interaction.Selection.Count} selected";
    }

    private void DrawInspectorSelectedContent(ObjectSceneItemSnapshot snapshot, bool selectedActive, EditorSceneState.EditorSceneData scene)
    {
        using var inputScope = ImRaii.PushId(_inputScope ? 1 : 0);
        var multi = _multiSelection;
        var sections = multi is null ? _singleSections : _multiSections;
        if (multi is not null)
        {
            EditorBadgeRenderer.DrawInline(multi.Badges, wrap: true);
            DrawLocationBadges(_locationMetadata.Badges);
        }
        else
        {
            DrawInspectorMetadata(snapshot, selectedActive);
        }

        using var tableColors = PushPropertyTableColors();
        using var borders = new EditorFieldFrame.InputBorders(multi is null ? default : _mixedInputPattern.GetWrapOrEmpty().Handle);
        if (sections.DrawProperties())
            DrawCommonInspector(snapshot, multi);
        if (sections.DrawTransform())
            DrawInspectorTransform(snapshot, scene);
        if (multi is null ? snapshot is SceneGroupSnapshot : multi.Pivots is not null)
        {
            using var accent = ImRaii.PushColor(ImGuiCol.CheckMark, EditorColors.GroupAccent, multi is { GroupsOnly: false });
            if (sections.DrawPivot(multi?.Pivots?.Roots.CountLabel))
                DrawInspectorTransform(snapshot, scene, editGroupPivot: true);
        }

        if (multi is not null)
        {
            foreach (var kind in multi.Kinds)
                DrawAppearance(kind.Items[0], kind);
        }
        else if (snapshot is ObjectSnapshot obj)
        {
            DrawAppearance(obj, null);
            DrawInspectorDebugInfo(obj);
        }

        void DrawAppearance(ObjectSnapshot first, InspectorSelection<ObjectSnapshot>? kind)
        {
            using var id = ImRaii.PushId((int)first.Kind);
            if (!sections.DrawAppearance(first.Kind, kind?.CountLabel))
                return;

            using var table = EditorPropertyTable.Begin("appearance");

            if (!table)
                return;

            if (kind is { Items.Count: > 1 })
                _models.DrawSelection(kind);
            else
                _models.DrawSingle(first);
        }
    }

    private sealed class InspectorSections
    {
        private readonly HashSet<string> _collapsed = new(StringComparer.Ordinal);

        public bool DrawProperties()
            => Draw("Properties", FontAwesomeIcon.SlidersH);

        public bool DrawTransform()
            => Draw("Transform", FontAwesomeIcon.ArrowsAlt);

        public bool DrawPivot(string? count = null)
            => Draw("Pivot", FontAwesomeIcon.Crosshairs, count);

        public bool DrawAppearance(ObjectKind kind, string? count = null)
            => Draw(kind.GetDisplayName(), SceneItemPresentation.ResolveObjectKindIcon(kind), count);

        private bool Draw(string title, FontAwesomeIcon icon, string? count = null)
        {
            using var id = ImRaii.PushId(title);
            bool expanded = !_collapsed.Contains(title);
            if (EditorBadgeRenderer.DrawDisclosure("##section", icon, title, ref expanded, count))
            {
                if (expanded)
                    _collapsed.Remove(title);
                else
                    _collapsed.Add(title);
            }
            return expanded;
        }
    }

    private static IDisposable PushPropertyTableColors()
        => ImRaii.PushColor(ImGuiCol.TableRowBg, ThemeColors.ButtonDefault with { W = 0.16f })
            .Push(ImGuiCol.TableRowBgAlt, ThemeColors.ButtonDefault with { W = 0.42f })
            .Push(ImGuiCol.TableBorderLight, ThemeColors.Border with { W = 0.70f })
            .Push(ImGuiCol.TableBorderStrong, ThemeColors.Border with { W = 0.70f });

    private string ResolveObjectLayoutLabel(ObjectSceneItemSnapshot snapshot)
    {
        if (!snapshot.LayoutId.HasValue)
        {
            return ObjectDestinationMenu.UnassignedLabel;
        }

        return _layoutManager.TryGetLayout(snapshot.LayoutId.Value, out ObjectLayoutSnapshot layout)
            ? TextUtility.TrimOrFallback(layout.Name, "Unnamed layout")
            : "Missing layout";
    }

    private void DrawCommonInspector(ObjectSceneItemSnapshot snapshot, MultiSelection? selected)
    {
        using var table = EditorPropertyTable.Begin("commonInspector");
        if (!table)
            return;

        if (selected is not null)
        {
            var roots = selected.Transforms.Roots;
            _selectionRows.Text("Name", roots, static item => item.Name, name =>
            {
                if (selected.Pivots is null || !string.IsNullOrWhiteSpace(name))
                    roots.Apply("Rename Items", item => item with { Name = name }, SceneHistoryKind.Organization);
            }, 128);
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
                value => _sceneCommands.TrySetSceneItemsVisibleWithHistory(affected.Items, value));
            SelectionPropertyRows<ObjectSceneItemSnapshot>.Toggle("Locked", affected, static item => item.Locked,
                value => _sceneCommands.TrySetSceneItemsLockedWithHistory(affected.Items, value));
            return;
        }

        bool visible = snapshot.Visible;

        if (EditorPropertyTable.Checkbox("commonVisible", "Visible", ref visible))
        {
            if (snapshot is ObjectSnapshot { GroupId: not null })
                _sceneCommands.TrySetSceneItemsVisibleWithHistory([snapshot], visible);
            else
                Record("CommonVisible", SceneHistoryKind.Visibility, $"Set {ItemTypeName(snapshot)} Visibility", snapshot with { Visible = visible });
        }

        bool locked = snapshot.Locked;

        if (EditorPropertyTable.Checkbox("commonLocked", "Locked", ref locked))
            Record("CommonLocked", SceneHistoryKind.Organization, $"{(locked ? "Lock" : "Unlock")} {ItemTypeName(snapshot)}", snapshot with { Locked = locked });

        void Record(string id, SceneHistoryKind kind, string title, ObjectSceneItemSnapshot updated, bool immediate = true)
            => _historyCoordinator.ApplyInspectorSnapshotEdit(id, kind, title, snapshot, updated, recordImmediately: immediate);
    }

    private static string ItemTypeName(ObjectSceneItemSnapshot snapshot)
        => snapshot is SceneGroupSnapshot ? "Group" : "Object";

    private void DrawOrganizationRows(ObjectSceneItemSnapshot snapshot, MultiSelection? selected)
    {
        var targets = selected?.Transforms;
        var roots = targets?.Roots;

        if (roots is not null)
            snapshot = roots.Items[0];

        bool sameLayout = roots is null || roots.TryGet(static item => item.LayoutId, out _);
        float pickerWidth = EditorIconButton.MeasureCompactEdge();

        DrawDestinationRow(folderOnly: false);
        string label = sameLayout ? ResolveObjectLayoutLabel(snapshot) : EditorPropertyTable.MixedValue;
        ImGui.AlignTextToFramePadding();
        EditorTextUtility.DrawClippedText(label);

        DrawDestinationRow(folderOnly: true);

        if (roots is not null)
        {
            _selectionRows.TextInput("Folder", roots, static item => item.FolderPath, ApplyFolder, 256, StringComparer.OrdinalIgnoreCase);
        }
        else
        {
            string folder = snapshot.FolderPath;

            if (EditorFieldFrame.FinishInput(ImGui.InputTextWithHint("##commonFolderPath", FolderSelectionMenu.RootLabel, ref folder, 256)))
                SetSingleFolder(folder, immediate: false);
        }

        if ((selected?.Objects?.Items[0] ?? snapshot as ObjectSnapshot) is { } obj)
            DrawObjectCollectionSelectionRow(obj, selected?.Objects);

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
                    IReadOnlyList<string> folders = roots is null || sameLayout ? _sceneView.GetPlacedFolders(snapshot.LayoutId)
                        : ObjectFolderUtility.OrderFolders(roots.Items.Select(static item => item.LayoutId).Distinct().SelectMany(_sceneView.GetPlacedFolders));
                    FolderSelectionMenu.DrawPaths(folders, CommonFolder(), ApplyFolder);
                }
                else
                {
                    ObjectDestinationMenu.Draw(_layoutManager.GetEnabledLayouts(), _sceneView.GetPlacedFolders, snapshot.LayoutId,
                        sameLayout ? CommonFolder() : null, MoveToDestination);
                }
            });
        }

        string? CommonFolder() => roots is null ? snapshot.FolderPath : ObjectFolderUtility.GetCommonFolderPath(roots.Items);

        void ApplyFolder(string folder)
        {
            if (targets is null)
                SetSingleFolder(folder, immediate: true);
            else
                _sceneCommands.TrySetObjectFolderWithHistory(targets.Affected.Items, folder);
        }

        void SetSingleFolder(string folder, bool immediate)
            => _historyCoordinator.ApplyInspectorSnapshotEdit("CommonFolderPath", SceneHistoryKind.Organization,
                $"Set {ItemTypeName(snapshot)} Folder", snapshot, ObjectOrganizationUtility.WithDestination(snapshot, snapshot.LayoutId, folder),
                recordImmediately: immediate);

        void MoveToDestination(Guid? layout, string folder)
        {
            if (targets is null)
                _historyCoordinator.ApplyInspectorSnapshotEdit("CommonDestination", SceneHistoryKind.Organization, $"Move {ItemTypeName(snapshot)}",
                    snapshot, ObjectOrganizationUtility.WithDestination(snapshot, layout, folder), recordImmediately: true);
            else
                _sceneCommands.TrySetObjectDestinationWithHistory(targets.Affected.Items, layout, folder);
        }
    }

    private void DrawInspectorTransform(ObjectSceneItemSnapshot snapshot, EditorSceneState.EditorSceneData scene, bool editGroupPivot = false)
    {
        using var table = EditorPropertyTable.Begin(editGroupPivot ? "inspectorPivot" : "inspectorTransform");
        if (!table)
            return;

        var targets = editGroupPivot ? _multiSelection?.Pivots : _multiSelection?.Transforms;
        if (targets is not null)
        {
            _transformEditor.DrawInspectorRows(targets, _selectionRows.Axes, scene.ActiveItemLookup);
            return;
        }

        using var disabled = ImRaii.Disabled(snapshot is SceneGroupSnapshot && (snapshot.Locked
            || !editGroupPivot && scene.GroupsWithLockedMembers.Contains(snapshot.Id)));
        _transformEditor.DrawInspectorRows(snapshot, editGroupPivot);
    }

    private void DrawInspectorDebugInfo(ObjectSnapshot snapshot)
    {
        if (!_configurationService.Current.Ui.ShowDebugInformation)
        {
            return;
        }

        using var debug = ImRaii.Header("Debug Info##inspectorDebug", ImGuiTreeNodeFlags.None);
        if (!debug)
        {
            return;
        }

        ImGui.TextUnformatted("Object ID");
        string id = snapshot.Id.ToString();
        ImGui.SetNextItemWidth(-1f);
        EditorFieldFrame.InputText("##inspectorObjectId", ref id, 64, ImGuiInputTextFlags.ReadOnly);

        ImGui.TextUnformatted("Raw Snapshot");
        string json = JsonSerializer.Serialize(snapshot, JsonOptions);
        EditorFieldFrame.FinishInput(ImGui.InputTextMultiline(
            "##inspectorRawSnapshot",
            ref json,
            System.Text.Encoding.UTF8.GetByteCount(json) + 1,
            new Vector2(-1f, EditorLayout.Scaled(200f)),
            ImGuiInputTextFlags.ReadOnly));
    }

    private void DrawObjectCollectionSelectionRow(ObjectSnapshot snapshot, InspectorSelection<ObjectSnapshot>? selection)
    {
        static string CollectionId(ObjectSnapshot item) => ObjectCollectionKeyUtility.NormalizeCollectionId(item.CollectionId);

        string? currentId;
        if (selection is null)
            currentId = CollectionId(snapshot);
        else
            currentId = selection.TryGet(CollectionId, out string sharedId) ? sharedId : null;

        string? currentName = currentId is { Length: > 0 } ? _objectCollectionManager.GetCollectionName(currentId) : null;
        string? previewLabel = currentId switch
        {
            null => null,
            "" => "<none>",
            _ => currentName ?? $"<missing: {currentId}>",
        };
        EditorPropertyTable.NextRow(selection is not null && selection.Items.Count < _interaction.Selection.Count
            ? new EditorPropertyLabel("Collection", selection.Items, _interaction.Selection.Count) : "Collection");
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

        foreach ((string collectionId, string name) in _objectCollectionManager.GetCollectionNames())
        {
            bool selected = string.Equals(collectionId, currentId, StringComparison.OrdinalIgnoreCase);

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

            if (string.Equals(currentId, normalized, StringComparison.Ordinal))
                return;

            if (selection is not null)
                _sceneCommands.ApplyObjectCollectionToSelectedObjects(normalized, selection.Items);
            else
                _historyCoordinator.ApplyInspectorSnapshotEdit("CommonCollection", SceneHistoryKind.Appearance,
                    normalized.Length == 0 ? "Clear Object Collection" : "Set Object Collection", snapshot,
                    snapshot with { CollectionId = normalized }, recordImmediately: true);
        }
    }
}
