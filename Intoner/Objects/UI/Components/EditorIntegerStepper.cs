using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Intoner.Services.Input;
using Intoner.UI;
using System.Globalization;
using System.Numerics;

namespace Intoner.Objects.UI.Components;

internal sealed class EditorIntegerStepper
{
    internal readonly record struct Change(int Value, bool Relative = false)
    {
        public int Apply(int current)
            => Relative ? (int)Math.Clamp((long)current + Value, int.MinValue, int.MaxValue) : Value;
    }

    private sealed class Input(uint id, int? initial)
    {
        public uint Id => id;
        public int? Initial => initial;
        public int Frame = ImGui.GetFrameCount();
        public string? Text;
    }

    private Input? _input;

    private const float ButtonWidth = 22f;
    private const float MinimumValueWidth = 30f;
    internal const KeyboardModifiers LargeStepModifier = KeyboardModifiers.Shift;
    private static readonly string DecreaseTooltip = $"Decrease by 1. Hold {KeyboardGestureFormatter.Format(LargeStepModifier)} to decrease by 10.";
    private static readonly string IncreaseTooltip = $"Increase by 1. Hold {KeyboardGestureFormatter.Format(LargeStepModifier)} to increase by 10.";

    public Change? Draw(string id, int? value, Vector2 size, Vector4 accent, bool enabled = true,
        EditorSegmentStyle style = EditorSegmentStyle.Compact, Action? drawValueTooltip = null)
    {
        using var pushId = ImRaii.PushId(id);
        float spacing = EditorSegmentedControl.Spacing;
        float contentWidth = MathF.Max(1f, size.X - (spacing * 2f));
        float buttonWidth = MathF.Min(
            EditorLayout.Scaled(ButtonWidth),
            MathF.Max(1f, (contentWidth - EditorLayout.Scaled(MinimumValueWidth)) * 0.5f));
        float valueWidth = MathF.Max(1f, contentWidth - (buttonWidth * 2f));
        Change? change = null;
        int step = UiKeyboard.AreModifiersDown(LargeStepModifier) ? 10 : 1;

        var segments = new EditorSegmentedControl(3, style);
        var buttonSize = new Vector2(buttonWidth, size.Y);

        if (segments.Draw(0, buttonSize, new("##decrement", accent)
            { Icon = FontAwesomeIcon.Minus, Enabled = enabled && value != int.MinValue, Tooltip = DecreaseTooltip }))
            change = new(-step, Relative: true);

        ImGui.SameLine(0f, spacing);
        var valueSize = new Vector2(valueWidth, size.Y);
        const string valueId = "##value";
        if (_input is { } previous && ImGui.GetFrameCount() > previous.Frame + 1)
            _input = null;

        if (_input is { } edit && edit.Id == ImGui.GetID(valueId) && enabled && edit.Initial == value)
        {
            change = DrawInput(edit, valueSize) ?? change;
        }
        else
        {
            string text = value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            string tooltip = enabled && drawValueTooltip is null ? "Click to enter a value." : string.Empty;
            segments.Draw(1, valueSize, new(valueId, accent, text) { Enabled = enabled, Tooltip = tooltip });
            if (enabled && ImGui.IsItemActivated())
                _input = new(ImGuiP.GetItemID(), value);
            if (!value.HasValue)
                EditorFieldFrame.DrawMixedInput();
            if (enabled && drawValueTooltip is not null)
                IntonerTooltip.Attach(drawValueTooltip);
        }

        ImGui.SameLine(0f, spacing);
        if (segments.Draw(2, buttonSize, new("##increment", accent)
            { Icon = FontAwesomeIcon.Plus, Enabled = enabled && value != int.MaxValue, Tooltip = IncreaseTooltip }))
            change = new(step, Relative: true);

        return change;
    }

    private Change? DrawInput(Input edit, Vector2 size)
    {
        edit.Frame = ImGui.GetFrameCount();
        if (edit.Text is null)
        {
            edit.Text = edit.Initial?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            ImGui.SetKeyboardFocusHere();
        }

        float padding = EditorLayout.CenterY(0f, size.Y, ImGui.GetTextLineHeight());
        using var width = ImRaii.ItemWidth(size.X);
        using var style = ImRaii.PushStyle(ImGuiStyleVar.FrameRounding, 0f)
            .Push(ImGuiStyleVar.FramePadding, new Vector2(ImGui.GetStyle().FramePadding.X, padding));
        const ImGuiInputTextFlags flags = ImGuiInputTextFlags.AutoSelectAll | ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.CharsDecimal;
        if (EditorFieldFrame.InputText("##number", ref edit.Text, 32, flags))
        {
            _input = null;
            if (int.TryParse(edit.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) && value != edit.Initial)
                return new(value);
        }
        else if (ImGui.IsItemDeactivated() || ImGui.IsKeyPressed(ImGuiKey.Escape))
            _input = null;

        return null;
    }
}
