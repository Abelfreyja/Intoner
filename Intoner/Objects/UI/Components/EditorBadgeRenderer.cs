using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility.Raii;
using System.Numerics;
using System.Runtime.InteropServices;
using static Intoner.Objects.UI.EditorLayout;

namespace Intoner.Objects.UI.Components;

internal static class EditorBadgeRenderer
{
    /// <summary> an action segment attached to the final inline badge row </summary>
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct InlineAction(string Id, EditorBadge Badge, bool Enabled = true);

    private const int StackMetricsLimit = 16;
    private const float BadgeHeight = 22f;
    private const float IconScale = 0.84f;
    private const float MultiplierScale = 0.72f;
    private const float ThumbnailWidth = 30f;
    private const float ThumbnailHeight = 18f;
    private const float ThumbnailSpacing = 2f;

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct ContentMetrics(EditorIcon.Metrics Icon, Vector2 TextSize, float TextOffset, float QuantityOffset, float ContentWidth, float Width);

    public static float Height => Scaled(BadgeHeight);

    public static void DrawPairContents(ImDrawListPtr drawList, EditorBadge first, EditorBadge second, Vector2 min, Vector2 max)
    {
        float width = MathF.Max(0f, max.X - min.X);

        if (width <= 0f)
        {
            return;
        }

        ContentMetrics secondMetrics = MeasureContent(second);
        float secondWidth = MathF.Min(width, secondMetrics.Width);
        ContentMetrics firstMetrics = width > secondWidth ? MeasureContent(first) : default;
        float firstWidth = MathF.Min(firstMetrics.Width, width - secondWidth);
        float height = max.Y - min.Y;

        if (firstWidth > 0f)
        {
            DrawSegment(drawList, first, firstMetrics, min, new Vector2(firstWidth, height), secondWidth > 0f,
                1f, hoverFeedback: false);
        }

        if (secondWidth > 0f)
        {
            DrawSegment(drawList, second, secondMetrics, min + new Vector2(firstWidth, 0f), new Vector2(secondWidth, height), false,
                1f, hoverFeedback: false);
        }
    }

    public static bool DrawDisclosure(string id, FontAwesomeIcon icon, string title, ref bool expanded, string? count = null)
    {
        float height = Height;
        Vector2 size = new(MathF.Max(1f, ImGui.GetContentRegionAvail().X), height);
        Vector2 min = ImGui.GetCursorScreenPos();
        bool clicked = DrawButton(id, size);
        if (clicked)
            expanded = !expanded;

        if (!ImGui.IsItemVisible())
            return clicked;

        ImDrawListPtr drawList = ImGui.GetWindowDrawList();
        DrawFrame(drawList, min, min + size, expanded, 1f, panelSurface: true);
        EditorBadge countBadge = new(string.Empty) { Quantity = count };
        ContentMetrics countMetrics = count is null ? default : MeasureContent(countBadge);
        float iconWidth = height + Scaled(6f);
        float arrowLeft = MathF.Max(0f, size.X - iconWidth);
        float countLeft = count is null ? arrowLeft : MathF.Max(0f, arrowLeft - MathF.Max(height, countMetrics.Width));
        float titleLeft = MathF.Min(iconWidth, countLeft);
        FontAwesomeIcon chevron = expanded ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight;

        Segment(new(string.Empty, EditorBadgeStyle.IconOnly, icon), 0f, titleLeft);
        Segment(EditorBadge.Label(title), titleLeft, countLeft, alignLeft: true);
        Segment(countBadge, countLeft, arrowLeft, measured: countMetrics);
        Segment(new(string.Empty, EditorBadgeStyle.IconOnly, chevron, Color: ThemeColors.Text), arrowLeft, size.X);
        return clicked;

        void Segment(EditorBadge badge, float left, float right, bool alignLeft = false, ContentMetrics? measured = null)
        {
            if (right > left)
                DrawSegment(drawList, badge, measured ?? MeasureContent(badge), min + new Vector2(left, 0f), new Vector2(right - left, height),
                    right < size.X, 1f, alignLeft: alignLeft);
        }
    }

