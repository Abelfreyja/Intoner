using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Intoner.Objects.Catalog;
using Intoner.Objects.Library;
using Intoner.Objects.Models;
using Intoner.Objects.Preview;
using Intoner.Objects.Runtime;
using Intoner.Objects.UI.Components;
using Intoner.Objects.Utils;
using System.Numerics;

namespace Intoner.Objects.UI;

/// <summary> reuses descriptors while their tiles are visible in the catalog grid </summary>
internal sealed class CatalogGridPreviews
{
    private Dictionary<ObjectCatalogEntry, PreviewAsset> _previous = [];
    private Dictionary<ObjectCatalogEntry, PreviewAsset> _visible = [];

    public void BeginFrame()
    {
        (_previous, _visible) = (_visible, _previous);
        _visible.Clear();
    }

    public PreviewAsset Get(ObjectCatalogEntry entry)
    {
        if (!_visible.TryGetValue(entry, out PreviewAsset? asset))
        {
            asset = _previous.TryGetValue(entry, out PreviewAsset? previous) ? previous : CatalogPreviewAssetFactory.Create(entry);
            _visible.Add(entry, asset);
        }

        return asset;
    }
}

internal sealed class ObjectCatalogBrowser
{
    private readonly IObjectHousingModePolicy _housingModePolicy;
    private readonly PreviewService _previewService;
    private readonly EditorFilterBar _filterBar;
    private readonly ObjectBrowserRowRenderer _browserRows;
    private readonly CreateBrowserSelection _browserSelection;
    private readonly ObjectCreationDraft _draft;
    private readonly LibraryPresetMenu _presetMenu;
    private readonly ObjectBrowserPanel _browserPanel;
    private readonly CatalogLibraryStatus _libraryStatus;
    private readonly FurnitureCatalogView _furnitureView = new();
    private readonly CatalogGridPreviews _gridPreviews = new();
    private readonly AssetCatalogState _bgObjects = new(
        "##bgobjectCatalog", "search name, row, territory, or path", "No bgobject entries match the current filter.",
        CatalogLayoutMode.List);
    private readonly AssetCatalogState _furniture = new(
        "##furnitureCatalog", "search name, row, category, or path", "No furniture entries match the current filter.",
        CatalogLayoutMode.List);
    private readonly AssetCatalogState _vfx = new(
        "##vfxCatalog", "search name, category, or path", "No VFX entries match the current filter.",
        allFiltersLabel: "All categories");
    private string _lightFilter = string.Empty;
    private bool _focusCurrentCatalogEntry;

    public ObjectCatalogBrowser(
        IObjectHousingModePolicy housingModePolicy,
        PreviewService previewService,
        EditorFilterBar filterBar,
        ObjectBrowserRowRenderer browserRows,
        CreateBrowserSelection browserSelection,
        ObjectCreationDraft draft,
        LibraryPresetMenu presetMenu,
        ObjectBrowserPanel browserPanel,
        CatalogLibraryStatus libraryStatus)
    {
        _housingModePolicy = housingModePolicy;
        _previewService    = previewService;
        _filterBar         = filterBar;
        _browserRows       = browserRows;
        _browserSelection  = browserSelection;
        _draft             = draft;
        _presetMenu        = presetMenu;
        _browserPanel      = browserPanel;
        _libraryStatus     = libraryStatus;
    }

    private enum CatalogLayoutMode
    {
        List,
        Grid,
    }

    private sealed class AssetCatalogState(
        string id,
        string searchHint,
        string emptyText,
        CatalogLayoutMode? layout = null,
        string allFiltersLabel = "All")
    {
        public readonly string Id = id;
        public readonly string SearchHint = searchHint;
        public readonly string EmptyText = emptyText;
        public readonly string AllFiltersLabel = allFiltersLabel;

        public string Search = string.Empty;
        public string SelectedFilter = string.Empty;
        public CatalogLayoutMode? Layout = layout;
    }

    internal readonly record struct ActiveCatalog(
        ObjectCatalogSection? Section,
        IReadOnlyList<LightCatalogEntry>? LightEntries)
    {
        public int Count => Section?.Count ?? LightEntries?.Count ?? 0;
    }

