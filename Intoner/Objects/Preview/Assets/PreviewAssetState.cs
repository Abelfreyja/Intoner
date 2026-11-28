using Intoner.Objects.Assets;
using System.Collections.Frozen;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Preview.Assets;

internal static class PreviewAssetState
{
    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct DebugSnapshot(
        int SharedGeometryCount,
        long SharedGeometryBytes,
        int SharedGeometryUseCount,
        int DecodedTextureCount,
        long DecodedTextureBytes);

    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct MaterialRequest(int Index, GameMaterialRequest Material);

    internal sealed class ModelState(int count, IReadOnlySet<int> loadedIndices)
    {
        private volatile string? _error;

        public object SyncRoot { get; } = new();
        public int Count { get; } = count;
        public IReadOnlySet<int> LoadedIndices { get; } = loadedIndices.ToFrozenSet();
        public bool IsIncomplete => LoadedIndices.Count < Count;
        public string? Error => _error;
        public long NextRetryAtMs { get; set; } = loadedIndices.Count < count
            ? Environment.TickCount64 + (long)ObjectAssetFileUtility.AssetReadRetryDelay.TotalMilliseconds
            : 0;

        public void Invalidate(string error, CancellationToken cancellationToken = default)
        {
            lock (SyncRoot)
            {
                cancellationToken.ThrowIfCancellationRequested();
                _error = error;
            }
        }

        public bool TryScheduleRetry(long now, long retryAtMs, out long previousRetryAtMs)
        {
            lock (SyncRoot)
            {
                previousRetryAtMs = NextRetryAtMs;

                if (!IsIncomplete || now < NextRetryAtMs)
                {
                    return false;
                }

                NextRetryAtMs = retryAtMs;
                return true;
            }
        }

        public void RestoreRetryDeadline(long expectedRetryAtMs, long previousRetryAtMs)
        {
            lock (SyncRoot)
            {
                if (NextRetryAtMs == expectedRetryAtMs)
                {
                    NextRetryAtMs = previousRetryAtMs;
                }
            }
        }
    }

    internal sealed class GeometryEntry(
        string cacheKey,
        ModelPreviewGeometryReader.PreviewGeometry geometry,
        IReadOnlyList<MaterialRequest>? missingMaterials,
        ModelState models)
    {
        public object SyncRoot => Models.SyncRoot;
        public ModelState Models { get; } = models;
        public string CacheKey { get; } = cacheKey;
        public ModelPreviewGeometryReader.PreviewGeometry Geometry { get; } = geometry;
        public long GeometryByteCount { get; } = geometry.EstimatedByteCount;
        public List<MaterialRequest> MissingMaterials { get; } = missingMaterials is null ? [] : [.. missingMaterials];
        public long NextMaterialRetryAtMs { get; set; } = missingMaterials is { Count: > 0 }
            ? Environment.TickCount64 + (long)ObjectAssetFileUtility.AssetReadRetryDelay.TotalMilliseconds
            : 0;
        public long NextTextureRetryAtMs { get; set; }
        public long LastThumbnailAccessAtMs { get; private set; }
        public long LastDetailAccessAtMs { get; private set; }
        public int ActiveUseCount { get; private set; }

        public void RecordAccess(long thumbnailAtMs = 0, long detailAtMs = 0)
        {
            lock (SyncRoot)
            {
                RecordAccessLocked(thumbnailAtMs, detailAtMs);
            }
        }

        public void RecordAccessLocked(long thumbnailAtMs, long detailAtMs)
        {
            LastThumbnailAccessAtMs = Math.Max(LastThumbnailAccessAtMs, thumbnailAtMs);
            LastDetailAccessAtMs = Math.Max(LastDetailAccessAtMs, detailAtMs);
        }

        [StructLayout(LayoutKind.Auto)]
        public ref struct Lease : IDisposable
        {
            public GeometryEntry? Entry { get; private set; }

            internal Lease(GeometryEntry entry)
            {
                Debug.Assert(Monitor.IsEntered(entry.SyncRoot));
                ++entry.ActiveUseCount;
                Entry = entry;
            }

            public void Dispose()
            {
                if (Entry is not { } entry)
                    return;

                lock (entry.SyncRoot)
                {
                    --entry.ActiveUseCount;
                    Entry = null;
                }
            }
        }
    }
}
