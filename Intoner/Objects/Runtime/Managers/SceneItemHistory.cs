using System.Collections.Immutable;

namespace Intoner.Scene;

/// <summary> builds ordered scene item changes from before and after snapshots </summary>
internal static class SceneItemHistoryChanges
{
    public static IReadOnlyList<SceneItemSnapshotChange> Build(
        IReadOnlyList<SceneItemSnapshot> beforeSnapshots,
        IReadOnlyList<SceneItemSnapshot> afterSnapshots, List<SceneItemSnapshot>? unchanged = null)
    {
        if (beforeSnapshots.Count == 0 && afterSnapshots.Count == 0)
            return [];

        var byId = new Dictionary<Guid, SceneItemSnapshotChange>(Math.Max(beforeSnapshots.Count, afterSnapshots.Count));
        foreach (var before in beforeSnapshots)
            byId[before.Id] = new(before, null);
        foreach (var after in afterSnapshots)
            byId[after.Id] = new(byId.GetValueOrDefault(after.Id).Before, after);

        List<SceneItemSnapshotChange> changes = new(byId.Count);
        foreach (var change in byId.Values)
        {
            if (change.HasChange)
                changes.Add(change);
            else
                unchanged?.Add(change.Before!);
        }

        return changes;
    }

    public static SceneItemSnapshotChange[] Reverse(IReadOnlyList<SceneItemSnapshotChange> changes)
    {
        var reversed = new SceneItemSnapshotChange[changes.Count];
        for (int index = 0; index < changes.Count; ++index)
        {
            reversed[index] = changes[^(index + 1)].Reverse();
        }

        return reversed;
    }

    public static bool ItemsMatch<T>(IReadOnlyList<T> left, IReadOnlyList<T> right) where T : SceneItemSnapshot
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left.Count != right.Count)
        {
            return false;
        }

        if (left.Count == 0 || left.SequenceEqual(right))
            return true;

        Dictionary<Guid, T> remaining = new(left.Count);
        for (int i = 0; i < left.Count; ++i)
        {
            T item = left[i];

            if (!remaining.TryAdd(item.Id, item))
                return false;
        }

        for (int i = 0; i < right.Count; ++i)
        {
            T item = right[i];

            if (!remaining.Remove(item.Id, out T? expected) || !Equals(expected, item))
                return false;
        }

        return true;
    }
}

/// <summary> replays scene item snapshot changes through their owning domains </summary>
internal sealed class SceneItemHistoryChange
{
    private readonly ISceneItemService _sceneItems;
    private readonly IReadOnlyList<SceneItemSnapshotChange> _forward;
    private readonly IReadOnlyList<SceneItemSnapshotChange> _reverse;
    private readonly SceneItemHistoryDependencies _beforeDependencies;
    private readonly SceneItemHistoryDependencies _afterDependencies;
    private long _validationRevision = long.MinValue;
    private bool _validationApply;
    private SceneHistoryResult _validation;

    public SceneItemHistoryChange(
        ISceneItemService sceneItems,
        string title,
        IReadOnlyList<SceneItemSnapshotChange> changes,
        IReadOnlyList<SceneItemSnapshot> unchanged,
        IReadOnlyList<SceneItemSnapshot> stored)
    {
        _sceneItems = sceneItems;
        Title       = title;
        _forward    = [.. changes];
        _reverse    = SceneItemHistoryChanges.Reverse(changes);

        (_beforeDependencies, _afterDependencies) = changes.Count == 0 && unchanged.Count == 0
            ? (SceneItemHistoryDependencies.Empty, SceneItemHistoryDependencies.Empty)
            : SceneItemHistoryDependencies.Capture(stored, changes, unchanged);
    }

    public string Title { get; }
    public bool HasChanges => _forward.Count > 0;

    public SceneHistoryResult Validate(bool apply)
    {
        long revision = _sceneItems.GetHistoryRevision();

        if (revision != _validationRevision || apply != _validationApply)
        {
            _validation = Describe(_sceneItems.CheckStoredChanges(GetChanges(apply), GetDependencies(apply)), apply);
            _validationRevision = revision;
            _validationApply = apply;
        }

        return _validation;
    }

