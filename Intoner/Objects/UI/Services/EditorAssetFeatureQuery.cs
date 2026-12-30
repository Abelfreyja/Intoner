using Intoner.Objects.Assets;
using Intoner.Objects.Models;
using Intoner.Objects.Resources;
using Intoner.Services.Loading;
using Microsoft.Extensions.Logging;

namespace Intoner.Objects.UI
{
    internal sealed class EditorAssetFeatureQuery(
        ObjectAssetDependencyResolver dependencies,
        IObjectResolvedCollectionStore collections,
        ILogger<EditorAssetFeatureQuery> logger) : IAsyncDisposable
    {
        private readonly BackgroundOperation<(ObjectResourceKey Key, AssetFeatures Features)?> _lookup = new(logger);
        private readonly Dictionary<(string Path, string CollectionId), Result> _results = [];
        private readonly Dictionary<(string Path, string CollectionId), AssetFeatures> _selection = [];
        private Func<ObjectSnapshot, AssetFeatures>? _readSelection;
        private long _lastTrim;

        private sealed class Result(long revision, AssetFeatures features, long now)
        {
            public long Revision { get; } = revision;
            public AssetFeatures Features { get; } = features;
            public long CompletedAt { get; } = now;
            public long LastUsed { get; set; } = now;
        }

        internal AssetFeatures Get(string path, string collectionId = "")
        {
            PublishCompletedLookup();
            return GetPublished(path, collectionId);
        }

        internal Func<ObjectSnapshot, AssetFeatures> ForSelection()
        {
            PublishCompletedLookup();
            _selection.Clear();
            return _readSelection ??= ReadSelection;
        }

        private AssetFeatures ReadSelection(ObjectSnapshot item)
        {
            var key = (item.Model.RootResourcePath, item.CollectionId);
            if (!_selection.TryGetValue(key, out AssetFeatures features))
            {
                features = GetPublished(key.RootResourcePath, key.CollectionId);
                _selection.Add(key, features);
            }

            return features;
        }

        private void PublishCompletedLookup()
        {
            if (!_lookup.TryTakeCompleted(out var completed) || !completed.IsCompletedSuccessfully || completed.Result is not { } lookup)
                return;

            ObjectResourceKey root = lookup.Key;
            if (!root.IsCurrent(collections))
                return;

            long now = Environment.TickCount64;
            const int idleMilliseconds = 60_000;

            if (_results.Count >= 128 && now - _lastTrim >= idleMilliseconds)
            {
                foreach (var (key, result) in _results)
                {
                    if (now - result.LastUsed >= idleMilliseconds)
                        _results.Remove(key);
                }

                _lastTrim = now;
            }

            _results[(root.Path, root.CollectionId)] = new Result(root.Revision, lookup.Features, now);
        }

        private AssetFeatures GetPublished(string path, string collectionId)
        {
            if (ObjectResourceKey.Resolve(collections, path, collectionId) is not { } key
                || !ObjectAssetPathRules.IsPlacementFileName(key.Path))
                return default;

            if (_results.TryGetValue((key.Path, key.CollectionId), out Result? cached) && cached.Revision == key.Revision)
            {
                long now = Environment.TickCount64;

                if (cached.Features.IsComplete || now - cached.CompletedAt < ObjectAssetFileUtility.AssetReadRetryDelay.TotalMilliseconds)
                {
                    cached.LastUsed = now;
                    return cached.Features;
                }
            }

            if (!_lookup.IsBusy)
                QueueLookup(key);

            return default;
        }

        private void QueueLookup(ObjectResourceKey key)
            => _lookup.TryStart(token =>
            {
                AssetFeatures features;
                try
                {
                    using var source = key.CollectionId.Length == 0 ? null : collections.AcquireCollection(key.CollectionId);
                    if (!key.Matches(source?.Snapshot))
                        return Task.FromResult<(ObjectResourceKey, AssetFeatures)?>(null);

                    features = dependencies.InspectFeatures(key.Path, source?.Snapshot, token);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "could not inspect asset properties for {Path}", key.Path);
                    features = default;
                }

                return Task.FromResult<(ObjectResourceKey, AssetFeatures)?>((key, features));
            });

        public ValueTask DisposeAsync()
            => _lookup.DisposeAsync();
    }
}
