using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Intoner.Objects.UI.Components;
using Intoner.Services.Input;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Intoner.UI.Tooltips;

[StructLayout(LayoutKind.Auto)]
internal readonly record struct IntonerTooltipKeyHint(string Prefix, string Keys, string Description)
{
    public IntonerTooltipKeyHint(KeyboardModifiers modifiers, string description)
        : this("Hold", KeyboardGestureFormatter.Format(modifiers), description)
    { }

    public IntonerTooltipKeyHint(KeyboardGesture gesture, string description)
        : this("Press", KeyboardGestureFormatter.Format(gesture), description)
    { }

    public static IntonerTooltipKeyHint? HoldOverride(
        KeyboardGesture? gesture, bool enabled, string enabledDescription, string disabledDescription)
    {
        if (gesture is not { } binding)
        {
            return null;
        }

        return new("Hold", KeyboardGestureFormatter.Format(binding), enabled ? enabledDescription : disabledDescription);
    }
}

internal static class IntonerTooltipContent
{
    private const float TextBlockIconSpacing = 6f;
    private const float TextBlockLineSpacing = 2f;
    private const float HeaderVerticalPadding = 6f;
    private const float SectionSpacing = 8f;
    private const float NoticeRailWidth = 2f;
    private const float NoticeContentInset = 9f;
    private const float NoticeVerticalPadding = 4f;
    private const float NoticeIconSpacing = 7f;
    private const float PropertyCellPaddingX = 4f;
    private const float PropertyCellPaddingY = 2f;
    private const float PropertyLabelMinWidth = 62f;
    private const float KeyHintHorizontalPadding = 5f;
    private const float KeyHintSegmentSpacing = 5f;

    internal const ImGuiTableFlags TableFlags = ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.NoPadOuterX;

    internal static Vector2 TableCellPadding
    {
        get
        {
            float scale = ImGuiHelpers.GlobalScale;
            return new Vector2(MathF.Round(8f * scale), MathF.Round(2f * scale));
        }
    }

    public static float MeasureHeaderWidth(FontAwesomeIcon? icon, string title, string subtitle = "")
        => MathF.Max(
            MeasureItemWidth(icon, title),
            ImGui.CalcTextSize(subtitle).X);

    public static float MeasureItemWidth(FontAwesomeIcon? icon, string title, string subtitle = "")
        => EditorIconText.MeasureWidth(icon, title, subtitle, TextBlockIconSpacing);

    public static float MeasureNoticeWidth(FontAwesomeIcon icon, string text)
        => (NoticeContentInset * ImGuiHelpers.GlobalScale)
         + EditorIconText.MeasureWidth(icon, text, string.Empty, NoticeIconSpacing);

    public static float MeasureKeyHintWidth(IntonerTooltipKeyHint hint)
        => MeasureKeyHintWidth(hint.Prefix, hint.Keys, hint.Description);

    public static float MeasureKeyHintWidth(string prefix, string key, string suffix)
    {
        if (string.IsNullOrWhiteSpace(prefix)
         || string.IsNullOrWhiteSpace(key)
         || string.IsNullOrWhiteSpace(suffix))
        {
            return 0f;
        }

        return ImGui.CalcTextSize(prefix).X
             + ImGui.CalcTextSize(key).X
             + ImGui.CalcTextSize(suffix).X
             + ((KeyHintHorizontalPadding * 2f) + (KeyHintSegmentSpacing * 2f)) * ImGuiHelpers.GlobalScale;
    }

    public static float MeasurePropertyWidth(string label, string value)
        => MeasurePropertiesWidth([(label, value)]);

    public static float MeasurePropertiesWidth(ReadOnlySpan<(string Label, string Value)> rows)
    {
        float valueWidth = 0f;
        foreach (var row in rows)
            valueWidth = MathF.Max(valueWidth, ImGui.CalcTextSize(row.Value).X);

        return MeasureLabelColumn(rows) + valueWidth + (PropertyCellPaddingX * 2f * ImGuiHelpers.GlobalScale);
    }