    public static void Draw(EditorBadge badge)
    {
        Vector2 min = ImGui.GetCursorScreenPos();
        ReadOnlySpan<ContentMetrics> badgeMetrics = stackalloc ContentMetrics[] { MeasureContent(badge) };
        float width = MathF.Min(badgeMetrics[0].Width, MathF.Max(0f, ImGui.GetContentRegionAvail().X));
        ImGui.Dummy(new Vector2(width, Height));
        DrawGroup(ImGui.GetWindowDrawList(), new(null, badge), badgeMetrics, min, width, false, 1f, panelSurface: true, borderColor: null);
    }

    public static float DrawRightAligned(
        ImDrawListPtr drawList,
        IReadOnlyList<EditorBadge>? badges,
        EditorBadge? trailingBadge,
        float right,
        float top,
        bool selected,
        float contentAlpha,
        bool panelSurface = false,
        Vector4? borderColor = null)
    {
        BadgeGroup group = new(badges, trailingBadge);
        int segmentCount = group.Count;
        Span<ContentMetrics> badgeMetrics = segmentCount <= StackMetricsLimit
            ? stackalloc ContentMetrics[segmentCount]
            : new ContentMetrics[segmentCount];
        float width = group.Measure(badgeMetrics);
        float left = right - width;
        DrawGroup(drawList, group, badgeMetrics, new Vector2(left, top), width,
            selected, contentAlpha, panelSurface, borderColor);
        return left;
    }

    public static float DrawAt(
        ImDrawListPtr drawList,
        IReadOnlyList<EditorBadge> badges,
        float left,
        float top,
        bool selected = false,
        float contentAlpha = 1f,
        float? maxRight = null,
        bool panelSurface = false,
        Vector4? borderColor = null)
    {
        Span<ContentMetrics> badgeMetrics = badges.Count <= StackMetricsLimit
            ? stackalloc ContentMetrics[badges.Count]
            : new ContentMetrics[badges.Count];
        BadgeGroup group = new(badges);
        float width = group.Measure(badgeMetrics);

        if (maxRight is { } right)
        {
            width = MathF.Min(width, MathF.Max(0f, right - left));
        }

        DrawGroup(drawList, group, badgeMetrics, new Vector2(left, top), width, selected, contentAlpha, panelSurface, borderColor);
        return left + width;
    }

    public static bool DrawInline(
        IReadOnlyList<EditorBadge> badges,
        bool selected = false,
        float maxWidth = float.PositiveInfinity,
        Vector4? borderColor = null,
        bool wrap = false,
        InlineAction? action = null)
    {
        int badgeCount = badges.Count;
        if (badgeCount == 0)
        {
            return false;
        }

        BadgeGroup group = new(badges, action?.Badge);
        int segmentCount = group.Count;
        Span<ContentMetrics> badgeMetrics = segmentCount <= StackMetricsLimit
            ? stackalloc ContentMetrics[segmentCount]
            : new ContentMetrics[segmentCount];
        float totalWidth = group.Measure(badgeMetrics);
        float actionWidth = action.HasValue ? badgeMetrics[^1].Width : 0f;
        float availableWidth = MathF.Min(
            MathF.Max(0f, maxWidth),
            MathF.Max(0f, ImGui.GetContentRegionAvail().X));
        float height = Height;
        bool clicked = false;
        int start = 0;
        while (start < badgeCount)
        {
            int end = badgeCount;
            float width = totalWidth;

            if (wrap)
            {
                width = badgeMetrics[start].Width;
                end = start + 1;
                while (end < badgeCount)
                {
                    float nextWidth = width + badgeMetrics[end].Width;
                    float trailingWidth = end == badgeCount - 1 ? actionWidth : 0f;

                    if (nextWidth + trailingWidth > availableWidth)
                        break;

                    width = nextWidth;
                    ++end;
                }

                if (end == badgeCount)
                    width += actionWidth;
            }

            bool hasAction = action.HasValue && end == badgeCount;
            int segmentEnd = hasAction ? segmentCount : end;
            width = MathF.Min(width, availableWidth);
            float reservedWidth = hasAction ? MathF.Min(width, actionWidth) : 0f;
            Vector2 topLeft = ImGui.GetCursorScreenPos();
            ImGui.Dummy(new Vector2(width, height));
            DrawGroup(ImGui.GetWindowDrawList(), group, badgeMetrics[start..segmentEnd],
                topLeft, width, selected, 1f, panelSurface: true, borderColor, start, reservedWidth);

            if (reservedWidth > 0f)
            {
                Vector2 actionMin = topLeft + new Vector2(width - reservedWidth, 0f);
                clicked = DrawAction(action!.Value, actionMin, new(reservedWidth, height));
            }

            start = end;
        }

        return clicked;
    }

