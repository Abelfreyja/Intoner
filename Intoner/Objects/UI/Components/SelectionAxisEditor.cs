using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Intoner.Objects.Models;
using System.Globalization;

namespace Intoner.Objects.UI.Components;

internal enum InspectorAxisAction { Set, Drag, Release, Cancel }

/// <summary> drags selection axes relatively or assigns an absolute value on Enter </summary>
internal sealed class SelectionAxisEditor<TItem> where TItem : ObjectSceneItemSnapshot
{
    private enum Mode { Dragging, FocusInput, Typing }

    private sealed class Gesture(uint id, int axis, float? initial, InspectorSelection<TItem> selection,
        Action<int, float, InspectorAxisAction> apply, Func<int, float, (float Delta, bool Reapply)>? resolveDrag)
    {
        public readonly uint Id = id;
        public readonly InspectorSelection<TItem> Selection = selection;
        public int Frame;
        public Mode Mode;
        public float RawDelta { get; private set; }
        public float Delta { get; private set; }
        public string Text = string.Empty;
        public bool Moved { get; private set; }

        public bool UpdateDelta(float raw, float min, float max)
        {
            RawDelta = raw;
            Moved = true;
            float delta = raw;
            bool reapply = false;
            if (resolveDrag is not null)
                (delta, reapply) = resolveDrag(axis, raw);
            else if (initial is { } start)
                delta = Math.Clamp(start + raw, min, max) - start;

            bool changed = !EqualityComparer<float>.Default.Equals(delta, Delta);
            Delta = delta;
            return changed || reapply && delta != 0f;
        }

        public void Apply(float value, InspectorAxisAction action) => apply(axis, value, action);

        public string FormatDelta()
            => initial is { } start ? (start + Delta).ToString("0.###", CultureInfo.InvariantCulture)
                : Delta.ToString("+0.###;-0.###;0", CultureInfo.InvariantCulture);

        public void BeginTyping()
        {
            Text = initial?.ToString("G", CultureInfo.InvariantCulture) ?? string.Empty;
            Mode = Mode.FocusInput;
        }
    }

    private Gesture? _active;

    public void Reset()
    {
        Gesture? previous = _active;
        _active = null;
        if (previous is { Mode: Mode.Dragging, Moved: true })
            previous.Apply(previous.Delta, InspectorAxisAction.Cancel);
    }

    public void EndFrame()
    {
        if (_active is { } edit && edit.Frame != ImGui.GetFrameCount())
            Reset();
    }

    public void Draw(string label, IReadOnlyList<string> axes, InspectorSelection<TItem> selection, InspectorAxes values,
        Action<int, float, InspectorAxisAction> apply, float min, float max, float speed,
        Func<int, float, (float Delta, bool Reapply)>? resolveDrag = null)
    {
        int frame = ImGui.GetFrameCount();
        if (_active is { } previous && frame > previous.Frame + 1)
            Reset();

        using var id = ImRaii.PushId(label);
        EditorPropertyTable.DrawAxisInputs(axes, 0.95f, axis =>
        {
            using var axisId = ImRaii.PushId(axis);
            uint key = ImGui.GetID("##axis");
            Gesture? edit = _active?.Id == key ? _active : null;
            if (edit is { Mode: not Mode.Dragging })
            {
                if (selection.HasSameSnapshots(edit.Selection))
                {
                    edit.Frame = frame;
                    DrawNumber(edit, min, max);
                    return;
                }

                _active = edit = null;
            }

            float? first = values[axis];
            float delta = edit?.RawDelta ?? 0f;
            string display = edit is { Moved: true } ? edit.FormatDelta() : first?.ToString("0.###", CultureInfo.InvariantCulture) ?? string.Empty;
            bool moved = ImGui.DragFloat("##axis", ref delta, speed, 0, 0, display, ImGuiSliderFlags.NoInput);
            if (display.Length == 0)
                EditorFieldFrame.DrawMixedInput();

            if (ImGui.IsItemActivated())
            {
                Reset();
                _active = edit = new(key, axis, first, selection, apply, resolveDrag);
            }

            if (edit is not null)
            {
                edit.Frame = frame;
                if (ImGui.IsKeyPressed(ImGuiKey.Escape))
                    Reset();
                else
                {
                    bool changed = (moved || edit.Moved) && edit.UpdateDelta(delta, min, max);

                    if (ImGui.IsItemDeactivated())
                    {
                        if (edit.Moved)
                        {
                            _active = null;
                            edit.Apply(edit.Delta, edit.Delta == 0 ? InspectorAxisAction.Cancel : InspectorAxisAction.Release);
                        }
                        else
                            edit.BeginTyping();
                    }
                    else if (changed)
                        edit.Apply(edit.Delta, InspectorAxisAction.Drag);
                }
            }

            IntonerTooltip.Attach("Drag to adjust each value. Click to enter a value.", hoverFlags: ImGuiHoveredFlags.None);
        });
    }

    private void DrawNumber(Gesture edit, float min, float max)
    {
        if (edit.Mode == Mode.FocusInput)
        {
            ImGui.SetKeyboardFocusHere();
            edit.Mode = Mode.Typing;
        }

        if (ImGui.InputText("##number", ref edit.Text, 32, ImGuiInputTextFlags.AutoSelectAll | ImGuiInputTextFlags.EnterReturnsTrue))
        {
            _active = null;
            if (float.TryParse(edit.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out float value)
                && float.IsFinite(value) && value >= min && value <= max)
                edit.Apply(value, InspectorAxisAction.Set);
        }
        else if (ImGui.IsKeyPressed(ImGuiKey.Escape) || ImGui.IsItemDeactivated())
            _active = null;
    }
}
