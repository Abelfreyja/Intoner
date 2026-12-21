using Dalamud.Bindings.ImGui;
using Intoner.Objects.UI.Components;
using System.Numerics;
using static Intoner.Objects.UI.Settings.Components.SettingsChrome;

namespace Intoner.Objects.UI.Settings.Components;

internal static class SegmentedChoiceRow
{
    private const float ButtonHeight = 34f;
    private const float ProminentButtonHeight = 38f;

    public static float ResolveHeight(bool prominentControl)
        => Scaled(prominentControl ? ProminentButtonHeight : ButtonHeight);

    public static bool Draw<TValue>(
        SettingDefinition definition,
        IReadOnlyList<ChoiceOption<TValue>> options,
        ref TValue value,
        Vector4 accent,
        bool enabled,
        float controlWidth,
        float controlHeight,
        Func<TValue, bool> isOptionEnabled)
    {
        bool changed = false;
        float spacing = EditorSegmentedControl.Spacing;
        var segments = new EditorSegmentedControl(options.Count);
        var size = new Vector2(segments.SegmentWidth(controlWidth), controlHeight);

        for (var index = 0; index < options.Count; ++index)
        {
            ChoiceOption<TValue> option = options[index];
            bool selected = EqualityComparer<TValue>.Default.Equals(value, option.Value);
            bool optionEnabled = enabled && isOptionEnabled(option.Value);

            if (index > 0)
            {
                ImGui.SameLine(0f, spacing);
            }

            if (segments.Draw(index, size, new($"##segmentedChoice_{definition.Id}_{index}", accent, option.Label)
                {
                    Selected = selected,
                    Enabled = optionEnabled,
                    Tooltip = ResolveTooltip(option, definition.Description),
                }))
            {
                value = option.Value;
                changed = true;
            }
        }

        return changed;
    }

    private static string ResolveTooltip<TValue>(ChoiceOption<TValue> option, string fallback)
        => string.IsNullOrWhiteSpace(option.Tooltip)
            ? fallback
            : option.Tooltip;
}

