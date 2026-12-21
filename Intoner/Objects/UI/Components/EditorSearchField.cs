using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Intoner.Objects.UI.Components;

internal static class EditorSearchField
{
    private const float FieldHeight = 30f;
    private const float SearchInset = 12f;
    private const float InputGap = 4f;
    private const float StatusInset = 12f;

    internal sealed class LabelFilter<T>(Func<T, string> label)
    {
        private IReadOnlyList<T>? _source;
        private string _filter = string.Empty;
        private readonly List<T> _matches = [];

        public IReadOnlyList<T> Match(IReadOnlyList<T> source, string filter)
        {
            if (filter.Length == 0)
            {
                _source = null;
                _matches.Clear();
                return source;
            }

            if (!ReferenceEquals(_source, source) || !string.Equals(_filter, filter, StringComparison.Ordinal))
            {
                _matches.Clear();
                for (int i = 0; i < source.Count; ++i)
                {
                    T item = source[i];

                    if (label(item).Contains(filter, StringComparison.OrdinalIgnoreCase))
                        _matches.Add(item);
                }

                _source = source;
                _filter = filter;
            }

            return _matches;
        }
    }

    public static float Height => ResolveHeight();

    public static bool Draw(string id, ref string text, EditorSearchFieldOptions options)
    {
        text ??= string.Empty;
        options = options with
        {
            Hint = options.Hint ?? string.Empty,
            StatusText = options.StatusText ?? string.Empty,
        };
        Vector2 startCursorPos = ImGui.GetCursorPos();
        Vector2 fieldMin = ImGui.GetCursorScreenPos();
        float availableWidth = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
        float width = options.Width > 0f
            ? MathF.Min(availableWidth, options.Width)
            : availableWidth;
        Vector2 fieldSize = new(width, ResolveHeight(options.Height));
        Vector2 fieldMax = fieldMin + fieldSize;
        ImDrawListPtr drawList = ImGui.GetWindowDrawList();
        string before = text;
        Vector2 statusSize = options.StatusText.Length > 0 ? ImGui.CalcTextSize(options.StatusText) : Vector2.Zero;
        float gap = EditorLayout.Scaled(InputGap);
        float actionWidth = text.Length > 0 ? fieldSize.Y + gap : gap;

        if (statusSize.X > 0f)
            actionWidth = statusSize.X + StatusRightInset(text, fieldSize.Y) + gap;

        EditorFieldFrame.DrawFill(drawList, fieldMin, fieldMax);

        bool inputActive;
        using (ImRaii.PushId(id))
        {
            inputActive = DrawInput(fieldMin, fieldSize, actionWidth, options, ref text);
            DrawActions(drawList, fieldMin, fieldSize, statusSize, options, ref text);
        }

        bool active = inputActive || ImGui.IsItemActive();
        bool hovered = ImGui.IsMouseHoveringRect(fieldMin, fieldMax, true);
        EditorFieldFrame.DrawBorder(drawList, fieldMin, fieldMax, options.Accent, active, hovered);
        ImGui.SetCursorPos(startCursorPos);
        ImGui.Dummy(fieldSize);

        return !string.Equals(before, text, StringComparison.Ordinal);
    }

    private static bool DrawInput(
        Vector2 fieldMin,
        Vector2 fieldSize,
        float actionWidth,
        EditorSearchFieldOptions options,
        ref string text)
    {
        float leftInset = fieldSize.Y + EditorLayout.Scaled(InputGap);
        float inputPaddingY = MathF.Max(0f, (fieldSize.Y - ImGui.GetTextLineHeight()) * 0.5f);
        float inputWidth = MathF.Max(1f, fieldSize.X - leftInset - actionWidth);

        ImGui.SetCursorScreenPos(new Vector2(fieldMin.X + leftInset, fieldMin.Y));
        using var width = ImRaii.ItemWidth(inputWidth);
        using var style = ImRaii.PushStyle(ImGuiStyleVar.FrameRounding, 0f)
            .Push(ImGuiStyleVar.FrameBorderSize, 0f)
            .Push(ImGuiStyleVar.FramePadding, new Vector2(0f, inputPaddingY));
        using var colors = ImRaii.PushColor(ImGuiCol.FrameBg, Vector4.Zero)
            .Push(ImGuiCol.FrameBgHovered, Vector4.Zero)
            .Push(ImGuiCol.FrameBgActive, Vector4.Zero)
            .Push(ImGuiCol.Text, ThemeColors.Text with { W = 0.96f })
            .Push(ImGuiCol.TextDisabled, ThemeColors.TextDisabled with { W = 0.82f });

        ImGui.InputTextWithHint("##input", options.Hint, ref text, options.MaxLength);
        bool inputActive = ImGui.IsItemActive();

        if (ImGui.IsItemFocused() && ImGui.IsKeyPressed(ImGuiKey.Escape) && text.Length > 0)
            text = string.Empty;

        return inputActive;
    }

