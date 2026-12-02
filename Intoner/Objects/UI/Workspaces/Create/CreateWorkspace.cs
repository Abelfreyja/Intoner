using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Intoner.Objects.Catalog;
using Intoner.Objects.Library;
using Intoner.Objects.Models;
using Intoner.Objects.Runtime;
using Intoner.Objects.UI.Components;
using System.Numerics;

namespace Intoner.Objects.UI;

internal sealed class CreateWorkspace
{
    private readonly IObjectHousingModePolicy _housingModePolicy;
    private readonly EditorOverlayLayer _editorOverlayLayer;
    private readonly SceneTransformEditor _transformEditor;
    private readonly EditorColorField _colors = new();
    private readonly FurnitureModelEditor _furnitureEditor;
    private readonly ObjectEditorCatalog _catalogInfo;
    private readonly EditorAssetSoundQuery _assetSound;
    private readonly CreateBrowserSelection _browserSelection;
    private readonly ObjectCreationDraft _draft;
    private readonly ObjectPreviewRenderer _preview;
    private readonly CreatePlacementControls _placementControls;
    private readonly ObjectCatalogBrowser _catalogBrowser;
    private readonly ObjectLibraryBrowser _libraryBrowser;
    private readonly LibraryPresetMenu _presetMenu;
    private const string PreviewControlsText = "drag to rotate | scroll to zoom | double click to reset";

    public CreateWorkspace(
        IObjectHousingModePolicy housingModePolicy,
        EditorOverlayLayer editorOverlayLayer,
        SceneTransformEditor transformEditor,
        FurnitureModelEditor furnitureEditor,
        ObjectEditorCatalog catalogInfo,
        EditorAssetSoundQuery assetSound,
        CreateBrowserSelection browserSelection,
        ObjectCreationDraft draft,
        ObjectPreviewRenderer preview,
        CreatePlacementControls placementControls,
        ObjectCatalogBrowser catalogBrowser,
        ObjectLibraryBrowser libraryBrowser,
        LibraryPresetMenu presetMenu)
    {
        _housingModePolicy     = housingModePolicy;
        _editorOverlayLayer    = editorOverlayLayer;
        _transformEditor       = transformEditor;
        _furnitureEditor       = furnitureEditor;
        _catalogInfo           = catalogInfo;
        _assetSound            = assetSound;
        _browserSelection      = browserSelection;
        _draft                 = draft;
        _preview               = preview;
        _placementControls     = placementControls;
        _catalogBrowser        = catalogBrowser;
        _libraryBrowser        = libraryBrowser;
        _presetMenu            = presetMenu;
    }

    internal void DrawBrowser(ObjectCatalogData catalog)
    {
        ObjectCatalogBrowser.ActiveCatalog activeCatalog = _catalogBrowser.ResolveActiveCatalog(catalog);

        if (_browserSelection.Source == CreateBrowserSelection.CreateBrowserSource.Library)
        {
            _libraryBrowser.DrawObjectLibraryBrowser(activeCatalog.Count);
            return;
        }

        _catalogBrowser.DrawCatalogPanel(activeCatalog);
    }

    private void DrawCreateHero(FontAwesomeIcon icon, string title, string description)
    {
        var accent = ThemeColors.AccentPrimary;
        EditorCard.DrawPanelCard(
            "create-hero",
            ThemeColors.ButtonDefault with { W = 0.30f },
            accent with { W = 0.28f },
            EditorLayout.Scaled(8f),
            EditorLayout.ResolveObjectListCardPadding(),
            () =>
            {
                Vector2 start = ImGui.GetCursorPos();
                float availableWidth = ImGui.GetContentRegionAvail().X;
                float actionEdge = ResolveCreateBrowserActionButtonEdge();
                Vector2 spacing = ImGui.GetStyle().ItemSpacing;
                float iconWidth = EditorIconText.MeasureWidth(icon, string.Empty, string.Empty);
                float textWidth = MathF.Max(0f, availableWidth - iconWidth - actionEdge - spacing.X);
                float lineHeight = ImGui.GetTextLineHeight();
                Vector2 textStart = ImGui.GetCursorScreenPos() + new Vector2(iconWidth, 0f);
                EditorTextUtility.ClippedText clippedTitle = EditorTextUtility.ClipTextToWidthResult(title, textWidth);
                EditorTextUtility.ClippedText clippedDescription = EditorTextUtility.ClipTextToWidthResult(description, textWidth);
                EditorIconText.Draw(icon, clippedTitle.Text, clippedDescription.Text, accent);
                if (ImGui.IsWindowHovered())
                {
                    Vector2 textSize = new(textWidth, lineHeight);
                    EditorTextUtility.AttachTooltipIfClipped(textStart, textSize, title, clippedTitle.IsClipped);
                    EditorTextUtility.AttachTooltipIfClipped(
                        textStart + new Vector2(0f, lineHeight + spacing.Y), textSize, description, clippedDescription.IsClipped);
                }

                ImGui.SetCursorPos(new Vector2(
                    start.X + MathF.Max(0f, availableWidth - actionEdge),
                    start.Y));
                DrawCreateBrowserActionButton();
                ImGui.SetCursorPos(start);
                ImGui.Dummy(new Vector2(availableWidth, MathF.Max(actionEdge, lineHeight * 2f + spacing.Y)));
            });
    }

