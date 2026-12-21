using Intoner.Logging;
using Microsoft.Extensions.Logging;

namespace Intoner.Scene;

/// <summary> coordinates checked scene item mutations and cross domain rollback </summary>
internal sealed class SceneItemMutationCoordinator
{
    private readonly ILogger _logger;
    private readonly SceneItemDomains _domains;

    public SceneItemMutationCoordinator(ILogger logger, SceneItemDomains domains)
    {
        _logger = logger;
        _domains = domains;
    }

    public bool TryGetManipulation(
        SceneItemSnapshot snapshot,
        out SceneItemManipulationPolicy manipulation)
    {
        if (_domains.TryResolve(snapshot, out ISceneItemDomain domain))
        {
            manipulation = domain.Manipulation;
            return true;
        }

        manipulation = null!;
        return false;
    }

    public SceneMutationStatus UpdateMany(
        IReadOnlyList<SceneItemSnapshot> snapshots,
        out IReadOnlyList<SceneItemSnapshot> appliedSnapshots)
    {
        appliedSnapshots = [];
        if (snapshots.Count == 0)
        {
            return SceneMutationStatus.Applied;
        }

        if (!TryBuildUpdateChanges(snapshots, out IReadOnlyList<SceneItemSnapshotChange> changes))
        {
            return SceneMutationStatus.Rejected;
        }

        IReadOnlyList<SceneItemSnapshot> resolvedSnapshots = [];
        SceneMutationStatus status = ApplyChanges(
            changes,
            () => TryResolvePlacedItems(snapshots, out resolvedSnapshots));
        if (status.IsApplied())
        {
            appliedSnapshots = resolvedSnapshots;
        }

        return status;
    }

    public SceneMutationStatus ApplyChanges(IReadOnlyList<SceneItemSnapshotChange> changes)
        => ApplyChangesCore(changes, null, stored: false);

    public SceneMutationStatus ApplyChanges(
        IReadOnlyList<SceneItemSnapshotChange> changes,
        Func<bool> commit)
        => ApplyChangesCore(changes, () => commit() ? SceneMutationStatus.Applied : SceneMutationStatus.Rejected, stored: false);

    public SceneMutationStatus ApplyChanges<TDomain>(
        IReadOnlyList<SceneItemSnapshotChange> changes,
        Func<TDomain?, IReadOnlyList<SceneItemSnapshotChange>, SceneMutationStatus> commit, bool stored)
        where TDomain : class, ISceneItemDomain
    {
        TDomain? domain = _domains.All.OfType<TDomain>().SingleOrDefault();
        if (stored && domain is null)
            return SceneMutationStatus.Rejected;

        DomainChangeBatch? batch = domain is null ? null : new(domain);
        return ApplyChangesCore(changes, () => commit(domain, batch?.Changes ?? []), stored, batch);
    }

    public SceneMutationStatus ApplyStoredChanges(IReadOnlyList<SceneItemSnapshotChange> changes, Func<bool>? commit = null)
        => ApplyChangesCore(changes, commit is null ? null : () => commit() ? SceneMutationStatus.Applied : SceneMutationStatus.Rejected,
            stored: true);

    private SceneMutationStatus ApplyChangesCore(IReadOnlyList<SceneItemSnapshotChange> changes,
        Func<SceneMutationStatus>? commit, bool stored, DomainChangeBatch? commitBatch = null)
    {
        if (!TryBuildChangeBatches(changes, stored, commitBatch, out IReadOnlyList<DomainChangeBatch> batches))
        {
            return SceneMutationStatus.Rejected;
        }

        SceneMutationStatus result = SceneMutationStatus.Applied;
        for (int index = 0; index < batches.Count; ++index)
        {
            DomainChangeBatch batch = batches[index];
            SceneMutationStatus status = ApplyBatch(batch.Domain, batch.Changes, stored);
            if (!status.IsApplied())
            {
                return Recover(status, status == SceneMutationStatus.RecoveryRequired ? index + 1 : index);
            }

            result = result.MergeApplied(status);
        }

        SceneMutationStatus committed = Commit(commit);
        return committed.IsApplied() ? result.MergeApplied(committed) : Recover(committed, batches.Count);

        SceneMutationStatus Recover(SceneMutationStatus failure, int appliedCount)
        {
            for (int index = appliedCount - 1; index >= 0; --index)
            {
                DomainChangeBatch batch = batches[index];
                if (!ApplyBatch(batch.Domain, SceneItemHistoryChanges.Reverse(batch.Changes), stored).IsFullyApplied())
                {
                    DiagnosticLog.Write(_logger, LogLevel.Error, null, "could not roll back scene items in domain {DomainType}", batch.Domain.GetType().Name);
                    failure = SceneMutationStatus.RecoveryRequired;
                }
            }

            return failure;
        }
    }

