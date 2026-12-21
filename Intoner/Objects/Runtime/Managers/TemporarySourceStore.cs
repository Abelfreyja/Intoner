using Intoner.Objects.Models;
using Intoner.Objects.Utils;
using Intoner.Scene;
using System.Collections.Immutable;

namespace Intoner.Objects.Runtime;

/// <summary>owns temporary source identity, sessions, revisions, and desired state</summary>
internal interface ITemporarySourceStore
{
    /// <summary> gets the version of the complete active source set </summary>
    long Revision { get; }

    /// <summary> gets environments in source key order, reusing the snapshot until the environments change </summary>
    ImmutableArray<ImmutableArray<SceneEnvironment>> GetEnvironmentSources();

    /// <summary> gets immutable snapshots for all active temporary sources </summary>
    IReadOnlyList<ObjectTemporarySourceSnapshot> GetSources();

    /// <summary> tries to get one active temporary source </summary>
    bool TryGetSource(string sourceKey, out ObjectTemporarySourceSnapshot source);

    /// <summary> gets the authoritative revision for an active source or removed source tombstone </summary>
    long GetRevision(string sourceKey);

    /// <summary>replaces a complete source and allows a new session to replace the previous session</summary>
    ObjectTemporaryMutationResult TryReplace(ObjectTemporarySourceSnapshot source,
        out ObjectTemporarySourceSnapshot? previousSource, ObjectTemporarySourceSnapshot? expected = null);

    /// <summary> removes one source and retains its revision tombstone </summary>
    ObjectTemporaryMutationResult TryRemove(
        string sourceKey,
        Guid sessionId,
        long revision,
        out ObjectTemporarySourceSnapshot? removedSource);
}

internal sealed class TemporarySourceStore : ITemporarySourceStore
{
    internal const int MaximumRemovedSourceTombstones = 4096;

    private readonly Lock _stateLock;
    private long _revision;
    private IReadOnlyList<ObjectTemporarySourceSnapshot>? _sourceSnapshots;
    private readonly Dictionary<string, ObjectTemporarySourceSnapshot> _sources = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ObjectTemporarySourceState> _removedSourceStates = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<(string SourceKey, ObjectTemporarySourceState State)> _removedSourceOrder = new();
    private ImmutableArray<ImmutableArray<SceneEnvironment>> _environmentSources = [];

    public TemporarySourceStore(ObjectStateLock stateLock)
    {
        _stateLock = stateLock.Value;
    }

    public long Revision
    {
        get
        {
            lock (_stateLock)
            {
                return _revision;
            }
        }
    }

    public ImmutableArray<ImmutableArray<SceneEnvironment>> GetEnvironmentSources()
    {
        lock (_stateLock)
        {
            if (_environmentSources.IsDefault)
            {
                _environmentSources = _sources.Values
                    .Where(static source => !source.Environments.IsDefaultOrEmpty)
                    .OrderBy(static source => source.SourceKey, StringComparer.OrdinalIgnoreCase)
                    .Select(static source => source.Environments)
                    .ToImmutableArray();

                if (_environmentSources.IsEmpty)
                    _environmentSources = [];
            }

            return _environmentSources;
        }
    }

    public IReadOnlyList<ObjectTemporarySourceSnapshot> GetSources()
    {
        lock (_stateLock)
        {
            return _sourceSnapshots ??= _sources.Values
                .OrderBy(static source => source.UpdatedAtUtc)
                .ThenBy(static source => source.SourceKey, StringComparer.OrdinalIgnoreCase)
                .ToImmutableArray();
        }
    }

    public bool TryGetSource(string sourceKey, out ObjectTemporarySourceSnapshot source)
    {
        string normalizedSourceKey = TemporarySourceUtility.NormalizeKey(sourceKey);
        lock (_stateLock)
        {
            if (_sources.TryGetValue(normalizedSourceKey, out ObjectTemporarySourceSnapshot? resolved))
            {
                source = resolved;
                return true;
            }
        }

        source = null!;
        return false;
    }

    public long GetRevision(string sourceKey)
    {
        string normalizedSourceKey = TemporarySourceUtility.NormalizeKey(sourceKey);
        lock (_stateLock)
        {
            return ResolveState(normalizedSourceKey).Revision;
        }
    }