    private static bool DrawAction(InlineAction action, Vector2 min, Vector2 size)
    {
        Vector2 cursor = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(min);
        using var disabled = ImRaii.Disabled(!action.Enabled);
        bool clicked = DrawButton($"##{action.Id}", size);
        ImGui.SetCursorScreenPos(cursor);
        return clicked;
    }

    private static bool DrawButton(string id, Vector2 size)
    {
        using var button = ImRaii.PushColor(ImGuiCol.Button, Vector4.Zero)
            .Push(ImGuiCol.ButtonHovered, Vector4.Zero)
            .Push(ImGuiCol.ButtonActive, Vector4.Zero);
        using var border = ImRaii.PushStyle(ImGuiStyleVar.FrameBorderSize, 0f);
        return ImGui.Button(id, size);
    }

    private readonly struct BadgeGroup(IReadOnlyList<EditorBadge>? badges, EditorBadge? trailing = null)
    {
        public int Count => (badges?.Count ?? 0) + (trailing.HasValue ? 1 : 0);
        public EditorBadge this[int index] => badges is not null && index < badges.Count ? badges[index] : trailing!.Value;

        public float Measure(Span<ContentMetrics> metrics)
        {
            float width = 0f;
            for (int i = 0; i < metrics.Length; ++i)
            {
                metrics[i] = MeasureContent(this[i]);
                width += metrics[i].Width;
            }
            return width;
        }
    }

    private static void DrawGroup(
        ImDrawListPtr drawList,
        in BadgeGroup group,
        ReadOnlySpan<ContentMetrics> badgeMetrics,
        Vector2 min,
        float width,
        bool selected,
        float contentAlpha,
        bool panelSurface,
        Vector4? borderColor,
        int badgeStart = 0,
        float reservedWidth = 0f)
    {
        if (badgeMetrics.IsEmpty || width <= 0f)
        {
            return;
        }

        float height = Height;
        Vector2 max = min + new Vector2(width, height);
        EditorScreenArea clip = new(drawList.GetClipRectMin(), drawList.GetClipRectMax());

        if (!clip.Intersects(min, max))
        {
            return;
        }

        DrawFrame(drawList, min, max, selected, contentAlpha, panelSurface, borderColor);

        int flowCount = badgeMetrics.Length - (reservedWidth > 0f ? 1 : 0);
        float left = min.X;
        float remaining = width - reservedWidth;
        for (int i = 0; i < flowCount && remaining > 0f; ++i)
        {
            float segmentWidth = MathF.Min(badgeMetrics[i].Width, remaining);
            remaining -= segmentWidth;
            bool separator = i + 1 < badgeMetrics.Length && (remaining > 0f || reservedWidth > 0f);
            DrawSegment(drawList, group[badgeStart + i], badgeMetrics[i], new(left, min.Y), new(segmentWidth, height), separator, contentAlpha);
            left += segmentWidth;
        }

        if (reservedWidth > 0f)
            DrawSegment(drawList, group[badgeStart + flowCount], badgeMetrics[^1], new(max.X - reservedWidth, min.Y),
                new(reservedWidth, height), drawSeparator: false, contentAlpha: contentAlpha);
    }

    private static void DrawFrame(ImDrawListPtr drawList, Vector2 min, Vector2 max, bool selected, float contentAlpha, bool panelSurface, Vector4? borderColor = null)
    {
        float rounding = Scaled(5f);
        const float panelAlpha = 0.50f;
        Vector4 background = panelSurface
            ? ThemeColors.ButtonDefault with { W = panelAlpha * contentAlpha }
            : ThemeColors.WindowBg with { W = 0.66f * contentAlpha };
        drawList.AddRectFilled(min, max, ImGui.GetColorU32(background), rounding);
        Vector4 border = borderColor ?? (selected ? ThemeColors.AccentPrimary : ThemeColors.Border);
        float borderAlpha = panelSurface ? 0.38f : 0.50f;
        if (selected)
            borderAlpha = 0.44f;
        drawList.AddRect(min, max, ImGui.GetColorU32(border with { W = borderAlpha * contentAlpha }), rounding, ImDrawFlags.None, Scaled(1f));
    }

    public static float MeasureWidth(EditorBadge badge)
        => badge.Style == EditorBadgeStyle.IconOnly ? Height : MeasureContent(badge).Width;

