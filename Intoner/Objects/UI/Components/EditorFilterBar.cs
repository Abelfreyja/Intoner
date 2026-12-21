using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Intoner.Objects.Catalog;
using Intoner.Objects.Models;
using Intoner.Objects.UI.Components;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Intoner.Objects.UI;

internal sealed class EditorFilterBar
{
    private const float MinimumHeight = 30f;
    private const float Inset = 3f;
    private const float ScrollbarSize = 3f;
    private const float VerticalGap = 2f;
    private const float DividerSpacing = 5f;

    private readonly EditorOverlayLayer _editorOverlayLayer;
    private readonly Dictionary<string, FilterState> _filterStates = new(StringComparer.Ordinal);

    private sealed class FilterState
    {
        public bool Reset;
        public string? Selected;
        public float ViewportWidth;
        public IReadOnlyList<ObjectCatalogFilterCount>? Source;
        public ImFontPtr Font;
        public float FontSize;
        public float Scale;
        public FilterChip[] Chips = [];
        public float ContentWidth;
        public readonly EditorOverflowMenu<FilterChip> Menu = new(static chip => chip.Value, static chip => chip.Label,
            StringComparison.OrdinalIgnoreCase);
    }

    private static readonly EditorSegmentedControl Filter = new(1, EditorSegmentStyle.Filter);
    private static readonly ObjectKind[] Kinds = Enum.GetValues<ObjectKind>();

    public static IEnumerable<ObjectCatalogFilterCount> CountKinds<T>(IEnumerable<T> items, Func<T, ObjectKind> kindOf,
        Func<ObjectKind, string> label)
    {
        Dictionary<ObjectKind, int> counts = new(Kinds.Length);
        foreach (T item in items)
            ++CollectionsMarshal.GetValueRefOrAddDefault(counts, kindOf(item), out _);

        foreach (ObjectKind kind in Kinds)
            yield return new(label(kind), counts.GetValueOrDefault(kind));
    }

    private readonly record struct FilterChip(string Value, string Label, string? Count, float Width, float Offset)
    {
        public bool Draw(Vector2 size, bool selected)
            => Filter.Draw(0, size, new(Value.Length == 0 ? "all" : Value, ThemeColors.AccentPrimary, Label)
                { Count = Count, Selected = selected, Tooltip = Label });
    }

    public EditorFilterBar(EditorOverlayLayer editorOverlayLayer)
    {
        _editorOverlayLayer = editorOverlayLayer;
    }

    public void ResetScroll(string id)
        => GetFilterState(id).Reset = true;

    private FilterState GetFilterState(string id)
    {
        if (!_filterStates.TryGetValue(id, out FilterState? state))
        {
            state = new FilterState();
            _filterStates.Add(id, state);
        }

        return state;
    }

    internal string DrawWrappedFilterButtons(string id, string selected, IReadOnlyList<ObjectCatalogFilterCount> counts, float width)
    {
        FilterState state = GetFilterState(id);
        UpdateChips(state, counts);
        Vector2 start = ImGui.GetCursorScreenPos();
        float spacing = EditorSegmentedControl.Spacing;
        float rowSpacing = ImGui.GetStyle().ItemSpacing.Y;
        float x = start.X;
        float y = start.Y;
        float height = EditorBadgeRenderer.Height;
        width = MathF.Max(1f, width);
        using ImRaii.IdDisposable scope = ImRaii.PushId(id);

        foreach (FilterChip chip in state.Chips)
        {
            float chipWidth = MathF.Min(chip.Width, width);

            if (x > start.X && x + chipWidth > start.X + width)
            {
                x = start.X;
                y += height + rowSpacing;
            }

            ImGui.SetCursorScreenPos(new Vector2(x, y));

            if (chip.Draw(new(chipWidth, height), string.Equals(selected, chip.Value, StringComparison.OrdinalIgnoreCase)))
            {
                selected = chip.Value;
            }

            x += chipWidth + spacing;
        }

        ImGui.SetCursorScreenPos(new Vector2(start.X, y + height));
        return selected;
    }

