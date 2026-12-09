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
    private EditorSceneState.EditorSceneData? _boundsScene;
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
        IReadOnlyList<SceneItemBoundsSnapshot> boundsSnapshots, EditorSceneState.EditorSceneData scene)
    {
        if (ReferenceEquals(_editorBoundsSource, boundsSnapshots) && _boundsScene is { } previous
            && (ReferenceEquals(previous, scene) || HasSameBoundsInputs(boundsSnapshots, previous, scene)))
        {
            _boundsScene = scene;
            return _editorBoundsSnapshots;
        }

        _editorBoundsSource = boundsSnapshots;
        _boundsScene = scene;
        _boundsGroupIds.Clear();
        List<SceneItemBoundsSnapshot> physical = new(boundsSnapshots.Count);
        Dictionary<Guid, List<SceneItemBoundsSnapshot>> groupMembers = [];
        foreach (var bounds in boundsSnapshots)
        {
            if (!scene.ItemLookup.TryGetValue(bounds.Id, out var item))
                continue;
            physical.Add(bounds);
            if (item is not ObjectSnapshot { GroupId: { } groupId })
                continue;
            if (!groupMembers.TryGetValue(groupId, out var members))
            {
                members = [];
                groupMembers.Add(groupId, members);
            }
            members.Add(bounds);
        }

        List<SceneItemBoundsSnapshot>? overlays = null;
        foreach ((Guid id, var members) in groupMembers)
        {
            if (scene.FindCurrentItem(id) is not SceneGroupSnapshot group || SceneGroupBoundsGeometry.Create(group, members) is not { } bounds)
                continue;
            overlays ??= new(physical);
            overlays.Add(bounds);
            _boundsGroupIds.Add(id);
        }
        _editorBoundsSnapshots = physical;
        _editorOverlayBoundsSnapshots = overlays ?? physical;
        return physical;
    }

    private static bool HasSameBoundsInputs(IReadOnlyList<SceneItemBoundsSnapshot> bounds,
        EditorSceneState.EditorSceneData previous, EditorSceneState.EditorSceneData current)
    {
        for (int i = 0; i < bounds.Count; ++i)
        {
            Guid itemId = bounds[i].Id;
            bool wasPlaced = previous.ItemLookup.TryGetValue(itemId, out var before);
            bool isPlaced = current.ItemLookup.TryGetValue(itemId, out var after);
            Guid? group = (after as ObjectSnapshot)?.GroupId;

            if (wasPlaced != isPlaced || (before as ObjectSnapshot)?.GroupId != group)
                return false;

            if (group is { } id && (previous.FindCurrentItem(id) as SceneGroupSnapshot)?.Transform.RotationDegrees
                != (current.FindCurrentItem(id) as SceneGroupSnapshot)?.Transform.RotationDegrees)
                return false;
        }

        return true;
    }

    private void SubmitBoundsOverlay(IReadOnlyList<SceneItemBoundsSnapshot> boundsSnapshots, EditorSceneState.EditorSceneData scene)
    {
        SceneBoundsInteractionSettings settings = _gizmo.Settings.BoundsInteractionSettings;

        if (!settings.BoundsEnabled || boundsSnapshots.Count == 0)
            return;

        float thickness = MathF.Max(1.5f * ImGuiHelpers.GlobalScale, 1f);
        DrawBatch batch = _drawManager.BeginPass(DrawPassKind.Bounds, "Bounds", DrawLayer.CurrentWindow);
        var selection = _interaction.Selection;
        DrawRole(EditorSelectionRole.None);
        DrawRole(EditorSelectionRole.Secondary);
        DrawRole(EditorSelectionRole.Primary);

        void DrawRole(EditorSelectionRole role)
        {
            bool selected = role != EditorSelectionRole.None;
            float opacity = selected ? settings.SelectedBoundsOpacity : settings.InactiveBoundsOpacity;
            foreach (SceneItemBoundsSnapshot bounds in boundsSnapshots)
            {
                if (selection.GetRole(bounds.Id) != role || !settings.ShouldDraw(bounds.Category, selected))
                    continue;

                Guid owner = selection.ResolveWorldSelectionId(bounds.Id);
                if (owner != bounds.Id && _boundsGroupIds.Contains(owner) && !selection.IsExplicitlySelected(bounds.Id))
                    continue;

                if (selected && bounds is ObjectBoundsSnapshot { Kind: ObjectKind.Light } && selection.IsExplicitlySelected(bounds.Id))
                    continue;

                Vector4 color = _boundsGroupIds.Contains(bounds.Id) && role != EditorSelectionRole.Primary
                    ? EditorColors.GroupAccent with { W = opacity }
                    : EditorColors.BoundsOverlay(bounds.Category, opacity, role);

                AddBoundsShape(batch, bounds, scene, color, thickness);
            }
        }
    }

    private void AddBoundsShape(DrawBatch batch, SceneItemBoundsSnapshot bounds, EditorSceneState.EditorSceneData scene, Vector4 color, float thickness)
    {
        if (bounds is ObjectBoundsSnapshot { Kind: ObjectKind.Light })
        {
            if (scene.ActiveItemLookup.GetValueOrDefault(bounds.Id) is ObjectSnapshot light)
                LightOverlay.DrawOrigin(batch, light.Transform, color, thickness);

            return;
        }

        Span<Vector3> corners = stackalloc Vector3[BoundsOverlayGeometry.BoxCornerCount];
        BoundsOverlayGeometry.CopyBoxCorners(bounds, _gizmo.Settings.BoundsOverlaySpace, corners);
        ShapeBuilder.AddBox(batch, corners, color, thickness);
    }

    private void SubmitSelectedLights(IReadOnlyDictionary<Guid, SceneItemSnapshot> active)
    {
        var selection = _interaction.Selection;
        var ids = selection.SelectedItemIds;
        for (int last = ids.Count - 1; last >= 0; --last)
        {
            if (active.GetValueOrDefault(ids[last]) is not ObjectSnapshot { Model: LightModel model } light)
                continue;

            float scale = ImGuiHelpers.GlobalScale;
            DrawBatch batch = _drawManager.BeginPass(DrawPassKind.Bounds, "Selected Lights", DrawLayer.CurrentWindow);
            LightOverlay.DrawRange(batch, light.Transform, model, scale);
            for (int i = 0; i <= last; ++i)
            {
                if (active.GetValueOrDefault(ids[i]) is ObjectSnapshot { Model: LightModel } selected)
                {
                    Vector4 color = EditorColors.BoundsOverlay(SceneBoundsCategory.Light, 0.95f, selection.GetRole(selected.Id));
                    LightOverlay.DrawOrigin(batch, selected.Transform, color, 2f * scale);
                }
            }
            break;
        }
    }

    private void SubmitHousingPlacementOverlay(
        EditorSceneFrame frame,
        IReadOnlyDictionary<Guid, PlacementEvaluation> evaluations)
    {
        if (frame.ObjectBounds.Count == 0 || evaluations.Count == 0)
        {
            return;
        }

        float thickness = MathF.Max(2.25f * ImGuiHelpers.GlobalScale, 1.4f);
        Vector4 color = EditorColors.HousingPlacementInvalid;
        DrawBatch batch = _drawManager.BeginPass(DrawPassKind.HousingPlacement, "Housing Placement", DrawLayer.CurrentWindow);
        foreach (ObjectBoundsSnapshot boundsSnapshot in frame.ObjectBounds)
        {
            if (!evaluations.TryGetValue(boundsSnapshot.Id, out PlacementEvaluation? evaluation)
                || evaluation.Status != PlacementValidationStatus.Invalid)
            {
                continue;
            }

            AddBoundsShape(batch, boundsSnapshot, frame.Scene, color, thickness);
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

    public bool IsWorldPicking => _worldPicker.BlocksSceneInput;
    public bool HasWorldPickerBounds => IsWorldPicking || (_worldPicker.IsOpen && (_worldPicker.State.LiveSelection is { HasBounds: true } || _worldPicker.BrowserHover is { HasBounds: true }));
    public bool IsSelecting => IsWorldPicking || _sceneSelection.IsActive || _viewportMouseInput.IsCapturing;

    public EditorSceneFrame PrepareFrame(bool allowSceneInteraction, bool processPointer = true)
    {
        EditorSceneFrame frame = RefreshFrame();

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

    internal EditorSceneFrame RefreshFrame(EditorSceneFrame? previous = null)
    {
        EditorSceneState.EditorSceneData scene = _sceneState.GetEditorSceneData();
        IReadOnlyList<ObjectBoundsSnapshot> objectBounds = _sceneView.GetObjectBoundsSnapshots();
        IReadOnlyList<SceneItemBoundsSnapshot> sceneBounds = GetEditorBoundsSnapshots(_sceneItemService.GetBoundsSnapshots(), scene);
        if (previous is { } frame && ReferenceEquals(frame.Scene, scene) && frame.SelectionRevision == _interaction.Selection.Revision
            && ReferenceEquals(frame.ObjectBounds, objectBounds) && ReferenceEquals(frame.SceneBounds, sceneBounds))
            return frame;

        _sceneState.EvaluatePlacement(scene.CurrentObjects, objectBounds);
        _interaction.SelectionChanged(_interaction.Selection.TryPrune(scene.SelectableItemIds));
        IReadOnlyList<SceneItemSnapshot> activeSelection = _sceneState.ResolveSelectedCurrentItems(scene, activeOnly: true);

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
        _drawManager.BeginFrame();
        SubmitBoundsOverlay(_editorOverlayBoundsSnapshots, frame.Scene);
        SubmitSelectedLights(frame.Scene.ActiveItemLookup);
        SubmitWorldPickerBounds();
        var evaluations = _sceneState.PlacementEvaluations;
        SubmitHousingPlacementOverlay(frame, evaluations);
        DrawCurrentWindowLayer(frame.ObjectBounds, evaluations);
        if (drawGizmo)
            _gizmo.Draw(frame.ActiveSelection, frame.SceneBounds, CreateGizmoDrawOptions(obscuredArea));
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
