using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Intoner.Services.Configuration;
using System.Numerics;

namespace Intoner.Objects.UI.Components;

internal static class EditorAccentPicker
{
    private static readonly (string Value, Vector4 Color, string Tooltip)[] Swatches =
    [
        (string.Empty, default, "Default color"),
        Swatch(EditorColors.FolderAccent()),
        Swatch(ThemeColors.AccentBlue),
        Swatch(ThemeColors.AccentGreen),
        Swatch(ThemeColors.AccentYellow),
        Swatch(ThemeColors.AccentOrange),
        Swatch(ThemeColors.DimRed),
    ];

    private static (string, Vector4, string) Swatch(Vector4 color)
    {
        string value = RgbColor.FromNormalizedVector3(new(color.X, color.Y, color.Z)).ToString();
        return (value, color, $"Color {value}");
    }

    public static string? Draw(string label, string? currentColor, Vector4? defaultAccent = null)
    {
        EditorContextMenu.DrawSectionLabel(label);
        using var scope = ImRaii.PushId(label);
        float scale = ImGuiHelpers.GlobalScale;
        Vector2 size = new(18f * scale, 12f * scale);
        float spacing = 6f * scale;
        float width = Swatches.Length * (size.X + spacing) - spacing;
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + MathF.Max(0f, (ImGui.GetContentRegionAvail().X - width) * 0.5f));

        for (int index = 0; index < Swatches.Length; ++index)
        {
            if (index > 0)
                ImGui.SameLine(0f, spacing);

            using var swatch = ImRaii.PushId(index);
            var (value, color, tooltip) = Swatches[index];
            bool selected = string.Equals(currentColor, value, StringComparison.Ordinal);
            bool clicked = ImGui.InvisibleButton("##swatch", size);
            bool isDefault = index == 0;
            Vector4 accent = isDefault ? defaultAccent ?? ThemeColors.AccentPrimary : color;
            EditorColorSwatch.Draw(ImGui.GetWindowDrawList(), ImGui.GetItemRectMin(), ImGui.GetItemRectMax(),
                ThemeColors.WithAlpha(accent, 0.96f), isDefault, selected);

            if (ImGui.IsItemHovered())
                IntonerTooltip.DrawText(tooltip);

            if (!clicked)
                continue;
            if (!selected)
                return value;

            ImGui.CloseCurrentPopup();
            break;
        }

        return null;
    }
}
