using Intoner.Objects.Models;
using Intoner.Objects.UI.Services;
using Intoner.Scene;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Intoner.Objects.UI.Components;

/// <summary> the values shared on each axis of a selection </summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct InspectorAxes(float? X, float? Y, float? Z)
{
    public float? this[int axis] => axis switch { 0 => X, 1 => Y, 2 => Z, _ => throw new ArgumentOutOfRangeException(nameof(axis)) };
    public Vector3? Shared => X is { } x && Y is { } y && Z is { } z ? new(x, y, z) : null;

    public static InspectorAxes Read<T>(IReadOnlyList<T> items, Func<T, Vector3> read)
    {
        if (items.Count == 0)
            return default;

        var comparer = EqualityComparer<float>.Default;
        Vector3 first = read(items[0]);
        float? x = first.X, y = first.Y, z = first.Z;
        for (int i = 1; i < items.Count && (x.HasValue || y.HasValue || z.HasValue); ++i)
        {
            Vector3 value = read(items[i]);
            x = comparer.Equals(first.X, value.X) ? x : null;
            y = comparer.Equals(first.Y, value.Y) ? y : null;
            z = comparer.Equals(first.Z, value.Z) ? z : null;
        }

        return new(x, y, z);
    }
}

internal sealed record InspectorMultiSelection(
    InspectorTransformTargets Transforms,
    InspectorTransformTargets? Pivots,
    InspectorSelection<ObjectSnapshot>? Objects,
    InspectorSelection<ObjectSnapshot>[] Kinds,
    EditorBadge[] Badges)
{
    public bool GroupsOnly => Objects is null;
}

internal static class InspectorSelection
{
    public static bool TryGet<TItem, T>(IReadOnlyList<TItem> items, Func<TItem, T> read, out T value, IEqualityComparer<T>? comparer = null)
    {
        if (items.Count == 0)
        {
            value = default!;
            return false;
        }

        comparer ??= EqualityComparer<T>.Default;
        value = read(items[0]);
        for (int i = 1; i < items.Count; ++i)
        {
            if (!comparer.Equals(value, read(items[i])))
                return false;
        }

        return true;
    }
}

/// <summary> the snapshots represented by a field and its checked undoable edit </summary>
internal sealed class InspectorSelection<TItem>(IReadOnlyList<TItem> items, IHistoryCoordinator history) where TItem : ObjectSceneItemSnapshot
{
    private string? _countLabel;

    public IReadOnlyList<TItem> Items { get; } = items;
    public string CountLabel => _countLabel ??= Items.Count.ToString(CultureInfo.InvariantCulture);

    /// <summary> reuses the full selection and returns null when no items match </summary>
    public InspectorSelection<TItem>? Matching(Func<TItem, bool> predicate)
        => Matching(predicate, static (item, test) => test(item));

    public InspectorSelection<TItem>? Matching<TState>(TState state, Func<TItem, TState, bool> predicate)
    {
        int firstExcluded = 0;
        while (firstExcluded < Items.Count && predicate(Items[firstExcluded], state))
            ++firstExcluded;

        if (firstExcluded == Items.Count)
            return firstExcluded > 0 ? this : null;

        List<TItem>? matches = null;
        if (firstExcluded > 0)
        {
            matches = new(firstExcluded);
            for (int i = 0; i < firstExcluded; ++i)
                matches.Add(Items[i]);
        }

        for (int i = firstExcluded + 1; i < Items.Count; ++i)
        {
            if (predicate(Items[i], state))
                (matches ??= []).Add(Items[i]);
        }

        return matches is null ? null : new(matches, history);
    }

    public bool HasSameSnapshots(InspectorSelection<TItem>? other)
        => ReferenceEquals(this, other) || other is not null && Items.SequenceEqual(other.Items);

    public bool TryGet<T>(Func<TItem, T> read, out T value, IEqualityComparer<T>? comparer = null)
        => InspectorSelection.TryGet(Items, read, out value, comparer);

    public void Apply(string title, Func<TItem, TItem> update, SceneHistoryKind kind = SceneHistoryKind.Appearance)
        => history.TryApplySceneItemUpdate(kind, title, Items, update);
}