    public SceneMutationStatus DuplicateMany(
        IReadOnlyList<SceneItemSnapshot> snapshots,
        out IReadOnlyList<SceneItemSnapshot> duplicates)
    {
        duplicates = [];
        if (snapshots.Count == 0)
        {
            return SceneMutationStatus.Applied;
        }

        if (!TryBuildInputBatches(
                snapshots,
                out IReadOnlyList<DomainInputBatch> batches,
                out Dictionary<Guid, SceneItemOwnership> assignedItems))
        {
            return SceneMutationStatus.Rejected;
        }

        var ordered = new SceneItemSnapshot[snapshots.Count];
        foreach (DomainInputBatch batch in batches)
        {
            if (!TryCreateDuplicates(batch, out IReadOnlyList<SceneItemSnapshot> batchDuplicates)
                || !TryAssignDuplicates(batch, batchDuplicates, assignedItems, ordered))
            {
                return SceneMutationStatus.Rejected;
            }
        }

        SceneItemSnapshotChange[] changes = ordered
            .Select(static snapshot => new SceneItemSnapshotChange(null, snapshot))
            .ToArray();
        IReadOnlyList<SceneItemSnapshot> resolvedDuplicates = [];
        SceneMutationStatus status = ApplyChanges(
            changes,
            () => TryResolvePlacedItems(ordered, out resolvedDuplicates));
        if (status.IsApplied())
        {
            duplicates = resolvedDuplicates;
        }

        return status;
    }

    private SceneMutationStatus ApplyBatch(ISceneItemDomain domain, IReadOnlyList<SceneItemSnapshotChange> changes, bool stored)
    {
        try
        {
            return stored ? domain.ApplyStoredChanges(changes) : domain.ApplyChanges(changes);
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write(_logger, LogLevel.Error, ex, "scene item change failed in domain {DomainType}", domain.GetType().Name);
            return SceneMutationStatus.RecoveryRequired;
        }
    }

    private SceneMutationStatus Commit(Func<SceneMutationStatus>? commit)
    {
        try
        {
            return commit?.Invoke() ?? SceneMutationStatus.Applied;
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write(() => _logger.LogError(ex, "scene item transaction commit failed"));
            return SceneMutationStatus.RecoveryRequired;
        }
    }

    private bool TryBuildUpdateChanges(
        IReadOnlyList<SceneItemSnapshot> snapshots,
        out IReadOnlyList<SceneItemSnapshotChange> changes)
    {
        changes = [];
        if (!TryResolveInputs(snapshots, out SceneItemOwnership[] currentItems, out _))
        {
            return false;
        }

        var result = new SceneItemSnapshotChange[snapshots.Count];
        for (int index = 0; index < snapshots.Count; ++index)
        {
            result[index] = new SceneItemSnapshotChange(currentItems[index].Snapshot, snapshots[index]);
        }

        changes = result;
        return true;
    }

    private bool TryBuildInputBatches(
        IReadOnlyList<SceneItemSnapshot> snapshots,
        out IReadOnlyList<DomainInputBatch> batches,
        out Dictionary<Guid, SceneItemOwnership> assignedItems)
    {
        batches = [];
        if (!TryResolveInputs(snapshots, out SceneItemOwnership[] currentItems, out assignedItems))
        {
            return false;
        }

        var result = new List<DomainInputBatch>();
        var byDomain = new Dictionary<ISceneItemDomain, DomainInputBatch>(ReferenceEqualityComparer.Instance);
        for (int index = 0; index < snapshots.Count; ++index)
        {
            SceneItemOwnership current = currentItems[index];
            ISceneItemDomain domain = current.Domain;

            if (!byDomain.TryGetValue(domain, out DomainInputBatch? batch))
            {
                batch = new DomainInputBatch(domain);
                byDomain.Add(domain, batch);
                result.Add(batch);
            }

            batch.Snapshots.Add(current.Snapshot);
            batch.InputIndices.Add(index);
        }

        batches = result;
        return true;
    }

