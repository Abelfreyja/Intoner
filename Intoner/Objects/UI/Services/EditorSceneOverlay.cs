using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Intoner.Objects.Models;
using Intoner.Objects.Rendering.Drawing;
using Intoner.Objects.Runtime;
using Intoner.Objects.UI.Bounds;
using Intoner.Objects.UI.Components;
using Intoner.Objects.UI.Services;
using Intoner.Objects.Utils;
using Intoner.Scene;
using Intoner.Services.Input;
using Intoner.UI;
using System.Numerics;

namespace Intoner.Objects.UI;

internal sealed class EditorSceneOverlay
{
    private readonly EditorWorldPicker _worldPicker;
    private readonly EditorSceneSelection _sceneSelection;
    private readonly IViewportMouseInputService _viewportMouseInput;
    private readonly ISceneInputService _sceneInputService;
    private readonly DrawManager _drawManager;
    private readonly Gizmo _gizmo;
    private readonly EditorInteraction _interaction;
    private readonly EditorSceneState _sceneState;
    private readonly IObjectSceneView _sceneView;
    private readonly ISceneItemService _sceneItemService;
    private readonly PlacementBoundsAnnotationProvider _placementBoundsAnnotationProvider = new();
    private readonly BoundsAnnotationRenderer _boundsAnnotationRenderer = new();
    private readonly List<BoundsAnnotation> _boundsAnnotations = [];
    private IReadOnlyList<SceneItemBoundsSnapshot>? _editorBoundsSource;
    private IReadOnlyDictionary<Guid, SceneItemSnapshot>? _editorBoundsItems;
    private IReadOnlyDictionary<Guid, SceneItemSnapshot>? _editorBoundsActiveItems;
    private readonly Dictionary<Guid, Guid> _boundsMemberGroups = [];
    private readonly HashSet<Guid> _boundsGroupIds = [];
    private IReadOnlyList<SceneItemBoundsSnapshot> _editorBoundsSnapshots = [];
    private IReadOnlyList<SceneItemBoundsSnapshot> _editorOverlayBoundsSnapshots = [];

    public EditorSceneOverlay(
        ISceneSelectionService sceneSelectionService,
        IViewportMouseInputService viewportMouseInput,
        ISceneInputService sceneInputService,
        DrawManager drawManager,
        Gizmo gizmo,
        EditorInteraction interaction,
        EditorSceneState sceneState,
        IObjectSceneView sceneView,
        ISceneItemService sceneItemService,
        EditorWorldPicker worldPicker)
    {
        _worldPicker           = worldPicker;
        _sceneSelection        = new EditorSceneSelection(sceneSelectionService, interaction);
        _viewportMouseInput    = viewportMouseInput;
        _sceneInputService     = sceneInputService;
        _drawManager           = drawManager;
        _gizmo                 = gizmo;
        _interaction           = interaction;
        _sceneState            = sceneState;
        _sceneView             = sceneView;
        _sceneItemService      = sceneItemService;
    }

