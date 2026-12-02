using Intoner.Objects.Assets;
using Intoner.Objects.Resources;
using Intoner.Services.Loading;
using Microsoft.Extensions.Logging;

namespace Intoner.Objects.UI
{
    internal sealed class EditorAssetSoundQuery : IAsyncDisposable
    {
        private readonly ObjectAssetDependencyResolver _dependencies;
        private readonly IObjectResolvedCollectionStore _collections;
        private readonly ILogger<EditorAssetSoundQuery> _logger;
        private readonly BackgroundOperation<(SoundKey Key, bool? HasSound)> _soundLookup;
        private readonly Dictionary<SoundKey, SoundResult> _sounds = [];
        private long _lastTrim;
        private sealed class SoundResult(bool? hasSound, long now)
        {
            public bool? HasSound { get; } = hasSound;
            public long CompletedAt { get; } = now;
            public long LastUsed { get; set; } = now;
        }
        private readonly record struct SoundKey(string Path, string CollectionId, long Revision);

        public EditorAssetSoundQuery(ObjectAssetDependencyResolver dependencies,
            IObjectResolvedCollectionStore collections, ILogger<EditorAssetSoundQuery> logger)
        {
            _dependencies = dependencies;
            _collections = collections;
            _logger = logger;
            _soundLookup = new(logger);
        }

        internal bool HasSound(string path, string collectionId = "")
        {
            PublishCompletedLookup();
            return HasSoundFromCurrentResults(path, collectionId);
        }

        /// <summary> publishes one completed lookup before resolving the sound rows for a selection </summary>
        internal void PublishCompletedLookup()
        {
            if (!_soundLookup.TryTakeCompleted(out Task<(SoundKey Key, bool? HasSound)>? completed)
                || !completed.IsCompletedSuccessfully)
                return;

            long now = Environment.TickCount64;
            const int idleMilliseconds = 60_000;

            if (_sounds.Count >= 128 && now - _lastTrim >= idleMilliseconds)
            {
                foreach ((SoundKey key, SoundResult result) in _sounds)
                {
                    if (now - result.LastUsed >= idleMilliseconds)
                        _sounds.Remove(key);
                }

                _lastTrim = now;
            }

            (SoundKey asset, bool? hasSound) = completed.Result;
            _sounds[asset] = new SoundResult(hasSound, now);
        }

        /// <summary> reads published results and queues a missing lookup when the reader is idle </summary>
        internal bool HasSoundFromCurrentResults(string path, string collectionId)
        {
            path = ObjectResolvedPath.FromGamePath(path).Path;

            if (GameAssetPathRules.ClassifyNormalizedFilePath(path) is not (GameAssetFileKind.Sgb or GameAssetFileKind.Avfx))
            {
                return false;
            }

            ObjectCollectionResolveData? collection = null;

            long revision = 0;

            if (collectionId.Length > 0)
            {
                if (!_collections.TryGetCollection(collectionId, out collection)
                    || collection.GetResourceRevision(path) is not { } resourceRevision)
                {
                    return false;
                }

                revision = resourceRevision;
            }

            SoundKey key = new(path, collection?.CollectionId ?? string.Empty, revision);

            if (_sounds.TryGetValue(key, out SoundResult? cached))
            {
                long now = Environment.TickCount64;

                if (cached.HasSound.HasValue || now - cached.CompletedAt < ObjectAssetFileUtility.AssetReadRetryDelay.TotalMilliseconds)
                {
                    cached.LastUsed = now;
                    return cached.HasSound == true;
                }
            }

            if (!_soundLookup.IsBusy)
            {
                QueueSoundLookup(key, collection);
            }

            return false;
        }

        private void QueueSoundLookup(SoundKey key, ObjectCollectionResolveData? collection)
            => _soundLookup.TryStart(token =>
            {
                bool? hasSound;
                try
                {
                    hasSound = _dependencies.HasSound(key.Path, collection, token);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "could not inspect asset sound for {Path}", key.Path);
                    hasSound = null;
                }

                return Task.FromResult((key, hasSound));
            });

        public ValueTask DisposeAsync()
            => _soundLookup.DisposeAsync();
    }
}