    private static ContentMetrics MeasureContent(EditorBadge badge)
    {
        EditorIcon.Metrics icon = badge.Thumbnails is null && badge.Icon is { } value
            ? EditorIcon.Measure(value, IconScale)
            : default;
        Vector2 textSize = string.IsNullOrEmpty(badge.Text) ? Vector2.Zero : ImGui.CalcTextSize(badge.Text);
        float visualWidth = badge.Thumbnails is { } thumbnails ? MeasureThumbnailStripWidth(thumbnails.Count) : icon.Size.X;
        float gap = visualWidth > 0f && textSize.X > 0f ? Scaled(4f) : 0f;
        float contentWidth = visualWidth + textSize.X + gap;
        float quantityOffset = contentWidth;
        if (badge.Quantity is { } quantity)
        {
            if (contentWidth > 0f)
                quantityOffset += Scaled(5f);
            contentWidth = quantityOffset + MeasureQuantity(quantity);
        }

        float width = badge.Style == EditorBadgeStyle.IconOnly ? Height : contentWidth + Scaled(12f);
        return new ContentMetrics(icon, textSize, visualWidth + gap, quantityOffset, contentWidth, width);
    }

    private static void DrawSegment(
        ImDrawListPtr drawList,
        EditorBadge badge,
        in ContentMetrics metrics,
        Vector2 min,
        Vector2 size,
        bool drawSeparator,
        float contentAlpha,
        bool hoverFeedback = true, bool alignLeft = false)
    {
        Vector2 max = min + size;
        Vector4 color = badge.Color ?? ThemeColors.AccentPrimary;
        bool hovered = hoverFeedback && IntonerTooltip.IsAreaHovered(min, max);

        if (hovered)
        {
            float inset = Scaled(1f);
            drawList.AddRectFilled(
                min + new Vector2(inset),
                max - new Vector2(inset),
                ImGui.GetColorU32(color with { W = 0.12f * contentAlpha }),
                Scaled(4f));
        }

        drawList.PushClipRect(min, max, true);
        try
        {
            if (alignLeft)
                size.X = MathF.Min(size.X, metrics.Width);

            DrawContent(drawList, badge, metrics, min, size, color, contentAlpha);
        }
        finally
        {
            drawList.PopClipRect();
        }

        if (drawSeparator)
        {
            float separatorInset = Scaled(5f);
            drawList.AddLine(
                new Vector2(max.X, min.Y + separatorInset),
                new Vector2(max.X, max.Y - separatorInset),
                ImGui.GetColorU32(ThemeColors.Border with { W = 0.62f * contentAlpha }),
                Scaled(1f));
        }

        if (hovered)
            DrawTooltip(badge, color, size.X < metrics.ContentWidth);
    }

