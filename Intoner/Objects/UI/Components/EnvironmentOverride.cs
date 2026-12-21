using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Intoner.Objects.Api;
using Intoner.Scene;
using System.Collections.Immutable;

namespace Intoner.Objects.UI.Components;

/// <summary> the active or remembered value of a single override </summary>
internal readonly record struct EnvironmentOverride<T>(T? Active, T? Remembered) where T : struct
{
    internal EnvironmentOverride<T> WithEnabled(bool enabled, T? initial)
    {
        if (enabled == Active.HasValue)
            return this;

        return enabled ? new(Remembered ?? initial, null) : new(null, Active);
    }
}

/// <summary> the values represented by one inspector row, in selection order </summary>
internal class EnvironmentFieldValues<T> where T : struct
{
    internal readonly record struct Entry(int Index, EnvironmentOverride<T> Original, T? Live, T? Initial)
    {
        public EnvironmentOverride<T> State { get; init; } = Original;
        public T? Displayed => State.Active ?? State.Remembered ?? Live;
        public bool Changed => State != Original;
        public bool RememberedChanged => !Nullable.Equals(Original.Remembered, State.Remembered);
    }

    private readonly List<Entry> _entries = [];
    private int _initialActiveCount;
    public IReadOnlyList<Entry> Entries => _entries;
    public bool Changed { get; private set; }
    public bool HasReset { get; private set; }

    public void Clear()
    {
        _entries.Clear();
        _initialActiveCount = 0;
        Changed = HasReset = false;
    }

    public void Add(int index, EnvironmentOverride<T> state, T? live, T? initial)
    {
        _entries.Add(new(index, state, live, initial));
        HasReset |= state != default;

        if (state.Active.HasValue)
            ++_initialActiveCount;
    }

    public ImRaii.DisabledDisposable BeginRow(EditorPropertyLabel label, bool? canEnable = true, string? resetDetail = null)
    {
        bool enabled = _initialActiveCount == _entries.Count;
        bool mixed = _initialActiveCount > 0 && !enabled;
        resetDetail ??= _entries.Count == 1 ? "Removes your custom value from this preset." : "Clears this setting from each selected Environment you can edit.";
        EditorBadgeRenderer.InlineAction? reset = HasReset
            ? new(label.Text, EditorBadge.IconOnly(FontAwesomeIcon.Undo, "Use the game's setting", resetDetail))
            : null;

        bool wasEnabled = enabled;
        bool clear = EditorPropertyTable.ToggleRow(label, ref enabled, reset, canEnable, mixed);
        if (clear || wasEnabled != enabled)
        {
            enabled &= canEnable is true;
            for (int i = 0; i < _entries.Count; ++i)
            {
                Entry entry = _entries[i];
                Update(i, clear ? default : entry.State.WithEnabled(enabled, entry.Initial));
            }
        }

        return ImRaii.Disabled(clear || !enabled);
    }

    public bool TryGet(out T? first)
        => InspectorSelection.TryGet(_entries, static entry => entry.Displayed, out first);

    public void Set(T value) => Edit(value, static (_, replacement) => replacement);

    public void Edit<TEdit>(TEdit change, Func<T, TEdit, T> apply)
    {
        for (int i = 0; i < _entries.Count; ++i)
        {
            Entry entry = _entries[i];
            if (entry.State.Active is { } value)
                Update(i, entry.State with { Active = apply(value, change) });
        }
    }

    private void Update(int index, EnvironmentOverride<T> state)
    {
        Entry entry = _entries[index];
        if (entry.State == state)
            return;

        _entries[index] = entry with { State = state };
        Changed = true;
    }
}

/// <summary> reads and writes environment settings of the same value type </summary>
internal sealed class EnvironmentAppearanceChannel<T>(
    Func<EnvironmentAppearance, ImmutableSortedDictionary<EnvironmentProperty, T>> values,
    Func<EnvironmentAppearance, ImmutableSortedDictionary<EnvironmentProperty, T>, EnvironmentAppearance> replace,
    Func<EnvironmentField, T?, T> initial) : EnvironmentFieldValues<T> where T : struct
{
    public void Load(EnvironmentField field, EnvironmentInspection inspection)
    {
        var targets = inspection.Targets;
        Clear();
        for (int i = 0; i < targets.Count; ++i)
        {
            if (field.Group == EnvironmentGroup.Housing && !inspection[i].Interior)
                continue;

            var preset = targets[i].After;
            T? local = Read(inspection.ReadingAt(i)?.Appearance);
            Add(i, new(Read(preset.Appearance), Read(preset.DisabledOverrides?.Appearance)), local, initial(field, local));
        }

        T? Read(EnvironmentAppearance? appearance)
            => appearance is not null && values(appearance).TryGetValue(field.Id, out T value) ? value : null;
    }

    public void Store(EnvironmentProperty id, EnvironmentInspection inspection)
    {
        if (!Changed)
            return;

        for (int i = 0; i < Entries.Count; ++i)
        {
            var entry = Entries[i];
            if (!entry.Changed)
                continue;

            var preset = inspection.Targets[entry.Index].After;
            var active = Write(preset.Appearance, id, entry.State.Active);
            if (entry.RememberedChanged)
            {
                var saved = preset.DisabledOverrides ?? DisabledEnvironmentOverrides.Empty;
                preset = preset.WithDisabledOverrides(saved with { Appearance = Write(saved.Appearance, id, entry.State.Remembered) });
            }

            inspection.Set(entry.Index, preset with { Appearance = active });
        }
    }

    private EnvironmentAppearance? Write(EnvironmentAppearance? appearance, EnvironmentProperty id, T? value)
    {
        var source = appearance ?? EnvironmentAppearance.Empty;
        var current = values(source);
        var next = value is { } v ? current.SetItem(id, v) : current.Remove(id);

        if (ReferenceEquals(current, next))
            return appearance;

        var result = replace(source, next);
        return result.IsEmpty ? null : result;
    }
}
