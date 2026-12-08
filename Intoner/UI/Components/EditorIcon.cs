using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Intoner.UI.Components;

internal static class EditorIcon
{
    public static float ItemImageSize => 24f * ImGuiHelpers.GlobalScale;

    public static void DrawImage(ImDrawListPtr drawList, ImTextureID texture, Vector2 min, Vector2 max, float alpha = 1f)
    {
        if (!texture.IsNull)
        {
            drawList.AddImage(texture, min, max, Vector2.Zero, Vector2.One, ImGui.GetColorU32(new Vector4(1f, 1f, 1f, alpha)));
        }
    }

    public static void DrawInline(FontAwesomeIcon icon, Vector4 color)
    {
        using var font = ImRaii.PushFont(UiBuilder.IconFont);
        float inset = InlineLeftInset(icon);

        if (inset > 0f)
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + inset);

        ImGui.TextColored(color, icon.ToIconString());
    }

    public static Vector2 MeasureInline(FontAwesomeIcon icon)
    {
        using var font = ImRaii.PushFont(UiBuilder.IconFont);
        Vector2 size = ImGui.CalcTextSize(icon.ToIconString());
        return new Vector2(size.X + InlineLeftInset(icon), size.Y);
    }

    private static float InlineLeftInset(FontAwesomeIcon icon)
    {
        ImFontGlyphPtr glyph = FindGlyph(icon);
        return glyph.IsNull || glyph.X0 >= 0f ? 0f : MathF.Ceiling(-glyph.X0 * (ImGui.GetFontSize() / UiBuilder.IconFont.FontSize));
    }

    private static unsafe ImFontGlyphPtr FindGlyph(FontAwesomeIcon icon)
        => (ImFontGlyphPtr)UiBuilder.IconFont.FindGlyph(icon.ToIconChar());

    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Metrics(Vector2 BoundsMin, Vector2 Size, float Scale);

    public static Metrics Measure(FontAwesomeIcon icon, float scale = 1f)
    {
        ImFontGlyphPtr glyph = FindGlyph(icon);
        if (!glyph.IsNull)
        {
            return new Metrics(
                new Vector2(glyph.X0 * scale, glyph.Y0 * scale),
                new Vector2((glyph.X1 - glyph.X0) * scale, (glyph.Y1 - glyph.Y0) * scale),
                scale);
        }

        float fontSize = UiBuilder.IconFont.FontSize * scale;
        Vector2 fallbackSize = ImGui.CalcTextSizeA(
            UiBuilder.IconFont,
            fontSize,
            float.MaxValue,
            0f,
            icon.ToIconString(),
            out _);
        return new Metrics(Vector2.Zero, fallbackSize, scale);
    }

    public static void Draw(
        ImDrawListPtr drawList,
        FontAwesomeIcon icon,
        Metrics metrics,
        Vector2 visiblePosition,
        Vector4 color)
    {
        Vector2 position = visiblePosition - metrics.BoundsMin;
        drawList.AddText(
            UiBuilder.IconFont,
            UiBuilder.IconFont.FontSize * metrics.Scale,
            position,
            ImGui.GetColorU32(color),
            icon.ToIconString());
    }

    public static void DrawCentered(
        ImDrawListPtr drawList,
        FontAwesomeIcon icon,
        Vector2 min,
        Vector2 max,
        Vector4 color,
        float scale = 1f)
        => DrawCentered(drawList, icon, Measure(icon, scale), min, max, color);

    public static void DrawCentered(ImDrawListPtr drawList, FontAwesomeIcon icon, Metrics metrics, Vector2 min, Vector2 max, Vector4 color)
    {
        Vector2 size = max - min;
        Draw(
            drawList,
            icon,
            metrics,
            min + new Vector2(
                MathF.Max(0f, (size.X - metrics.Size.X) * 0.5f),
                MathF.Max(0f, (size.Y - metrics.Size.Y) * 0.5f)),
            color);
    }
}
