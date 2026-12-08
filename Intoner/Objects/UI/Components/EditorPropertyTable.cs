using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Intoner.Objects.Models;
using Intoner.Scene;
using Intoner.UI;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Intoner.Objects.UI.Components;

[StructLayout(LayoutKind.Auto)]
internal readonly record struct FloatDragSettings(float Min, float Max, float Speed)
{
    public float Clamp(float value) => Math.Clamp(value, Min, Max);
    public Vector3 Clamp(Vector3 value) => Vector3.Clamp(value, new Vector3(Min), new Vector3(Max));
}

internal readonly record struct EditorPropertyLabel(string Text, IReadOnlyList<SceneItemSnapshot>? AppliesTo = null,
    int SelectedCount = 0, ObjectKind? Kind = null)
{
    public static implicit operator EditorPropertyLabel(string text) => new(text);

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

    internal static Vector4 AxisColor(int axis) => axis switch { 0 => AxisXColor, 1 => AxisYColor, _ => AxisZColor };

    public static ImRaiiScope.TableScope Begin(string id)
    {
        const ImGuiTableFlags flags =
            ImGuiTableFlags.SizingStretchProp
          | ImGuiTableFlags.RowBg
          | ImGuiTableFlags.BordersInnerV
          | ImGuiTableFlags.BordersInnerH
          | ImGuiTableFlags.NoPadOuterX
          | ImGuiTableFlags.NoSavedSettings;

        ImRaiiScope.TableScope table = ImRaiiScope.Table($"##{id}", 2, flags, new Vector2(8f, 3f) * ImGuiHelpers.GlobalScale);
        if (!table)
        {
            return table;
        }

        ImGui.TableSetupColumn("Setting", ImGuiTableColumnFlags.WidthFixed, 156f * ImGuiHelpers.GlobalScale);
        ImGui.TableSetupColumn("Value", ImGuiTableColumnFlags.WidthStretch);
        return table;
    }

    public static void NextRow(EditorPropertyLabel title, float actionWidth = 0f, Action? drawActions = null, string? originalValue = null)
    {
        ImGui.TableNextRow(ImGuiTableRowFlags.None, ImGui.GetFrameHeight() + (2f * ImGuiHelpers.GlobalScale));
        ImGui.TableNextColumn();
        ImGui.AlignTextToFramePadding();
        DrawLabel(title, actionWidth, drawActions, originalValue);

        ImGui.TableNextColumn();
        ImGui.SetNextItemWidth(-1f);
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

        if (title.AppliesTo is not null)
        {
            bool hovered = ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled);
            ImGui.SameLine();
            ImGui.SetCursorPosX(hintX);
            ImGui.Dummy(new Vector2(hintWidth, ImGui.GetFrameHeight()));
            EditorIcon.DrawCentered(ImGui.GetWindowDrawList(), FontAwesomeIcon.InfoCircle,
                ImGui.GetItemRectMin(), ImGui.GetItemRectMax(), ThemeColors.TextDisabled);
            if (hovered || ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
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

    public static bool Checkbox(string id, EditorPropertyLabel title, ref bool value, bool mixed = false, string? originalValue = null)
    {
        NextRow(title, originalValue: originalValue);

        if (!mixed)
            return EditorFieldFrame.FinishInput(ImGui.Checkbox($"##{id}", ref value));

        uint flags = 1u;
        bool changed = EditorFieldFrame.FinishInput(ImGui.CheckboxFlags($"##{id}", ref flags, 3u));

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

        if (dragSpeed > 0f)
        {
            ImGui.SetNextItemWidth(MathF.Max(1f, ImGui.GetContentRegionAvail().X));
            return EditorFieldFrame.FinishInput(DrawDragFloatInput(id, ref value, new(min, max, dragSpeed), format));
        }

        return EditorFieldFrame.FinishInput(ImGui.SliderFloat($"##{id}", ref value, min, max, format));
    }

    public static bool FloatRow(string id, string title, ref Vector2 value, float min, float max, string format = "%.3f", float dragSpeed = 0f)
    {
        NextRow(title);
        bool changed = dragSpeed > 0f
            ? ImGui.DragFloat2($"##{id}", ref value, dragSpeed, min, max, format)
            : ImGui.SliderFloat2($"##{id}", ref value, min, max, format);
        return EditorFieldFrame.FinishInput(changed, paired: true);
    }

    internal static bool DrawDragFloatInput(string id, ref float value, FloatDragSettings drag, string format = "%.3f", float snapStep = 0f)
    {
        string label = $"##{id}";
        bool wasTyping = snapStep > 0f && ImGuiP.TempInputIsActive(ImGui.GetID(label));
        bool changed = ImGui.DragFloat(label, ref value, drag.Speed, drag.Min, drag.Max, format);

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

    public static bool EnumRow<T>(string id, EditorPropertyLabel title, ref T current, bool mixed = false) where T : struct, Enum
    {
        NextRow(title);
        using var combo = EditorFieldFrame.Combo($"##{id}", mixed ? null : current.ToString());
        if (!combo)
        {
            return false;
        }

        bool changed = false;
        foreach (T value in Enum.GetValues<T>())
        {
            bool selected = !mixed && EqualityComparer<T>.Default.Equals(current, value);
            if (ImGui.Selectable(value.ToString(), selected) && !selected)
            {
                current = value;
                changed = true;
            }

            if (selected)
            {
                ImGui.SetItemDefaultFocus();
            }
        }
        return changed;
    }
}
