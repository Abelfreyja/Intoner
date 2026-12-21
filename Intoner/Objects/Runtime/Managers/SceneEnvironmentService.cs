using Intoner.Objects.Models;
using Intoner.Objects.Runtime;
using System.Collections.Immutable;

namespace Intoner.Scene;

/// <summary> edits environments while in saved layouts and unassigned state </summary>
internal interface ISceneEnvironmentService
{
    /// <summary> gets the entries for a saved layout, or unassigned when the layout id is null </summary>
    ImmutableArray<SceneEnvironment> GetEntries(Guid? layoutId);

    /// <summary> returns the saved entry, or null if its destination is unavailable or the write fails </summary>
    SceneEnvironment? Add(Guid? layoutId, SceneLocationScope location, SceneSelectionSnapshot? previousSelection = null);

    /// <summary> validates and saves the selected environments in one history action </summary>
    /// <returns> true when the edits were accepted, including when all entries already match </returns>
    bool TryUpdate(IReadOnlyList<SceneEnvironmentEdit> edits);

    /// <summary> changes only the locations of the selected environments </summary>
    bool TryChangeLocations(IReadOnlyList<SceneEnvironmentEdit> edits);

    /// <summary> enables or disables the selected environments, skipping locked ones </summary>
    bool TrySetEnabled(IReadOnlyList<SceneEnvironmentEdit> selection, bool enabled);

    /// <summary> changes the lock state and records the editor selection for undo and redo </summary>
    bool TrySetLocked(IReadOnlyList<SceneEnvironmentEdit> targets, bool locked, SceneSelectionSnapshot selection);
}

internal sealed class SceneEnvironmentService(
    IObjectPersistenceState workspace,
    ObjectStateLock stateLock,
    ISceneHistoryManager history) : ISceneEnvironmentService
{
    private readonly Lock _stateLock = stateLock.Value;

    public ImmutableArray<SceneEnvironment> GetEntries(Guid? layoutId)
        => workspace.GetEnvironments(layoutId, includeDisabledLayouts: true);

    public SceneEnvironment? Add(Guid? layoutId, SceneLocationScope location, SceneSelectionSnapshot? previousSelection = null)
    {
        if (!location.IsValid)
            return null;

        lock (_stateLock)
        {
            if (!workspace.HasStoredOwner(layoutId))
                return null;

            ImmutableArray<SceneEnvironment> entries = GetEntries(layoutId);
            SceneCreationContext captured = SceneCreationContext.FromScope(location.Normalize(), string.Empty);
            var entry = new SceneEnvironment(Guid.NewGuid(), captured).PrepareForInsertion(entries);
            var change = SceneEnvironmentChanges.Between(layoutId, entries, entries.Add(entry));
            ISceneHistoryAction action = new SceneEditHistoryAction(workspace, [change], "Add Environment", SceneHistoryKind.Create);

            if (previousSelection is not null)
                action = new SelectionHistoryAction(action, SceneSelectionSnapshot.ForEnvironments([(layoutId, entry.Id)]), previousSelection);

            return history.Apply(action) ? entry : null;
        }
    }

    public bool TryUpdate(IReadOnlyList<SceneEnvironmentEdit> edits)
        => ApplyEdits(edits, EnvironmentEditKind.Settings);

    public bool TryChangeLocations(IReadOnlyList<SceneEnvironmentEdit> edits)
        => ApplyEdits(edits, EnvironmentEditKind.Location);

    public bool TrySetEnabled(IReadOnlyList<SceneEnvironmentEdit> selection, bool enabled)
        => ApplyEdits(selection, enabled ? EnvironmentEditKind.Enable : EnvironmentEditKind.Disable);

    public bool TrySetLocked(IReadOnlyList<SceneEnvironmentEdit> targets, bool locked, SceneSelectionSnapshot selection)
        => ApplyEdits(targets, locked ? EnvironmentEditKind.Lock : EnvironmentEditKind.Unlock, selection);

    private bool ApplyEdits(IReadOnlyList<SceneEnvironmentEdit> edits, EnvironmentEditKind kind, SceneSelectionSnapshot? selection = null)
    {
        lock (_stateLock)
        {
            List<SceneLayoutChange> changes = [];
            foreach (IGrouping<Guid?, SceneEnvironmentEdit> owner in edits.GroupBy(static edit => edit.LayoutId))
            {
                SceneEnvironmentChanges? delta = SceneEnvironmentChanges.ForEdits(GetEntries(owner.Key), owner, kind);

                if (delta is null)
                    return false;

                if (!delta.IsEmpty)
                    changes.Add(delta);
            }

            if (changes.Count == 0)
                return true;

            string noun = edits.Count > 1 ? "Environments" : "Environment";
            (string verb, SceneHistoryKind historyKind) = kind switch
            {
                EnvironmentEditKind.Lock => ("Lock", SceneHistoryKind.Organization),
                EnvironmentEditKind.Unlock => ("Unlock", SceneHistoryKind.Organization),
                _ => ("Edit", SceneHistoryKind.Appearance),
            };
            ISceneHistoryAction action = new SceneEditHistoryAction(workspace, changes, $"{verb} {noun}", historyKind);

            return history.Apply(SelectionHistoryAction.Attach(action, selection, selection));
        }
    }
}