    public static void Label(
        FontAwesomeIcon? icon,
        string title,
        Vector4? accentOverride = null,
        Vector4? titleColorOverride = null)
    {
        DrawHeaderFrame();
        EditorIconText.Draw(icon, title, string.Empty, accentOverride ?? ThemeColors.AccentPrimary, CreateTextBlockOptions(titleColorOverride));
    }

    public static bool Header(
        FontAwesomeIcon icon,
        string title,
        string subtitle = "",
        Vector4? accentOverride = null,
        Vector4? titleColorOverride = null,
        (EditorBadge Badge, EditorBadgeRenderer.InlineAction Action)? trailing = null)
    {
        float scale = ImGuiHelpers.GlobalScale;
        ImGuiStylePtr style = ImGui.GetStyle();
        Vector2 contentStart = ImGui.GetCursorScreenPos();
        float padding = HeaderVerticalPadding * scale;
        float titleY = ImGui.GetWindowPos().Y + style.WindowBorderSize + padding;
        float contentWidth = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
        EditorIconTextOptions textOptions = CreateTextBlockOptions(titleColorOverride);
        float titleHeight = EditorIconText.MeasureHeight(icon, title, string.Empty, contentWidth, textOptions);
        float headerBottom = titleY + titleHeight + padding;
        Vector2 badgePosition = default;

        if (trailing is { } group)
        {
            float badgeWidth = EditorBadgeRenderer.MeasureWidth(group.Badge) + EditorBadgeRenderer.MeasureWidth(group.Action.Badge);
            float badgeHeight = EditorBadgeRenderer.Height;

            if (MeasureItemWidth(icon, title) + TextBlockIconSpacing * scale + badgeWidth <= contentWidth)
            {
                float height = MathF.Max(titleHeight, badgeHeight);
                badgePosition = new(contentStart.X + contentWidth - badgeWidth, titleY + (height - badgeHeight) * 0.5f);
                headerBottom += height - titleHeight;
                titleY += (height - titleHeight) * 0.5f;
            }
            else
            {
                badgePosition = new(contentStart.X, titleY + titleHeight + style.ItemSpacing.Y);
                headerBottom += style.ItemSpacing.Y + badgeHeight;
            }
        }

        DrawHeaderFrame(headerBottom);
        ImGui.SetCursorScreenPos(new Vector2(contentStart.X, titleY));
        EditorIconText.Draw(icon, title, string.Empty, accentOverride ?? ThemeColors.AccentPrimary, textOptions);

        bool clicked = false;
        if (trailing is { } controls)
        {
            ImGui.SetCursorScreenPos(badgePosition);
            clicked = EditorBadgeRenderer.DrawInline([controls.Badge], action: controls.Action);
        }

        ImGui.SetCursorScreenPos(new Vector2(contentStart.X, headerBottom));
        ImGui.Dummy(new Vector2(0f, MathF.Max(0f, SectionSpacing * scale - style.ItemSpacing.Y)));

        if (!string.IsNullOrWhiteSpace(subtitle))
            Description(subtitle);

        return clicked;
    }

    public static void Description(string text)
    {
        using var color = ImRaii.PushColor(ImGuiCol.Text, ThemeColors.TextDisabled);
        using var wrap = ImRaii.TextWrapPos(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X);
        ImGui.TextUnformatted(text);
    }

    private static void DrawHeaderFrame(float? separatorY = null)
    {
        ImGuiStylePtr style = ImGui.GetStyle();
        Vector2 windowMin = ImGui.GetWindowPos();
        Vector2 windowMax = windowMin + ImGui.GetWindowSize();
        Vector2 headerMin = windowMin + new Vector2(style.WindowBorderSize);
        Vector2 headerMax = new(windowMax.X - style.WindowBorderSize, separatorY ?? windowMax.Y - style.WindowBorderSize);
        Vector4 background = IntonerTooltip.ResolveHeaderBackground(ThemeColors.Style(ImGuiCol.PopupBg));
        ImDrawListPtr drawList = ImGui.GetWindowDrawList();

        drawList.PushClipRect(windowMin, windowMax, false);
        try
        {
            drawList.AddRectFilled(
                headerMin,
                headerMax,
                ImGui.GetColorU32(background),
                MathF.Max(0f, style.WindowRounding - style.WindowBorderSize),
                separatorY.HasValue ? ImDrawFlags.RoundCornersTop : ImDrawFlags.RoundCornersAll);

            if (separatorY.HasValue)
            {
                drawList.AddLine(
                    new Vector2(headerMin.X, headerMax.Y),
                    headerMax,
                    ImGui.GetColorU32(ThemeColors.Border with { W = 0.58f }),
                    ImGuiHelpers.GlobalScale);
            }
        }
        finally
        {
            drawList.PopClipRect();
        }
    }