    private void DrawScrollableCreateSettingsCard(string id, float height, Action content)
    {
        Vector4 accent = ThemeColors.AccentPrimary;
        Vector4 background = ThemeColors.ButtonDefault with { W = 0.24f };
        float rounding = EditorLayout.Scaled(8f);
        Vector2 padding = EditorLayout.ResolveObjectListCardPadding();

        EditorCard.DrawPanelCard(
            id,
            background,
            accent with { W = 0.18f },
            rounding,
            padding,
            height,
            () =>
            {
                float innerHeight = EditorLayout.Positive(height - (padding.Y * 2f) - ImGui.GetStyle().ItemSpacing.Y);

                using var childBg = ImRaii.PushColor(ImGuiCol.ChildBg, Vector4.Zero);
                _preview.ResetHover();
                using var child = EditorScrollList.Begin(
                    $"##{id}_scroll",
                    new Vector2(0f, innerHeight),
                    _editorOverlayLayer.CreateScrollPanelOptions(background, rounding, accent),
                    false,
                    ImGuiWindowFlags.NoScrollWithMouse);
                if (child)
                {
                    content();

                    var childHovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
                    _ = EditorScrollList.ScrollCurrentWindowFromMouseWheel(
                        childHovered && !_preview.IsHovered);
                }
            });
    }

    private float ResolveCreateBrowserActionButtonEdge()
        => EditorIconButton.MeasureMaxEdge(
            FontAwesomeIcon.LayerGroup,
            FontAwesomeIcon.FolderPlus,
            SceneItemPresentation.ResolveObjectKindIcon(_browserSelection.Kind));

    private void DrawCreateBrowserActionButton()
    {
        float edge = ResolveCreateBrowserActionButtonEdge();
        if (_browserSelection.Source == CreateBrowserSelection.CreateBrowserSource.Library)
        {
            FontAwesomeIcon catalogIcon = SceneItemPresentation.ResolveObjectKindIcon(_browserSelection.Kind);
            if (EditorIconButton.DrawToggle(
                    "createOpenCatalog",
                    catalogIcon,
                    new Vector2(edge),
                    false,
                    ThemeColors.AccentPrimary,
                    ThemeColors.AccentPrimary,
                    $"Open in {_browserSelection.Kind.GetDisplayName()} Catalog"))
            {
                _catalogBrowser.OpenCurrentDraftInCatalog();
            }

            return;
        }

        _draft.TryCaptureCurrentLibraryPreset(out string name, out ObjectLibraryPreset? preset);
        _presetMenu.DrawPresetButton(name, preset, edge);
    }

    internal void DrawCreatePanel(IReadOnlyList<ObjectKindInfo> kindInfos)
    {
        if (_browserSelection.Kind == ObjectKind.Furniture && !_housingModePolicy.AllowsFurniturePath(_draft.Furniture.Model.SharedGroupPath))
        {
            _draft.ClearFurnitureCatalogSelection();
        }

        ObjectKind kind = _browserSelection.Kind;
        FontAwesomeIcon icon = SceneItemPresentation.ResolveObjectKindIcon(kind);
        string title = ObjectEditorCatalog.ResolveCreateObjectTitle(kind);
        string description = kind switch
        {
            ObjectKind.BgObject  => "Create a specific world object anywhere.",
            ObjectKind.Furniture => "Create housing furniture object anywhere.",
            ObjectKind.Vfx       => "Create a VFX object anywhere.",
            ObjectKind.Light     => "Create a light object from /gpose anywhere.",
            _                    => throw new InvalidOperationException($"unsupported draft kind {kind}"),
        };
        (title, description) = kind switch
        {
            ObjectKind.BgObject when !string.IsNullOrWhiteSpace(_draft.BgObject.Model.ModelPath)
                => (_catalogInfo.ResolveCatalogName(ObjectCatalogKind.BgObject, _draft.BgObject.Model.ModelPath, title), _draft.BgObject.Model.ModelPath),
            ObjectKind.Furniture when !string.IsNullOrWhiteSpace(_draft.Furniture.Model.SharedGroupPath)
                => (_catalogInfo.ResolveFurnitureCatalogName(_draft.Furniture.Model), _draft.Furniture.Model.SharedGroupPath),
            ObjectKind.Vfx when !string.IsNullOrWhiteSpace(_draft.Vfx.Model.VfxPath)
                => (_catalogInfo.ResolveCatalogName(ObjectCatalogKind.Vfx, _draft.Vfx.Model.VfxPath, title), _draft.Vfx.Model.VfxPath),
            ObjectKind.Light when ObjectEditorCatalog.FindLightCatalogEntry(_draft.Light.Model.LightType) is { } light
                => (light.Name, light.Description),
            _ => (title, description),
        };
        var spacingY = ImGui.GetStyle().ItemSpacing.Y;
        float actionHostHeight = CreatePlacementControls.MeasureHeight();

        DrawCreateHero(icon, title, description);
        var availableAfterHero = ImGui.GetContentRegionAvail().Y;
        var settingsHostHeight = MathF.Max(
            40f * ImGuiHelpers.GlobalScale,
            availableAfterHero - actionHostHeight - spacingY);

        ObjectKindInfo? kindInfo = FindKindInfo(kindInfos, kind);
        if (kindInfo is null)
        {
            return;
        }

        string id = kind.ToString().ToLowerInvariant();
        DrawScrollableCreateSettingsCard($"{id}-settings", MathF.Max(1f, settingsHostHeight), () =>
        {
            switch (_browserSelection.Kind)
            {
                case ObjectKind.BgObject:
                    DrawBgObjectCreateSettings();
                    break;
                case ObjectKind.Furniture:
                    DrawFurnitureCreateSettings();
                    break;
                case ObjectKind.Vfx:
                    DrawVfxCreateSettings();
                    break;
                case ObjectKind.Light:
                    DrawLightCreateSettings();
                    break;
            }
        });

        _placementControls.Draw(id, kindInfo, actionHostHeight);
    }

