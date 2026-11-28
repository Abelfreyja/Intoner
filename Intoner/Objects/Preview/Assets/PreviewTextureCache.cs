using Dalamud.Plugin.Services;
using Dalamud.Utility;
using Intoner.Objects.Assets;
using Intoner.Objects.Resources;
using Lumina.Data.Files;
using Microsoft.Extensions.Logging;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Preview.Assets;

internal sealed class PreviewTextureCache(ILogger logger, IDataManager gameData) : IDisposable
{
    private const int MaxPreviewTextureDimension = 512;
    private const long MaxPreviewTextureCacheBytes = 32L * 1024 * 1024;

    private static readonly TimeSpan PreviewTextureCacheRetention = TimeSpan.FromSeconds(45);

    private sealed class Entry(long now)
    {
        public TaskCompletionSource<ModelPreviewGeometryReader.PreviewTexture?> Load { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsLoading => !Load.Task.IsCompleted;
        public ModelPreviewGeometryReader.PreviewTexture? Texture => Load.Task.IsCompletedSuccessfully ? Load.Task.Result : null;
        public long ByteCount => Texture?.RgbaPixels.LongLength ?? 0;
        public long LastLoadAttemptAtMs { get; } = now;
        public long LastAccessAtMs { get; set; } = now;
    }

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Snapshot(int Count, long ByteCount);

    public ModelPreviewGeometryReader.PreviewTexture? GetOrLoad(string texturePath, CancellationToken cancellationToken = default)
        => GetOrLoad(texturePath, Environment.TickCount64, cancellationToken);

    internal ModelPreviewGeometryReader.PreviewTexture? GetOrLoad(string texturePath, long now, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string normalizedTexturePath = ObjectResolvedPath.FromGamePath(texturePath).Path;

        if (string.IsNullOrWhiteSpace(normalizedTexturePath))
        {
            return null;
        }

        while (true)
        {
            Entry entry;
            bool startLoad;
            lock (_lock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                cancellationToken.ThrowIfCancellationRequested();
                startLoad = !_entries.TryGetValue(normalizedTexturePath, out entry!)
                    || !entry.IsLoading && entry.Texture is null
                        && PreviewCachePolicy.IsExpired(entry.LastLoadAttemptAtMs, now, ObjectAssetFileUtility.AssetReadRetryDelay);

                if (startLoad)
                {
                    entry = new Entry(now);
                    _entries[normalizedTexturePath] = entry;
                }

                entry.LastAccessAtMs = Math.Max(entry.LastAccessAtMs, now);

                if (!entry.IsLoading)
                {
                    return entry.Texture;
                }
            }

            if (startLoad)
            {
                return LoadEntry(normalizedTexturePath, entry, cancellationToken);
            }

            try
            {
                ModelPreviewGeometryReader.PreviewTexture? texture = entry.Load.Task.WaitAsync(cancellationToken).GetAwaiter().GetResult();
                lock (_lock)
                {
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    cancellationToken.ThrowIfCancellationRequested();
                }

                return texture;
            }
            catch (OperationCanceledException) when (entry.Load.Task.IsCanceled && !cancellationToken.IsCancellationRequested)
            {
                // the caller that owned the cancelled read removed the entry before signalling
            }
        }
    }

    private ModelPreviewGeometryReader.PreviewTexture? LoadEntry(string texturePath, Entry entry, CancellationToken cancellationToken)
    {
        try
        {
            ModelPreviewGeometryReader.PreviewTexture? texture = LoadTexture(texturePath, cancellationToken);
            lock (_lock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                cancellationToken.ThrowIfCancellationRequested();
                entry.Load.SetResult(texture);
            }

            return texture;
        }
        catch (Exception exception)
        {
            lock (_lock)
            {
                if (_entries.TryGetValue(texturePath, out Entry? current) && ReferenceEquals(current, entry))
                {
                    _entries.Remove(texturePath);
                }
            }

            if (exception is OperationCanceledException && cancellationToken.IsCancellationRequested)
            {
                entry.Load.SetCanceled(cancellationToken);
            }
            else
            {
                entry.Load.SetException(exception);
                _ = entry.Load.Task.Exception;
            }

            throw;
        }
    }

    public long GetNextRetryAtMs(string texturePath, long now)
    {
        string normalizedPath = ObjectResolvedPath.FromGamePath(texturePath).Path;

        if (normalizedPath.Length == 0)
        {
            return 0;
        }

        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _entries.TryGetValue(normalizedPath, out Entry? entry) && entry.Texture is null
                ? entry.LastLoadAttemptAtMs + (long)ObjectAssetFileUtility.AssetReadRetryDelay.TotalMilliseconds
                : now;
        }
    }