    private IReadOnlyList<SceneItemBoundsSnapshot> GetEditorBoundsSnapshots(
        IReadOnlyList<SceneItemBoundsSnapshot> boundsSnapshots,
        IReadOnlyDictionary<Guid, SceneItemSnapshot> placedItems,
        IReadOnlyDictionary<Guid, SceneItemSnapshot> activeItems)
    {
        if (!ReferenceEquals(_editorBoundsSource, boundsSnapshots) || !ReferenceEquals(_editorBoundsItems, placedItems)
            || !ReferenceEquals(_editorBoundsActiveItems, activeItems))
        {
            _editorBoundsSource = boundsSnapshots;
            _editorBoundsItems = placedItems;
            _editorBoundsActiveItems = activeItems;
            _boundsMemberGroups.Clear();
            _boundsGroupIds.Clear();
            List<SceneItemBoundsSnapshot> editorBounds = boundsSnapshots.Where(bounds => placedItems.ContainsKey(bounds.Id)).ToList();
            _editorBoundsSnapshots = editorBounds.ToArray();
            Dictionary<Guid, List<SceneItemBoundsSnapshot>> groupMembers = [];
            foreach (SceneItemBoundsSnapshot bounds in editorBounds)
            {
                if (placedItems[bounds.Id] is not ObjectSnapshot { GroupId: { } groupId })
                    continue;
                if (!groupMembers.TryGetValue(groupId, out List<SceneItemBoundsSnapshot>? members))
                {
                    members = [];
                    groupMembers.Add(groupId, members);
                }
                members.Add(bounds);
            }
            foreach ((Guid groupId, List<SceneItemBoundsSnapshot> members) in groupMembers)
            {
                SceneItemSnapshot? item = activeItems.GetValueOrDefault(groupId) ?? placedItems.GetValueOrDefault(groupId);
                if (item is not SceneGroupSnapshot group || SceneGroupBoundsGeometry.Create(group, members) is not { } groupBounds)
                    continue;
                editorBounds.Add(groupBounds);
                _boundsGroupIds.Add(groupId);
                foreach (SceneItemBoundsSnapshot member in members)
                    _boundsMemberGroups.Add(member.Id, groupId);
            }
            _editorOverlayBoundsSnapshots = editorBounds;
        }

        return _editorBoundsSnapshots;
    }

    private void SubmitBoundsOverlay(IReadOnlyList<SceneItemBoundsSnapshot> boundsSnapshots)
    {
        if (!_gizmo.Settings.BoundsInteractionSettings.BoundsEnabled || boundsSnapshots.Count == 0)
        {
            return;
        }

        float thickness = MathF.Max(1.5f * ImGuiHelpers.GlobalScale, 1f);
        DrawBatch batch = _drawManager.BeginPass(DrawPassKind.Bounds, "Bounds", DrawLayer.CurrentWindow);
        AddBoundsDrawPass(batch, boundsSnapshots, thickness, EditorSelectionRole.None);
        AddBoundsDrawPass(batch, boundsSnapshots, thickness, EditorSelectionRole.Secondary);
        AddBoundsDrawPass(batch, boundsSnapshots, thickness, EditorSelectionRole.Primary);
    }

    private void SubmitHousingPlacementOverlay(
        IReadOnlyList<ObjectBoundsSnapshot> boundsSnapshots,
        IReadOnlyDictionary<Guid, PlacementEvaluation> evaluations)
    {
        if (boundsSnapshots.Count == 0 || evaluations.Count == 0)
        {
            return;
        }

        float thickness = MathF.Max(2.25f * ImGuiHelpers.GlobalScale, 1.4f);
        Vector4 color = EditorColors.HousingPlacementInvalid;
        DrawBatch batch = _drawManager.BeginPass(DrawPassKind.HousingPlacement, "Housing Placement", DrawLayer.CurrentWindow);
        foreach (ObjectBoundsSnapshot boundsSnapshot in boundsSnapshots)
        {
            if (!evaluations.TryGetValue(boundsSnapshot.Id, out PlacementEvaluation? evaluation)
                || evaluation.Status != PlacementValidationStatus.Invalid)
            {
                continue;
            }

            AddBoundsOverlayBox(batch, boundsSnapshot, color, thickness);
        }
    }