    internal ActiveCatalog ResolveActiveCatalog(ObjectCatalogData catalog)
        => _browserSelection.Kind switch
        {
            ObjectKind.BgObject => new(catalog.BgObjects, null),
            ObjectKind.Furniture => new(catalog.Furniture, null),
            ObjectKind.Vfx => new(catalog.Vfx, null),
            ObjectKind.Light => new(null, ObjectEditorCatalog.LightCatalogEntries),
            _ => default,
        };

    internal void DrawCatalogPanel(ActiveCatalog catalog)
    {
        _gridPreviews.BeginFrame();
        switch (catalog.Section)
        {
            case { Kind: ObjectCatalogKind.BgObject } bgObjects:
                DrawAssetCatalogBrowser(bgObjects, ObjectKind.BgObject, _bgObjects);
                break;
            case { Kind: ObjectCatalogKind.Furniture } furniture:
                DrawFurnitureCatalogBrowser(furniture);
                break;
            case { Kind: ObjectCatalogKind.Vfx } vfx:
                DrawAssetCatalogBrowser(vfx, ObjectKind.Vfx, _vfx);
                break;
            case null when catalog.LightEntries is { } lights:
                DrawLightCatalogBrowser(lights);
                break;
        }
    }

    private void DrawLightCatalogBrowser(IReadOnlyList<LightCatalogEntry> entries)
    {
        const string Id = "##lightCatalog";
        IReadOnlyList<LightCatalogEntry> filteredEntries = FilterLightCatalogEntries(entries, _lightFilter);

        if (_browserPanel.DrawBrowserHeader(
                new(Id, "Light Catalog", "search light type or description"),
                new(entries.Count, filteredEntries.Count),
                ref _lightFilter))
        {
            filteredEntries = FilterLightCatalogEntries(entries, _lightFilter);
        }

        int focusIndex = _focusCurrentCatalogEntry
            ? ConsumeCatalogFocusIndex(filteredEntries, entry => entry.Type == _draft.Light.Model.LightType)
            : -1;

        _browserPanel.DrawEntries(
            Id,
            filteredEntries,
            "No light types match the current filter.",
            focusIndex,
            (entry, itemHeight) =>
            {
                ObjectLibraryPreset libraryPreset = ObjectEditorCatalog.CreateCatalogLibraryPreset(entry);
                _ = _browserRows.DrawObjectBrowserRow(
                    new ObjectBrowserRowRenderer.ObjectBrowserRow
                    {
                        Id = $"lightCatalog:{entry.Type}",
                        Title = entry.Name,
                        Detail = entry.Description,
                        TrailingBadge = ObjectEditorCatalog.ResolveLightTypeBadge(entry),
                        Badges = _libraryStatus.ResolveCatalogBadges(libraryPreset),
                        Selected = _draft.Light.Model.LightType == entry.Type,
                    },
                    itemHeight,
                    () => _draft.Light.Model = _draft.Light.Model with { LightType = entry.Type });
                _presetMenu.DrawCatalogEntryMenu(
                    $"light:{entry.Type}",
                    entry.Name,
                    libraryPreset);
            });
    }

    private void DrawAssetCatalogBrowser(ObjectCatalogSection section, ObjectKind kind, AssetCatalogState state)
    {
        string selectedPath = GetSelectedAssetPath(kind);
        DrawFilteredCatalog(section, state, () => section.Filter(state.Search, state.SelectedFilter), IsSelected,
            (entry, height) => DrawCatalogEntryCard(entry, IsSelected(entry), () => Toggle(entry), height),
            DrawTile);

        bool IsSelected(ObjectCatalogEntry entry)
            => string.Equals(selectedPath, entry.PlacementPath, StringComparison.OrdinalIgnoreCase);

        void Toggle(ObjectCatalogEntry entry)
            => _draft.SelectAssetPath(kind, ObjectCreationDraft.ToggleCatalogSelectionPath(GetSelectedAssetPath(kind), entry.PlacementPath));

        void DrawTile(ObjectCatalogEntry entry, Vector2 size)
        {
            string id = $"{entry.Source}:{entry.RowId}:{entry.PlacementPath}";
            DrawCatalogGridTile($"bgobjectCatalogGrid:{id}", entry, IsSelected(entry), () => Toggle(entry), size);
            _presetMenu.DrawCatalogEntryMenu($"bgobject-grid:{id}", entry.Name, entry, ObjectEditorCatalog.CreateCatalogLibraryPreset);
        }
    }