    public Snapshot GetSnapshot()
    {
        int count;
        long byteCount = 0;
        lock (_lock)
        {
            count = _entries.Count;
            foreach (Entry entry in _entries.Values)
            {
                byteCount += entry.ByteCount;
            }
        }

        return new Snapshot(count, byteCount);
    }

    public void Trim(long now)
    {
        lock (_lock)
        {
            long totalBytes = 0;
            foreach ((string key, Entry entry) in _entries)
            {
                if (entry.IsLoading)
                {
                    continue;
                }

                bool missing = entry.Texture is null;
                long retainedAtMs = missing ? entry.LastLoadAttemptAtMs : entry.LastAccessAtMs;
                TimeSpan retention = missing ? ObjectAssetFileUtility.AssetReadRetryDelay : PreviewTextureCacheRetention;
                if (PreviewCachePolicy.IsExpired(retainedAtMs, now, retention))
                {
                    _entries.Remove(key);
                }
                else
                {
                    totalBytes += entry.ByteCount;
                }
            }

            if (totalBytes <= MaxPreviewTextureCacheBytes)
            {
                return;
            }

            foreach ((string key, Entry entry) in _entries.Where(pair => pair.Value.ByteCount > 0).OrderBy(pair => pair.Value.LastAccessAtMs))
            {
                _entries.Remove(key);
                totalBytes -= entry.ByteCount;
                if (totalBytes <= MaxPreviewTextureCacheBytes)
                {
                    break;
                }
            }
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _entries.Clear();
        }
    }

    private ModelPreviewGeometryReader.PreviewTexture? LoadTexture(string normalizedTexturePath, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            TexFile? texFile = gameData.GetFile<TexFile>(normalizedTexturePath);
            cancellationToken.ThrowIfCancellationRequested();

            if (texFile is null)
            {
                return null;
            }

            int width = texFile.Header.Width;
            int height = texFile.Header.Height;
            long requiredBytes = (long)width * height * 4;
            if (width <= 0 || height <= 0 || requiredBytes > Array.MaxLength)
            {
                return null;
            }

            bool needsDownscale = Math.Max(width, height) > MaxPreviewTextureDimension;
            byte[] pixels = needsDownscale ? texFile.ImageData : texFile.GetRgbaImageData();
            cancellationToken.ThrowIfCancellationRequested();

            if (pixels.LongLength < requiredBytes)
            {
                return null;
            }

            if (needsDownscale)
            {
                float scale = MaxPreviewTextureDimension / (float)Math.Max(width, height);
                int targetWidth = Math.Max(1, (int)MathF.Round(width * scale));
                int targetHeight = Math.Max(1, (int)MathF.Round(height * scale));
                pixels = DownscaleBgraToRgba(pixels, width, height, targetWidth, targetHeight, cancellationToken);
                width = targetWidth;
                height = targetHeight;
            }

            return new ModelPreviewGeometryReader.PreviewTexture(pixels, width, height);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            logger.LogDebug(ex, "Failed to load preview texture {TexturePath}", normalizedTexturePath);
            return null;
        }
    }

    private static byte[] DownscaleBgraToRgba(
        byte[] sourcePixels,
        int sourceWidth,
        int sourceHeight,
        int targetWidth,
        int targetHeight,
        CancellationToken cancellationToken)
    {
        byte[] scaledPixels = new byte[targetWidth * targetHeight * 4];
        for (int y = 0; y < targetHeight; y++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int sourceY = Math.Min(sourceHeight - 1, (int)MathF.Floor(y * sourceHeight / (float)targetHeight));
            for (int x = 0; x < targetWidth; x++)
            {
                int sourceX = Math.Min(sourceWidth - 1, (int)MathF.Floor(x * sourceWidth / (float)targetWidth));
                int sourceIndex = ((sourceY * sourceWidth) + sourceX) * 4;
                int targetIndex = ((y * targetWidth) + x) * 4;
                scaledPixels[targetIndex] = sourcePixels[sourceIndex + 2];
                scaledPixels[targetIndex + 1] = sourcePixels[sourceIndex + 1];
                scaledPixels[targetIndex + 2] = sourcePixels[sourceIndex];
                scaledPixels[targetIndex + 3] = sourcePixels[sourceIndex + 3];
            }
        }

        return scaledPixels;
    }
}