    private void DrawCurrentWindowLayer(
        IReadOnlyList<ObjectBoundsSnapshot> boundsSnapshots,
        IReadOnlyDictionary<Guid, PlacementEvaluation>? placementEvaluations)
    {
        _boundsAnnotations.Clear();
        if (placementEvaluations is not null)
        {
            _placementBoundsAnnotationProvider.Append(placementEvaluations, _boundsAnnotations);
        }

        if (!_drawManager.HasPendingLayer(DrawLayer.CurrentWindow) && _boundsAnnotations.Count == 0 && !_sceneSelection.IsDragging)
        {
            return;
        }

        ImGuiViewportPtr viewport = ImGui.GetMainViewport();

        ImGuiHelpers.ForceNextWindowMainViewport();
        ImGui.SetNextWindowPos(viewport.Pos);
        ImGui.SetNextWindowSize(viewport.Size);
        using var windowRounding = ImRaii.PushStyle(ImGuiStyleVar.WindowRounding, 0f);
        using var windowBorderSize = ImRaii.PushStyle(ImGuiStyleVar.WindowBorderSize, 0f);

        const ImGuiWindowFlags overlayFlags =
            ImGuiWindowFlags.NoDecoration
          | ImGuiWindowFlags.NoInputs
          | ImGuiWindowFlags.NoNav
          | ImGuiWindowFlags.NoSavedSettings
          | ImGuiWindowFlags.NoBackground;

        using ImRaiiScope.WindowScope overlay = ImRaiiScope.Window("##objectEditorOverlay", overlayFlags);
        if (!overlay.Success)
        {
            return;
        }

        _sceneSelection.Draw(ImGui.GetWindowDrawList());
        if (!DrawContext.TryCaptureEditor(viewport.Pos, viewport.Size, DrawLayer.CurrentWindow, 1f, out DrawContext context))
        {
            return;
        }

        _drawManager.DrawLayer(context);
        _boundsAnnotationRenderer.Draw(
            ImGui.GetWindowDrawList(),
            boundsSnapshots,
            _boundsAnnotations,
            _gizmo.Settings.BoundsOverlaySpace,
            context);
    }

    private void AddBoundsDrawPass(
        DrawBatch batch,
        IReadOnlyList<SceneItemBoundsSnapshot> boundsSnapshots,
        float thickness,
        EditorSelectionRole selectionRole)
    {
        SceneBoundsInteractionSettings settings = _gizmo.Settings.BoundsInteractionSettings;
        bool selected = selectionRole != EditorSelectionRole.None;
        float opacity = selected ? settings.SelectedBoundsOpacity : settings.InactiveBoundsOpacity;
        foreach (SceneItemBoundsSnapshot boundsSnapshot in boundsSnapshots)
        {
            if (_boundsMemberGroups.TryGetValue(boundsSnapshot.Id, out Guid groupId)
                && (!_interaction.Selection.Contains(boundsSnapshot.Id) || _interaction.Selection.Contains(groupId)))
                continue;
            bool isGroup = _boundsGroupIds.Contains(boundsSnapshot.Id);
            bool shouldDraw = isGroup
                ? (settings.BoundsFilter & boundsSnapshot.Category) != SceneBoundsCategory.None && (!settings.ShowSelectedOnly || selected)
                : settings.ShouldDraw(boundsSnapshot.Category, selected);
            if (_interaction.Selection.GetRole(boundsSnapshot.Id) != selectionRole
                || !shouldDraw)
            {
                continue;
            }

            AddBoundsOverlayBox(
                batch,
                boundsSnapshot,
                isGroup && selectionRole != EditorSelectionRole.Primary
                    ? EditorColors.GroupAccent with { W = opacity }
                    : EditorColors.BoundsOverlay(boundsSnapshot.Category, opacity, selectionRole),
                thickness);
        }
    }

    private void AddBoundsOverlayBox(
        DrawBatch batch,
        SceneItemBoundsSnapshot boundsSnapshot,
        Vector4 color,
        float thickness)
    {
        if (boundsSnapshot is ObjectBoundsSnapshot { OverlayShapes: { } overlayShapes })
        {
            foreach (ObjectOverlayShapeSnapshot overlayShape in overlayShapes)
            {
                AddOverlayShape(
                    batch,
                    overlayShape,
                    color with { W = color.W * Math.Clamp(overlayShape.OpacityScale, 0f, 1f) },
                    thickness);
            }

            return;
        }

        Span<Vector3> worldCorners = stackalloc Vector3[BoundsOverlayGeometry.BoxCornerCount];
        BoundsOverlayGeometry.CopyBoxCorners(boundsSnapshot, _gizmo.Settings.BoundsOverlaySpace, worldCorners);
        ShapeBuilder.AddBox(batch, worldCorners, color, thickness);
    }

