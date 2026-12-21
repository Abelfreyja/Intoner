using Dalamud.Bindings.ImGui;
using Intoner.UI.Performance;
using System.Globalization;
using System.Numerics;

namespace Intoner.Objects.UI.Components;

internal static class EditorTextUtility
{
    public readonly record struct ClippedText(string Text, bool IsClipped);

    public static string FormatCount(int count, string singular, string? plural = null)
    {
        if (count == 1)
            return $"1 {singular}";

        return plural is null
            ? string.Create(CultureInfo.InvariantCulture, $"{count} {singular}s")
            : string.Create(CultureInfo.InvariantCulture, $"{count} {plural}");
    }

    public static string ClipTextToWidth(string? text, float width)
        => UiText.ClipToWidth(text ?? string.Empty, width);

    public static ClippedText ClipTextToWidthResult(string? text, float width)
    {
        text ??= string.Empty;
        string visibleText = ClipTextToWidth(text, width);
        return new ClippedText(visibleText, !string.Equals(text, visibleText, StringComparison.Ordinal));
    }

    public static void DrawClippedText(string text)
    {
        ClippedText label = ClipTextToWidthResult(text, ImGui.GetContentRegionAvail().X);
        ImGui.TextUnformatted(label.Text);

        if (label.IsClipped)
            IntonerTooltip.Attach(text, hoverFlags: ImGuiHoveredFlags.None);
    }

    public static void AttachTooltipIfClipped(Vector2 min, Vector2 size, string text, bool clipped)
    {
        if (clipped && !string.IsNullOrWhiteSpace(text) && IntonerTooltip.IsAreaHovered(min, min + size))
        {
            IntonerTooltip.DrawText(text);
        }
    }
}