    private bool TryBuildChangeBatches(
        IReadOnlyList<SceneItemSnapshotChange> changes,
        bool stored,
        DomainChangeBatch? commitBatch,
        out IReadOnlyList<DomainChangeBatch> batches)
    {
        batches = [];

        if (stored && changes.Count == 0)
            return true;

        bool captured = stored
            ? _domains.TryCaptureStoredItems(out Dictionary<Guid, SceneItemOwnership> placedItems)
            : _domains.TryCapturePlacedItems(out placedItems);

        if (!captured)
        {
            return false;
        }

        var result = new List<DomainChangeBatch>();
        foreach (SceneItemSnapshotChange change in changes)
        {
            if (!change.HasChange)
            {
                continue;
            }

            if (!_domains.TryResolve(change, out ISceneItemDomain domain))
            {
                return false;
            }

            SceneItemSnapshot candidate = change.After ?? change.Before!;
            if (candidate.Id == Guid.Empty
                || change.Before is { } before && before.Id != candidate.Id
                || change.After is { } after && after.Id != candidate.Id)
            {
                return false;
            }

            if (change.Before is null)
            {
                if (!placedItems.TryAdd(candidate.Id, new SceneItemOwnership(domain, change.After!)))
                {
                    return false;
                }
            }
            else if (!placedItems.TryGetValue(candidate.Id, out SceneItemOwnership current)
                     || !ReferenceEquals(current.Domain, domain)
                     || !Equals(current.Snapshot, change.Before))
            {
                return false;
            }
            else if (change.After is null)
            {
                _ = placedItems.Remove(candidate.Id);
            }
            else
            {
                placedItems[candidate.Id] = new SceneItemOwnership(domain, change.After);
            }

            if (commitBatch is not null && ReferenceEquals(domain, commitBatch.Domain))
            {
                commitBatch.Changes.Add(change);
                continue;
            }

            DomainChangeBatch? batch = result.Count > 0 ? result[^1] : null;
            if (batch is null || !ReferenceEquals(batch.Domain, domain))
            {
                batch = new DomainChangeBatch(domain);
                result.Add(batch);
            }

            batch.Changes.Add(change);
        }

        batches = result;
        return true;
    }

    private bool TryResolvePlacedItems(
        IReadOnlyList<SceneItemSnapshot> requested,
        out IReadOnlyList<SceneItemSnapshot> resolved)
    {
        resolved = [];
        if (!TryResolveInputs(requested, out SceneItemOwnership[] currentItems, out _))
        {
            return false;
        }

        var result = new SceneItemSnapshot[requested.Count];
        for (int index = 0; index < requested.Count; ++index)
        {
            result[index] = currentItems[index].Snapshot;
        }

        resolved = result;
        return true;
    }

    private bool TryResolveInputs(
        IReadOnlyList<SceneItemSnapshot> requested,
        out SceneItemOwnership[] currentItems,
        out Dictionary<Guid, SceneItemOwnership> currentById)
    {
        currentItems = [];
        if (!_domains.TryCapturePlacedItems(out currentById))
        {
            return false;
        }

        var result = new SceneItemOwnership[requested.Count];
        var requestedIds = new HashSet<Guid>();
        for (int index = 0; index < requested.Count; ++index)
        {
            SceneItemSnapshot item = requested[index];
            if (item.Id == Guid.Empty
                || !requestedIds.Add(item.Id)
                || !_domains.TryResolve(item, out ISceneItemDomain domain)
                || !currentById.TryGetValue(item.Id, out SceneItemOwnership current)
                || !ReferenceEquals(current.Domain, domain))
            {
                return false;
            }

            result[index] = current;
        }

        currentItems = result;
        return true;
    }

    private bool TryCreateDuplicates(
        DomainInputBatch batch,
        out IReadOnlyList<SceneItemSnapshot> duplicates)
    {
        try
        {
            return batch.Domain.TryCreateDuplicates(batch.Snapshots, out duplicates);
        }
        catch (Exception ex)
        {
            DiagnosticLog.Write(_logger, LogLevel.Error, ex, "scene item duplicate preparation failed in domain {DomainType}", batch.Domain.GetType().Name);
            duplicates = [];
            return false;
        }
    }

    private static bool TryAssignDuplicates(
        DomainInputBatch batch,
        IReadOnlyList<SceneItemSnapshot> duplicates,
        Dictionary<Guid, SceneItemOwnership> assignedItems,
        SceneItemSnapshot[] ordered)
    {
        if (duplicates.Count != batch.Snapshots.Count)
        {
            return false;
        }

        for (int index = 0; index < duplicates.Count; ++index)
        {
            SceneItemSnapshot duplicate = duplicates[index];
            if (duplicate.Id == Guid.Empty
                || !batch.Domain.CanHandle(duplicate)
                || !assignedItems.TryAdd(duplicate.Id, new SceneItemOwnership(batch.Domain, duplicate)))
            {
                return false;
            }

            ordered[batch.InputIndices[index]] = duplicate;
        }

        return true;
    }

    private sealed class DomainInputBatch(ISceneItemDomain domain)
    {
        public ISceneItemDomain Domain { get; } = domain;
        public List<SceneItemSnapshot> Snapshots { get; } = [];
        public List<int> InputIndices { get; } = [];
    }

    private sealed class DomainChangeBatch(ISceneItemDomain domain)
    {
        public ISceneItemDomain Domain { get; } = domain;
        public List<SceneItemSnapshotChange> Changes { get; } = [];
    }
}