    public static void Item(
        FontAwesomeIcon icon,
        string title,
        string detail,
        Vector4? accentOverride = null,
        Vector4? titleColorOverride = null)
        => EditorIconText.Draw(icon, title, detail, accentOverride ?? ThemeColors.AccentPrimary, CreateTextBlockOptions(titleColorOverride));

    public static void Property(string label, string value)
        => Properties([(label, value)]);

    public static void Properties(ReadOnlySpan<(string Label, string Value)> rows)
    {
        if (rows.IsEmpty)
            return;

        using var cellPadding = ImRaii.PushStyle(
            ImGuiStyleVar.CellPadding,
            new Vector2(PropertyCellPaddingX, PropertyCellPaddingY) * ImGuiHelpers.GlobalScale);
        using var table = ImRaii.Table($"##tooltipProperty:{rows[0].Label}", 2, TableFlags);
        if (!table)
            return;

        ImGui.TableSetupColumn("Label", ImGuiTableColumnFlags.WidthFixed, MeasureLabelColumn(rows));
        ImGui.TableSetupColumn("Value", ImGuiTableColumnFlags.WidthStretch);
        foreach (var (label, value) in rows)
        {
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.TextDisabled(label);
            ImGui.TableNextColumn();
            using var wrap = ImRaii.TextWrapPos(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X);
            ImGui.TextUnformatted(value);
        }
    }

    public static void Notice(
        FontAwesomeIcon icon,
        string text,
        Vector4? accentOverride = null)
    {
        Vector4 accent = accentOverride ?? ThemeColors.AccentPrimary;
        float scale = ImGuiHelpers.GlobalScale;
        float width = MathF.Max(1f, ImGui.GetContentRegionAvail().X);
        Vector2 cursor = ImGui.GetCursorPos();
        Vector2 start = ImGui.GetCursorScreenPos();
        Vector2 contentStart = start + new Vector2(NoticeContentInset * scale, NoticeVerticalPadding * scale);
        ImGui.SetCursorScreenPos(contentStart);
        using (ImRaii.Group())
        {
            EditorIconText.Draw(
                icon,
                text,
                string.Empty,
                accent,
                new EditorIconTextOptions
                {
                    WrapTitle = true,
                    IconSpacing = NoticeIconSpacing,
                    TitleColor = ThemeColors.Text,
                });
        }

        float contentHeight = MathF.Max(ImGui.GetTextLineHeight(), ImGui.GetItemRectMax().Y - contentStart.Y);
        float height = contentHeight + (NoticeVerticalPadding * 2f * scale);
        ImDrawListPtr drawList = ImGui.GetWindowDrawList();
        drawList.AddRectFilled(
            start,
            start + new Vector2(NoticeRailWidth * scale, height),
            ImGui.GetColorU32(accent with { W = 0.78f }),
            scale);

        ImGui.SetCursorPos(cursor);
        ImGui.Dummy(new Vector2(width, height));
    }

