using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using System.Numerics;
using static Intoner.Objects.UI.EditorLayout;

namespace Intoner.Objects.UI.Components;

internal readonly struct EditorButton(string id, FontAwesomeIcon icon, string label, Vector4 accent,
    EditorButton.Style style = EditorButton.Style.Standard)
{
    internal enum Style
    {
        Standard,
        Primary,
        FormAction,
        Subtle,
    }

    private const float ButtonHeight = 30f;
    private const float PrimaryButtonHeight = 32f;

    public static float Height => Scaled(ButtonHeight);
    public static float PrimaryHeight => Scaled(PrimaryButtonHeight);

    public static bool DrawTransparent(string id, Vector2 size)
    {
        using var button = ImRaii.PushColor(ImGuiCol.Button, Vector4.Zero)
            .Push(ImGuiCol.ButtonHovered, Vector4.Zero)
            .Push(ImGuiCol.ButtonActive, Vector4.Zero);
        using var border = ImRaii.PushStyle(ImGuiStyleVar.FrameBorderSize, 0f);
        return ImGui.Button(id, size);
    }

    public float MeasureWidth(float minimumWidth = 0f)
        => MeasureWidth(icon, label, minimumWidth);

    public static float MeasureWidth(FontAwesomeIcon icon, string label, float minimumWidth = 0f)
    {
        float contentWidth = EditorIcon.Measure(icon).Size.X
                           + Scaled(6f)
                           + ImGui.CalcTextSize(label ?? string.Empty).X
                           + Scaled(24f);
        return MathF.Max(Scaled(minimumWidth), contentWidth);
    }

    public bool Draw(Vector2 size, bool enabled = true, string? tooltip = null)
    {
        Vector4 fill = ThemeColors.ButtonDefault with { W = 0.88f };
        Vector4 hoverFill = accent with { W = 0.22f };
        Vector4 activeFill = accent with { W = 0.32f };
        Vector4 borderColor = accent with { W = 0.52f };
        if (!enabled)
        {
            fill = ThemeColors.ButtonDefault with { W = style == Style.Standard ? 0.68f : 0.48f };
            hoverFill = fill;
            activeFill = fill;
            borderColor = ThemeColors.Border with { W = 0.26f };
        }
        else if (style == Style.Primary)
        {
            fill = Vector4.Lerp(ThemeColors.ButtonDefault, accent, 0.14f) with { W = 0.86f };
            hoverFill = ThemeColors.PrimaryButtonInteraction(accent, active: false);
            activeFill = ThemeColors.PrimaryButtonInteraction(accent, active: true);
            borderColor = accent with { W = 0.42f };
        }
        else if (style == Style.FormAction)
        {
            fill = Vector4.Lerp(ThemeColors.ButtonDefault, accent, 0.07f) with { W = 0.72f };
            hoverFill = Vector4.Lerp(ThemeColors.ButtonDefault, accent, 0.16f) with { W = 0.82f };
            activeFill = Vector4.Lerp(ThemeColors.ButtonDefault, accent, 0.23f) with { W = 0.88f };
            borderColor = EditorFieldFrame.FormBorderColor(accent);
        }
        else if (style == Style.Subtle)
        {
            fill = ThemeColors.WithAlpha(ThemeColors.ButtonDefault, 0.38f);
            hoverFill = ThemeColors.WithAlpha(accent, 0.10f);
            activeFill = ThemeColors.WithAlpha(accent, 0.16f);
            borderColor = ThemeColors.WithAlpha(ThemeColors.Border, 0.34f);
        }

        float rounding = style == Style.Standard ? Scaled(5f) : EditorFieldFrame.InsetRounding;
        bool customBorder = style != Style.Standard;
        float borderSize = customBorder ? 0f : MathF.Max(1f, Scaled(1f));

        bool clicked;
        using (ImRaii.Disabled(!enabled))
        using (ImRaii.PushColor(ImGuiCol.Button, fill))
        using (ImRaii.PushColor(ImGuiCol.ButtonHovered, hoverFill))
        using (ImRaii.PushColor(ImGuiCol.ButtonActive, activeFill))
        using (ImRaii.PushColor(ImGuiCol.Border, borderColor))
        using (ImRaii.PushStyle(ImGuiStyleVar.FrameBorderSize, borderSize))
        using (ImRaii.PushStyle(ImGuiStyleVar.FrameRounding, rounding))
        {
            clicked = ImGui.Button($"##editorButton:{id}", size);
        }

        Vector2 min = ImGui.GetItemRectMin();
        Vector2 max = ImGui.GetItemRectMax();
        bool hovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
        bool active = ImGui.IsItemActive();
        if (style == Style.Subtle)
        {
            if (hovered || active)
            {
                borderColor = ThemeColors.WithAlpha(accent, active ? 0.46f : 0.34f);
            }

            ImGui.GetWindowDrawList().AddRect(min, max, ImGui.GetColorU32(borderColor), rounding);
        }
        else if (customBorder)
        {
            EditorFieldFrame.DrawInsetBorder(borderColor);
        }

        bool labelClipped = DrawContent(min, max, enabled, hovered || active);

        if (hovered && style == Style.Subtle && (labelClipped || !string.IsNullOrWhiteSpace(tooltip)))
        {
            string detail = string.Equals(label, tooltip, StringComparison.Ordinal) ? string.Empty : tooltip ?? string.Empty;
            IntonerTooltip.DrawDescription(icon, label ?? string.Empty, detail, new IntonerTooltipOptions { Accent = accent });
        }
        else if (hovered && !string.IsNullOrWhiteSpace(tooltip))
        {
            IntonerTooltip.DrawDescription(
                icon,
                tooltip,
                options: new IntonerTooltipOptions { Accent = accent });
        }

        return enabled && clicked;
    }

    private bool DrawContent(Vector2 min, Vector2 max, bool enabled, bool emphasized)
    {
        EditorIcon.Metrics iconMetrics = EditorIcon.Measure(icon);
        float spacing = Scaled(6f);
        bool subtle = style == Style.Subtle;
        float paddingX = Scaled(subtle ? 8f : 12f);
        float availableLabelWidth = MathF.Max(
            subtle ? 1f : Scaled(12f),
            max.X - min.X - (paddingX * 2f) - iconMetrics.Size.X - spacing);
        EditorTextUtility.ClippedText clippedLabel = EditorTextUtility.ClipTextToWidthResult(label ?? string.Empty, availableLabelWidth);
        string renderedLabel = clippedLabel.Text;
        Vector2 labelSize = ImGui.CalcTextSize(renderedLabel);
        float contentWidth = iconMetrics.Size.X + spacing + labelSize.X;
        float startX = min.X + MathF.Max(subtle ? paddingX : 0f, ((max.X - min.X) - contentWidth) * 0.5f);
        Vector4 textColor = subtle && !emphasized ? ThemeColors.WithAlpha(ThemeColors.TextDisabled, 0.88f) : ThemeColors.Text;
        Vector4 iconColor = style is Style.Primary or Style.FormAction ? accent : textColor;

        if (!enabled)
        {
            textColor = style != Style.Standard ? ThemeColors.WithAlpha(ThemeColors.TextDisabled, 0.90f) : ThemeColors.TextDisabled;
            iconColor = style != Style.Standard ? ThemeColors.TextDisabled with { W = 0.72f } : ThemeColors.TextDisabled;
        }

        ImDrawListPtr drawList = ImGui.GetWindowDrawList();

        EditorIcon.Draw(drawList, icon, iconMetrics, new(startX, CenterY(min.Y, max.Y - min.Y, iconMetrics.Size.Y)), iconColor);
        drawList.AddText(new Vector2(startX + iconMetrics.Size.X + spacing, CenterY(min.Y, max.Y - min.Y, labelSize.Y)),
            ImGui.GetColorU32(textColor), renderedLabel);
        return clippedLabel.IsClipped;
    }
}