    private static void AddOverlayShape(DrawBatch batch, ObjectOverlayShapeSnapshot overlayShape, Vector4 color, float thickness)
    {
        switch (overlayShape.Kind)
        {
            case ObjectOverlayShapeKind.Sphere:
                ShapeBuilder.AddSphere(batch, overlayShape.Transform, overlayShape.Extent, color, thickness);
                break;
            case ObjectOverlayShapeKind.Cone:
                ShapeBuilder.AddCone(batch, overlayShape.Transform, overlayShape.Extent, overlayShape.AngleDegrees, color, thickness);
                break;
            case ObjectOverlayShapeKind.Box:
                ShapeBuilder.AddBox(batch, overlayShape.Transform, color, thickness);
                break;
        }
    }

    public bool IsWorldPicking => _worldPicker.BlocksSceneInput;
    public bool HasWorldPickerBounds => IsWorldPicking || (_worldPicker.IsOpen && (_worldPicker.State.LiveSelection is { HasBounds: true } || _worldPicker.BrowserHover is { HasBounds: true }));
    public bool IsSelecting => IsWorldPicking || _sceneSelection.IsActive || _viewportMouseInput.IsCapturing;

    public EditorSceneFrame PrepareFrame(bool allowSceneInteraction, bool processPointer = true)
    {
        EditorSceneFrame frame = CaptureFrame();

        if (IsWorldPicking)
        {
            _sceneSelection.Cancel();
            _gizmo.CancelInteractions();
            _sceneInputService.Deactivate();
        }
        else if (processPointer)
        {
            ScenePointerButtons pointerButtons = EditorInputUtility.CaptureScenePointerButtons(includeAuxiliaryButtons: true);
            bool inputActive = ProcessScenePointerInput(pointerButtons, allowSceneInteraction && !IsSelecting);
            HandleSceneSelectionInput(frame.ActiveSelection, frame.SceneBounds, allowSceneInteraction, inputActive);
        }
        else
        {
            CancelSceneSelection();
        }

        return RefreshFrame(frame);
    }

    internal EditorSceneFrame RefreshFrame(EditorSceneFrame frame)
        => ReferenceEquals(frame.Scene, _sceneState.GetEditorSceneData())
            && frame.SelectionRevision == _interaction.Selection.Revision
            && ReferenceEquals(frame.ObjectBounds, _sceneView.GetObjectBoundsSnapshots())
            && ReferenceEquals(frame.SceneBounds, GetEditorBoundsSnapshots(
                _sceneItemService.GetBoundsSnapshots(), frame.Scene.ItemLookup, frame.Scene.ActiveItemLookup))
                ? frame : CaptureFrame();

    private EditorSceneFrame CaptureFrame()
    {
        EditorSceneState.EditorSceneData scene = _sceneState.GetEditorSceneData();
        IReadOnlyList<ObjectBoundsSnapshot> objectBounds = _sceneView.GetObjectBoundsSnapshots();
        IReadOnlyList<SceneItemBoundsSnapshot> sceneBounds = GetEditorBoundsSnapshots(_sceneItemService.GetBoundsSnapshots(), scene.ItemLookup, scene.ActiveItemLookup);
        _sceneState.EvaluatePlacement(objectBounds);
        _interaction.SelectionChanged(_interaction.Selection.TryPrune(scene.SelectableItemIds));
        IReadOnlyList<SceneItemSnapshot> activeSelection = _interaction.Selection.HasSelection
            ? _interaction.Selection.ResolveSelectedItems(scene.ActiveItemLookup) : [];

        if (SceneSelectionTransformMath.HasLockedItems(activeSelection)
            && SceneGroupUtility.ResolveSelectedGroup(activeSelection) is not { Locked: false })
        {
            activeSelection = [];
        }

        _gizmo.NormalizeMode(activeSelection);
        return new EditorSceneFrame(scene, objectBounds, sceneBounds, activeSelection, _interaction.Selection.Revision);
    }

