using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility.Raii;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static Intoner.Objects.UI.EditorLayout;

namespace Intoner.Objects.UI.Components;

internal sealed class InspectorSections(bool initiallyExpanded = true)
{
    private readonly HashSet<string> _toggled = new(StringComparer.Ordinal);

    public bool Draw(string title, FontAwesomeIcon icon, string? count = null, string? disabledReason = null)
    {
        using var id = ImRaii.PushId(title);
        bool expanded = disabledReason is null && (initiallyExpanded != _toggled.Contains(title));
        bool clicked;
        using (disabledReason is null ? null : ImRaii.Disabled())
        using (IntonerTooltip.Suppress(disabledReason is not null))
            clicked = EditorBadgeRenderer.DrawDisclosure("##section", icon, title, ref expanded, count);

        if (disabledReason is not null)
            IntonerTooltip.Attach(disabledReason);
        else if (clicked)
        {
            if (expanded == initiallyExpanded)
                _toggled.Remove(title);
            else
                _toggled.Add(title);
        }

        return expanded;
    }
}

internal ref struct EditorBadgeRenderer
{
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct InlineAction(string Id, EditorBadge Badge, bool Enabled = true);

    private const float BadgeHeight = 22f;
    private const float IconScale = 0.84f;
    private const float MultiplierScale = 0.72f;
    private const float ThumbnailWidth = 30f;
    private const float ThumbnailHeight = 18f;
    private const float ThumbnailSpacing = 2f;

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct ContentMetrics(EditorIcon.Metrics Icon, Vector2 TextSize, float TextOffset, float QuantityOffset, float ContentWidth, float Width);

    public static float Height => Scaled(BadgeHeight);

    private readonly IReadOnlyList<EditorBadge>? _badges;
    private readonly EditorBadge?                _trailing;
    private readonly ContentMetrics[]?           _overflow;
    private InlineArray16<ContentMetrics>        _buffer = default;
    private readonly int                         _count;

    public float Width { get; }

    public EditorBadgeRenderer(IReadOnlyList<EditorBadge>? badges, EditorBadge? trailing = null)
    {
        _badges   = badges;
        _trailing = trailing;
        _count    = (badges?.Count ?? 0) + (trailing.HasValue ? 1 : 0);

        Span<ContentMetrics> metrics = _buffer;

        if (_count > metrics.Length)
            metrics = _overflow = new ContentMetrics[_count];

        for (int i = 0; i < _count; ++i)
        {
            metrics[i] = MeasureContent(this[i]);
            Width += metrics[i].Width;
        }
    }

    private readonly EditorBadge this[int index]
        => index == _count - 1 && _trailing is { } last ? last : _badges![index];

    public readonly float DrawRightAligned(ImDrawListPtr drawList, Vector2 topRight, Frame frame)
    {
        Vector2 start = topRight - new Vector2(Width, 0f);
        DrawAt(drawList, start, Width, frame);
        return start.X;
    }

    private readonly float WidthAt(int index)
        => _overflow is null ? _buffer[index].Width : _overflow[index].Width;

    public readonly float DrawAt(ImDrawListPtr drawList, Vector2 min, float available, Frame frame)
        => DrawRow(drawList, min, available, frame);

    private readonly float DrawRow(ImDrawListPtr drawList, Vector2 min, float available, Frame frame, Range? row = null, float reserved = 0f)
    {
        if (available <= 0f || _count == 0)
            return min.X;

        ReadOnlySpan<ContentMetrics> metrics = _overflow is null ? _buffer : _overflow;
        (int start, int count) = (row ?? Range.All).GetOffsetAndLength(_count);
        int end = start + count;
        float width = MathF.Min(Width, available);
        EditorBadge? compact = null;
        ContentMetrics compactMetrics = default;

        if (row is null && Width > available && this[end - 1] is { CompactText: { } shortText } label)
        {
            ref readonly ContentMetrics last = ref metrics[end - 1];
            float prefix = Width - last.Width;
            string visible = shortText.Fit(available - prefix - (last.Width - last.TextSize.X));
            compact = label with { Text = visible, Tooltip = label.Tooltip ?? label.Text };
            compactMetrics = MeasureContent(compact.Value);
            width = MathF.Min(width, visible.Length == 0 ? prefix : prefix + compactMetrics.Width);
        }

        float height = Height;
        Vector2 max = min + new Vector2(width, height);
        EditorScreenArea clip = new(drawList.GetClipRectMin(), drawList.GetClipRectMax());

        if (width <= 0f || !clip.Intersects(min, max))
            return max.X;

        frame.DrawBackground(drawList, min, max);
        var line = new BadgeRow(drawList, min, new(width, height), frame.Alpha);
        float limit = width - reserved;
        float left = 0f;

        for (int i = start; i < end && left < limit; ++i)
        {
            if (i == end - 1 && compact is { } shortened)
            {
                line.DrawSegment(shortened, left, limit, compactMetrics);
                break;
            }

            float right = i == end - 1 ? limit : MathF.Min(left + metrics[i].Width, limit);
            line.DrawSegment(this[i], left, right, metrics[i]);
            left = right;
        }

        if (reserved > 0f)
            line.DrawSegment(this[end], limit, width, metrics[end]);

        return max.X;
    }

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
        float pairWidth = firstWidth + secondWidth;
        var line = new BadgeRow(drawList, min, new(pairWidth, max.Y - min.Y), itemHovered: false);
        line.DrawSegment(first, 0f, firstWidth, firstMetrics);
        line.DrawSegment(second, firstWidth, pairWidth, secondMetrics);
    }

    public static bool DrawDisclosure(string id, FontAwesomeIcon icon, string title, ref bool expanded, string? count = null)
    {
        float height = Height;
        Vector2 size = new(MathF.Max(1f, ImGui.GetContentRegionAvail().X), height);
        Vector2 min = ImGui.GetCursorScreenPos();
        bool clicked = EditorButton.DrawTransparent(id, size);
        if (clicked)
            expanded = !expanded;

        if (!ImGui.IsItemVisible())
            return clicked;

        ImDrawListPtr drawList = ImGui.GetWindowDrawList();
        new Frame(expanded, PanelSurface: true).DrawBackground(drawList, min, min + size);
        EditorBadge countBadge = new(string.Empty) { Quantity = count };
        ContentMetrics countMetrics = count is null ? default : MeasureContent(countBadge);
        float iconWidth = height + Scaled(6f);
        float arrowLeft = MathF.Max(0f, size.X - iconWidth);
        float countLeft = count is null ? arrowLeft : MathF.Max(0f, arrowLeft - MathF.Max(height, countMetrics.Width));
        float titleLeft = MathF.Min(iconWidth, countLeft);
        FontAwesomeIcon chevron = expanded ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight;

        var line = new BadgeRow(drawList, min, size);
        line.DrawSegment(new(string.Empty, EditorBadgeStyle.IconOnly, icon), 0f, titleLeft);
        line.DrawSegment(EditorBadge.Label(title), titleLeft, countLeft, alignLeft: true);
        line.DrawSegment(countBadge, countLeft, arrowLeft, countMetrics);
        line.DrawSegment(new(string.Empty, EditorBadgeStyle.IconOnly, chevron, Color: ThemeColors.Text), arrowLeft, size.X);
        return clicked;
    }

    public static bool DrawLeadingButton(InlineAction action)
    {
        using var disabled = ImRaii.Disabled(!action.Enabled);
        EditorBadge badge = action.Badge;
        Vector2 size = new(ImGui.GetFrameHeight());
        bool clicked = EditorButton.DrawTransparent($"##{action.Id}", size);

        if (!ImGui.IsItemVisible())
            return clicked;

        Vector2 min = ImGui.GetItemRectMin();
        bool hovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
        ImDrawListPtr draw = ImGui.GetWindowDrawList();
        ImGuiCol fill = ImGuiCol.FrameBg;
        if (ImGui.IsItemActive())
            fill = ImGuiCol.FrameBgActive;
        else if (ImGui.GetIO().NavVisible && ImGui.IsItemFocused())
            fill = ImGuiCol.FrameBgHovered;

        draw.AddRectFilled(min, min + size, ImGui.GetColorU32(fill), EditorFieldFrame.InsetRounding, ImDrawFlags.RoundCornersLeft);
        var line = new BadgeRow(draw, min, size, itemHovered: hovered && !IntonerTooltip.IsSuppressed);
        line.DrawSegment(badge, 0f, size.X, MeasureContent(badge, Scaled(13f) / UiBuilder.IconFont.FontSize));
        return clicked;
    }

    internal readonly record struct Frame(bool Selected, float Alpha = 1f, bool PanelSurface = false, Vector4? Border = null)
    {
        public static Frame Panel => new(false, PanelSurface: true);

        public static Frame InteractivePanel(bool selected, bool hovered, Vector4 accent)
            => new(selected, PanelSurface: true, Border: selected || hovered ? accent : null);

        public void DrawBackground(ImDrawListPtr drawList, Vector2 min, Vector2 max)
        {
            float rounding = Scaled(5f);
            const float panelAlpha = 0.50f;
            Vector4 background = PanelSurface
                ? ThemeColors.ButtonDefault with { W = panelAlpha * Alpha }
                : ThemeColors.WindowBg with { W = 0.66f * Alpha };
            drawList.AddRectFilled(min, max, ImGui.GetColorU32(background), rounding);
            Vector4 border = Border ?? (Selected ? ThemeColors.AccentPrimary : ThemeColors.Border);
            float borderAlpha = PanelSurface ? 0.38f : 0.50f;
            if (Selected)
                borderAlpha = 0.44f;
            drawList.AddRect(min, max, ImGui.GetColorU32(border with { W = borderAlpha * Alpha }), rounding, ImDrawFlags.None, Scaled(1f));
        }
    }

    public static void Draw(EditorBadge badge)
    {
        var group = new EditorBadgeRenderer(null, badge);
        Vector2 min = ImGui.GetCursorScreenPos();
        float width = MathF.Min(group.Width, MathF.Max(0f, ImGui.GetContentRegionAvail().X));
        ImGui.Dummy(new(width, Height));
        group.DrawAt(ImGui.GetWindowDrawList(), min, width, Frame.Panel);
    }

    public static float DrawLabeled(string label, IReadOnlyList<EditorBadge>? badges, Vector2 position, float width,
        Vector4 color, Frame? frame = null)
    {
        var draw = ImGui.GetWindowDrawList();
        EditorBadgeRenderer group = badges is { Count: > 0 } ? new(badges) : default;
        float gap = Scaled(6f);
        string title = label;
        float textWidth = ImGui.CalcTextSize(title).X;
        float titleWidth = width;

        if (group.Width > 0f && textWidth > width * 0.5f && width * 0.5f >= Height + gap)
            titleWidth = MathF.Max(width * 0.5f, width - gap - group.Width);

        bool clipped = textWidth > titleWidth;
        if (clipped)
        {
            title = EditorTextUtility.ClipTextToWidth(title, titleWidth);
            textWidth = ImGui.CalcTextSize(title).X;
        }

        draw.AddText(position, ImGui.GetColorU32(color), title);
        EditorTextUtility.AttachTooltipIfClipped(position, new(textWidth, ImGui.GetTextLineHeight()), label, clipped);
        float end = position.X + textWidth;
        if (group.Width <= 0f || position.X + width - end - gap < Height)
            return end;

        float top = position.Y + (ImGui.GetTextLineHeight() - Height) * 0.5f;
        float left = end + gap;
        return group.DrawAt(draw, new(left, top), position.X + width - left, (frame ?? Frame.Panel) with { Alpha = color.W });
    }

    public static bool DrawInline(IReadOnlyList<EditorBadge> badges, float maxWidth = float.PositiveInfinity,
        bool wrap = false, InlineAction? action = null)
    {
        int count = badges.Count;
        if (count == 0)
            return false;

        var group = new EditorBadgeRenderer(badges, action?.Badge);
        float available = MathF.Max(0f, MathF.Min(maxWidth, ImGui.GetContentRegionAvail().X));
        float actionWidth = action.HasValue ? group.WidthAt(count) : 0f;
        int start = 0;
        while (start < count)
        {
            int end = count;
            float width = group.Width;

            if (wrap)
            {
                width = group.WidthAt(start);
                end = start + 1;
                while (end < count)
                {
                    float next = width + group.WidthAt(end);
                    if (next + (end == count - 1 ? actionWidth : 0f) > available)
                        break;

                    width = next;
                    ++end;
                }

                if (end == count)
                    width += actionWidth;
            }

            bool hasAction = action.HasValue && end == count;
            width = MathF.Min(width, available);
            float reserved = hasAction ? MathF.Min(width, actionWidth) : 0f;
            Vector2 min = ImGui.GetCursorScreenPos();
            ImGui.Dummy(new(width, Height));
            group.DrawRow(ImGui.GetWindowDrawList(), min, width, Frame.Panel, start..end, reserved);

            if (reserved > 0f)
                return DrawAction(action!.Value, min + new Vector2(width - reserved, 0f), new(reserved, Height));

            start = end;
        }

        return false;
    }

    private static bool DrawAction(InlineAction action, Vector2 min, Vector2 size)
    {
        Vector2 cursor = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(min);
        using var disabled = ImRaii.Disabled(!action.Enabled);
        bool clicked = EditorButton.DrawTransparent($"##{action.Id}", size);
        ImGui.SetCursorScreenPos(cursor);
        return clicked;
    }

    public static float MeasureWidth(EditorBadge badge)
        => badge.Style == EditorBadgeStyle.IconOnly ? Height : MeasureContent(badge).Width;

    private static ContentMetrics MeasureContent(in EditorBadge badge, float iconScale = IconScale)
    {
        EditorIcon.Metrics icon = badge.Thumbnails is null && badge.Icon is { } value
            ? EditorIcon.Measure(value, iconScale)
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

    private readonly struct BadgeRow(ImDrawListPtr drawList, Vector2 origin, Vector2 extent,
        float contentAlpha = 1f, bool? itemHovered = null)
    {
        public void DrawSegment(in EditorBadge badge, float left, float right, ContentMetrics? measured = null, bool alignLeft = false)
        {
            if (right <= left)
                return;

            ContentMetrics metrics = measured ?? MeasureContent(badge);
            Vector2 min = origin + new Vector2(left, 0f);
            Vector2 size = new(right - left, extent.Y);
            Vector2 max = min + size;
            Vector4 color = badge.Color ?? ThemeColors.AccentPrimary;
            bool hovered = itemHovered ?? IntonerTooltip.IsAreaHovered(min, max);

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

                DrawContent(badge, metrics, min, size, color);
            }
            finally
            {
                drawList.PopClipRect();
            }

            if (right < extent.X)
                DrawSeparator(drawList, new(max.X, min.Y), max.Y, contentAlpha);

            if (hovered)
                DrawTooltip(badge, color, size.X < metrics.ContentWidth);
        }

        private void DrawContent(in EditorBadge badge, in ContentMetrics metrics, Vector2 min, Vector2 size, Vector4 color)
        {
            float contentX = min.X + MathF.Max(0f, (size.X - metrics.ContentWidth) * 0.5f);

            if (badge.Thumbnails is { } thumbnailStrip)
            {
                DrawThumbnails(thumbnailStrip, badge.Icon, contentX, color);
            }
            else if (badge.Icon is { } badgeIcon)
            {
                float iconTop = CenterY(min.Y, size.Y, metrics.Icon.Size.Y);

                if (badge.Style == EditorBadgeStyle.IconOnly && badgeIcon == FontAwesomeIcon.Undo)
                    iconTop += 1f;

                EditorIcon.Draw(
                    drawList,
                    badgeIcon,
                    metrics.Icon,
                    new Vector2(contentX, iconTop),
                    color with { W = 0.94f * contentAlpha });
            }

            if (metrics.TextSize.X > 0f)
            {
                Vector4 textColor = badge.Style == EditorBadgeStyle.Muted
                    ? ThemeColors.TextDisabled with { W = 0.82f * contentAlpha }
                    : ThemeColors.Text with { W = 0.88f * contentAlpha };
                drawList.AddText(
                    new Vector2(contentX + metrics.TextOffset, CenterY(min.Y, size.Y, metrics.TextSize.Y)),
                    ImGui.GetColorU32(textColor),
                    badge.Text);
            }

            if (badge.Quantity is { } quantity)
            {
                float x = contentX + metrics.QuantityOffset;
                float textY = MathF.Floor(CenterY(min.Y, size.Y, ImGui.GetTextLineHeight()));
                DrawQuantity(drawList, quantity, new Vector2(x, textY), contentAlpha);
            }
        }

        private void DrawThumbnails(EditorBadgeThumbnailStrip thumbnailStrip, FontAwesomeIcon? icon, float contentX, Vector4 color)
        {
            Vector2 thumbnailSize = new(
                Scaled(ThumbnailWidth),
                MathF.Max(0f, MathF.Min(Scaled(ThumbnailHeight), extent.Y - Scaled(4f))));
            float thumbnailTop = CenterY(origin.Y, extent.Y, thumbnailSize.Y);
            float thumbnailStep = thumbnailSize.X + Scaled(ThumbnailSpacing);
            EditorIcon.Metrics fallbackMetrics = icon is { } fallback ? EditorIcon.Measure(fallback, IconScale) : default;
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
                else if (icon is { } fallbackIcon)
                {
                    drawList.AddRectFilled(thumbnailMin, thumbnailMax, ImGui.GetColorU32(color with { W = 0.10f * contentAlpha }), Scaled(3f));
                    EditorIcon.DrawCentered(drawList, fallbackIcon, fallbackMetrics, thumbnailMin, thumbnailMax, color with { W = 0.78f * contentAlpha });
                }
            }
        }

        private static void DrawTooltip(in EditorBadge badge, Vector4 color, bool clipped)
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
    }

    internal static void DrawSeparator(ImDrawListPtr draw, Vector2 top, float bottom, float contentAlpha = 1f)
    {
        float inset = Scaled(5f);
        draw.AddLine(new(top.X, top.Y + inset), new(top.X, bottom - inset),
            ImGui.GetColorU32(ThemeColors.Border with { W = 0.62f * contentAlpha }), Scaled(1f));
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

    private static float MeasureThumbnailStripWidth(int count)
        => count <= 0
            ? 0f
            : (Scaled(ThumbnailWidth) * count) + (Scaled(ThumbnailSpacing) * (count - 1));
}
