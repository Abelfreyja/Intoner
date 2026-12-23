using Intoner.Objects.Models;
using Intoner.Scene;
using System.Collections.Immutable;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Runtime;

[StructLayout(LayoutKind.Auto)]
internal readonly record struct ObjectWorkspaceHistoryVersion(long Content, long Identities);

/// <summary> captures stored owner state and workspace selection for layout history </summary>
internal sealed record ObjectWorkspaceHistoryState(
    IReadOnlyList<ObjectLayoutSnapshot> Layouts,
    ObjectSceneContent Standalone,
    IReadOnlyList<Guid> EnabledLayoutIds,
    Guid? CreationLayoutId);

/// <summary> retains only the sections changed by a workspace operation </summary>
internal readonly struct WorkspaceContentChange
{
    private readonly ImmutableArray<SceneContentSection> _sections;
    public bool ItemsChanged => HasChange && _sections.Contains(SceneContentSection.Items);
    public bool HasChange => !_sections.IsDefaultOrEmpty;

    private WorkspaceContentChange(ImmutableArray<SceneContentSection> sections)
        => _sections = sections;

    public static WorkspaceContentChange Between(ObjectSceneContent? before, ObjectSceneContent? after)
    {
        if (ReferenceEquals(before, after))
            return default;

        if (before is null || after is null)
            return new(SceneContentSection.All);

        return new([.. SceneContentSection.All.Where(section => !section.Matches(before, after))]);
    }

    public bool Matches(ObjectSceneContent current, ObjectSceneContent expected)
        => !HasChange || _sections.All(section => section.Matches(current, expected));

    public T Apply<T>(ObjectSceneContent source, T target) where T : ObjectSceneContent
    {
        foreach (var section in _sections.AsSpan())
            target = section.Copy(source, target);

        return target;
    }
}

internal sealed record ObjectLayoutHistoryChange(ObjectLayoutSnapshot? Before, ObjectLayoutSnapshot? After,
    int BeforeIndex, int AfterIndex, WorkspaceContentChange Content)
{
    public Guid Id => (After ?? Before)!.Id;
    private bool NameChanged => !string.Equals(Before?.Name, After?.Name, StringComparison.Ordinal);
    private bool ColorChanged => Before is null || After is null
        || !string.Equals(Before.RowColor, After.RowColor, StringComparison.Ordinal);

    public static ObjectLayoutHistoryChange? Between(ObjectLayoutSnapshot? before, ObjectLayoutSnapshot? after, int beforeIndex, int afterIndex)
    {
        if (ReferenceEquals(before, after))
            return null;

        var content = WorkspaceContentChange.Between(before, after);

        if (before is null || after is null)
            return new(before, after, beforeIndex, afterIndex, content);

        if (!content.HasChange && before.HasSameMetadata(after))
            return null;

        return new(Retain(before), Retain(after), beforeIndex, afterIndex, content);

        ObjectLayoutSnapshot Retain(ObjectLayoutSnapshot layout)
            => content.Apply(layout, new ObjectLayoutSnapshot
            {
                Id = layout.Id,
                Name = layout.Name,
                RowColor = layout.RowColor,
                Revision = layout.Revision,
                CreatedAtUtc = layout.CreatedAtUtc,
                UpdatedAtUtc = layout.UpdatedAtUtc,
            });
    }

    public bool Matches(ObjectLayoutSnapshot? saved)
        => Before is null ? saved is null
            : saved is not null && (!NameChanged || string.Equals(saved.Name, Before.Name, StringComparison.Ordinal))
            && (!ColorChanged || string.Equals(saved.RowColor, Before.RowColor, StringComparison.Ordinal))
            && Content.Matches(saved, Before);

    public ObjectLayoutSnapshot? Restore(ObjectLayoutSnapshot? saved, long revisionFloor)
    {
        if (After is null)
            return null;

        var next = saved is null ? After : Content.Apply(After, saved);
        return next with
        {
            Name = NameChanged ? After.Name : next.Name,
            RowColor = ColorChanged ? After.RowColor : next.RowColor,
            Revision = checked(Math.Max(next.Revision, revisionFloor) + 1),
            UpdatedAtUtc = DateTime.UtcNow,
        };
    }

    public ObjectLayoutHistoryChange Reverse() => this with { Before = After, After = Before, BeforeIndex = AfterIndex, AfterIndex = BeforeIndex };
}

/// <summary> retains only the owners and selection changed by a layout operation </summary>
internal sealed class ObjectWorkspaceHistoryChange
{
    public IReadOnlyList<ObjectLayoutHistoryChange> Layouts { get; }
    public ObjectWorkspaceHistoryState Before { get; }
    public ObjectWorkspaceHistoryState After { get; }
    public bool SelectionChanged { get; }
    public WorkspaceContentChange Standalone { get; }
    private readonly HashSet<Guid> _changedEnabledIds;
    private readonly bool _creationChanged;
    private readonly bool _enabledOrderChanged;
    public bool HasChange => Layouts.Count > 0 || SelectionChanged || Standalone.HasChange;

    private ObjectWorkspaceHistoryChange(
        IReadOnlyList<ObjectLayoutHistoryChange> layouts,
        ObjectWorkspaceHistoryState before,
        ObjectWorkspaceHistoryState after,
        bool selectionChanged,
        WorkspaceContentChange standalone)
    {
        Layouts          = layouts;
        Before           = before;
        After            = after;
        SelectionChanged = selectionChanged;
        Standalone       = standalone;

        _changedEnabledIds = before.EnabledLayoutIds.ToHashSet();
        _changedEnabledIds.SymmetricExceptWith(after.EnabledLayoutIds);
        _creationChanged = before.CreationLayoutId != after.CreationLayoutId;
        _enabledOrderChanged = !before.EnabledLayoutIds.Where(id => !_changedEnabledIds.Contains(id))
            .SequenceEqual(after.EnabledLayoutIds.Where(id => !_changedEnabledIds.Contains(id)));
    }

