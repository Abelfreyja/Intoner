using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Intoner.Objects.Models;
using Intoner.Scene;
using Intoner.UI;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Intoner.Objects.UI.Components;

internal sealed record FloatDragFormat(string Input, string Value, string Delta)
{
    public static readonly FloatDragFormat Default = new("%.3f", "0.###", "+0.###;-0.###;0");

    public string FormatValue(float? value)
        => value?.ToString(Value, CultureInfo.InvariantCulture) ?? string.Empty;

    public string FormatDelta(float delta)
        => delta.ToString(Delta, CultureInfo.InvariantCulture);

    public static FloatDragFormat Fixed(int decimals)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(decimals);
        string value = decimals == 0 ? "0" : "0." + new string('0', decimals);
        return new($"%.{decimals}f", value, $"+{value};-{value};{value}");
    }
}

[StructLayout(LayoutKind.Auto)]
internal readonly record struct FloatDragSettings(float Min, float Max, float Speed)
{
    public FloatDragFormat Format { get; init; } = FloatDragFormat.Default;

    public float Clamp(float value) => Math.Clamp(value, Min, Max);
    public Vector3 Clamp(Vector3 value) => Vector3.Clamp(value, new Vector3(Min), new Vector3(Max));
}

internal sealed class EditorPropertyHint(FontAwesomeIcon icon, Vector4 color, string title, string detail,
    Func<string, (string Label, string Value)[]>? properties = null)
{
    public FontAwesomeIcon Icon => icon;
    public Vector4 Color => color;
    private (string Label, string Value)[]? _rows;

    public void DrawTooltip(string label)
    {
        _rows ??= properties?.Invoke(label) ?? [];
        float width = MathF.Max(IntonerTooltipContent.MeasureHeaderWidth(icon, title), IntonerTooltipContent.MeasurePropertiesWidth(_rows));
        IntonerTooltip.DrawContentSized(DrawContent, MathF.Max(width, EditorLayout.Scaled(192f)), IntonerTooltipOptions.Compact);
    }

    private void DrawContent()
    {
        IntonerTooltipContent.Header(icon, title, accentOverride: color);
        IntonerTooltipContent.Properties(_rows);
        IntonerTooltipContent.Description(detail);
    }
}

internal readonly record struct EditorPropertyLabel(string Text, IReadOnlyList<SceneItemSnapshot>? AppliesTo = null,
    int SelectedCount = 0, ObjectKind? Kind = null, string? Tooltip = null)
{
    public EditorPropertyHint? Hint { get; init; }
    public Action? DrawTooltip { get; init; }

    public static implicit operator EditorPropertyLabel(string text) => new(text);

    public void AttachTooltip()
    {
        if (DrawTooltip is not null)
            IntonerTooltip.Attach(DrawTooltip);
        else if (Tooltip is not null)
            IntonerTooltip.Attach(Tooltip);
    }

    public void DrawScopeTooltip()
    {
        if (AppliesTo is not { } items)
            return;

        const int maxNames = 5;
        string names = string.Join("\n", items.Take(maxNames).Select(static item => item.Name));
        if (items.Count > maxNames)
            names += $"\n+{items.Count - maxNames} more";

        string selected = Kind is { } type ? $"{type.GetDisplayName()} objects" : "items";
        IntonerTooltip.DrawDescription(FontAwesomeIcon.InfoCircle, $"Applies to {items.Count} of {SelectedCount} selected {selected}", names);
    }
}

internal static class EditorPropertyTable
{
    public const string MixedValue = "-";
    internal static readonly IReadOnlyList<string> AxisLabels = ["X", "Y", "Z"];
    internal static readonly IReadOnlyList<string> ColorLabels = ["R", "G", "B"];
    private static readonly Vector4 AxisXColor = new(0.95f, 0.42f, 0.42f, 0.95f);
    private static readonly Vector4 AxisYColor = new(0.46f, 0.84f, 0.52f, 0.95f);
    private static readonly Vector4 AxisZColor = new(0.46f, 0.66f, 1.00f, 0.95f);

    private static Vector2 CellPadding => new Vector2(8f, 3f) * ImGuiHelpers.GlobalScale;
    public static float FramedRowHeight => MathF.Truncate(ImGui.GetFrameHeight() + 2f * CellPadding.Y);