    internal bool DrawCatalogFilterButtons(string id, ref string selected, IReadOnlyList<ObjectCatalogFilterCount> filterCounts, string allLabel = "All")
    {
        string filterValue = selected;
        FilterState state = GetFilterState(id);
        UpdateChips(state, filterCounts, allLabel);
        Vector2 cursor = ImGui.GetCursorPos();
        Vector2 min = ImGui.GetCursorScreenPos();
        float scale = ImGuiHelpers.GlobalScale;
        float inset = Inset * scale;
        float dividerSpacing = DividerSpacing * scale;
        float width = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
        float height = MathF.Max(MinimumHeight * scale, ImGui.GetTextLineHeight() + 12f * scale);
        float buttonHeight = height - inset * 2f;
        float allWidth = state.Chips[0].Width;
        float actionWidth = buttonHeight;
        Vector2 max = min + new Vector2(width, height);
        Vector2 allMin = min + new Vector2(inset);
        float leftDivider = allMin.X + allWidth + dividerSpacing;
        float actionX = max.X - inset - actionWidth;
        float rightDivider = actionX - dividerSpacing - scale;
        Vector2 railMin = new(leftDivider + dividerSpacing + scale, allMin.Y);
        float railWidth = MathF.Max(1f, rightDivider - dividerSpacing - railMin.X);
        Vector4 accent = ThemeColors.AccentPrimary;
        ImDrawListPtr drawList = ImGui.GetWindowDrawList();
        EditorFieldFrame.DrawFill(drawList, min, max);

        using (ImRaii.PushId(id))
        {
            ImGui.SetCursorScreenPos(allMin);

            if (state.Chips[0].Draw(new(allWidth, buttonHeight), string.IsNullOrWhiteSpace(filterValue)))
            {
                filterValue = string.Empty;
            }

            DrawDivider(drawList, leftDivider, allMin.Y, buttonHeight, scale);
            DrawDivider(drawList, rightDivider, allMin.Y, buttonHeight, scale);
            ImGui.SetCursorScreenPos(railMin);
            filterValue = DrawRail(state, filterValue, new Vector2(railWidth, buttonHeight), accent);
            ImGui.SetCursorScreenPos(new Vector2(actionX, allMin.Y));
            bool open = Filter.Draw(0, new(actionWidth, buttonHeight), new("categories", accent)
                { Icon = FontAwesomeIcon.ChevronDown, Selected = ImGui.IsPopupOpen("categoryMenu"), Tooltip = "Choose filter" });
            filterValue = state.Menu.Draw("categoryMenu", state.Chips, filterValue, open, min, max, accent, "Search filters...",
                static (chip, selected, rowAccent, rowHeight) => EditorContextMenu.DrawChoice(
                    chip.Value, chip.Label, selected, rowAccent, count: chip.Count, height: rowHeight), _editorOverlayLayer);
            bool active = ImGui.IsItemActive() || ImGui.IsPopupOpen("categoryMenu");
            EditorFieldFrame.DrawBorder(drawList, min, max, accent, active, ImGui.IsMouseHoveringRect(min, max, true));

            ImGui.SetCursorPos(cursor);
            ImGui.InvisibleButton("background", new Vector2(width, height));
        }

        bool changed = !string.Equals(selected, filterValue, StringComparison.Ordinal);
        selected = filterValue;
        return changed;
    }

    private string DrawRail(FilterState state, string selected, Vector2 size, Vector4 accent)
    {
        float scale = ImGuiHelpers.GlobalScale;
        bool scrollable = state.ContentWidth > MathF.Floor(size.X);

        float chipHeight = scrollable ? size.Y - (ScrollbarSize + VerticalGap) * scale : MathF.Floor(size.Y);
        using ImRaii.StyleDisposable style = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, Vector2.Zero)
            .Push(ImGuiStyleVar.ChildBorderSize, 0f)
            .Push(ImGuiStyleVar.ItemSpacing, new Vector2(EditorSegmentedControl.Spacing, 0f))
            .Push(ImGuiStyleVar.ScrollbarSize, ScrollbarSize * scale)
            .Push(ImGuiStyleVar.ScrollbarRounding, ScrollbarSize * 0.5f * scale);
        using ImRaii.ColorDisposable colors = ImRaii.PushColor(ImGuiCol.ScrollbarBg, ThemeColors.WindowBg with { W = 0.60f })
            .Push(ImGuiCol.ScrollbarGrab, accent with { W = 0.70f })
            .Push(ImGuiCol.ScrollbarGrabHovered, accent with { W = 0.90f })
            .Push(ImGuiCol.ScrollbarGrabActive, accent with { W = 1f });