    private IReadOnlyList<SceneItemSnapshotChange> GetChanges(bool apply) => apply ? _forward : _reverse;
    private SceneItemHistoryDependencies GetDependencies(bool apply) => apply ? _beforeDependencies : _afterDependencies;
    internal long HistoryRevision => _sceneItems.GetHistoryRevision();

    public SceneHistoryResult Replay(bool apply)
        => Describe(_sceneItems.ApplyStoredChanges(GetChanges(apply), GetDependencies(apply)), apply);

    public SceneHistoryResult Replay<TDomain>(bool apply, Func<TDomain?, IReadOnlyList<SceneItemSnapshotChange>, SceneMutationStatus> commit)
        where TDomain : class, ISceneItemDomain
        => Describe(_sceneItems.ApplyStoredChanges(GetChanges(apply), GetDependencies(apply), commit), apply);

    private SceneHistoryResult Describe(SceneHistoryResult result, bool apply)
        => result.WithActionContext(Title, apply);
}

/// <summary> replays checked item transitions from scene history </summary>
internal sealed class SceneItemHistoryAction : SceneHistoryActionBase
{
    private readonly SceneItemHistoryChange _change;

    public SceneItemHistoryAction(SceneHistoryKind kind, SceneItemHistoryChange change)
        : base(change.Title, kind)
        => _change = change;

    public override SceneHistoryResult Validate(bool apply) => _change.Validate(apply);
    protected override SceneHistoryResult ApplyCore() => _change.Replay(apply: true);
    protected override SceneHistoryResult RevertCore() => _change.Replay(apply: false);
}

/// <summary> stores the active selection in order without retaining the editor </summary>
internal class SceneSelectionSnapshot
{
    private SceneSelectionSnapshot() { }

    public static SceneSelectionSnapshot Empty { get; } = new();

    internal sealed class Items(ImmutableArray<Guid> ids) : SceneSelectionSnapshot
    {
        public ImmutableArray<Guid> Ids { get; } = ids;
    }

    internal sealed class Environments(ImmutableArray<(Guid? LayoutId, Guid Id)> ids) : SceneSelectionSnapshot
    {
        public ImmutableArray<(Guid? LayoutId, Guid Id)> Ids { get; } = ids;
    }

    public static SceneSelectionSnapshot ForItems(IEnumerable<Guid> items)
    {
        var ids = items.ToImmutableArray();
        return ids.IsEmpty ? Empty : new Items(ids);
    }

    public static SceneSelectionSnapshot ForEnvironments(IEnumerable<(Guid? LayoutId, Guid Id)> environments)
    {
        var ids = environments.ToImmutableArray();
        return ids.IsEmpty ? Empty : new Environments(ids);
    }
}

/// <summary> restores editor selection after replaying one scene history action </summary>
internal sealed class SelectionHistoryAction : SceneHistoryActionBase
{
    private readonly ISceneHistoryAction _action;

    public static ISceneHistoryAction Attach(ISceneHistoryAction action, SceneSelectionSnapshot? after, SceneSelectionSnapshot? before)
        => after is null && before is null ? action : new SelectionHistoryAction(action, after, before);

    public SelectionHistoryAction(
        ISceneHistoryAction action,
        SceneSelectionSnapshot? selectionAfterApply,
        SceneSelectionSnapshot? selectionAfterRevert)
        : base(action.Title, action.Kind)
    {
        _action              = action;
        SelectionAfterApply  = selectionAfterApply;
        SelectionAfterRevert = selectionAfterRevert;
    }

    public SceneSelectionSnapshot? SelectionAfterApply { get; }
    public SceneSelectionSnapshot? SelectionAfterRevert { get; }
    public override SceneHistoryResult Validate(bool apply) => _action.Validate(apply);
    protected override SceneHistoryResult ApplyCore() => _action.Apply();
    protected override SceneHistoryResult RevertCore() => _action.Revert();

    internal override void MarkRecordedApplied()
    {
        base.MarkRecordedApplied();

        if (_action is SceneHistoryActionBase historyAction)
        {
            historyAction.MarkRecordedApplied();
        }
    }
}