    public static ObjectWorkspaceHistoryChange Build(ObjectWorkspaceHistoryState before, ObjectWorkspaceHistoryState after)
    {
        var remaining = after.Layouts.Select(static (layout, index) => (Layout: layout, Index: index))
            .ToDictionary(static entry => entry.Layout.Id);
        List<ObjectLayoutHistoryChange> layouts = [];
        for (int i = 0; i < before.Layouts.Count; ++i)
        {
            var previous = before.Layouts[i];
            remaining.Remove(previous.Id, out var current);

            if (ObjectLayoutHistoryChange.Between(previous, current.Layout, i, current.Layout is null ? -1 : current.Index) is { } change)
                layouts.Add(change);
        }

        foreach (var (layout, index) in remaining.Values)
            layouts.Add(ObjectLayoutHistoryChange.Between(null, layout, -1, index)!);

        bool selection = before.CreationLayoutId != after.CreationLayoutId || !before.EnabledLayoutIds.SequenceEqual(after.EnabledLayoutIds);
        var standalone = WorkspaceContentChange.Between(before.Standalone, after.Standalone);
        ObjectWorkspaceHistoryState Retain(ObjectWorkspaceHistoryState state)
            => state with
            {
                Layouts = [],
                Standalone = standalone.Apply(state.Standalone, ObjectSceneContent.Empty),
                EnabledLayoutIds = selection ? state.EnabledLayoutIds : [],
                CreationLayoutId = selection ? state.CreationLayoutId : null,
            };
        return new ObjectWorkspaceHistoryChange(layouts.ToImmutableArray(), Retain(before), Retain(after), selection, standalone);
    }

    public ObjectWorkspaceHistoryChange Reverse()
        => new(Layouts.Reverse().Select(static change => change.Reverse()).ToImmutableArray(), After, Before, SelectionChanged, Standalone);

    public SceneHistoryResult Resolve(ObjectWorkspaceHistoryState current, IReadOnlyDictionary<Guid, long>? revisionFloors,
        out ObjectWorkspaceHistoryState? result)
    {
        result = null;

        if (SelectionChanged && (_creationChanged && current.CreationLayoutId != Before.CreationLayoutId
            || _changedEnabledIds.Any(id => current.EnabledLayoutIds.Contains(id) != Before.EnabledLayoutIds.Contains(id))
            || _enabledOrderChanged && !current.EnabledLayoutIds.SequenceEqual(Before.EnabledLayoutIds)))
        {
            return SceneHistoryResult.Conflict("Enabled layouts or the creation destination changed externally.");
        }

        if (!Standalone.Matches(current.Standalone, Before.Standalone))
        {
            return SceneHistoryResult.Conflict("Standalone objects or folders changed externally.");
        }

        OrderedDictionary<Guid, ObjectLayoutSnapshot> layouts = new(current.Layouts.Count);
        foreach (var layout in current.Layouts)
            layouts.Add(layout.Id, layout);

        List<(ObjectLayoutSnapshot Layout, int Index)> restored = [];
        foreach (var change in Layouts)
        {
            layouts.TryGetValue(change.Id, out var saved);

            if (!change.Matches(saved))
                return SceneHistoryResult.Conflict($"Layout \"{(change.After ?? change.Before)!.Name}\" changed, was removed, or was replaced externally.");

            var next = change.Restore(saved, revisionFloors?.GetValueOrDefault(change.Id) ?? 0);

            if (next is null)
                layouts.Remove(change.Id);
            else if (saved is null)
                restored.Add((next, change.AfterIndex));
            else
                layouts[change.Id] = next;
        }

        foreach (var (layout, index) in restored.OrderBy(static entry => entry.Index))
            layouts.Insert(Math.Min(index, layouts.Count), layout.Id, layout);

        GetSelection(current, out IReadOnlyList<Guid> enabled, out Guid? creation);

        if (enabled.Any(id => !layouts.ContainsKey(id)))
            return SceneHistoryResult.Conflict("A layout required by this action no longer exists.");

        if (creation.HasValue && !enabled.Contains(creation.Value))
        {
            return SceneHistoryResult.Conflict("The current creation destination requires this layout to stay enabled.");
        }

        result = new(layouts.Values.ToImmutableArray(), Standalone.Apply(After.Standalone, current.Standalone), enabled, creation);
        return SceneHistoryResult.Success;
    }

    private void GetSelection(ObjectWorkspaceHistoryState current, out IReadOnlyList<Guid> enabled, out Guid? creation)
    {
        creation = _creationChanged ? After.CreationLayoutId : current.CreationLayoutId;

        if (_enabledOrderChanged)
        {
            enabled = After.EnabledLayoutIds;
            return;
        }

        if (_changedEnabledIds.Count == 0)
        {
            enabled = current.EnabledLayoutIds;
            return;
        }

        List<Guid> ids = current.EnabledLayoutIds.Where(id => !_changedEnabledIds.Contains(id)).ToList();
        for (int index = 0; index < After.EnabledLayoutIds.Count; ++index)
        {
            Guid id = After.EnabledLayoutIds[index];

            if (!_changedEnabledIds.Contains(id))
            {
                continue;
            }

            int insertion = ids.Count;
            for (int next = index + 1; next < After.EnabledLayoutIds.Count; ++next)
            {
                int neighbor = ids.IndexOf(After.EnabledLayoutIds[next]);

                if (neighbor >= 0)
                {
                    insertion = neighbor;
                    break;
                }
            }

            ids.Insert(insertion, id);
        }

        enabled = ids;
    }
}
