using Intoner.Objects.Models;
using Intoner.Objects.Runtime;
using Intoner.Objects.UI.Components;
using Intoner.Scene;
using System.Collections.Immutable;

namespace Intoner.Objects.UI.Services;

internal sealed class SceneEnvironmentSelection : OrderedSelection<(Guid? LayoutId, Guid Id)>, IEditorSelection
{
    private EnvironmentSelection? _resolved;

    public SceneEnvironmentSelection()
        => Changed += () => _resolved = null;

    public override void ClearSilently()
    {
        _resolved = null;
        base.ClearSilently();
    }

    public SceneSelectionSnapshot Capture()
        => SceneSelectionSnapshot.ForEnvironments(Ids);

    public SceneSelectionSnapshot ForPlacement(Guid? layoutId, ObjectSceneContent content)
        => content.Environments.IsEmpty ? SceneSelectionSnapshot.Empty
            : SceneSelectionSnapshot.ForEnvironments(content.Environments.Where(static entry => !entry.Locked)
                .Select(entry => (layoutId, entry.Id)));

    public bool TryRestore(SceneSelectionSnapshot snapshot, SelectionRestoreContext? context)
    {
        if (snapshot is not SceneSelectionSnapshot.Environments { Ids: var ids })
            return false;

        var visible = context is { } history ? new EnvironmentSelection(ids, history.Scene.GetPlacedEnvironments) : null;
        TryReplace(visible is null || visible.Entries.Length == ids.Length ? ids : visible.Entries.Select(static edit => edit.Key));
        return true;
    }

    public EnvironmentSelection Resolve(IObjectSceneView scene, bool prune = false)
    {
        if (Count == 0)
            return EnvironmentSelection.Empty;

        if (_resolved is null || !_resolved.IsCurrent(scene))
            _resolved = new(Ids, scene.GetPlacedEnvironments);

        var current = _resolved;

        if (prune && current.Entries.Length != Count && TryPrune(current, static (selection, row) => selection.Contains(row)))
            return Resolve(scene);

        return current.Complete;
    }
}

internal sealed class EnvironmentSelection
{
    public static readonly EnvironmentSelection Empty = new();

    private readonly Dictionary<Guid, ImmutableArray<SceneEnvironment>> _owners = [];
    private readonly Dictionary<(Guid? LayoutId, Guid Id), SceneEnvironment?> _rows = [];

    public ImmutableArray<SceneEnvironmentEdit> Entries { get; } = [];
    private bool HasMissing { get; }
    public EnvironmentSelection Complete => HasMissing ? Empty : this;
    public string? RowColor { get; }
    public bool? Enabled { get; } = false;
    public bool EnableOnToggle => Enabled != true;

    private EnvironmentSelection() { }

    public EnvironmentSelection(
        IReadOnlyList<(Guid? LayoutId, Guid Id)> rows,
        Func<Guid?, ImmutableArray<SceneEnvironment>> readOwner)
    {
        _rows.EnsureCapacity(rows.Count);
        foreach (var row in rows)
        {
            _rows.TryAdd(row, null);
            Guid owner = row.LayoutId.GetValueOrDefault();
            if (!_owners.ContainsKey(owner))
                _owners.Add(owner, readOwner(row.LayoutId));
        }

        foreach (var (owner, presets) in _owners)
        {
            Guid? layoutId = owner == Guid.Empty ? null : owner;
            foreach (var preset in presets.AsSpan())
                if (_rows.ContainsKey((layoutId, preset.Id)))
                    _rows[(layoutId, preset.Id)] = preset;
        }

        var entries = ImmutableArray.CreateBuilder<SceneEnvironmentEdit>(rows.Count);
        int enabled = 0;
        foreach (var row in rows)
        {
            if (_rows[row] is not { } entry)
            {
                HasMissing = true;
                continue;
            }

            if (entry.Locked)
                continue;

            entries.Add(new(row.LayoutId, entry, entry));
            if (entry.Enabled)
                ++enabled;
        }

        RowColor = InspectorSelection.TryGet(entries, static edit => edit.Before.RowColor ?? string.Empty, out var color) ? color : null;
        Entries = entries.DrainToImmutable();
        Enabled = enabled == 0 || enabled == Entries.Length ? enabled != 0 : null;
    }

    public bool Contains((Guid? LayoutId, Guid Id) row)
        => _rows.GetValueOrDefault(row) is { Locked: false };

    public bool IsCurrent(IObjectSceneView scene)
    {
        foreach (var (owner, entries) in _owners)
            if (scene.GetPlacedEnvironments(owner == Guid.Empty ? null : owner) != entries)
                return false;

        return true;
    }
}
