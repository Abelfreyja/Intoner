using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Intoner.Objects.Library;
using Intoner.Objects.Models;
using Intoner.Objects.UI.Components;
using Intoner.UI.Performance;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Intoner.Objects.UI;

internal sealed class ObjectBrowserPanel
{
    private readonly IObjectLibrary         _objectLibrary;
    private readonly EditorOverlayLayer     _editorOverlayLayer;
    private readonly CreateBrowserSelection _browserSelection;

    public ObjectBrowserPanel(
        IObjectLibrary objectLibrary,
        EditorOverlayLayer editorOverlayLayer,
        CreateBrowserSelection browserSelection)
    {
        _objectLibrary      = objectLibrary;
        _editorOverlayLayer = editorOverlayLayer;
        _browserSelection   = browserSelection;
    }

    internal void DrawCatalogEntriesPanel(string id, int entryCount, string emptyText, Action drawEntries)
    {
        var background = ThemeColors.ButtonDefault with { W = 0.28f };
        using var childBg = ImRaii.PushColor(ImGuiCol.ChildBg, background);
        using var entriesChild = EditorScrollList.Begin(
            $"{id}_entries",
            new Vector2(0f, 0f),
            _editorOverlayLayer.CreateScrollPanelOptions(background, EditorLayout.Scaled(8f), ThemeColors.AccentPrimary),
            true,
            ImGuiWindowFlags.NoScrollWithMouse);
        if (!entriesChild)
        {
            return;
        }

        if (entryCount == 0)
        {
            EditorEmptyState.Draw(emptyText, ImGui.GetContentRegionAvail().Y);
            return;
        }

        drawEntries();
        bool hovered = ImGui.IsWindowHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
        _ = EditorScrollList.ScrollCurrentWindowFromMouseWheel(
            hovered && !IntonerTooltipScroll.MouseWheelClaimed);
    }

    internal void DrawEntries<T>(string id, IReadOnlyList<T> entries, string emptyText, int focusIndex,
        Action<T, float> drawRow, Action<T, Vector2>? drawTile = null)
        => DrawCatalogEntriesPanel(id, entries.Count, emptyText, () =>
        {
            if (drawTile is null)
            {
                float itemHeight = EditorLayout.Scaled(48f);
                float itemSpacingY = EditorLayout.ResolveObjectListItemSpacingY();
                UiVirtualList.Draw(
                    entries,
                    UiVirtualListOptions.Rows(itemHeight, itemSpacingY) with
                    {
                        DrawTrailingSpacing = true,
                        FocusIndex = focusIndex,
                    },
                    (entry, _) => drawRow(entry, itemHeight));
                return;
            }

            float tileSpacing = ImGui.GetStyle().ItemSpacing.X;
            float availableWidth = EditorScrollList.GetStableContentWidth();
            float minimumTileEdge = EditorLayout.Scaled(72f);
            int columns = Math.Clamp((int)MathF.Floor((availableWidth + tileSpacing) / (minimumTileEdge + tileSpacing)), 1, 5);
            float tileEdge = EditorLayout.Positive((availableWidth - ((columns - 1) * tileSpacing)) / columns);
            int rowCount = (entries.Count + columns - 1) / columns;
            Vector2 tileSize = new(tileEdge, tileEdge);

            UiVirtualList.DrawIndices(
                rowCount,
                UiVirtualListOptions.Rows(tileEdge, tileSpacing) with
                {
                    DrawTrailingSpacing = true,
                    FocusIndex = focusIndex >= 0 ? focusIndex / columns : -1,
                },
                row =>
                {
                    for (int column = 0; column < columns; column++)
                    {
                        int entryIndex = (row * columns) + column;
                        if (entryIndex >= entries.Count)
                        {
                            break;
                        }

                        drawTile(entries[entryIndex], tileSize);

                        if (column + 1 < columns && entryIndex + 1 < entries.Count)
                        {
                            ImGui.SameLine(0f, tileSpacing);
                        }
                    }
                });
        });

    internal readonly record struct Header(string Id, string Title, string SearchHint);

    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct EntryCounts(int Total, int Filtered, int? Catalog = null);

