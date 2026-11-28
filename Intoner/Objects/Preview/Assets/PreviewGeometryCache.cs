using Intoner.Objects.Assets;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Preview.Assets;

internal sealed class PreviewGeometryCache(PreviewMaterialResolver materialResolver) : IDisposable
{
    private const int MaxSharedGeometryCount = 24;
    private const long MaxSharedGeometryBytes = 192L * 1024 * 1024;

    private readonly Lock _lock = new();
    private readonly Dictionary<string, PreviewAssetState.GeometryEntry> _entries = new(StringComparer.Ordinal);
    private volatile bool _disposed;

    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Snapshot(int Count, long ByteCount, int ActiveUseCount);

    public bool TryGet(string cacheKey, out PreviewAssetState.GeometryEntry? entry)
    {
        lock (_lock)
        {
            return _entries.TryGetValue(cacheKey, out entry);
        }
    }

    public PreviewAssetState.GeometryEntry GetOrCreate(
        string cacheKey,
        PreviewGeometryBuilder.BuiltGeometry built,
        CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();

            if (_entries.TryGetValue(cacheKey, out PreviewAssetState.GeometryEntry? existingEntry))
            {
                lock (existingEntry.SyncRoot)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (existingEntry.Models.Error is null
                        && (!existingEntry.Models.IsIncomplete || built.LoadedModelIndices.Count <= existingEntry.Models.LoadedIndices.Count
                            || !existingEntry.Models.LoadedIndices.IsSubsetOf(built.LoadedModelIndices)))
                    {
                        return existingEntry;
                    }
                }
            }