    private void DrawBgObjectCreateSettings()
    {
        _preview.DrawPreviewSection(
            "bgobject-preview",
            PreviewControlsText,
            ObjectCatalogKind.BgObject,
            _draft.BgObject.Model.ModelPath,
            _draft.BgObject.Preview);

        ImGuiHelpers.ScaledDummy(6f);

        using var bgObjectSettingsTable = EditorPropertyTable.Begin("bgobjectCreate");
        if (bgObjectSettingsTable)
        {
            EditorPropertyTable.Checkbox("bgobjectCreateVisible", "Visible", ref _draft.BgObject.Visible);
            _transformEditor.DrawScaleClipboardRow("bgobjectCreateScale", ref _draft.BgObject.Scale);
            ObjectModelEditor.DrawBgObjectRows(new(ref _draft.BgObject.Model, _colors), _catalogInfo.ResolveBgObjectCatalogInfo(_draft.BgObject.Model.ModelPath));
        }
    }

    private void DrawFurnitureCreateSettings()
    {
        _preview.DrawPreviewSection(
            "furniture-preview",
            PreviewControlsText,
            _draft.Furniture.Model,
            _draft.Furniture.Preview);

        ImGuiHelpers.ScaledDummy(6f);

        using (var furnitureSettingsTable = EditorPropertyTable.Begin("furnitureCreate"))
        {
            if (furnitureSettingsTable)
            {
                EditorPropertyTable.Checkbox("furnitureCreateVisible", "Visible", ref _draft.Furniture.Visible);
                _transformEditor.DrawScaleClipboardRow("furnitureCreateScale", ref _draft.Furniture.Scale);
                _furnitureEditor.Draw(new(ref _draft.Furniture.Model, _colors));
            }
        }
    }

    private void DrawLightCreateSettings()
    {
        using (var lightSettingsTable = EditorPropertyTable.Begin("lightCreate"))
        {
            if (lightSettingsTable)
            {
                EditorPropertyTable.Checkbox("lightCreateVisible", "Visible", ref _draft.Light.Visible);
            }
        }

        using var lightModelTable = EditorPropertyTable.Begin("lightModel_create");
        if (lightModelTable)
        {
            ObjectModelEditor.DrawLightRows(new(ref _draft.Light.Model, _colors), includeLightType: false);
        }
    }

    private void DrawVfxCreateSettings()
    {
        using var vfxSettingsTable = EditorPropertyTable.Begin("vfxCreate");
        if (!vfxSettingsTable)
        {
            return;
        }

        EditorPropertyTable.Checkbox("vfxCreateVisible", "Visible", ref _draft.Vfx.Visible);
        var vfxModel = _draft.Vfx.Model;
        ModelPropertyEditor<VfxModel> rows = new(ref vfxModel, _colors);
        rows.Path(_catalogInfo.VfxPath);
        bool canUseReplayLoop = _catalogInfo.CanLoopVfx(vfxModel.VfxPath);
        if (!canUseReplayLoop && vfxModel.Loop)
        {
            vfxModel = vfxModel with { Loop = false };
        }

        ObjectModelEditor.DrawVfxRows(rows, canUseReplayLoop, _assetSound.HasSound(vfxModel.VfxPath));
        _draft.Vfx.Model = vfxModel;

        _transformEditor.DrawScaleClipboardRow("vfxCreateScale", ref _draft.Vfx.Scale);
    }

    private static ObjectKindInfo? FindKindInfo(IReadOnlyList<ObjectKindInfo> kindInfos, ObjectKind kind)
    {
        return kindInfos.FirstOrDefault(info => info.Kind == kind);
    }
}
