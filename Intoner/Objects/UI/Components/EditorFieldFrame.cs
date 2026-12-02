using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using System.Numerics;

namespace Intoner.Objects.UI.Components;

internal static class EditorFieldFrame
{
    private static readonly Stack<(ImDrawListPtr DrawList, ImTextureID Pattern)> Inspectors = new();

    internal readonly ref struct InputBorders
    {
        private readonly ImRaii.StyleDisposable _style;

        public InputBorders(ImTextureID mixedPattern)
        {
            Inspectors.Push((ImGui.GetWindowDrawList(), mixedPattern));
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

    public static bool InputText(string id, ref string value, int maxLength, ImGuiInputTextFlags flags = ImGuiInputTextFlags.None, bool mixed = false)
    {
        bool changed = ImGui.InputText(id, ref value, maxLength, flags);

        if (mixed && value.Length == 0)
            DrawMixedInput();

        return FinishInput(changed);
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

    public static void DrawMixedInput()
    {
        if (!ImGui.IsItemActive() && ImGui.IsItemVisible())
            DrawMixedPattern(ImGui.GetWindowDrawList(), ImGui.GetItemRectMin(), ImGui.GetItemRectMax());
    }

    private static void DrawMixedPattern(ImDrawListPtr draw, Vector2 min, Vector2 max, ImDrawFlags corners = ImDrawFlags.None)
    {
        if (!Inspectors.TryPeek(out var inspector) || draw != inspector.DrawList || inspector.Pattern.IsNull || max.X <= min.X)
            return;

        Vector2 repeats = (max - min) / (new Vector2(4, 6) * EditorLayout.Scaled(1f));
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
        var combo = ImRaii.Combo(id, preview ?? string.Empty);
        if (visible)
        {
            float previewRight = max.X - (max.Y - min.Y);
            if (preview is null && !combo)
                DrawMixedPattern(draw, min, new(previewRight, max.Y), ImDrawFlags.RoundCornersLeft);

            DrawInsetBorder(draw, min, max, NeutralFormBorder);
        }

        return combo;
    }

    public static void DrawInsetBorder(Vector4 color)
        => DrawInsetBorder(ImGui.GetWindowDrawList(), ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), color);

    private static void DrawInsetBorder(ImDrawListPtr draw, Vector2 min, Vector2 max, Vector4 color)
    {
        float thickness = BorderThickness;
        float inset = thickness * 0.5f;
        draw.AddRect(
            min + new Vector2(inset),
            max - new Vector2(inset),
            ImGui.GetColorU32(color),
            MathF.Max(0f, InsetRounding - inset),
            ImDrawFlags.None,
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