            PreviewAssetState.GeometryEntry entry = new(cacheKey, built.Geometry, built.MissingMaterials, new(built.ModelCount, built.LoadedModelIndices))
            {
                NextTextureRetryAtMs = materialResolver.GetNextTextureRetryAtMs(built.Geometry, Environment.TickCount64, cancellationToken),
            };
            cancellationToken.ThrowIfCancellationRequested();
            _entries[cacheKey] = entry;
            return entry;
        }
    }

    public PreviewAssetState.GeometryEntry? Invalidate(
        PreviewAssetState.GeometryEntry expected,
        string error,
        CancellationToken cancellationToken = default)
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            expected.Models.Invalidate(error, cancellationToken);
            return _entries.GetValueOrDefault(expected.CacheKey);
        }
    }

    public PreviewAssetState.GeometryEntry.Lease Acquire(PreviewAssetState.GeometryEntry entry, PreviewRender.Mode mode, long now)
    {
        lock (entry.SyncRoot)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            entry.RecordAccessLocked(
                mode == PreviewRender.Mode.Thumbnail ? now : 0,
                mode == PreviewRender.Mode.Detail ? now : 0);
            return new(entry);
        }
    }

    public PreviewAssetState.GeometryEntry RefreshResources(
        PreviewAssetState.GeometryEntry entry,
        long now,
        CancellationToken cancellationToken = default)
    {
        ModelPreviewGeometryReader.PreviewGeometry snapshot;
        List<PreviewAssetState.MaterialRequest> missingMaterials;
        bool refreshMaterials;
        PreviewAssetState.GeometryEntry.Lease lease;

        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();

            if (!_entries.TryGetValue(entry.CacheKey, out PreviewAssetState.GeometryEntry? current))
            {
                return entry;
            }

            if (!ReferenceEquals(current, entry))
            {
                return current;
            }

            lock (entry.SyncRoot)
            {
                if (entry.Models.Error is not null)
                {
                    return entry;
                }

                snapshot = entry.Geometry.CreateRenderSnapshot(cancellationToken);
                missingMaterials = [.. entry.MissingMaterials];
                refreshMaterials = missingMaterials.Count > 0 && now >= entry.NextMaterialRetryAtMs;
                lease = new(entry);
            }
        }

        using (lease)
        {
            if (refreshMaterials)
            {
                materialResolver.RefreshMaterials(snapshot, missingMaterials, cancellationToken);
            }

            materialResolver.EnsureTextures(snapshot, cancellationToken);
            long nextTextureRetryAtMs = materialResolver.GetNextTextureRetryAtMs(snapshot, now, cancellationToken);
            PreviewAssetState.GeometryEntry replacement;

            lock (entry.SyncRoot)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                cancellationToken.ThrowIfCancellationRequested();
                long nextMaterialRetryAtMs = entry.NextMaterialRetryAtMs;

                if (refreshMaterials)
                {
                    nextMaterialRetryAtMs = missingMaterials.Count > 0
                        ? now + (long)ObjectAssetFileUtility.AssetReadRetryDelay.TotalMilliseconds : 0;
                }

                bool changed = missingMaterials.Count != entry.MissingMaterials.Count;

                for (int index = 0; !changed && index < snapshot.Materials.Length; ++index)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    changed = !ReferenceEquals(snapshot.Materials[index].DiffuseTexture, entry.Geometry.Materials[index].DiffuseTexture);
                }

                if (!changed)
                {
                    entry.NextMaterialRetryAtMs = nextMaterialRetryAtMs;
                    entry.NextTextureRetryAtMs = nextTextureRetryAtMs;
                    return entry;
                }

                replacement = new(entry.CacheKey, snapshot, missingMaterials, entry.Models)
                {
                    NextMaterialRetryAtMs = nextMaterialRetryAtMs,
                    NextTextureRetryAtMs = nextTextureRetryAtMs,
                };
            }

            if (TryReplace(entry, replacement, cancellationToken))
            {
                return replacement;
            }

            return TryGet(entry.CacheKey, out PreviewAssetState.GeometryEntry? latest) && latest is not null ? latest : entry;
        }
    }

    private bool TryReplace(
        PreviewAssetState.GeometryEntry expected,
        PreviewAssetState.GeometryEntry replacement,
        CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (_disposed || !_entries.TryGetValue(expected.CacheKey, out PreviewAssetState.GeometryEntry? current)
             || !ReferenceEquals(current, expected))
            {
                return false;
            }

            lock (expected.SyncRoot)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (expected.Models.Error is not null)
                {
                    return false;
                }

                replacement.RecordAccessLocked(expected.LastThumbnailAccessAtMs, expected.LastDetailAccessAtMs);
            }

            _entries[expected.CacheKey] = replacement;
            return true;
        }
    }

    public Snapshot GetSnapshot()
    {
        int count;
        long byteCount = 0;
        int activeUseCount = 0;
        lock (_lock)
        {
            count = _entries.Count;
            foreach (PreviewAssetState.GeometryEntry entry in _entries.Values)
            {
                lock (entry.SyncRoot)
                {
                    byteCount += entry.GeometryByteCount;
                    if (entry.ActiveUseCount > 0)
                    {
                        activeUseCount++;
                    }
                }
            }
        }

        return new Snapshot(count, byteCount, activeUseCount);
    }

    public void Trim(long now)
    {
        List<PreviewAssetState.GeometryEntry> entries;
        lock (_lock)
        {
            entries = [.. _entries.Values];
        }

        long totalBytes = 0;
        foreach (PreviewAssetState.GeometryEntry entry in entries)
        {
            totalBytes += entry.GeometryByteCount;
            TrimMaterialTextures(entry, now);
        }

        if (entries.Count <= MaxSharedGeometryCount && totalBytes <= MaxSharedGeometryBytes)
        {
            return;
        }

        foreach ((PreviewAssetState.GeometryEntry candidate, _) in GetTrimCandidates(entries, now))
        {
            lock (_lock)
            {
                if (_entries.Count <= MaxSharedGeometryCount
                 && totalBytes <= MaxSharedGeometryBytes)
                {
                    break;
                }

                if (!_entries.TryGetValue(candidate.CacheKey, out PreviewAssetState.GeometryEntry? cachedEntry)
                 || !ReferenceEquals(candidate, cachedEntry))
                {
                    continue;
                }

                lock (candidate.SyncRoot)
                {
                    if (!CanTrim(candidate, now))
                    {
                        continue;
                    }

                    PreviewMaterialResolver.ReleaseTextures(candidate.Geometry);
                }

                _entries.Remove(candidate.CacheKey);
                totalBytes -= candidate.GeometryByteCount;
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            foreach (PreviewAssetState.GeometryEntry entry in _entries.Values)
            {
                lock (entry.SyncRoot)
                {
                    PreviewMaterialResolver.ReleaseTextures(entry.Geometry);
                    entry.MissingMaterials.Clear();
                    entry.NextMaterialRetryAtMs = 0;
                    entry.NextTextureRetryAtMs = 0;
                }
            }

            _entries.Clear();
        }
    }

    private static void TrimMaterialTextures(PreviewAssetState.GeometryEntry entry, long now)
    {
        lock (entry.SyncRoot)
        {
            if (entry.ActiveUseCount == 0
             && PreviewCachePolicy.IsExpired(entry.LastThumbnailAccessAtMs, now, PreviewCachePolicy.ThumbnailTextureRetention)
             && PreviewCachePolicy.IsExpired(entry.LastDetailAccessAtMs, now, PreviewCachePolicy.DetailGeometryRetention)
             && PreviewMaterialResolver.ReleaseTextures(entry.Geometry))
            {
                entry.NextTextureRetryAtMs = now;
            }
        }
    }

    private static List<TrimCandidate> GetTrimCandidates(
        IReadOnlyList<PreviewAssetState.GeometryEntry> entries,
        long now)
    {
        List<TrimCandidate> candidates = [];
        foreach (PreviewAssetState.GeometryEntry entry in entries)
        {
            lock (entry.SyncRoot)
            {
                if (CanTrim(entry, now))
                {
                    candidates.Add(new TrimCandidate(
                        entry,
                        Math.Max(entry.LastThumbnailAccessAtMs, entry.LastDetailAccessAtMs)));
                }
            }
        }

        candidates.Sort(static (left, right) => left.LastAccessAtMs.CompareTo(right.LastAccessAtMs));
        return candidates;
    }

    private static bool CanTrim(PreviewAssetState.GeometryEntry entry, long now)
        => entry.ActiveUseCount == 0
            && PreviewCachePolicy.IsExpired(entry.LastThumbnailAccessAtMs, now, PreviewCachePolicy.ThumbnailWorkRetention)
            && PreviewCachePolicy.IsExpired(entry.LastDetailAccessAtMs, now, PreviewCachePolicy.DetailGeometryRetention);

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct TrimCandidate(PreviewAssetState.GeometryEntry Entry, long LastAccessAtMs);
}