    internal bool DrawBrowserHeader(
        Header header,
        EntryCounts counts,
        ref string filter,
        Func<bool>? drawFilters = null,
        (Vector2 Size, Action Draw)? actions = null)
    {
        var accent = ThemeColors.AccentPrimary;
        var currentFilter = filter;
        bool changed = false;
        var cardPadding = EditorLayout.ResolveObjectListCardPadding();
        EditorCard.DrawPanelCard(
            $"{header.Id}_header",
            ThemeColors.ButtonDefault with { W = 0.30f },
            accent with { W = 0.28f },
            EditorLayout.Scaled(8f),
            cardPadding,
            () =>
            {
                Vector2 headerRowStart = ImGui.GetCursorPos();
                float headerRowWidth = ImGui.GetContentRegionAvail().X;
                float headerRowMaxX = headerRowStart.X + headerRowWidth;
                DrawCreateBrowserSourceHeading(
                    header.Title,
                    counts.Filtered == counts.Total
                        ? $"{counts.Total} entries"
                        : $"{counts.Filtered} shown of {counts.Total}",
                    counts.Catalog ?? counts.Total);

                float headerRowEndY = ImGui.GetCursorPosY();

                if (actions is { } buttons)
                {
                    float actionY = headerRowStart.Y + MathF.Max(0f, ((headerRowEndY - headerRowStart.Y) - buttons.Size.Y) * 0.5f);
                    var previousCursorY = ImGui.GetCursorPosY();
                    var rightAlignedX = MathF.Max(ImGui.GetCursorPosX(), headerRowMaxX - buttons.Size.X);
                    ImGui.SetCursorPos(new Vector2(rightAlignedX, actionY));
                    buttons.Draw();
                    ImGui.SetCursorPos(new Vector2(headerRowStart.X, MathF.Max(headerRowEndY, previousCursorY)));
                }

                changed = EditorSearchField.Draw(
                    $"{header.Id}Filter",
                    ref currentFilter,
                    new EditorSearchFieldOptions(header.SearchHint, ThemeColors.AccentPrimary));
                changed |= drawFilters?.Invoke() == true;
            });
        filter = currentFilter;
        return changed;
    }

    private void DrawCreateBrowserSourceHeading(string title, string summary, int catalogCount)
    {
        Vector4 accent = ThemeColors.AccentPrimary;
        FontAwesomeIcon catalogIcon = SceneItemPresentation.ResolveObjectKindIcon(_browserSelection.Kind);
        FontAwesomeIcon icon = _browserSelection.Source == CreateBrowserSelection.CreateBrowserSource.Library ? FontAwesomeIcon.LayerGroup : catalogIcon;
        string iconText = icon.ToIconString();
        using (ImRaii.PushFont(UiBuilder.IconFont))
        using (ImRaii.PushColor(ImGuiCol.Text, accent))
        {
            ImGui.TextUnformatted(iconText);
        }

        ImGui.SameLine();
        using (ImRaii.Group())
        {
            string caret = FontAwesomeIcon.ChevronDown.ToIconString();
            Vector2 titleSize = ImGui.CalcTextSize(title);
            Vector2 caretSize;
            using (ImRaii.PushFont(UiBuilder.IconFont))
            {
                caretSize = ImGui.CalcTextSize(caret);
            }

            float spacing = EditorLayout.Scaled(6f);
            Vector2 buttonSize = new(titleSize.X + spacing + caretSize.X, MathF.Max(titleSize.Y, caretSize.Y));
            bool clicked = ImGui.InvisibleButton("##createBrowserSource", buttonSize);
            bool hovered = ImGui.IsItemHovered();
            Vector2 buttonMin = ImGui.GetItemRectMin();
            Vector2 buttonMax = ImGui.GetItemRectMax();
            Vector4 titleColor = hovered ? accent : ThemeColors.Text;
            ImDrawListPtr drawList = ImGui.GetWindowDrawList();
            drawList.AddText(buttonMin, ImGui.GetColorU32(titleColor), title);
            drawList.AddText(
                UiBuilder.IconFont,
                UiBuilder.IconFont.FontSize,
                new Vector2(buttonMin.X + titleSize.X + spacing, buttonMin.Y),
                ImGui.GetColorU32(accent with { W = hovered ? 1f : 0.76f }),
                caret);
            if (hovered)
            {
                ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
            }

            ImGui.TextDisabled(summary);
            using EditorContextMenu.PopupScope sourceMenu = EditorContextMenu.BeginDropdown(
                "##createBrowserSourceMenu",
                clicked,
                new Vector2(buttonMin.X, buttonMax.Y),
                EditorLayout.Scaled(252f));
            if (sourceMenu)
            {
                DrawCreateBrowserSourceMenu(catalogIcon, catalogCount);
            }
        }
    }

    private void DrawCreateBrowserSourceMenu(FontAwesomeIcon catalogIcon, int catalogCount)
    {
        string catalogLabel = $"{_browserSelection.Kind.GetDisplayName()} Catalog";
        string catalogDetail = catalogCount == 1
            ? "Browse the available catalog entry"
            : $"Browse all {catalogCount} available entries";
        if (EditorChoiceMenu.DrawOption(
                "createCatalogSource",
                catalogIcon,
                catalogLabel,
                catalogDetail,
                _browserSelection.Source == CreateBrowserSelection.CreateBrowserSource.Catalog))
        {
            _browserSelection.Source = CreateBrowserSelection.CreateBrowserSource.Catalog;
        }

        ObjectLibrarySnapshot library = _objectLibrary.Current;
        string libraryDetail = $"{ObjectEditorCatalog.BuildSavedObjectCountLabel(library.Entries.Count)} in "
            + ObjectEditorCatalog.BuildLibraryGroupCountLabel(library.Folders.Count, library.Prefabs.Count);
        if (EditorChoiceMenu.DrawOption(
                "objectLibrarySource",
                FontAwesomeIcon.LayerGroup,
                "Object Library",
                libraryDetail,
                _browserSelection.Source == CreateBrowserSelection.CreateBrowserSource.Library))
        {
            _browserSelection.Source = CreateBrowserSelection.CreateBrowserSource.Library;
        }
    }
}