    public void DrawFrame(EditorSceneFrame frame, EditorScreenArea? obscuredArea, bool drawGizmo)
    {
        if (IsWorldPicking)
        {
            DrawWorldPicker();
            return;
        }

        frame = RefreshFrame(frame);
        DrawSceneTools(frame.ActiveSelection, frame.SceneBounds, frame.ObjectBounds, _sceneState.PlacementEvaluations,
            drawGizmo ? CreateGizmoDrawOptions(obscuredArea) : null);
    }

    public void DrawWorldPicker()
    {
        _drawManager.BeginFrame();
        SubmitWorldPickerBounds();
        DrawCurrentWindowLayer([], null);
    }

    private void SubmitWorldPickerBounds()
    {
        if (!_worldPicker.IsOpen)
        {
            return;
        }

        WorldAssetPickState state = _worldPicker.State;
        WorldAsset? hover = _worldPicker.IsPointerInScene && state.IsPicking && state.Hover.Status == WorldAssetPickStatus.Hit
            ? state.Hover.Asset : _worldPicker.BrowserHover;
        if (state.LiveSelection is not { HasBounds: true } && hover is not { HasBounds: true })
        {
            return;
        }

        DrawBatch batch = _drawManager.BeginPass(DrawPassKind.Bounds, "World Picker", DrawLayer.CurrentWindow);
        if (state.LiveSelection is { HasBounds: true } selected)
        {
            DrawBounds(selected, ThemeColors.AccentCyan);
        }

        if (hover is { HasBounds: true } && hover.InstanceId != state.LiveSelection?.InstanceId)
        {
            DrawBounds(hover, ThemeColors.WithAlpha(ThemeColors.AccentCyan, _worldPicker.BrowserHover is not null ? 0.35f : 0.7f));
        }

        void DrawBounds(WorldAsset asset, Vector4 color)
        {
            Span<Vector3> corners = stackalloc Vector3[BoundsOverlayGeometry.BoxCornerCount];
            ObjectShapeMath.CopyOrientedBoxCorners(asset.Bounds, corners);
            ShapeBuilder.AddBox(batch, corners, color, MathF.Max(1f, 1.5f * ImGuiHelpers.GlobalScale));
        }
    }

    public void Deactivate()
    {
        CancelSceneSelection();
        _gizmo.CancelInteractions();
        _sceneInputService.Deactivate();
    }

    private void CancelSceneSelection()
    {
        _sceneSelection.Cancel();
        if (!IsWorldPicking)
        {
            _viewportMouseInput.Cancel();
        }
    }

    private void DrawSceneTools(
        IReadOnlyList<SceneItemSnapshot> activeSelectedItems,
        IReadOnlyList<SceneItemBoundsSnapshot> sceneBoundsSnapshots,
        IReadOnlyList<ObjectBoundsSnapshot> objectBoundsSnapshots,
        IReadOnlyDictionary<Guid, PlacementEvaluation> placementEvaluations,
        GizmoDrawOptions? gizmoOptions)
    {
        _drawManager.BeginFrame();
        SubmitBoundsOverlay(_editorOverlayBoundsSnapshots);
        SubmitWorldPickerBounds();
        SubmitHousingPlacementOverlay(objectBoundsSnapshots, placementEvaluations);
        DrawCurrentWindowLayer(objectBoundsSnapshots, placementEvaluations);
        if (gizmoOptions.HasValue)
        {
            _gizmo.Draw(activeSelectedItems, sceneBoundsSnapshots, gizmoOptions.Value);
        }
    }

