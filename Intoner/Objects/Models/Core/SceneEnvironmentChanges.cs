using Intoner.Objects.Models;
using Intoner.Objects.Utils;
using System.Collections.Immutable;

namespace Intoner.Scene;

internal readonly record struct SceneEnvironmentEdit(Guid? LayoutId, SceneEnvironment Before, SceneEnvironment After)
{
    internal (Guid? LayoutId, Guid Id) Key => (LayoutId, Before.Id);

    internal bool TryResolve(EnvironmentEditKind kind, out SceneEnvironment entry)
    {
        entry = Before;
        if (Before is null)
            return false;

        SceneEnvironment? desired = kind switch
        {
            EnvironmentEditKind.Enable or EnvironmentEditKind.Disable => Before.Locked ? Before : Before with { Enabled = kind == EnvironmentEditKind.Enable },
            EnvironmentEditKind.Lock or EnvironmentEditKind.Unlock => Before with { Locked = kind == EnvironmentEditKind.Lock },
            EnvironmentEditKind.Location when After is null || After != (Before with { Location = After.Location }) => null,
            _ => After,
        };

        return desired is not null && desired.Id == Before.Id && desired.TryNormalize(out entry)
            && (!Before.Locked || entry == Before || entry == (Before with { Locked = false }));
    }
}

internal enum EnvironmentEditKind { Settings, Location, Enable, Disable, Lock, Unlock }

internal sealed class EnvironmentSection : SceneLayoutSection
{
    internal override bool Matches(ObjectSceneContent left, ObjectSceneContent right)
        => SceneEnvironment.EntriesMatch(left.Environments, right.Environments);

    internal override T Copy<T>(ObjectSceneContent source, T target)
        => target with { Environments = source.Environments };

    internal override ObjectSceneContent Append(ObjectSceneContent current, ObjectSceneContent incoming)
        => incoming.Environments.IsEmpty ? current
            : current with { Environments = SceneEnvironment.Append(current.Environments, incoming.Environments) };

    internal override SceneLayoutChange? CreateEdit(Guid? owner, ObjectSceneContent before, ObjectSceneContent after)
    {
        if (before.Environments == after.Environments)
            return null;

        var changes = SceneEnvironmentChanges.Between(owner, before.Environments, after.Environments);
        return changes.IsEmpty ? null : changes;
    }
}

internal sealed class SceneEnvironmentChanges : SceneLayoutChange
{
    private readonly record struct Change(SceneEnvironment? Before, SceneEnvironment? After);

    private readonly Dictionary<Guid, Change> _changes;
    private readonly Order?                   _order;

    private SceneEnvironmentChanges(Guid? layoutId, Dictionary<Guid, Change> changes, Order? order = null) : base(layoutId)
    {
        _changes = changes;
        _order   = order;
    }

    internal override string ConflictMessage => "The Environment or its layout changed.";

    public bool IsEmpty => _changes.Count == 0 && _order is null;

    public static SceneEnvironmentChanges? ForEdits(ImmutableArray<SceneEnvironment> entries,
        IGrouping<Guid?, SceneEnvironmentEdit> edits, EnvironmentEditKind kind)
    {
        Dictionary<Guid, Change> changes = [];
        foreach (SceneEnvironmentEdit edit in edits)
        {
            if (!edit.TryResolve(kind, out var after) || !changes.TryAdd(after.Id, new(edit.Before, after)))
                return null;
        }

        int remaining = changes.Count;
        foreach (SceneEnvironment stored in entries.AsSpan())
        {
            if (!changes.TryGetValue(stored.Id, out Change change))
                continue;

            if (change.Before != stored)
                return null;

            if (change.After == stored)
                changes.Remove(stored.Id);

            if (--remaining == 0)
                break;
        }

        return remaining == 0 ? new(edits.Key, changes) : null;
    }

