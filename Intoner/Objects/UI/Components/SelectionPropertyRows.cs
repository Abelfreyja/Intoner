using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Intoner.Objects.Models;
using System.Numerics;

namespace Intoner.Objects.UI.Components;

internal sealed class SelectionTextInput<TItem>
{
    private TItem[]? _targets;
    private uint _id;
    private int _frame;
    private string _draft = string.Empty;
    private bool _edited;
    private bool _stale;

    public void Reset() => _targets = null;

    public string? Draw(string label, IReadOnlyList<TItem> items, Func<TItem, string> read, int maxLength, IEqualityComparer<string>? comparer = null)
    {
        comparer ??= StringComparer.Ordinal;
        bool shared = InspectorSelection.TryGet(items, read, out string value, comparer);
        string initial = shared ? value ?? string.Empty : string.Empty;
        string id = $"##{label}";
        uint key = ImGui.GetID(id);
        int frame = ImGui.GetFrameCount();
        bool editing = _targets is not null && _id == key && frame <= _frame + 1;
        if (editing)
            _stale |= !items.SequenceEqual(_targets!);

        string text = editing ? _draft : initial;
        string? submitted = null;
        if (EditorFieldFrame.InputText(id, ref text, maxLength, ImGuiInputTextFlags.EnterReturnsTrue | ImGuiInputTextFlags.AutoSelectAll, mixed: !shared))
        {
            if ((!editing || !_stale) && (!comparer.Equals(text, initial) || !shared && editing && _edited))
                submitted = text;
            Reset();
        }
        else if (ImGui.IsItemActive())
        {
            if (!editing)
            {
                _targets = [.. items];
                _id = key;
                _edited = false;
                _stale = false;
            }
            _frame = frame;
            _draft = text;
            _edited |= ImGui.IsItemEdited();
        }
        else if (editing)
            Reset();

        if (!shared && ImGui.IsItemHovered())
            IntonerTooltip.DrawText(string.Join("\n", items.Select(read).Distinct(comparer).Take(12)));
        return submitted;
    }
}

/// <summary> property controls that distinguish a shared value from an explicit selection edit </summary>
internal sealed class SelectionPropertyRows<TItem> where TItem : ObjectSceneItemSnapshot
{
    private record struct FieldEdit<TValue>(uint Id, int Frame, InspectorSelection<TItem>? Targets, TValue Value)
    {
        public bool Canceled { get; set; }

        public bool Continue(uint id, int frame, InspectorSelection<TItem> selection)
        {
            if (Targets is null || Id != id)
                return false;

            if (frame > Frame + 1)
            {
                this = default;
                return false;
            }

            Frame = frame;
            Canceled |= !selection.HasSameSnapshots(Targets);
            return true;
        }
    }

    private readonly SelectionTextInput<TItem> _input = new();
    private FieldEdit<float> _slider;

    public SelectionAxisEditor<TItem> Axes { get; } = new();
    public EditorColorField Colors { get; } = new();
    private readonly Dictionary<uint, (InspectorSelection<TItem> Selection, EditorColorField.Palette Palette)> _palettes = [];

    public void Reset()
    {
        _input.Reset();
        _slider = default;
        Axes.Reset();
        Colors.Reset();
        _palettes.Clear();
    }

    public static void Toggle(EditorPropertyLabel label, InspectorSelection<TItem> selection, Func<TItem, bool> read, Action<bool> apply)
    {
        bool shared = selection.TryGet(read, out bool value);

        if (EditorPropertyTable.Checkbox(label.Text, label, ref value, mixed: !shared))
            apply(value);

        if (!shared && ImGui.IsItemHovered())
            IntonerTooltip.DrawText($"{selection.Items.Count(read)} of {selection.Items.Count} enabled");
    }

    public void Text(EditorPropertyLabel label, InspectorSelection<TItem> selection, Func<TItem, string> read, Action<string> apply,
        int maxLength = 512)
    {
        EditorPropertyTable.NextRow(label);
        TextInput(label.Text, selection, read, apply, maxLength);
    }

    public void TextInput(string label, InspectorSelection<TItem> selection, Func<TItem, string> read, Action<string> apply,
        int maxLength, IEqualityComparer<string>? comparer = null)
    {
        if (_input.Draw(label, selection.Items, read, maxLength, comparer) is { } text)
            apply(text);
    }

    public void Slider(EditorPropertyLabel label, InspectorSelection<TItem> selection, Func<TItem, float> read, Action<float> apply,
        float min, float max, string format = "%.3f")
    {
        EditorPropertyTable.NextRow(label);
        string id = $"##{label.Text}";
        uint key = ImGui.GetID(id);
        float value;
        string display = format;

        int frame = ImGui.GetFrameCount();
        bool editing = _slider.Continue(key, frame, selection);
        if (editing)
        {
            value = _slider.Value;
        }
        else
        {
            value = read(selection.Items[0]);
            float lowest = value, highest = value;
            for (int i = 1; i < selection.Items.Count; ++i)
            {
                float current = read(selection.Items[i]);
                lowest = Math.Min(lowest, current);
                highest = Math.Max(highest, current);
            }

            if (!EqualityComparer<float>.Default.Equals(lowest, highest))
                display = $"{lowest:0.###} - {highest:0.###}";
        }

        EditorFieldFrame.FinishInput(ImGui.SliderFloat(id, ref value, min, max, display, ImGuiSliderFlags.AlwaysClamp));

        if (ImGui.IsItemActivated())
        {
            _slider = new(key, frame, selection, value);
        }
        else if (!editing)
        {
            return;
        }

        _slider.Value = value;
        _slider.Canceled |= ImGui.IsKeyPressed(ImGuiKey.Escape);

        if (!ImGui.IsItemActive())
        {
            bool commit = !_slider.Canceled && ImGui.IsItemDeactivatedAfterEdit() && float.IsFinite(value);
            _slider = default;
            if (commit)
                apply(value);
        }
    }

    public void Color(EditorPropertyLabel label, InspectorSelection<TItem> selection, Func<TItem, Vector4> read,
        Func<TItem, Vector4, TItem> write, bool alpha, float maxComponent)
    {
        using var id = ImRaii.PushId(label.Text);
        uint key = ImGui.GetID("##colors");
        if (!_palettes.TryGetValue(key, out var cached) || !selection.HasSameSnapshots(cached.Selection))
        {
            cached = (selection, EditorColorField.Palette.FromSelection(selection.Items, read));
            _palettes[key] = cached;
        }

        EditorPropertyTable.NextRow(label);
        if (Colors.DrawSwatch(cached.Palette, alpha, maxComponent, requireConfirmation: true) is { } edit)
            selection.Apply($"Set {label.Text}", x => write(x, edit.ApplyTo(read(x))));

        FloatDragSettings drag = EditorColorField.ChannelDrag(maxComponent);
        Axes.Draw(label.Text, EditorPropertyTable.ColorLabels, selection, cached.Palette.SharedRgb, (axis, value, action) =>
        {
            if (action is InspectorAxisAction.Drag or InspectorAxisAction.Cancel || !ReferenceEquals(cached.Selection, _palettes[key].Selection))
                return;

            selection.Apply($"Set {label.Text}", x =>
            {
                Vector4 c = read(x);
                c[axis] = drag.Clamp(action == InspectorAxisAction.Release ? c[axis] + value : value);
                return write(x, c);
            });
        }, drag);

        if (alpha)
            Slider("Alpha", selection, x => read(x).W, value => selection.Apply($"Set {label.Text} Alpha", x => write(x, read(x) with { W = value })), 0f, 1f);
    }
}