    private GizmoDrawOptions CreateGizmoDrawOptions(EditorScreenArea? obscuredArea)
        => new(IsSelecting || IsSceneInputBlockedByUi(), obscuredArea);

    private void HandleSceneSelectionInput(
        IReadOnlyList<SceneItemSnapshot> activeSelectedItems,
        IReadOnlyList<SceneItemBoundsSnapshot> boundsSnapshots,
        bool allowSceneInteraction,
        bool sceneInputActive)
    {
        ImGuiViewportPtr viewport = ImGui.GetMainViewport();
        ImGuiIOPtr io = ImGui.GetIO();
        bool cancel = !allowSceneInteraction || !_gizmo.Settings.BoundsInteractionSettings.SelectionEnabled
            || sceneInputActive || _sceneInputService.IsActive || !DesktopInputGuard.CanRoutePointerToCurrentProcess()
            || !ImGui.IsMousePosValid() || ImGui.IsAnyItemActive() || ImGui.IsKeyPressed(ImGuiKey.Escape, false);
        if (cancel)
        {
            CancelSceneSelection();
            return;
        }

        bool boxSelectionEnabled = _gizmo.Settings.BoundsInteractionSettings.BoxSelectionEnabled;
        if (!boxSelectionEnabled)
        {
            _sceneSelection.Cancel();
        }

        _viewportMouseInput.Configure(viewport.Pos, viewport.Size, !IsSceneSelectionBlockedByUi(),
            boxSelectionEnabled ? ViewportMouseCapture.Viewport : ViewportMouseCapture.None);
        for (int sample = 0; sample < 2 && _viewportMouseInput.TryRead(out ViewportMouseInput input); ++sample)
        {
            if (input.Pressed && (IsSceneSelectionBlockedByUi()
                || _gizmo.IsSelectionBlocked(activeSelectedItems, boundsSnapshots, input.Position)))
            {
                CancelSceneSelection();
                break;
            }

            _sceneSelection.ProcessPointer(new(
                new EditorScreenArea(viewport.Pos, viewport.Pos + viewport.Size), input.Position, input.Buttons,
                input.Pressed, input.Cancelled, input.Control, io.MouseDragThreshold * ImGuiHelpers.GlobalScale, boxSelectionEnabled));
        }
    }

    private bool ProcessScenePointerInput(ScenePointerButtons pointerButtons, bool allowNewInput)
    {
        if (!_sceneInputService.IsActive)
        {
            return false;
        }

        if (ImGui.IsKeyPressed(ImGuiKey.Escape))
        {
            _sceneInputService.Deactivate();
            return false;
        }

        ImGuiViewportPtr viewport = ImGui.GetMainViewport();
        ImGuiIOPtr io = ImGui.GetIO();
        bool ownsPointer = _sceneInputService.ProcessPointer(
            viewport.Pos,
            viewport.Size,
            io.MousePos,
            pointerButtons,
            io.MouseWheel,
            allowNewInput && !IsSceneInputBlockedByUi());
        if (ownsPointer)
        {
            ImGui.SetNextFrameWantCaptureMouse(true);
        }

        return ownsPointer;
    }

    private static bool IsSceneSelectionBlockedByUi()
    {
        var io = ImGui.GetIO();
        return IsSceneInputBlockedByUi() || io.WantCaptureMouse;
    }

    private static bool IsSceneInputBlockedByUi()
        => ImGui.IsAnyItemActive()
           || ImGui.IsWindowHovered(ImGuiHoveredFlags.AnyWindow);

}

internal readonly record struct EditorSceneFrame(
    EditorSceneState.EditorSceneData Scene,
    IReadOnlyList<ObjectBoundsSnapshot> ObjectBounds,
    IReadOnlyList<SceneItemBoundsSnapshot> SceneBounds,
    IReadOnlyList<SceneItemSnapshot> ActiveSelection,
    int SelectionRevision);