    private void DrawFurnitureCatalogBrowser(ObjectCatalogSection section)
    {
        ObjectHousingModeState housing = _housingModePolicy.GetState();
        DrawFilteredCatalog(section, _furniture,
            () => _furnitureView.GetEntries(section, _furniture.Search, _furniture.SelectedFilter, housing, _draft.Furniture.Model),
            _draft.IsFurnitureCatalogSelection,
            (row, height) => DrawFurnitureCatalogEntryCard(row, _draft.IsFurnitureCatalogSelection(row),
                () => _draft.ToggleFurnitureCatalogSelection(row), height), DrawTile);

        void DrawTile(ObjectCatalogFurnitureResult row, Vector2 size)
        {
            string id = $"{row.Entry.Source}:{row.Variant.HousingRowId}:{row.Variant.ItemRowId}:{row.Entry.PlacementPath}";
            DrawCatalogGridTile($"furnitureCatalogGrid:{id}", row.Entry, _draft.IsFurnitureCatalogSelection(row),
                () => _draft.ToggleFurnitureCatalogSelection(row), size, row.Variant);
            _presetMenu.DrawCatalogEntryMenu($"furniture-grid:{id}", row.Variant.Name, row, ObjectEditorCatalog.CreateCatalogLibraryPreset);
        }
    }

    private void DrawFilteredCatalog<T>(ObjectCatalogSection section, AssetCatalogState state,
        Func<IReadOnlyList<T>> getEntries, Predicate<T> isSelected, Action<T, float> drawRow, Action<T, Vector2> drawTile)
    {
        IReadOnlyList<T> entries = getEntries();
        if (_browserPanel.DrawBrowserHeader(
                new(state.Id, $"{section.DisplayName} Catalog", state.SearchHint),
                new(section.Count, entries.Count),
                ref state.Search,
                () => _filterBar.DrawCatalogFilterButtons(state.Id, ref state.SelectedFilter, section.FilterOptions, state.AllFiltersLabel),
                state.Layout.HasValue
                    ? (MeasureCatalogLayoutToggleButtonsSize(), () => DrawCatalogLayoutToggleButtons($"{state.Id}_layout", ref state.Layout))
                    : null))
        {
            entries = getEntries();
        }

        int focusIndex = _focusCurrentCatalogEntry ? ConsumeCatalogFocusIndex(entries, isSelected) : -1;
        _browserPanel.DrawEntries(state.Id, entries, state.EmptyText, focusIndex, drawRow,
            state.Layout == CatalogLayoutMode.Grid ? drawTile : null);
    }

    private string GetSelectedAssetPath(ObjectKind kind)
        => kind switch
        {
            ObjectKind.BgObject => _draft.BgObject.Model.ModelPath,
            ObjectKind.Vfx => _draft.Vfx.Model.VfxPath,
            _ => string.Empty,
        };

    private static void DrawCatalogLayoutToggleButtons(string id, ref CatalogLayoutMode? layoutMode)
    {
        var buttonEdge = ResolveCatalogLayoutToggleButtonEdge();
        var buttonSize = new Vector2(buttonEdge, buttonEdge);
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        using (ImRaii.Group())
        {
            if (EditorIconButton.DrawToggle(
                    $"{id}_grid",
                    FontAwesomeIcon.BorderAll,
                    buttonSize,
                    layoutMode == CatalogLayoutMode.Grid,
                    ThemeColors.AccentPrimary,
                    ThemeColors.AccentOrange,
                    "grid layout"))
            {
                layoutMode = CatalogLayoutMode.Grid;
            }

            ImGui.SameLine(0f, spacing);
            if (EditorIconButton.DrawToggle(
                    $"{id}_list",
                    FontAwesomeIcon.Bars,
                    buttonSize,
                    layoutMode == CatalogLayoutMode.List,
                    ThemeColors.AccentPrimary,
                    ThemeColors.AccentOrange,
                    "list layout"))
            {
                layoutMode = CatalogLayoutMode.List;
            }
        }
    }