    public ObjectTemporaryMutationResult TryReplace(ObjectTemporarySourceSnapshot source,
        out ObjectTemporarySourceSnapshot? previousSource, ObjectTemporarySourceSnapshot? expected = null)
    {
        string sourceKey = TemporarySourceUtility.NormalizeKey(source.SourceKey);
        lock (_stateLock)
        {
            ObjectTemporarySourceState current = ResolveState(sourceKey);
            previousSource = null;

            if (!TryValidateWrite(sourceKey, source.SessionId, source.Revision, current, expected is null, out ObjectTemporaryMutationResult error))
                return error;

            _sources.TryGetValue(sourceKey, out previousSource);

            if (source.SessionId == current.SessionId && source.Revision == current.Revision)
                return new(previousSource is null ? ObjectTemporaryMutationStatus.StaleRevision : ObjectTemporaryMutationStatus.AlreadyApplied, current.Revision);

            if (expected is not null && !ReferenceEquals(expected, previousSource))
                return new(previousSource is null ? ObjectTemporaryMutationStatus.ObjectNotFound : ObjectTemporaryMutationStatus.StaleRevision, current.Revision);

            _sources[sourceKey] = source with
            {
                SourceKey = sourceKey,
                Name = TemporarySourceUtility.ResolveName(previousSource?.Name, source.Name, sourceKey),
                UpdatedAtUtc = DateTime.UtcNow,
            };
            _removedSourceStates.Remove(sourceKey);
            SourcesChanged(previousSource, source);
            return new(ObjectTemporaryMutationStatus.Success, source.Revision);
        }
    }

    public ObjectTemporaryMutationResult TryRemove(
        string sourceKey,
        Guid sessionId,
        long revision,
        out ObjectTemporarySourceSnapshot? removedSource)
    {
        string normalizedSourceKey = TemporarySourceUtility.NormalizeKey(sourceKey);
        lock (_stateLock)
        {
            ObjectTemporarySourceState currentState = ResolveState(normalizedSourceKey);
            if (!TryValidateWrite(normalizedSourceKey, sessionId, revision, currentState, allowSessionReplacement: false, out ObjectTemporaryMutationResult error))
            {
                removedSource = null;
                return error;
            }

            if (!_sources.TryGetValue(normalizedSourceKey, out removedSource))
            {
                if (currentState.SessionId == sessionId && currentState.Revision == revision)
                {
                    return new ObjectTemporaryMutationResult(ObjectTemporaryMutationStatus.AlreadyApplied, revision);
                }

                return new ObjectTemporaryMutationResult(ObjectTemporaryMutationStatus.ObjectNotFound, currentState.Revision);
            }

            if (revision == currentState.Revision)
            {
                removedSource = null;
                return new ObjectTemporaryMutationResult(ObjectTemporaryMutationStatus.StaleRevision, currentState.Revision);
            }

            _sources.Remove(normalizedSourceKey);
            SourcesChanged(removedSource, null);
            RetainRemovedSourceState(
                normalizedSourceKey,
                new ObjectTemporarySourceState(sessionId, revision));
            return new ObjectTemporaryMutationResult(ObjectTemporaryMutationStatus.Success, revision);
        }
    }

    private void SourcesChanged(ObjectTemporarySourceSnapshot? previous, ObjectTemporarySourceSnapshot? current)
    {
        ++_revision;
        _sourceSnapshots = null;
        if (!SceneEnvironment.EntriesMatch(previous?.Environments ?? [], current?.Environments ?? []))
            _environmentSources = default;
    }

    private ObjectTemporarySourceState ResolveState(string sourceKey)
        => _sources.TryGetValue(sourceKey, out ObjectTemporarySourceSnapshot? source)
            ? new ObjectTemporarySourceState(source.SessionId, source.Revision)
            : _removedSourceStates.GetValueOrDefault(sourceKey);

    private static bool TryValidateWrite(
        string sourceKey,
        Guid sessionId,
        long revision,
        ObjectTemporarySourceState currentState,
        bool allowSessionReplacement,
        out ObjectTemporaryMutationResult error)
    {
        if (!TemporarySourceUtility.IsValidWrite(sourceKey, sessionId, revision))
        {
            error = new ObjectTemporaryMutationResult(ObjectTemporaryMutationStatus.InvalidSource, currentState.Revision);
            return false;
        }

        if (currentState.SessionId != Guid.Empty && sessionId != currentState.SessionId)
        {
            if (allowSessionReplacement)
            {
                error = default;
                return true;
            }

            error = new ObjectTemporaryMutationResult(ObjectTemporaryMutationStatus.SourceMismatch, currentState.Revision);
            return false;
        }

        if (revision < currentState.Revision)
        {
            error = new ObjectTemporaryMutationResult(ObjectTemporaryMutationStatus.StaleRevision, currentState.Revision);
            return false;
        }

        error = default;
        return true;
    }

    private void RetainRemovedSourceState(string sourceKey, ObjectTemporarySourceState state)
    {
        _removedSourceStates[sourceKey] = state;
        _removedSourceOrder.Enqueue((sourceKey, state));
        while (_removedSourceOrder.Count > MaximumRemovedSourceTombstones)
        {
            (string expiredSourceKey, ObjectTemporarySourceState expiredState) = _removedSourceOrder.Dequeue();
            if (_removedSourceStates.TryGetValue(expiredSourceKey, out ObjectTemporarySourceState currentState)
                && currentState == expiredState)
            {
                _removedSourceStates.Remove(expiredSourceKey);
            }
        }
    }
}
