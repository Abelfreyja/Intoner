using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Plugin.Services;
using Intoner.Displays;
using Intoner.Objects.Models;
using Intoner.Objects.UI.Components;
using Intoner.Objects.UI.Services;
using Intoner.Scene;
using Intoner.Services.Configuration;
using Intoner.Services.Gpu;
using System.Numerics;
using System.Text.Json;

namespace Intoner.Objects.UI;

internal sealed partial class SceneItemInspector
{
    private readonly InspectorHeader              _header;
    private readonly InspectorProperties          _properties;
    private readonly ISceneLocationService        _sceneLocationService;
    private readonly IHistoryCoordinator          _historyCoordinator;
    private readonly IIntonerConfigurationService _configurationService;
    private readonly WindowsCaptureTargetService  _captureTargetService;
    private readonly EditorInteraction            _interaction;
    private readonly EditorSceneState             _sceneState;
    private readonly EditorOverlayLayer           _editorOverlayLayer;
    private readonly SceneTransformEditor         _transformEditor;
    private readonly InspectorModelEditor         _models;
    private readonly SceneEnvironmentControls     _environmentControls;
    private readonly ISharedImmediateTexture      _pixelPattern;

    private readonly InspectorSections _singleSections = new();
    private readonly InspectorSections _multiSections = new();
    private InspectorMetadata? _inspectorMetadata;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        IncludeFields = true,
    };

    public SceneItemInspector(
        InspectorHeader header,
        InspectorProperties properties,
        ISceneLocationService sceneLocationService,
        IHistoryCoordinator historyCoordinator,
        IIntonerConfigurationService configurationService,
        WindowsCaptureTargetService captureTargetService,
        EditorInteraction interaction,
        EditorSceneState sceneState,
        EditorOverlayLayer editorOverlayLayer,
        SceneTransformEditor transformEditor,
        InspectorModelEditor models,
        SceneEnvironmentControls environmentControls,
        ITextureProvider textures)
    {
        _pixelPattern         = textures.GetFromManifestResource(typeof(SceneItemInspector).Assembly, "pixel.png");
        _header               = header;
        _properties           = properties;
        _sceneLocationService = sceneLocationService;
        _historyCoordinator   = historyCoordinator;
        _configurationService = configurationService;
        _captureTargetService = captureTargetService;
        _interaction          = interaction;
        _sceneState           = sceneState;
        _editorOverlayLayer   = editorOverlayLayer;
        _transformEditor      = transformEditor;
        _models               = models;
        _environmentControls  = environmentControls;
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
        string? unavailable = canEdit ? null : "Select items with a known world and territory to edit location.";

        if (SceneLocationEditor.DrawBadges("editObjectLocation", badges, "Change world or housing address.", unavailable))
            OpenInspectorLocationDialog();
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
        string detail = _interaction.Selection.Items.Count == 1 ? snapshots[^1].Name : $"{_interaction.Selection.Items.Count} selected";
        _interaction.OpenDialog(edit.CreateDialog("object-location", detail, changes => _historyCoordinator.TryChangeObjectLocations(snapshots, changes)));
    }

    internal void DrawInspectorPanel(EditorSceneState.EditorSceneData scene)
    {
        SceneItemSnapshot? selectedItem = _interaction.Selection.Items.Primary is { } itemId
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

                if (_interaction.Selection.Environments.Count > 0
                    && _environmentControls.TryDrawInspector(_editorOverlayLayer, _pixelPattern.GetWrapOrEmpty().Handle))
                    return;

                if (selectedItem is DisplaySnapshot selectedDisplay)
                {
                    _header.Draw(selectedDisplay, false);
                    DrawDisplayInspectorDetails(selectedDisplay);
                    return;
                }

                bool groupsOnly = _multiSelection?.GroupsOnly ?? selectedItem is SceneGroupSnapshot;
                using var accent = ImRaii.PushColor(ImGuiCol.CheckMark, EditorColors.GroupAccent, groupsOnly);
                bool active = selectedItem is not null && scene.ActiveItemLookup.ContainsKey(selectedItem.Id);
                _header.Draw(selectedItem, _multiSelection is not null);
                EditorCard.DrawScrollCard("inspector-details", "##inspectorDetailsScroll", _editorOverlayLayer, height =>
                {
                    if (selectedItem is ObjectSceneItemSnapshot snapshot)
                        DrawInspectorSelectedContent(snapshot, active, scene);
                    else
                        EditorEmptyState.Draw("Select an object to inspect and edit it.", height);
                });
            });

        _transformEditor.EndFrame();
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
        using var borders = new EditorFieldFrame.InputBorders(multi is null ? default : _pixelPattern.GetWrapOrEmpty().Handle);
        if (sections.Draw("Properties", FontAwesomeIcon.SlidersH))
            _properties.Draw(snapshot, multi, _interaction.Selection.Items.ResolveObjects());
        if (sections.Draw("Transform", FontAwesomeIcon.ArrowsAlt))
            DrawInspectorTransform(snapshot, scene);
        if (multi is null ? snapshot is SceneGroupSnapshot : multi.Pivots is not null)
        {
            using var accent = ImRaii.PushColor(ImGuiCol.CheckMark, EditorColors.GroupAccent, multi is { GroupsOnly: false });
            if (sections.Draw("Pivot", FontAwesomeIcon.Crosshairs, multi?.Pivots?.Roots.CountLabel))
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
            if (!sections.Draw(first.Kind.GetDisplayName(), SceneItemPresentation.ResolveObjectKindIcon(first.Kind), kind?.CountLabel))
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

    private static IDisposable PushPropertyTableColors()
        => ImRaii.PushColor(ImGuiCol.TableRowBg, ThemeColors.ButtonDefault with { W = 0.16f })
            .Push(ImGuiCol.TableRowBgAlt, ThemeColors.ButtonDefault with { W = 0.42f })
            .Push(ImGuiCol.TableBorderLight, ThemeColors.Border with { W = 0.70f })
            .Push(ImGuiCol.TableBorderStrong, ThemeColors.Border with { W = 0.70f });

    private void DrawInspectorTransform(ObjectSceneItemSnapshot snapshot, EditorSceneState.EditorSceneData scene, bool editGroupPivot = false)
    {
        using var table = EditorPropertyTable.Begin(editGroupPivot ? "inspectorPivot" : "inspectorTransform");
        if (!table)
            return;

        var targets = editGroupPivot ? _multiSelection?.Pivots : _multiSelection?.Transforms;
        if (targets is not null)
        {
            _transformEditor.DrawInspectorRows(targets, scene.ActiveItemLookup);
            return;
        }

        using var disabled = ImRaii.Disabled(snapshot is SceneGroupSnapshot && (snapshot.Locked
            || !editGroupPivot && scene.Groups.WithLockedMembers.Contains(snapshot.Id)));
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
}
