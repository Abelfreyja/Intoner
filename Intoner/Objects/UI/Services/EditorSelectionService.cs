using Intoner.Objects.Models;
using Intoner.Objects.Runtime;
using Intoner.Scene;

namespace Intoner.Objects.UI.Services;

internal enum EditorSelectionRole
{
    None,
    Secondary,
    Primary,
}

internal readonly record struct SelectionRestoreContext(ISceneItemService Items, IObjectSceneView Scene);

/// <summary> connects an ordered selection to editor history </summary>
internal interface IEditorSelection
{
    /// <summary> raised after the selection changes </summary>
    event Action? Changed;

    /// <summary> number of selected entries </summary>
    int Count { get; }

    /// <summary> clears the current selection and publishes the change </summary>
    bool TryClear();

    /// <summary> clears the previous selection when another one becomes active </summary>
    void ClearSilently();

    /// <summary> captures the selected ids in order </summary>
    SceneSelectionSnapshot Capture();

    /// <summary> selects the entries of this kind in a paste or prefab placement, if any </summary>
    SceneSelectionSnapshot ForPlacement(Guid? layoutId, ObjectSceneContent content);

    /// <summary> restores a matching snapshot, filtering unavailable entries during history replay </summary>
    bool TryRestore(SceneSelectionSnapshot snapshot, SelectionRestoreContext? context);
}

internal sealed class EditorSelectionService
{
    private readonly IEditorSelection[] _selections;
    private IEditorSelection? _active;

    public SceneItemSelection Items { get; } = new();
    public SceneEnvironmentSelection Environments { get; } = new();
    public int Revision { get; private set; } = 1;

    public event Action? Changed;

    public EditorSelectionService()
    {
        _selections = [Items, Environments];
        foreach (var selection in _selections)
            selection.Changed += () => OnChanged(selection);
    }

    public SceneSelectionSnapshot Capture()
        => _active is { Count: > 0 } ? _active.Capture() : SceneSelectionSnapshot.Empty;

    public SceneSelectionSnapshot ForPlacement(Guid? layoutId, ObjectSceneContent content)
    {
        foreach (var selection in _selections)
        {
            var snapshot = selection.ForPlacement(layoutId, content);

            if (snapshot != SceneSelectionSnapshot.Empty)
                return snapshot;
        }

        return SceneSelectionSnapshot.Empty;
    }

    public bool TryClear()
        => _active?.TryClear() == true;

    public void Apply(SceneSelectionSnapshot snapshot, SelectionRestoreContext? context = null)
    {
        foreach (var selection in _selections)
        {
            if (!selection.TryRestore(snapshot, context))
                continue;

            if (selection.Count == 0)
                TryClear();

            return;
        }

        TryClear();
    }

    private void OnChanged(IEditorSelection selection)
    {
        if (!ReferenceEquals(selection, _active))
            _active?.ClearSilently();

        _active = selection;
        ++Revision;
        Changed?.Invoke();
    }
}

internal sealed class SceneItemSelection : OrderedSelection<Guid>, IEditorSelection
{
    private EditorSceneGroups _groups = EditorSceneGroups.Empty;

    public SceneSelectionSnapshot Capture()
        => SceneSelectionSnapshot.ForItems(Ids);

    public SceneSelectionSnapshot ForPlacement(Guid? layoutId, ObjectSceneContent content)
        => content.Objects.Count == 0 && content.Groups.Count == 0 ? SceneSelectionSnapshot.Empty
            : SceneSelectionSnapshot.ForItems(content.Objects.Where(static item => !item.Locked && item.GroupId is null)
                .Select(static item => item.Id).Concat(content.Groups.Where(static group => !group.Locked).Select(static group => group.Id)));

    public bool TryRestore(SceneSelectionSnapshot snapshot, SelectionRestoreContext? context)
    {
        if (snapshot is not SceneSelectionSnapshot.Items { Ids: var ids })
            return false;

        if (context is { } history)
        {
            var items = history.Items.GetPlacedItemsById();
            TryReplace(ids.Where(id => IsSelectable(items, id)));
        }
        else
        {
            TryReplace(ids);
        }

        return true;
    }

    public static bool IsSelectable(IReadOnlyDictionary<Guid, SceneItemSnapshot> items, Guid id)
        => items.TryGetValue(id, out var item) && !item.Locked;

    public void UpdateGroups(EditorSceneGroups groups)
    {
        _groups = groups;
        TryPrune(this, static (selection, id) => !selection._groups.TryGetOwner(id, out Guid owner) || !selection.Contains(owner));
    }

    public Guid ResolveWorldSelectionId(Guid id)
        => _groups.TryGetOwner(id, out Guid owner) ? owner : id;

    public override bool Includes(Guid id) => GetRole(id) != EditorSelectionRole.None;

    public EditorSelectionRole GetRole(Guid id)
    {
        if (Count == 0)
            return EditorSelectionRole.None;

        if (!Contains(id))
        {
            if (!_groups.TryGetOwner(id, out Guid owner) || !Contains(owner))
                return EditorSelectionRole.None;

            id = owner;
        }

        return id == Primary ? EditorSelectionRole.Primary : EditorSelectionRole.Secondary;
    }

    private protected override void RemoveConflicts(Guid id)
    {
        if (_groups.Items.Count == 0)
            return;

        if (_groups.TryGetOwner(id, out Guid owner))
        {
            Exclude(owner);
            return;
        }

        var members = _groups.Members(id);
        for (int i = 0; i < members.Count; ++i)
            Exclude(members[i].Id);
    }
}