    internal static Vector4 AxisColor(int axis) => axis switch { 0 => AxisXColor, 1 => AxisYColor, _ => AxisZColor };

    public static ImRaiiScope.TableScope Begin(string id, bool withOverrides = false)
    {
        const ImGuiTableFlags flags =
            ImGuiTableFlags.SizingStretchProp
          | ImGuiTableFlags.RowBg
          | ImGuiTableFlags.BordersInnerV
          | ImGuiTableFlags.BordersInnerH
          | ImGuiTableFlags.NoPadOuterX
          | ImGuiTableFlags.NoSavedSettings;

        ImRaiiScope.TableScope table = ImRaiiScope.Table($"##{id}", 2, flags, CellPadding);
        if (!table)
        {
            return table;
        }

        float labelWidth = 156f * ImGuiHelpers.GlobalScale;
        if (withOverrides)
            labelWidth += ToggleWidth;
        ImGui.TableSetupColumn("Setting", ImGuiTableColumnFlags.WidthFixed, labelWidth);
        ImGui.TableSetupColumn("Value", ImGuiTableColumnFlags.WidthStretch);
        return table;
    }

    private static float ToggleWidth => ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X;

    public static void NextRow(EditorPropertyLabel title, float actionWidth = 0f, Action? drawActions = null, string? originalValue = null)
    {
        BeginLabelColumn();
        DrawLabel(title, actionWidth, drawActions, originalValue);
        BeginValueColumn();
    }