    private static Vector2 MeasureCatalogLayoutToggleButtonsSize()
    {
        float edge = ResolveCatalogLayoutToggleButtonEdge();
        return new Vector2(EditorLayout.ResolveActionStripWidth(edge, 2), edge);
    }

    private static float ResolveCatalogLayoutToggleButtonEdge()
        => EditorIconButton.MeasureMaxEdge(FontAwesomeIcon.BorderAll, FontAwesomeIcon.Bars);

    private int ConsumeCatalogFocusIndex<T>(IReadOnlyList<T> entries, Predicate<T> isSelected)
    {
        _focusCurrentCatalogEntry = false;
        for (int index = 0; index < entries.Count; ++index)
        {
            if (isSelected(entries[index]))
            {
                return index;
            }
        }

        return -1;
    }

    private static IReadOnlyList<LightCatalogEntry> FilterLightCatalogEntries(IReadOnlyList<LightCatalogEntry> entries, string filter)
    {
        string[] searchTokens = SearchTermUtility.BuildSearchTokens(filter);

        if (searchTokens.Length == 0)
        {
            return entries;
        }

        return entries
            .Where(entry => SearchTermUtility.MatchesSearchText(BuildLightCatalogSearchText(entry), searchTokens))
            .ToList();
    }

    private static string BuildLightCatalogSearchText(LightCatalogEntry entry)
        => SearchTermUtility.BuildSearchText(
        [
            entry.Name,
            entry.Description,
            entry.Type.ToString(),
        ]);

    private void DrawCatalogGridTile(
        string id,
        ObjectCatalogEntry entry,
        bool selected,
        Action onSelect,
        Vector2 size,
        ObjectCatalogFurnitureVariant? furniture = null)
    {
        float scale = ImGuiHelpers.GlobalScale;
        float innerPadding = 8f * scale;
        PreviewRender.Result? preview = null;

        if (furniture is null)
        {
            preview = string.IsNullOrWhiteSpace(entry.PlacementPath)
                ? new PreviewRender.Result(null, false, "Preview unavailable")
                : _previewService.GetPreview(
                    _gridPreviews.Get(entry),
                    CreateCatalogThumbnailRequest(size, innerPadding));
        }

        ImGui.InvisibleButton($"##{id}", size);
        if (ImGui.IsItemClicked(ImGuiMouseButton.Left))
        {
            onSelect();
        }

        bool hovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem | ImGuiHoveredFlags.AllowWhenOverlapped);
        if (hovered)
        {
            ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);

