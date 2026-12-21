using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Intoner.UI.Performance;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Intoner.Objects.UI.Components;

internal static class EditorFieldFrame
{
    private static readonly Stack<(ImDrawListPtr DrawList, ImTextureID Pattern, bool FadeDisabled)> Inspectors = new();

    internal readonly ref struct InputBorders
    {
        private readonly ImRaii.StyleDisposable _style;

        public InputBorders(ImTextureID pattern, bool fadeDisabled = false)
        {
            Inspectors.Push((ImGui.GetWindowDrawList(), pattern, fadeDisabled));
            _style = ImRaii.PushStyle(ImGuiStyleVar.FrameBorderSize, 0f)
                .Push(ImGuiStyleVar.FrameRounding, InsetRounding);
        }

        public void Dispose()
        {
            _style.Dispose();
            Inspectors.Pop();
        }
    }

    private static float BorderThickness => MathF.Max(1f, EditorLayout.Scaled(0.75f));

    public static Vector4 NeutralFormBorder => FormBorderColor(ThemeColors.AccentGrey);

    public static float InsetRounding => EditorLayout.Scaled(4f);

    public static Vector4 FormBorderColor(Vector4 accent) => accent with { W = 0.34f };

    internal readonly ref struct InputJoin
    {
        private static readonly List<JoinedBorder> Borders = [];

        [StructLayout(LayoutKind.Auto)]
        private record struct JoinedBorder(ImDrawListPtr Draw, Vector2 Min, Vector2 Seam, Vector2 Max = default, uint Color = 0)
        {
            public readonly bool Touches(ImDrawListPtr draw, Vector2 min, Vector2 max)
                => draw == Draw && new EditorScreenArea(min, max).Contains(Seam);
        }

        private readonly ClipRectDisposable? _clip;
        private readonly bool _joined;
        private readonly bool _fullDivider;

        public InputJoin(bool joined, bool fullDivider = false)
        {
            _joined = joined;
            _fullDivider = fullDivider;

            if (!joined)
                return;

            Vector2 seam = ImGui.GetCursorScreenPos();
            ImDrawListPtr draw = ImGui.GetWindowDrawList();
            Borders.Add(new(draw, ImGui.GetItemRectMin(), seam));

            if (!fullDivider && (ImGui.GetCurrentContext().CurrentItemFlags & ImGuiItemFlags.Disabled) == ImGuiItemFlags.None)
                return;

            float width = ImGui.CalcItemWidth();
            _clip = ImRaii.PushClipRect(new Vector2(seam.X, draw.GetClipRectMin().Y), draw.GetClipRectMax(), true);
            float overlap = MathF.Ceiling(InsetRounding);
            ImGui.SetCursorScreenPos(seam - new Vector2(overlap, 0f));
            ImGui.SetNextItemWidth(width + overlap);
        }

        public static float? ContentStartX(Vector2 min, Vector2 max, bool insetText = false)
        {
            if (Borders.Count == 0 || !Borders[^1].Touches(ImGui.GetWindowDrawList(), min, max))
                return null;

            return Borders[^1].Seam.X + (insetText ? EditorLayout.Scaled(8f) : 0f);
        }

        internal static bool TryDrawBorder(ImDrawListPtr draw, Vector2 min, Vector2 max, Vector4 color, Vector4? hoveredColor)
        {
            Span<JoinedBorder> borders = CollectionsMarshal.AsSpan(Borders);
            if (borders.IsEmpty || !borders[^1].Touches(draw, min, max))
                return false;

            ref JoinedBorder border = ref borders[^1];
            border.Max = max;
            border.Color = ImGui.GetColorU32(color);

            if (min == border.Seam && draw == ImGui.GetWindowDrawList() && !ImGui.IsItemHovered() && !ImGui.IsItemActive())
            {
                uint fill = ImGui.GetColorU32(ImGuiCol.FrameBg);
                if ((fill >> 24) == byte.MaxValue && !ImGuiP.GetCurrentTable().IsNull)
                {
                    ImGuiP.TablePushBackgroundChannel();
                    draw.AddRectFilled(min, new(MathF.Min(min.X + InsetRounding, max.X), max.Y), fill);
                    ImGuiP.TablePopBackgroundChannel();
                }
            }

            if (hoveredColor is { } highlight)
            {
                Vector2 inset = new(BorderThickness);
                DrawInsetBorder(draw, border.Seam + inset, max - inset, ImGui.GetColorU32(highlight));
            }
            return true;
        }

        public void Dispose()
        {
            if (!_joined)
                return;

            _clip?.Dispose();
            JoinedBorder border = Borders[^1];
            Borders.RemoveAt(Borders.Count - 1);

            if (border.Color == 0)
                return;

            DrawInsetBorder(border.Draw, border.Min, border.Max, border.Color);

            if (!_fullDivider)
            {
                EditorBadgeRenderer.DrawSeparator(border.Draw, border.Seam, border.Max.Y);
                return;
            }

            float thickness = BorderThickness;
            border.Draw.AddRectFilled(new(border.Seam.X - thickness, border.Min.Y + thickness),
                new(border.Seam.X, border.Max.Y - thickness), border.Color);
        }
    }