    public static SceneEnvironmentChanges Between(Guid? layoutId, ImmutableArray<SceneEnvironment> before, ImmutableArray<SceneEnvironment> after)
    {
        ReadOnlySpan<SceneEnvironment> beforeEntries = before.AsSpan();
        ReadOnlySpan<SceneEnvironment> afterEntries = after.AsSpan();
        Dictionary<Guid, Change> changes = [];

        int start = 0;
        while (start < beforeEntries.Length && start < afterEntries.Length && beforeEntries[start].Id == afterEntries[start].Id)
        {
            SceneEnvironment entry = beforeEntries[start];
            SceneEnvironment replacement = afterEntries[start];

            if (entry != replacement)
                changes.Add(entry.Id, new(entry, replacement));

            ++start;
        }

        if (start == beforeEntries.Length && start == afterEntries.Length)
            return new(layoutId, changes);

        Dictionary<Guid, int> indices = new(afterEntries.Length - start);
        for (int i = start; i < afterEntries.Length; ++i)
            indices.Add(afterEntries[i].Id, i);

        int removed = 0;
        int previous = -1;
        bool reordered = false;
        foreach (var entry in beforeEntries[start..])
        {
            if (!indices.Remove(entry.Id, out int index))
            {
                changes.Add(entry.Id, new(entry, null));
                ++removed;
                continue;
            }

            reordered |= index < previous;
            previous = index;
            if (entry != afterEntries[index])
                changes.Add(entry.Id, new(entry, afterEntries[index]));
        }

        foreach (int index in indices.Values)
        {
            var entry = afterEntries[index];
            changes.Add(entry.Id, new(null, entry));
        }

        return new(layoutId, changes, new(before, after, removed, indices.Count, reordered));
    }

    internal override ObjectSceneContent? Resolve(ObjectSceneContent current, bool forward, bool validateOnly)
    {
        if (IsEmpty)
            return current;

        var saved = current.Environments.AsSpan();
        int added = _order?.Added(forward) ?? 0;
        int removed = _order?.Added(!forward) ?? 0;

        if (removed > saved.Length || _order is not null && !_order.Matches(saved, forward))
            return null;

        var result = validateOnly ? null : ImmutableArray.CreateBuilder<SceneEnvironment>(saved.Length - removed + added);
        int matched = 0;
        foreach (var stored in saved)
        {
            var entry = stored;

            if (_changes.TryGetValue(stored.Id, out Change change))
            {
                if ((forward ? change.Before : change.After) != stored)
                    return null;

                ++matched;

                if ((forward ? change.After : change.Before) is not { } replacement)
                    continue;

                entry = replacement;
            }

            result?.Add(entry);
        }

        if (matched != _changes.Count - added)
            return null;

        if (result is null)
            return current;

        _order?.Apply(result, forward, _changes);
        return current with { Environments = result.MoveToImmutable() };
    }

    private sealed class Order(ImmutableArray<SceneEnvironment> before, ImmutableArray<SceneEnvironment> after,
        int removed, int added, bool reordered)
    {
        private readonly Guid[] _before = removed > 0 || reordered ? before.Select(static entry => entry.Id).ToArray() : [];
        private readonly Guid[] _after = added > 0 || reordered ? after.Select(static entry => entry.Id).ToArray() : [];

        public int Added(bool forward) => forward ? added : removed;

        public bool Matches(ReadOnlySpan<SceneEnvironment> saved, bool forward)
        {
            if (!reordered)
                return true;

            var expected = forward ? _before : _after;

            if (saved.Length != expected.Length)
                return false;

            for (int i = 0; i < expected.Length; ++i)
                if (saved[i].Id != expected[i])
                    return false;

            return true;
        }

        public void Apply(ImmutableArray<SceneEnvironment>.Builder rows, bool forward, Dictionary<Guid, Change> changes)
        {
            var target = forward ? _after : _before;

            int start = 0;
            while (start < rows.Count && start < target.Length && rows[start].Id == target[start])
                ++start;

            if (start == target.Length)
                return;

            var entries = start == rows.Count ? [] : rows.ToArray();
            var positions = new Dictionary<Guid, int>(rows.Count - start);
            for (int i = start; i < rows.Count; ++i)
                positions.Add(rows[i].Id, i);

            rows.Count = start;
            int cursor = start;
            foreach (Guid id in target.AsSpan(start))
            {
                if (positions.TryGetValue(id, out int index))
                {
                    if (reordered)
                        rows.Add(entries[index]);
                    else
                    {
                        while (cursor <= index)
                            rows.Add(entries[cursor++]);
                    }
                }
                else if (changes.TryGetValue(id, out var change))
                {
                    rows.Add((forward ? change.After : change.Before)!);
                }
            }

            if (!reordered && cursor < entries.Length)
                rows.AddRange(entries.AsSpan(cursor));
        }
    }
}