    private static void DrawActions(
        ImDrawListPtr drawList,
        Vector2 fieldMin,
        Vector2 fieldSize,
        Vector2 statusSize,
        EditorSearchFieldOptions options,
        ref string text)
    {
        EditorIcon.Metrics searchIconMetrics = EditorIcon.Measure(FontAwesomeIcon.Search);
        Vector2 searchIconPos = new(
            fieldMin.X + (options.CenterSearchIcon
                ? (fieldSize.Y - searchIconMetrics.Size.X) * 0.5f
                : EditorLayout.Scaled(SearchInset)),
            EditorLayout.CenterY(fieldMin.Y, fieldSize.Y, searchIconMetrics.Size.Y));
        EditorIcon.Draw(
            drawList,
            FontAwesomeIcon.Search,
            searchIconMetrics,
            searchIconPos,
            ThemeColors.TextDisabled with { W = 0.78f });

        float right = fieldMin.X + fieldSize.X;

        if (options.StatusText.Length > 0)
        {
            Vector2 statusPos = new(
                right - StatusRightInset(text, fieldSize.Y) - statusSize.X,
                EditorLayout.CenterY(fieldMin.Y, fieldSize.Y, statusSize.Y));
            Vector4 statusColor = options.StatusIsWarning
                ? ThemeColors.DimRed with { W = 0.88f }
                : ThemeColors.TextDisabled with { W = 0.72f };
            drawList.AddText(statusPos, ImGui.GetColorU32(statusColor), options.StatusText);
        }

        if (text.Length == 0)
        {
            return;
        }

        EditorIcon.Metrics clearIconMetrics = EditorIcon.Measure(FontAwesomeIcon.Times);
        float buttonWidth = fieldSize.Y;
        Vector2 buttonMin = new(right - buttonWidth, fieldMin.Y);
        ImGui.SetCursorScreenPos(buttonMin);
        bool clearClicked = ImGui.InvisibleButton("##clear", new Vector2(buttonWidth, fieldSize.Y));
        bool clearHovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenBlockedByActiveItem);
        Vector2 clearPos = new(
            buttonMin.X + ((buttonWidth - clearIconMetrics.Size.X) * 0.5f),
            EditorLayout.CenterY(fieldMin.Y, fieldSize.Y, clearIconMetrics.Size.Y));
        EditorIcon.Draw(
            drawList,
            FontAwesomeIcon.Times,
            clearIconMetrics,
            clearPos,
            clearHovered ? ThemeColors.Text : ThemeColors.TextDisabled);

        if (clearClicked)
        {
            text = string.Empty;
        }

        if (clearHovered)
        {
            IntonerTooltip.DrawDescription(FontAwesomeIcon.Times, "Clear search filter");
        }
    }

    private static float StatusRightInset(string text, float iconAreaWidth)
        => text.Length > 0 ? iconAreaWidth + EditorLayout.Scaled(InputGap) : EditorLayout.Scaled(StatusInset);

    private static float ResolveHeight(float requestedHeight = 0f)
    {
        float height = requestedHeight > 0f ? requestedHeight : EditorLayout.Scaled(FieldHeight);
        return MathF.Min(height, MathF.Max(1f, ImGui.GetFrameHeight() + EditorLayout.Scaled(10f)));
    }
}

[StructLayout(LayoutKind.Auto)]
internal readonly record struct EditorSearchFieldOptions(
    string Hint,
    Vector4 Accent,
    string StatusText = "",
    bool StatusIsWarning = false,
    int MaxLength = 128,
    float Width = 0f,
    float Height = 0f,
    bool CenterSearchIcon = false);