            if (furniture is not null)
            {
                FurnitureDataTooltip.Draw(furniture, entry.PlacementPath);
            }
            else
            {
                DrawCatalogEntryTooltip(entry, preview);
            }
        }

        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        var drawList = ImGui.GetWindowDrawList();
        var accent = ThemeColors.AccentPrimary;
        var fill = selected
            ? accent with { W = 0.16f }
            : ThemeColors.ButtonDefault with { W = 0.24f };
        Vector4 border;
        if (selected)
        {
            border = accent with { W = 0.88f };
        }
        else if (hovered)
        {
            border = accent with { W = 0.54f };
        }
        else
        {
            border = ThemeColors.Border with { W = 0.34f };
        }
        float rounding = 10f * scale;
        var previewMin = min + new Vector2(innerPadding);
        var previewMax = max - new Vector2(innerPadding);
        float imageRounding = MathF.Max(6f * scale, rounding - (2f * scale));

        drawList.AddRectFilled(min, max, ImGui.GetColorU32(fill), rounding);
        drawList.AddRect(min, max, ImGui.GetColorU32(border), rounding, ImDrawFlags.None, hovered || selected ? 1.35f * scale : 1f * scale);

        IDalamudTextureWrap? texture = preview?.Texture;

        if (furniture is { IconId: > 0 }
         && _browserRows.TryGetObjectItemIcon(furniture.IconId, out IDalamudTextureWrap? itemIcon))
        {
            texture = itemIcon;
        }

        if (texture is not null)
        {
            drawList.AddImageRounded(texture.Handle, previewMin, previewMax, Vector2.Zero, Vector2.One, 0xFFFFFFFF, imageRounding);
            return;
        }

        drawList.AddRectFilled(
            previewMin,
            previewMax,
            ImGui.GetColorU32(PreviewRender.BackgroundPalette.GetPlaceholderFill(PreviewRender.BackgroundStyle.White)),
            imageRounding);
        Vector4 placeholderColor = accent with { W = 0.88f };

        if (preview is { IsLoading: true })
        {
            DrawCenteredCatalogTileMessage(drawList, previewMin, previewMax, "Loading...", placeholderColor);
        }
        else
        {
            FontAwesomeIcon icon = furniture is null ? FontAwesomeIcon.Cube : FontAwesomeIcon.Home;
            EditorIcon.DrawCentered(drawList, icon, previewMin, previewMax, placeholderColor);
        }
    }

    private static PreviewRender.Request CreateCatalogThumbnailRequest(Vector2 tileSize, float innerPadding)
    {
        float previewWidth = MathF.Max(1f, tileSize.X - (innerPadding * 2f));
        float previewHeight = MathF.Max(1f, tileSize.Y - (innerPadding * 2f));

        return new(
            (int)MathF.Round(previewWidth),
            (int)MathF.Round(previewHeight),
            -85,
            34,
            100,
            PreviewRender.BackgroundStyle.White,
            PreviewRender.Mode.Thumbnail);
    }

    private static void DrawCatalogEntryTooltip(
        ObjectCatalogEntry entry,
        PreviewRender.Result? preview)
    {
        (FontAwesomeIcon icon, string kind) = entry.Kind switch
        {
            ObjectCatalogKind.Furniture => (FontAwesomeIcon.Home, "Furniture"),
            ObjectCatalogKind.BgObject  => (FontAwesomeIcon.Cube, "Background object"),
            ObjectCatalogKind.Vfx       => (FontAwesomeIcon.Magic, "VFX"),
            _                           => (FontAwesomeIcon.Cube, "Object"),
        };

        IntonerTooltip.Draw(
            () =>
            {
                IntonerTooltipContent.Header(icon, entry.Name, kind);
                IntonerTooltipContent.Separator();

                if (entry.Source.Length > 0)
                {
                    IntonerTooltipContent.Property("Source", entry.Source);
                }

                IntonerTooltipContent.Property(entry.Kind == ObjectCatalogKind.BgObject ? "Model" : "Asset", entry.PlacementPath);
                if (entry.BgObjectInfo is { } bgObject && entry.SourceFileLabel.Length > 0)
                {
                    IntonerTooltipContent.Property("Source file", bgObject.SourcePath);
                }

                if (preview is { IsLoading: true })
                {
                    IntonerTooltipContent.Notice(FontAwesomeIcon.SyncAlt, "Preview is loading", ThemeColors.AccentBlue);
                }
                else if (preview is { Error: { } error })
                {
                    IntonerTooltipContent.Notice(FontAwesomeIcon.ExclamationTriangle, error, ThemeColors.AccentOrange);
                }
            },
            new IntonerTooltipOptions
            {
                Accent = ThemeColors.AccentPrimary,
                Width = 360f,
            });
    }

    private static void DrawCenteredCatalogTileMessage(ImDrawListPtr drawList, Vector2 min, Vector2 max, string text, Vector4 color)
    {
        float scale = ImGuiHelpers.GlobalScale;
        float width = MathF.Max(1f, (max.X - min.X) - (16f * scale));
        string renderedText = EditorTextUtility.ClipTextToWidth(text, width);
        Vector2 textSize = ImGui.CalcTextSize(renderedText);
        var textPosition = new Vector2(
            min.X + MathF.Max(0f, ((max.X - min.X) - textSize.X) * 0.5f),
            min.Y + MathF.Max(0f, ((max.Y - min.Y) - textSize.Y) * 0.5f));
        drawList.AddText(textPosition, ImGui.GetColorU32(color), renderedText);
    }

    private void DrawCatalogEntryCard(ObjectCatalogEntry entry, bool selected, Action onSelect, float height)
    {
        bool isVfx = entry.Kind == ObjectCatalogKind.Vfx && entry.VfxInfo is not null;
        bool isPermanentLoop = isVfx && entry.VfxInfo is { IsPermanentLoop: true };
        Vector4 titleIconColor = ThemeColors.AccentGreen with { W = selected ? 0.95f : 0.82f };
        ObjectLibraryPreset libraryPreset = ObjectEditorCatalog.CreateCatalogLibraryPreset(entry);
        _ = _browserRows.DrawObjectBrowserRow(
            new ObjectBrowserRowRenderer.ObjectBrowserRow
            {
                Id = $"{entry.Source}:{entry.RowId}:{entry.PlacementPath}",
                Title = entry.Name,
                TitleSuffix = entry.SourceFileLabel,
                Detail = entry.PlacementPath,
                TitleIcon = isPermanentLoop ? FontAwesomeIcon.Repeat : null,
                TitleIconTooltip = isPermanentLoop ? "permanent loop" : null,
                TitleIconColor = isPermanentLoop ? titleIconColor : null,
                Badges = _libraryStatus.ResolveCatalogBadges(libraryPreset, entry.BgObjectInfo),
                Selected = selected,
            },
            height,
            onSelect);
        _presetMenu.DrawCatalogEntryMenu(
            $"{(isVfx ? "vfx" : "entry")}:{entry.Source}:{entry.RowId}:{entry.PlacementPath}",
            entry.Name,
            libraryPreset);
    }

    private void DrawFurnitureCatalogEntryCard(ObjectCatalogFurnitureResult result, bool selected, Action onSelect, float height)
    {
        ObjectCatalogEntry entry = result.Entry;
        ObjectCatalogFurnitureVariant variant = result.Variant;
        FontAwesomeIcon? titleIcon = null;
        string? titleIconTooltip = null;
        Vector4? titleIconColor = null;

        if (variant.DyeCount > 0)
        {
            titleIcon = FontAwesomeIcon.Palette;
            titleIconTooltip = variant.DyeCount == 1
                ? "1 dye channel"
                : $"{variant.DyeCount} dye channels";
            titleIconColor = ThemeColors.AccentOrange with { W = selected ? 0.95f : 0.82f };
        }

        ObjectLibraryPreset libraryPreset = ObjectEditorCatalog.CreateCatalogLibraryPreset(result);
        _ = _browserRows.DrawObjectBrowserRow(
            new ObjectBrowserRowRenderer.ObjectBrowserRow
            {
                Id = $"{entry.Source}:{variant.HousingRowId}:{variant.ItemRowId}:{entry.PlacementPath}",
                Title = result.Variant.Name,
                Detail = entry.PlacementPath,
                TrailingBadge = FurnitureDataTooltip.CreateBadge(variant),
                ItemIconId = variant.IconId,
                TitleIcon = titleIcon,
                TitleIconTooltip = titleIconTooltip,
                TitleIconColor = titleIconColor,
                Badges = _libraryStatus.ResolveCatalogBadges(libraryPreset),
                Selected = selected,
            },
            height,
            onSelect);
        _presetMenu.DrawCatalogEntryMenu(
            $"furniture:{entry.Source}:{variant.HousingRowId}:{variant.ItemRowId}:{entry.PlacementPath}",
            result.Variant.Name,
            libraryPreset);
    }

    internal void OpenCurrentDraftInCatalog()
    {
        AssetCatalogState? state = _browserSelection.Kind switch
        {
            ObjectKind.BgObject => _bgObjects,
            ObjectKind.Furniture => _furniture,
            ObjectKind.Vfx => _vfx,
            _ => null,
        };

        if (state is not null)
        {
            state.Search = string.Empty;
            state.SelectedFilter = string.Empty;
            _filterBar.ResetScroll(state.Id);
        }
        else if (_browserSelection.Kind == ObjectKind.Light)
        {
            _lightFilter = string.Empty;
        }

        _focusCurrentCatalogEntry = true;
        _browserSelection.Source = CreateBrowserSelection.CreateBrowserSource.Catalog;
    }
}