    public static bool InputText(string id, ref string value, int maxLength, ImGuiInputTextFlags flags = ImGuiInputTextFlags.None, bool mixed = false)
    {
        bool changed = ImGui.InputText(id, ref value, maxLength, flags);

        if (mixed && value.Length == 0)
            DrawMixedInput();

        return FinishInput(changed);
    }

    public static void EmptyInput(string id, bool drawInsetBorder = true)
    {
        using var disabled = ImRaii.Disabled();
        Span<byte> value = stackalloc byte[1] { 0 };
        ImGui.InputText(id, value);
        DrawDisabledEdges();

        if (drawInsetBorder)
            FinishInput(false);
    }

    public static bool FinishInput(bool changed, bool paired = false)
    {
        var draw = ImGui.GetWindowDrawList();
        if (!Inspectors.TryPeek(out var inspector) || draw != inspector.DrawList || !ImGui.IsItemVisible())
            return changed;

        Vector2 min = ImGui.GetItemRectMin();
        Vector2 max = ImGui.GetItemRectMax();
        if (paired)
        {
            float gap = ImGui.GetStyle().ItemInnerSpacing.X;
            float split = min.X + MathF.Floor((max.X - min.X - gap) * .5f);
            DrawInsetBorder(draw, min, new(split, max.Y), NeutralFormBorder);
            min.X = split + gap;
        }
        DrawInsetBorder(draw, min, max, NeutralFormBorder);
        return changed;
    }

    private static Vector2 PixelTileSize => new Vector2(4, 6) * EditorLayout.Scaled(1f);

    private static bool LastItemDisabled => (ImGuiP.GetItemFlags() & ImGuiItemFlags.Disabled) != ImGuiItemFlags.None;