    public static void NextChildRow(EditorPropertyLabel title)
    {
        BeginLabelColumn();
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ToggleWidth);
        ImGui.TextUnformatted(title.Text);
        title.AttachTooltip();
        BeginValueColumn();
    }

    public static bool ToggleRow(EditorPropertyLabel title, ref bool enabled, EditorBadgeRenderer.InlineAction? action, bool? canEnable, bool mixed)
    {
        bool available = enabled || canEnable is true || mixed && canEnable is false;
        BeginLabelColumn();
        float availableWidth = ImGui.GetContentRegionAvail().X;
        float hintX = ImGui.GetCursorPosX() + availableWidth - ImGui.GetTextLineHeight();
        using (ImRaii.Disabled(!available))
        {
            string label = title.Text;
            if (title.Hint is not null)
            {
                float width = availableWidth - ToggleWidth - ImGui.GetTextLineHeight() - EditorLayout.Scaled(4f);
                string clipped = EditorTextUtility.ClipTextToWidth(label, MathF.Max(0f, width));
                if (!string.Equals(clipped, label, StringComparison.Ordinal))
                    label = $"{clipped}###{label}";
            }

            DrawCheckbox(label, ref enabled, mixed);
            if (ImGui.IsItemVisible())
            {
                Vector2 min = ImGui.GetItemRectMin();
                EditorFieldFrame.DrawInsetBorder(ImGui.GetWindowDrawList(), min, min + new Vector2(ImGui.GetFrameHeight()), EditorFieldFrame.NeutralFormBorder);
            }

            if (mixed && available && ImGui.IsItemHovered())
            {
                string actionText = canEnable is true ? "Click to enable the rest." : "Click to turn off the active overrides.";
                IntonerTooltip.DrawDescription(FontAwesomeIcon.Check, title.Text, $"{title.Tooltip}\n{actionText}");
            }
            else
                title.AttachTooltip();
        }

        if (title.Hint is { } hint && DrawHintIcon(hintX, hint.Color, hint.Icon))
            hint.DrawTooltip(title.Text);

        return BeginValueColumn(action);
    }

    private static void BeginLabelColumn()
    {
        ImGui.TableNextRow(ImGuiTableRowFlags.None, ImGui.GetFrameHeight() + (2f * ImGuiHelpers.GlobalScale));
        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
    }

    private static bool BeginValueColumn(EditorBadgeRenderer.InlineAction? leading = null)
    {
        ImGui.TableNextColumn();
        bool clicked = false;
        if (leading is { } action)
        {
            clicked = EditorBadgeRenderer.DrawLeadingButton(action);
            ImGui.SameLine(0f, 0f);
        }

        ImGui.SetNextItemWidth(-1f);
        return clicked;
    }

    private static void DrawLabel(EditorPropertyLabel title, float actionWidth, Action? drawActions, string? originalValue)
    {
        float startX = ImGui.GetCursorPosX();
        float actionX = startX + MathF.Max(0f, ImGui.GetContentRegionAvail().X - actionWidth);
        float hintWidth = ImGui.GetTextLineHeight();
        float gap = EditorLayout.Scaled(4f);
        float hintX = MathF.Max(startX, actionX - hintWidth - (actionWidth > 0f ? gap : 0f));
        string text = originalValue is null ? title.Text : $"{title.Text} *";
        if (title.AppliesTo is not null)
            text = EditorTextUtility.ClipTextToWidth(text, MathF.Max(0f, hintX - startX - gap));

        if (originalValue is null)
        {
            ImGui.TextUnformatted(text);
        }
        else
        {
            ImGui.TextColored(ThemeColors.AccentPrimary, text);

            if (ImGui.IsItemHovered())
            {
                IntonerTooltip.DrawText($"Original: {originalValue}");
            }
        }

        title.AttachTooltip();

        if (title.AppliesTo is not null)
        {
            bool hovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
            bool hintHovered = DrawHintIcon(hintX, ThemeColors.TextDisabled);
            if (hovered || hintHovered)
                title.DrawScopeTooltip();
        }

        if (drawActions is null || actionWidth <= 0f)
        {
            return;
        }

        ImGui.SameLine();
        ImGui.SetCursorPosX(actionX);
        drawActions();
    }

    private static bool DrawHintIcon(float x, Vector4 color, FontAwesomeIcon icon = FontAwesomeIcon.InfoCircle)
    {
        ImGui.SameLine();
        ImGui.SetCursorPosX(x);
        ImGui.Dummy(new Vector2(ImGui.GetTextLineHeight(), ImGui.GetFrameHeight()));
        EditorIcon.DrawCentered(ImGui.GetWindowDrawList(), icon, ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), color);
        return ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
    }

    public static bool Checkbox(string id, EditorPropertyLabel title, ref bool value, bool mixed = false, string? originalValue = null)
    {
        NextRow(title, originalValue: originalValue);

        bool changed = EditorFieldFrame.FinishInput(DrawCheckbox($"##{id}", ref value, mixed));

        title.AttachTooltip();
        return changed;
    }

    private static bool DrawCheckbox(string id, ref bool value, bool mixed)
    {
        if (!mixed)
            return ImGui.Checkbox(id, ref value);

        uint flags = 1;
        bool changed = ImGui.CheckboxFlags(id, ref flags, 3u);
        if (changed)
            value = flags == 3u;

        return changed;
    }

    public static bool InputText(string id, string title, ref string value, int maxLength)
    {
        NextRow(title);
        value ??= string.Empty;
        return EditorFieldFrame.InputText($"##{id}", ref value, maxLength);
    }

    public static bool FloatRow(string id, string title, ref float value, float min, float max, string format, float dragSpeed = 0f)
    {
        NextRow(title);
        return FloatInput(id, ref value, min, max, format, dragSpeed);
    }

    public static bool FloatRow(string id, string title, ref Vector2 value, float min, float max, string format = "%.3f", float dragSpeed = 0f)
    {
        NextRow(title);
        bool changed = dragSpeed > 0f
            ? ImGui.DragFloat2($"##{id}", ref value, dragSpeed, min, max, format)
            : ImGui.SliderFloat2($"##{id}", ref value, min, max, format);
        return EditorFieldFrame.FinishInput(changed, paired: true);
    }

    public static bool FloatInput(string id, ref float value, float min, float max, string? format, float dragSpeed = 0f)
    {
        bool changed;
        if (dragSpeed > 0f)
        {
            ImGui.SetNextItemWidth(MathF.Max(1f, ImGui.GetContentRegionAvail().X));
            changed = DrawDragFloatInput(id, ref value, new(min, max, dragSpeed), format ?? string.Empty);
        }
        else
            changed = ImGui.SliderFloat($"##{id}", ref value, min, max, format ?? string.Empty);

        EditorFieldFrame.DrawDisabledEdges();
        bool edited = EditorFieldFrame.FinishInput(changed);

        if (format is null)
            EditorFieldFrame.DrawMixedInput();

        return edited;
    }

    internal static bool DrawDragFloatInput(string id, ref float value, FloatDragSettings drag, string? format = null, float snapStep = 0f)
    {
        string label = $"##{id}";
        bool wasTyping = snapStep > 0f && ImGuiP.TempInputIsActive(ImGui.GetID(label));
        bool changed = ImGui.DragFloat(label, ref value, drag.Speed, drag.Min, drag.Max, format ?? drag.Format.Input);

        if (changed && snapStep > 0f && !wasTyping && !ImGuiP.TempInputIsActive(ImGuiP.GetItemID()))
            value = drag.Clamp(SceneTransformSnapUtility.SnapValue(value, snapStep));

        return changed;
    }

    internal static bool DrawDragFloat3Inputs(string id, ref Vector3 value, FloatDragSettings drag, IReadOnlyList<string> labels,
        Action<int>? onActivated = null, float snapStep = 0f)
    {
        Vector3 next = value;
        bool changed = false;
        DrawAxisInputs(labels, 0.90f, axis =>
        {
            float component = next[axis];
            char suffix = char.ToLowerInvariant(labels[axis][0]);
            string inputId = $"{id}_{suffix}";
            changed |= DrawDragFloatInput(inputId, ref component, drag, snapStep: snapStep);
            EditorFieldFrame.DrawDisabledEdges();

            if (onActivated is not null && ImGui.IsItemActivated())
                onActivated(axis);

            next[axis] = component;
        });
        value = next;
        return changed;
    }

    internal static void DrawAxisInputs(IReadOnlyList<string> labels, float borderAlpha, Action<int> draw)
    {
        using var group = ImRaii.Group();
        float gap = EditorLayout.Scaled(6f);
        float labelGap = EditorLayout.Scaled(3f);
        float labelWidth = 0;
        foreach (string label in labels)
            labelWidth = MathF.Max(labelWidth, MathF.Ceiling(ImGui.CalcTextSize(label).X));

        float available = ImGui.GetContentRegionAvail().X;
        float width = MathF.Floor((available - 2 * gap) / 3 - labelWidth - labelGap);
        bool stacked = width < MathF.Max(EditorLayout.Scaled(56f), ImGui.CalcTextSize("0.000").X + ImGui.GetStyle().FramePadding.X * 2);

        if (stacked)
            width = MathF.Max(1f, available - labelWidth - labelGap);

        using var borderSize = ImRaii.PushStyle(ImGuiStyleVar.FrameBorderSize, ImGuiHelpers.GlobalScale);
        for (int axis = 0; axis < 3; ++axis)
        {
            if (axis > 0 && !stacked)
                ImGui.SameLine(0, gap);

            Vector4 color = AxisColor(axis);
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(color, labels[axis]);
            ImGui.SameLine(0, labelGap);
            using var border = ImRaii.PushColor(ImGuiCol.Border, color with { W = borderAlpha });
            ImGui.SetNextItemWidth(width);
            draw(axis);
        }
    }

    private static class EnumChoices<T> where T : struct, Enum
    {
        public static readonly string[] Names = Enum.GetNames<T>();
        public static readonly T[] Values = Enum.GetValues<T>();
    }

    public static bool EnumRow<T>(string id, EditorPropertyLabel title, ref T current, bool mixed = false) where T : struct, Enum
    {
        NextRow(title);

        if (ChoiceInput($"##{id}", EnumChoices<T>.Names, mixed ? null : current.ToString()) is not int index)
            return false;

        current = EnumChoices<T>.Values[index];
        return true;
    }

    public static int? ChoiceInput(string id, ReadOnlySpan<string> choices, string? preview)
    {
        using var combo = EditorFieldFrame.Combo(id, preview);

        if (!combo)
            return null;

        int? picked = null;
        for (int i = 0; i < choices.Length; ++i)
        {
            bool selected = string.Equals(choices[i], preview, StringComparison.Ordinal);

            if (ImGui.Selectable(choices[i], selected) && !selected)
                picked = i;

            if (selected)
                ImGui.SetItemDefaultFocus();
        }

        return picked;
    }
}