internal static class SceneEnvironmentEdits
{
    public static SceneContentState WithEnvironments(this SceneContentState state, Guid? owner, ImmutableArray<SceneEnvironment> entries)
        => state.WithOwner(owner, state[owner] with { Environments = entries });

    public static ImmutableArray<SceneEnvironment> TransformFolderPaths(this ImmutableArray<SceneEnvironment> entries, Func<string, string?> transform)
    {
        ImmutableArray<SceneEnvironment>.Builder? updated = null;
        for (int i = 0; i < entries.Length; ++i)
        {
            SceneEnvironment entry = entries[i];
            string? path = transform(entry.FolderPath);
            bool unchanged = string.Equals(path, entry.FolderPath, StringComparison.Ordinal);

            if (updated is null)
            {
                if (unchanged)
                    continue;

                updated = ImmutableArray.CreateBuilder<SceneEnvironment>(entries.Length);
                updated.AddRange(entries.AsSpan()[..i]);
            }

            if (path is not null)
                updated.Add(unchanged ? entry : entry with { FolderPath = path });
        }

        return updated?.DrainToImmutable() ?? entries;
    }

    public static (SceneContentState State, ImmutableArray<Guid> Ids) MoveEnvironments(this SceneContentState state,
        ImmutableArray<SceneEnvironmentEdit> targets, Guid? destination, string folder)
    {
        string path = ObjectFolderUtility.SanitizeFolderPath(folder);
        HashSet<Guid> staying = targets.Where(edit => edit.LayoutId == destination).Select(static edit => edit.Before.Id).ToHashSet();
        ImmutableArray<SceneEnvironment> existing = state[destination].Environments;
        ImmutableArray<SceneEnvironment>.Builder targetEntries = ImmutableArray.CreateBuilder<SceneEnvironment>(
            existing.Length + targets.Length - staying.Count);
        HashSet<Guid> identities = new(existing.Length);
        foreach (SceneEnvironment preset in existing)
        {
            targetEntries.Add(staying.Contains(preset.Id) ? preset with { FolderPath = path } : preset);
            identities.Add(preset.Id);
        }

        var moved = ImmutableArray.CreateBuilder<Guid>(targets.Length);
        foreach (SceneEnvironmentEdit edit in targets)
        {
            SceneEnvironment preset = edit.Before;
            Guid id = preset.Id;

            if (edit.LayoutId != destination)
            {
                id = preset.ReserveId(identities);
                targetEntries.Add(preset with { Id = id, FolderPath = path });
            }

            moved.Add(id);
        }

        var removals = RemoveFromOwners(state, targets.Where(edit => edit.LayoutId != destination));
        var target = state[destination] with { Environments = targetEntries.MoveToImmutable() };
        return (state.WithOwners(removals.Append((destination, target))), moved.MoveToImmutable());
    }

    public static SceneContentState RemoveEnvironments(this SceneContentState state, IEnumerable<SceneEnvironmentEdit> targets)
        => state.WithOwners(RemoveFromOwners(state, targets));

    private static IEnumerable<(Guid? Owner, ObjectSceneContent Content)> RemoveFromOwners(SceneContentState state,
        IEnumerable<SceneEnvironmentEdit> targets)
    {
        foreach (var group in targets.GroupBy(static edit => edit.LayoutId))
        {
            var current = state[group.Key];
            var ids = group.Select(static edit => edit.Before.Id).ToHashSet();
            var entries = current.Environments.RemoveAll(entry => ids.Contains(entry.Id));

            if (entries != current.Environments)
                yield return (group.Key, current with { Environments = entries });
        }
    }

    public static SceneContentState DuplicateEnvironments(this SceneContentState state, ImmutableArray<SceneEnvironmentEdit> targets,
        out ImmutableArray<(Guid? LayoutId, Guid Id)> selection)
    {
        var copies = targets.Select(static edit => (edit.LayoutId, Entry: edit.Before with { Id = Guid.NewGuid() })).ToArray();
        selection = copies.Select(static copy => (copy.LayoutId, copy.Entry.Id)).ToImmutableArray();
        return state.WithOwners(copies.GroupBy(static copy => copy.LayoutId, static copy => copy.Entry).Select(group =>
        {
            var current = state[group.Key];
            return (group.Key, current with { Environments = SceneEnvironment.Append(current.Environments, group.ToArray()) });
        }));
    }
}