    public static void DrawDisabledEdges()
    {
        if (!Inspectors.TryPeek(out var inspector) || !inspector.FadeDisabled || inspector.Pattern.IsNull
            || !LastItemDisabled || !ImGui.IsItemVisible()
            || inspector.DrawList != ImGui.GetWindowDrawList())
            return;

        DrawDisabledEdges(inspector.DrawList, inspector.Pattern, ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
    }

    private static void DrawDisabledEdges(ImDrawListPtr draw, ImTextureID pattern, Vector2 min, Vector2 max)
    {
        float inset = EditorLayout.Scaled(1f);
        min += new Vector2(inset);
        max -= new Vector2(inset);
        float width = MathF.Min(62f * inset, (max.X - min.X) * 0.3f);

        if (width <= 0f || max.Y <= min.Y)
            return;

        Vector2 tile = PixelTileSize;
        uint tint = ImGui.GetColorU32(new Vector4(0.66f, 0.68f, 0.71f, 0.93f));
        DrawEdge(min.X, true);
        DrawEdge(max.X - width, false);

        void DrawEdge(float left, bool fadeRight)
        {
            Vector2 start = new(left, min.Y);
            Vector2 end = new(left + width, max.Y);
            int first = draw.VtxBuffer.Size;
            draw.AddImageRounded(pattern, start, end, (start - min) / tile, (end - min) / tile, tint, 3f * inset);

            foreach (ref ImDrawVert vertex in draw.VtxBuffer.AsSpan()[first..])
            {
                float t = Math.Clamp((vertex.Pos.X - left) / width, 0f, 1f);
                uint alpha = (uint)MathF.Round((vertex.Col >> 24) * (fadeRight ? 1f - t : t));
                vertex.Col = (vertex.Col & 0x00FFFFFFu) | (alpha << 24);
            }
        }
    }

    public static void DrawMixedInput()
    {
        if (!ImGui.IsItemActive() && ImGui.IsItemVisible())
            DrawMixedPattern(ImGui.GetWindowDrawList(), ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
    }

    private static void DrawMixedPattern(ImDrawListPtr draw, Vector2 min, Vector2 max, ImDrawFlags corners = ImDrawFlags.None)
    {
        if (!Inspectors.TryPeek(out var inspector) || draw != inspector.DrawList || inspector.Pattern.IsNull || max.X <= min.X)
            return;

        Vector2 repeats = (max - min) / PixelTileSize;
        draw.AddImageRounded(inspector.Pattern, min, max, Vector2.Zero, repeats,
            ImGui.GetColorU32(ImGuiCol.TextDisabled), InsetRounding, corners);
    }

    public static ImRaii.ComboDisposable Combo(string id, string? preview)
    {
        var draw = ImGui.GetWindowDrawList();
        if (!Inspectors.TryPeek(out var inspector) || draw != inspector.DrawList)
            return ImRaii.Combo(id, preview ?? string.Empty);

        Vector2 min = ImGui.GetCursorScreenPos();
        Vector2 max = min + new Vector2(ImGui.CalcItemWidth(), ImGui.GetFrameHeight());
        bool visible = ImGui.IsRectVisible(min, max);
        float? textX = string.IsNullOrEmpty(preview) ? null : InputJoin.ContentStartX(min, max, insetText: true);
        var combo = ImRaii.Combo(id, textX.HasValue ? string.Empty : preview ?? string.Empty);
        if (visible)
        {
            float previewRight = max.X - (max.Y - min.Y);
            if (textX is { } left && left < previewRight)
                ImGuiP.RenderTextClippedEx(draw, new(left, min.Y + ImGui.GetStyle().FramePadding.Y), new(previewRight, max.Y), preview!);

            if (!combo && previewRight > min.X)
            {
                Vector2 previewMax = new(previewRight, max.Y);

                if (preview is null)
                    DrawMixedPattern(draw, min, previewMax, ImDrawFlags.RoundCornersLeft);
                else if (inspector.FadeDisabled && !inspector.Pattern.IsNull && LastItemDisabled)
                    DrawDisabledEdges(draw, inspector.Pattern, min, previewMax);
            }

            DrawInsetBorder(draw, min, max, NeutralFormBorder);
        }

        return combo;
    }

    public static void DrawComboPreview(string text, EditorImage? itemIcon, string? tooltip)
    {
        ImDrawListPtr drawList = ImGui.GetWindowDrawList();
        Vector2 min = ImGui.GetItemRectMin();
        Vector2 max = ImGui.GetItemRectMax();
        float height = max.Y - min.Y;
        float padding = ImGui.GetStyle().FramePadding.X;
        float? startX = InputJoin.ContentStartX(min, max, insetText: itemIcon is null);
        float contentX = startX ?? min.X + padding;
        float contentRight = max.X - height - padding;

        if (contentRight <= contentX)
        {
            if (tooltip is not null)
                IntonerTooltip.Attach(tooltip);

            return;
        }

        if (itemIcon is { } texture)
        {
            float edge = MathF.Min(EditorIcon.ItemImageSize, height - EditorLayout.Scaled(4f));

            if (edge <= contentRight - contentX)
            {
                Vector2 imageMin = new(contentX, min.Y + (height - edge) * 0.5f);
                texture.DrawIcon(drawList, imageMin, imageMin + new Vector2(edge), alignLeft: startX.HasValue);
                contentX += edge + EditorLayout.Scaled(6f);
            }
        }

        float textWidth = MathF.Max(0f, contentRight - contentX);
        drawList.AddText(new Vector2(contentX, min.Y + (height - ImGui.GetTextLineHeight()) * 0.5f),
            ImGui.GetColorU32(ImGuiCol.Text), UiText.ClipToWidth(text, textWidth));
        if (itemIcon?.TryDrawPreview(tooltip ?? string.Empty) != true && tooltip is not null)
            IntonerTooltip.Attach(tooltip);
    }

    public static void DrawInsetBorder(Vector4 color, Vector4? hoveredColor = null)
        => DrawInsetBorder(ImGui.GetWindowDrawList(), ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), color, hoveredColor);

    public static void DrawInsetBorder(ImDrawListPtr draw, Vector2 min, Vector2 max, Vector4 color, Vector4? hoveredColor = null)
    {
        bool hovered = hoveredColor.HasValue && ImGui.IsItemHovered();
        if (!InputJoin.TryDrawBorder(draw, min, max, color, hovered ? hoveredColor : null))
            DrawInsetBorder(draw, min, max, ImGui.GetColorU32(hovered ? hoveredColor.GetValueOrDefault() : color));
    }

    internal static void DrawInsetBorder(ImDrawListPtr draw, Vector2 min, Vector2 max, uint stroke, ImDrawFlags corners = ImDrawFlags.None)
    {
        float thickness = BorderThickness;
        float inset = thickness * 0.5f;
        draw.AddRect(
            min + new Vector2(inset),
            max - new Vector2(inset),
            stroke,
            MathF.Max(0f, InsetRounding - inset),
            corners,
            thickness);
    }

    public static void DrawFill(ImDrawListPtr drawList, Vector2 min, Vector2 max)
    {
        drawList.AddRectFilled(
            min,
            max,
            ImGui.GetColorU32(ThemeColors.ButtonDefault with { W = 0.48f }),
            EditorLayout.Scaled(5f));
    }

    public static void DrawBorder(ImDrawListPtr drawList, Vector2 min, Vector2 max, Vector4 accent, bool active, bool hovered)
    {
        Vector4 border = ThemeColors.Border with { W = hovered ? 0.54f : 0.30f };

        if (active)
        {
            border = accent with { W = 0.52f };
        }

        drawList.AddRect(min, max, ImGui.GetColorU32(border), EditorLayout.Scaled(5f), ImDrawFlags.None, EditorLayout.Scaled(1f));
    }
}
