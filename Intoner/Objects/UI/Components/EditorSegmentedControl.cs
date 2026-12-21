using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using System.Numerics;
using static Intoner.Objects.UI.EditorLayout;

namespace Intoner.Objects.UI.Components;

internal enum EditorSegmentStyle
{
    Standard,
    Emphasized,
    Action,
    Compact,
    CompactAction,
    Input,
    Filter,
}

internal readonly record struct EditorSegment(string Id, Vector4 Accent, string Label = "")
{
    public FontAwesomeIcon? Icon { get; init; }
    public string? Count { get; init; }
    public string? Tooltip { get; init; }
    public bool Selected { get; init; }
    public bool Enabled { get; init; } = true;
    public Vector4? DisabledIconColor { get; init; }
}

internal readonly struct EditorSegmentedControl(int segmentCount, EditorSegmentStyle style = EditorSegmentStyle.Standard)
{
    public bool ShowSelectionIndicator { get; init; } = style == EditorSegmentStyle.Standard;
    public float Rounding { get; init; } = style switch
    {
        EditorSegmentStyle.Standard => 7f,
        EditorSegmentStyle.Compact or EditorSegmentStyle.CompactAction => 4f,
        _ => 5f,
    };

    private bool Compact => style is EditorSegmentStyle.Compact or EditorSegmentStyle.CompactAction or EditorSegmentStyle.Input;
    private bool ShowIconInTooltip => style is EditorSegmentStyle.Standard or EditorSegmentStyle.Emphasized or EditorSegmentStyle.Action;

    private const float SegmentSpacing = 2f;
    private const float FilterPadding = 7f;
    private const float ContentGap = 6f;

    public static float Spacing => Scaled(SegmentSpacing);

    public static float MeasureWidth(FontAwesomeIcon? icon, string label)
    {
        label ??= string.Empty;
        float iconWidth = icon is { } glyph ? EditorIcon.Measure(glyph, 0.88f).Size.X : 0f;
        float gap = iconWidth > 0f && label.Length > 0 ? Scaled(ContentGap) : 0f;
        return iconWidth + gap + ImGui.CalcTextSize(label).X + Scaled(16f);
    }

    public float SegmentWidth(float totalWidth)
        => segmentCount <= 0
            ? 0f
            : MathF.Max(1f, (totalWidth - (Spacing * (segmentCount - 1))) / segmentCount);

    public static float MeasureFilterWidth(string label, string? count = null)
        => string.IsNullOrEmpty(count)
            ? ImGui.CalcTextSize(label).X + Scaled(FilterPadding * 2f)
            : EditorBadgeRenderer.MeasureWidth(EditorBadge.Label(label)) + EditorBadgeRenderer.MeasureWidth(new EditorBadge(count, EditorBadgeStyle.Muted));

    public bool Draw(int index, Vector2 size, in EditorSegment segment)
    {
        bool clicked;
        using (ImRaii.Disabled(!segment.Enabled))
        {
            if (style == EditorSegmentStyle.Filter)
            {
                using var itemId = ImRaii.PushId(segment.Id);
                clicked = EditorButton.DrawTransparent("##filter", size);
            }
            else
            {
                clicked = ImGui.InvisibleButton(segment.Id, size);
            }
        }

        bool hovered = segment.Enabled && (ImGui.IsItemHovered()
            || style == EditorSegmentStyle.Filter && ImGui.GetIO().NavVisible && ImGui.IsItemFocused());
        Vector2 min = ImGui.GetItemRectMin();
        Vector2 max = ImGui.GetItemRectMax();

        if (!ImGui.IsItemVisible())
        {
            return clicked && segment.Enabled;
        }

        ImDrawListPtr drawList = ImGui.GetWindowDrawList();
        DrawFrame(drawList, min, max, segment, hovered, ResolveRoundingFlags(index, segmentCount));
        drawList.PushClipRect(min, max, true);
        try
        {
            DrawContent(drawList, min, max, segment, hovered);
        }
        finally
        {
            drawList.PopClipRect();
        }

        if (segment.Selected && ShowSelectionIndicator)
        {
            DrawSelectionIndicator(drawList, min, max, segment.Accent, segment.Enabled);
        }

        if (!string.IsNullOrWhiteSpace(segment.Tooltip) && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
        {
            if (ShowIconInTooltip && segment.Icon is { } icon)
            {
                IntonerTooltip.Attach(icon, segment.Tooltip, options: new IntonerTooltipOptions { Accent = segment.Accent });
            }
            else
            {
                IntonerTooltip.Attach(segment.Tooltip);
            }
        }

        return clicked && segment.Enabled;
    }

    private void DrawFrame(ImDrawListPtr drawList, Vector2 min, Vector2 max, in EditorSegment segment, bool hovered, ImDrawFlags roundingFlags)
    {
        bool active = ImGui.IsItemActive();
        bool input = style == EditorSegmentStyle.Input;
        float rounding = input ? EditorFieldFrame.InsetRounding : Scaled(Rounding);
        Vector4 accent = segment.Accent;
        bool selected = segment.Selected || style == EditorSegmentStyle.CompactAction;
        Vector4 fill;
        Vector4 border;

        if (style == EditorSegmentStyle.Filter)
        {
            fill = ThemeColors.ButtonDefault with { W = 0.50f };
            border = ThemeColors.Border with { W = 0.38f };

            if (selected)
            {
                fill = accent with { W = 0.18f };
                border = accent with { W = 0.32f };
            }

            if (hovered)
            {
                fill = accent with { W = selected ? 0.30f : 0.22f };
                border.W = 0.62f;
            }

            if (active)
            {
                fill = accent with { W = selected ? 0.40f : 0.32f };
                border.W = 0.76f;
            }
        }
        else if (Compact)
        {
            if (selected)
            {
                fill = accent with { W = hovered ? 0.28f : 0.20f };
                border = accent with { W = hovered ? 0.66f : 0.48f };
            }
            else if (input)
            {
                fill = ThemeColors.Style(active ? ImGuiCol.FrameBgActive : ImGuiCol.FrameBg);
                border = EditorFieldFrame.NeutralFormBorder;
                if (hovered && !active)
                    fill = Vector4.Lerp(fill, accent, 0.10f) with { W = fill.W };
            }
            else
            {
                Vector4 baseFill = ThemeColors.ButtonDefault with { W = 0.44f };
                fill = hovered
                    ? Vector4.Lerp(baseFill, accent, 0.10f) with { W = 0.52f }
                    : baseFill;
                border = ThemeColors.Border with { W = hovered ? 0.46f : 0.32f };
            }

            if (!segment.Enabled)
            {
                fill.W *= 0.48f;
                border.W *= 0.50f;
            }
        }
        else if (!segment.Enabled)
        {
            fill = ThemeColors.ButtonDefault with { W = 0.18f };
            border = ThemeColors.Border with { W = 0.14f };
        }
        else if (style == EditorSegmentStyle.Action)
        {
            fill = ResolveActionFillColor(hovered, active, accent);
            border = accent with { W = hovered ? 0.68f : 0.46f };
        }
        else
        {
            fill = ResolveFillColor(selected, hovered, active, accent);
            border = ResolveBorderColor(selected, hovered, accent);
        }

        drawList.AddRectFilled(min, max, ImGui.GetColorU32(fill), rounding, roundingFlags);
        if (input)
            EditorFieldFrame.DrawInsetBorder(drawList, min, max, ImGui.GetColorU32(border), roundingFlags);
        else
            drawList.AddRect(min, max, ImGui.GetColorU32(border), rounding, roundingFlags, Scaled(1f));
    }

    private void DrawContent(ImDrawListPtr drawList, Vector2 min, Vector2 max, in EditorSegment segment, bool hovered)
    {
        string label = segment.Label ?? string.Empty;
        string? count = segment.Count;
        bool enabled = segment.Enabled;
        Vector4 accent = segment.Accent;
        bool highlighted = segment.Selected || style is EditorSegmentStyle.Action or EditorSegmentStyle.CompactAction or EditorSegmentStyle.Input;

        if (style == EditorSegmentStyle.Filter && !string.IsNullOrEmpty(count))
        {
            EditorBadgeRenderer.DrawPairContents(drawList,
                EditorBadge.Label(label), new EditorBadge(count, EditorBadgeStyle.Muted, Color: ThemeColors.TextDisabled), min, max);
            return;
        }

        if (segment.Icon is { } iconOnly && label.Length == 0 && string.IsNullOrEmpty(count))
        {
            float iconAlpha = hovered ? 1f : 0.88f;
            Vector4 enabledIconColor = accent;

            if (style == EditorSegmentStyle.Filter)
            {
                enabledIconColor = hovered ? ThemeColors.Text : ThemeColors.TextDisabled;
            }

            Vector4 iconColor = enabled
                ? enabledIconColor with { W = iconAlpha }
                : segment.DisabledIconColor ?? (ThemeColors.TextDisabled with { W = 0.42f });
            EditorIcon.DrawCentered(drawList, iconOnly, min, max, iconColor, 0.82f);
            return;
        }

        string countText = count ?? string.Empty;
        EditorIcon.Metrics iconMetrics = segment.Icon is { } value
            ? EditorIcon.Measure(value, 0.88f)
            : default;
        Vector2 countTextSize = countText.Length == 0 ? Vector2.Zero : ImGui.CalcTextSize(countText);
        float countWidth = countTextSize.X;
        float gap = Scaled(Compact ? 4f : ContentGap);
        bool gapAfterIcon = iconMetrics.Size.X > 0f && (label.Length > 0 || countWidth > 0f);
        bool gapBeforeCount = label.Length > 0 && countWidth > 0f;
        float fixedWidth = iconMetrics.Size.X + countWidth;
        if (gapAfterIcon)
        {
            fixedWidth += gap;
        }

        if (gapBeforeCount)
        {
            fixedWidth += gap;
        }

        float padding = Scaled(style switch
        {
            _ when Compact => 6f,
            EditorSegmentStyle.Filter => FilterPadding,
            _ => 8f,
        });
        float availableLabelWidth = MathF.Max(1f, max.X - min.X - fixedWidth - padding * 2f);
        string visibleLabel = EditorTextUtility.ClipTextToWidth(label, availableLabelWidth);
        Vector2 labelSize = ImGui.CalcTextSize(visibleLabel);
        float contentWidth = fixedWidth + labelSize.X;
        float contentX = min.X + MathF.Max(style == EditorSegmentStyle.Filter ? padding : Scaled(8f), ((max.X - min.X) - contentWidth) * 0.5f);
        Vector4 textColor = style switch
        {
            EditorSegmentStyle.Filter => ThemeColors.Text with { W = highlighted || hovered ? 0.98f : 0.90f },
            _ when enabled && !Compact => ThemeColors.Text,
            _ => ResolveTextColor(highlighted, enabled, hovered),
        };

        if (segment.Icon is { } segmentIcon)
        {
            Vector4 iconColor = ThemeColors.TextDisabled with { W = 0.42f };
            if (enabled)
            {
                iconColor = accent with { W = highlighted ? 1f : 0.82f };
            }

            EditorIcon.Draw(
                drawList,
                segmentIcon,
                iconMetrics,
                new Vector2(contentX, EditorLayout.CenterY(min.Y, max.Y - min.Y, iconMetrics.Size.Y)),
                iconColor);
            contentX += iconMetrics.Size.X + (gapAfterIcon ? gap : 0f);
        }

        drawList.AddText(
            new Vector2(contentX, EditorLayout.CenterY(min.Y, max.Y - min.Y, labelSize.Y)),
            ImGui.GetColorU32(textColor),
            visibleLabel);
        contentX += labelSize.X;

        if (countWidth <= 0f)
        {
            return;
        }

        if (gapBeforeCount)
        {
            contentX += gap;
        }
        Vector4 countColor = ThemeColors.TextDisabled with { W = 0.42f };
        if (enabled)
        {
            countColor = highlighted
                ? ThemeColors.Text with { W = 0.78f }
                : ThemeColors.TextDisabled with { W = 0.72f };
        }

        drawList.AddText(
            new Vector2(
                contentX,
                EditorLayout.CenterY(min.Y, max.Y - min.Y, countTextSize.Y)),
            ImGui.GetColorU32(countColor),
            countText);
    }

    private static void DrawSelectionIndicator(
        ImDrawListPtr drawList,
        Vector2 min,
        Vector2 max,
        Vector4 accent,
        bool enabled)
    {
        float width = MathF.Min(Scaled(46f), MathF.Max(1f, (max.X - min.X) - Scaled(28f)));
        float height = MathF.Max(Scaled(2f), 1f);
        float centerX = (min.X + max.X) * 0.5f;
        float y = max.Y - Scaled(6f);
        drawList.AddRectFilled(
            new Vector2(centerX - (width * 0.5f), y),
            new Vector2(centerX + (width * 0.5f), y + height),
            ImGui.GetColorU32(accent with { W = enabled ? 0.92f : 0.32f }),
            height * 0.5f);
    }

    private static ImDrawFlags ResolveRoundingFlags(int index, int count)
    {
        if (count <= 1)
        {
            return ImDrawFlags.RoundCornersAll;
        }

        return index switch
        {
            0                                => ImDrawFlags.RoundCornersLeft,
            var last when last == count - 1 => ImDrawFlags.RoundCornersRight,
            _                                => ImDrawFlags.RoundCornersNone,
        };
    }

    private Vector4 ResolveFillColor(bool selected, bool hovered, bool active, Vector4 accent)
    {
        bool emphasized = style == EditorSegmentStyle.Emphasized;

        if (selected)
        {
            float alpha = emphasized ? 0.44f : 0.26f;

            if (active)
            {
                alpha = emphasized ? 0.72f : 0.40f;
            }
            else if (hovered)
            {
                alpha = emphasized ? 0.62f : 0.35f;
            }

            return accent with { W = alpha };
        }

        if (emphasized && (hovered || active))
        {
            return ThemeColors.PrimaryButtonInteraction(accent, active);
        }

        float idleAlpha = emphasized ? 0.65f : 0.38f;
        return ThemeColors.ButtonDefault with { W = hovered ? 0.56f : idleAlpha };
    }

    private static Vector4 ResolveBorderColor(bool selected, bool hovered, Vector4 accent)
    {
        if (selected)
        {
            return accent with { W = hovered ? 0.70f : 0.54f };
        }

        return ThemeColors.Border with { W = hovered ? 0.42f : 0.26f };
    }

    private static Vector4 ResolveActionFillColor(bool hovered, bool active, Vector4 accent)
    {
        float alpha = 0.16f;

        if (active)
        {
            alpha = 0.34f;
        }
        else if (hovered)
        {
            alpha = 0.26f;
        }

        return Vector4.Lerp(ThemeColors.ButtonDefault, accent, alpha) with { W = 0.88f };
    }

    private static Vector4 ResolveTextColor(bool selected, bool enabled, bool hovered)
    {
        if (!enabled)
        {
            return ThemeColors.TextDisabled with { W = 0.48f };
        }

        if (selected)
        {
            return ThemeColors.Text with { W = 0.98f };
        }

        return hovered
            ? ThemeColors.Text with { W = 0.88f }
            : ThemeColors.TextDisabled with { W = 0.82f };
    }
}