        ImGui.SetNextWindowContentSize(new Vector2(state.ContentWidth, chipHeight));
        ImGuiWindowFlags scrollbarFlags = scrollable ? ImGuiWindowFlags.AlwaysHorizontalScrollbar : ImGuiWindowFlags.NoScrollbar;
        using ImRaii.ChildDisposable child = ImRaii.Child("rail", size, false,
            scrollbarFlags | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoMove);

        if (!child)
        {
            return selected;
        }

        bool reveal = !string.Equals(state.Selected, selected, StringComparison.OrdinalIgnoreCase) || !state.ViewportWidth.Equals(size.X);
        state.Selected = selected;
        state.ViewportWidth = size.X;

        if (state.Reset || reveal && string.IsNullOrWhiteSpace(selected))
        {
            ImGui.SetScrollX(0f);
            state.Reset = false;
            reveal = false;
        }

        for (int index = 1; index < state.Chips.Length; ++index)
        {
            FilterChip chip = state.Chips[index];

            if (index > 1)
            {
                ImGui.SameLine();
            }

            bool isSelected = string.Equals(selected, chip.Value, StringComparison.OrdinalIgnoreCase);

            if (chip.Draw(new(chip.Width, chipHeight), isSelected))
            {
                selected = chip.Value;
                isSelected = true;
                reveal = true;
            }

            if (isSelected && reveal)
            {
                float position = ImGui.GetScrollX();
                float nearest = MathF.Max(chip.Offset + chip.Width - size.X, MathF.Min(position, chip.Offset));
                ImGui.SetScrollX(MathF.Max(0f, nearest));
            }
        }

        ImGuiIOPtr io = ImGui.GetIO();
        float wheel = MathF.Abs(io.MouseWheelH) > MathF.Abs(io.MouseWheel) ? io.MouseWheelH : io.MouseWheel;

        if (ImGui.IsWindowHovered() && !io.KeyCtrl && !IntonerTooltipScroll.MouseWheelClaimed && MathF.Abs(wheel) > float.Epsilon)
        {
            ImGui.SetScrollX(ImGui.GetScrollX() - wheel * ImGui.GetTextLineHeight() * 4f);
        }

        _editorOverlayLayer.CaptureCurrentWindow();
        return selected;
    }

    private static void UpdateChips(FilterState state, IReadOnlyList<ObjectCatalogFilterCount> counts, string allLabel = "All")
    {
        ImFontPtr font = ImGui.GetFont();
        float fontSize = ImGui.GetFontSize();
        float scale = ImGuiHelpers.GlobalScale;

        if (ReferenceEquals(state.Source, counts) && state.Font == font && state.FontSize.Equals(fontSize) && state.Scale.Equals(scale)
         && state.Chips.Length > 0 && string.Equals(state.Chips[0].Label, allLabel, StringComparison.Ordinal))
        {
            return;
        }

        FilterChip[] chips = new FilterChip[counts.Count + 1];
        chips[0] = new FilterChip(string.Empty, allLabel, null, EditorSegmentedControl.MeasureFilterWidth(allLabel), 0f);
        float offset = 0f;

        for (int index = 0; index < counts.Count; ++index)
        {
            ObjectCatalogFilterCount count = counts[index];
            string countText = count.Count.ToString(CultureInfo.InvariantCulture);
            float width = EditorSegmentedControl.MeasureFilterWidth(count.Label, countText);
            chips[index + 1] = new FilterChip(count.Label, count.Label, countText, width, offset);
            offset += width + EditorSegmentedControl.Spacing;
        }

        state.Source = counts;
        state.Font = font;
        state.FontSize = fontSize;
        state.Scale = scale;
        state.Chips = chips;
        state.ContentWidth = MathF.Max(0f, offset - EditorSegmentedControl.Spacing);
        state.Selected = null;
    }

    private static void DrawDivider(ImDrawListPtr drawList, float x, float y, float height, float scale)
    {
        drawList.AddRectFilled(new Vector2(x, y + Inset * scale), new Vector2(x + scale, y + height - Inset * scale),
            ImGui.GetColorU32(ThemeColors.Border with { W = 0.30f }));
    }
}