    public static void Separator(float topSpacing = 0f)
    {
        float scale = ImGuiHelpers.GlobalScale;
        float inset = MathF.Max(0f, SectionSpacing * scale - ImGui.GetStyle().ItemSpacing.Y);
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + inset + topSpacing * scale);
        using var color = ImRaii.PushColor(ImGuiCol.Separator, ThemeColors.Separator with { W = 0.44f });
        ImGui.Separator();
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + inset);
    }

    public static void SectionLabel(string label, Vector4? accentOverride = null)
    {
        Vector4 accent = accentOverride ?? ThemeColors.AccentPrimary;
        using var color = ImRaii.PushColor(ImGuiCol.Text, accent with { W = 0.86f });
        ImGui.TextUnformatted(label);
    }

    public static void KeyHint(IntonerTooltipKeyHint? hint, Vector4? accentOverride = null, float topSpacing = 0f)
    {
        if (hint is { } value)
            KeyHint(value.Prefix, value.Keys, value.Description, accentOverride, topSpacing);
    }

    public static void KeyHint(
        string prefix,
        KeyboardGesture gesture,
        string suffix,
        Vector4? accentOverride = null,
        float topSpacing = 0f)
        => KeyHint(prefix, KeyboardGestureFormatter.Format(gesture), suffix, accentOverride, topSpacing);

    public static void KeyHint(
        string prefix,
        KeyboardModifiers modifiers,
        string suffix,
        Vector4? accentOverride = null,
        float topSpacing = 0f)
        => KeyHint(prefix, KeyboardGestureFormatter.Format(modifiers), suffix, accentOverride, topSpacing);

    public static void KeyHint(
        string prefix,
        ImGuiKey key,
        string suffix,
        Vector4? accentOverride = null,
        float topSpacing = 0f)
        => KeyHint(prefix, UiKeyboard.GetKeyLabel(key), suffix, accentOverride, topSpacing);

    public static void KeyHint(
        string prefix,
        string key,
        string suffix,
        Vector4? accentOverride = null,
        float topSpacing = 0f)
    {
        if (string.IsNullOrWhiteSpace(prefix)
         || string.IsNullOrWhiteSpace(key)
         || string.IsNullOrWhiteSpace(suffix))
        {
            return;
        }

        Vector4 accent = accentOverride ?? ThemeColors.AccentPrimary;
        float scale = ImGuiHelpers.GlobalScale;
        Vector2 keyPadding = new(KeyHintHorizontalPadding * scale, 1f * scale);
        Vector2 keyTextSize = ImGui.CalcTextSize(key);
        Vector2 keySize = keyTextSize + (keyPadding * 2f);
        ImDrawListPtr drawList = ImGui.GetWindowDrawList();
        Vector4 textColor = ThemeColors.TextDisabled with { W = 0.88f };

        if (topSpacing > 0f)
        {
            ImGuiHelpers.ScaledDummy(topSpacing);
        }

        using var group = ImRaii.Group();
        using (ImRaii.PushColor(ImGuiCol.Text, textColor))
        {
            ImGui.TextUnformatted(prefix);
        }

        ImGui.SameLine(0f, KeyHintSegmentSpacing * scale);
        Vector2 keyMin = ImGui.GetCursorScreenPos();
        Vector2 keyMax = keyMin + keySize;
        ImGui.Dummy(keySize);
        drawList.AddRectFilled(keyMin, keyMax, ImGui.GetColorU32(accent with { W = 0.10f }), 3f * scale);
        drawList.AddRect(
            keyMin,
            keyMax,
            ImGui.GetColorU32(accent with { W = 0.32f }),
            3f * scale,
            ImDrawFlags.None,
            MathF.Max(scale, 1f));
        drawList.AddText(keyMin + keyPadding, ImGui.GetColorU32(ThemeColors.Text with { W = 0.94f }), key);

        ImGui.SameLine(0f, KeyHintSegmentSpacing * scale);
        using var text = ImRaii.PushColor(ImGuiCol.Text, textColor);
        using var wrap = ImRaii.TextWrapPos(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X);
        ImGui.TextUnformatted(suffix);
    }

    private static EditorIconTextOptions CreateTextBlockOptions(Vector4? titleColorOverride)
        => new()
        {
            WrapTitle = true,
            WrapSubtitle = true,
            IconSpacing = TextBlockIconSpacing,
            LineSpacing = TextBlockLineSpacing,
            TitleColor = titleColorOverride ?? ThemeColors.Text,
            SubtitleColor = ThemeColors.TextDisabled,
        };

    private static float MeasureLabelColumn(ReadOnlySpan<(string Label, string Value)> rows)
    {
        float width = 0f;
        foreach (var row in rows)
            width = MathF.Max(width, ImGui.CalcTextSize(row.Label).X);

        return MathF.Max(PropertyLabelMinWidth * ImGuiHelpers.GlobalScale, width + PropertyCellPaddingX * 2f * ImGuiHelpers.GlobalScale);
    }
}