    private static void DrawContent(
        ImDrawListPtr drawList,
        EditorBadge badge,
        in ContentMetrics metrics,
        Vector2 min,
        Vector2 size,
        Vector4 color,
        float contentAlpha)
    {
        float contentX = min.X + MathF.Max(0f, (size.X - metrics.ContentWidth) * 0.5f);

        if (badge.Thumbnails is { } thumbnailStrip)
        {
            Vector2 thumbnailSize = new(
                Scaled(ThumbnailWidth),
                MathF.Max(0f, MathF.Min(Scaled(ThumbnailHeight), size.Y - Scaled(4f))));
            float thumbnailTop = EditorLayout.CenterY(min.Y, size.Y, thumbnailSize.Y);
            float thumbnailStep = thumbnailSize.X + Scaled(ThumbnailSpacing);
            EditorIcon.Metrics fallbackMetrics = badge.Icon is { } fallback ? EditorIcon.Measure(fallback, IconScale) : default;
            EditorScreenArea clip = new(drawList.GetClipRectMin(), drawList.GetClipRectMax());
            int firstThumbnail = Math.Max(0, (int)MathF.Floor((clip.Min.X - contentX) / thumbnailStep));
            for (int index = firstThumbnail; index < thumbnailStrip.Count; ++index)
            {
                Vector2 thumbnailMin = new(contentX + (thumbnailStep * index), thumbnailTop);
                Vector2 thumbnailMax = thumbnailMin + thumbnailSize;

                if (thumbnailMin.X >= clip.Max.X)
                {
                    break;
                }

                if (!clip.Intersects(thumbnailMin, thumbnailMax))
                {
                    continue;
                }

                IDalamudTextureWrap? thumbnail = thumbnailStrip.GetTexture(index);

                if (thumbnail is not null)
                {
                    EditorImage.DrawCover(
                        drawList,
                        thumbnail,
                        thumbnailMin,
                        thumbnailMax,
                        Scaled(3f),
                        contentAlpha);
                }
                else if (badge.Icon is { } fallbackIcon)
                {
                    drawList.AddRectFilled(thumbnailMin, thumbnailMax, ImGui.GetColorU32(color with { W = 0.10f * contentAlpha }), Scaled(3f));
                    EditorIcon.DrawCentered(drawList, fallbackIcon, fallbackMetrics, thumbnailMin, thumbnailMax, color with { W = 0.78f * contentAlpha });
                }
            }
        }
        else if (badge.Icon is { } badgeIcon)
        {
            EditorIcon.Draw(
                drawList,
                badgeIcon,
                metrics.Icon,
                new Vector2(contentX, EditorLayout.CenterY(min.Y, size.Y, metrics.Icon.Size.Y)),
                color with { W = 0.94f * contentAlpha });
        }

        if (metrics.TextSize.X > 0f)
        {
            Vector4 textColor = badge.Style == EditorBadgeStyle.Muted
                ? ThemeColors.TextDisabled with { W = 0.82f * contentAlpha }
                : ThemeColors.Text with { W = 0.88f * contentAlpha };
            drawList.AddText(
                new Vector2(contentX + metrics.TextOffset, EditorLayout.CenterY(min.Y, size.Y, metrics.TextSize.Y)),
                ImGui.GetColorU32(textColor),
                badge.Text);
        }

        if (badge.Quantity is { } quantity)
        {
            float x = contentX + metrics.QuantityOffset;
            float textY = MathF.Floor(EditorLayout.CenterY(min.Y, size.Y, ImGui.GetTextLineHeight()));
            DrawQuantity(drawList, quantity, new Vector2(x, textY), contentAlpha);
        }
    }

    public static float MeasureQuantity(string quantity)
        => MultiplierWidth() + ImGui.CalcTextSize(quantity).X;

    public static void DrawQuantity(ImDrawListPtr drawList, string quantity, Vector2 pos, float contentAlpha = 1f)
    {
        ImFontPtr font = ImGui.GetFont();
        float fontSize = ImGui.GetFontSize();
        float multiplierY = pos.Y + (GlyphCenterY(font, '0') - GlyphCenterY(font, '×') * MultiplierScale) * fontSize / font.FontSize;
        Vector4 ink = ThemeColors.Text;
        drawList.AddText(font, fontSize * MultiplierScale, new Vector2(pos.X, MathF.Round(multiplierY)),
            ImGui.GetColorU32(ink with { W = 0.56f * contentAlpha }), "×");
        drawList.AddText(new Vector2(pos.X + MultiplierWidth(), pos.Y),
            ImGui.GetColorU32(ink with { W = 0.88f * contentAlpha }), quantity);
    }

    private static float GlyphCenterY(ImFontPtr font, char character)
    {
        ImFontGlyphPtr glyph = ImGui.FindGlyph(font, character);
        return (glyph.Y0 + glyph.Y1) * 0.5f;
    }

    private static float MultiplierWidth()
        => ImGui.CalcTextSize("×").X * MultiplierScale + Scaled(2f);

    private static void DrawTooltip(EditorBadge badge, Vector4 color, bool clipped)
    {
        if (badge.DrawTooltip is { } draw)
        {
            draw();
            return;
        }

        string? text = badge.Tooltip;

        if (string.IsNullOrWhiteSpace(text))
        {
            if (!clipped)
                return;

            text = badge.Text;

            if (badge.Quantity is { } quantity)
                text = string.IsNullOrEmpty(text) ? $"×{quantity}" : $"{text} ×{quantity}";
        }
        else if (badge.Icon is { } icon)
        {
            IntonerTooltip.DrawDescription(icon, text, badge.TooltipDetail ?? string.Empty,
                options: new IntonerTooltipOptions { Accent = color });
            return;
        }

        if (!string.IsNullOrWhiteSpace(text))
            IntonerTooltip.DrawText(text, color, 35f);
    }

    private static float MeasureThumbnailStripWidth(int count)
        => count <= 0
            ? 0f
            : (Scaled(ThumbnailWidth) * count) + (Scaled(ThumbnailSpacing) * (count - 1));
}
