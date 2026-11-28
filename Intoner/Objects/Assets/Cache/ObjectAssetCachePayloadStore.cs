using Intoner.Services.Storage;
using Microsoft.Extensions.Logging;

namespace Intoner.Objects.Assets.Cache;

internal sealed class ObjectAssetCachePayloadStore(IPluginFileSystem fileSystem, string rootPath, ILogger logger)
{
    public Dictionary<ObjectAssetCacheSectionKind, ObjectAssetCacheSectionPayload> ReadSections(
        ObjectAssetCacheDirectory directory, ObjectAssetCacheSectionSet requested, bool continueOnReadFailure = false)
    {
        Dictionary<ObjectAssetCacheSectionKind, ObjectAssetCacheSectionPayload> result = [];
        foreach (ObjectAssetCacheFile file in directory.Manifest.Files)
        {
            try
            {
                ReadFileSections(file, requested, result);
            }
            catch (Exception ex) when (continueOnReadFailure && (ex is IOException or UnauthorizedAccessException))
            {
                logger.LogWarning(ex, "failed to read object asset cache payload {CacheFileName}", file.CacheFileName);
            }
        }

        return result;
    }

    private void ReadFileSections(
        ObjectAssetCacheFile file, ObjectAssetCacheSectionSet requested,
        Dictionary<ObjectAssetCacheSectionKind, ObjectAssetCacheSectionPayload> result)
    {
        ObjectAssetCacheSectionSet available = file.SectionSet;
        ObjectAssetCacheSectionSet selected = requested & available;
        if (selected == ObjectAssetCacheSectionSet.None || FindPayload(file) is not { } path)
            return;

        byte[]? payload = selected == available ? fileSystem.ReadAllBytes(path) : null;
        foreach (ObjectAssetCacheManifestSection section in file.Sections)
        {
            ObjectAssetCacheSectionKind kind = section.SectionKind;
            if (!selected.Contains(kind))
                continue;

            if (payload is not null && section.Offset + section.Length > payload.LongLength)
            {
                logger.LogInformation("ignoring object asset cache section {SectionKind} with invalid payload range", section.Kind);
                continue;
            }

            ReadOnlyMemory<byte> bytes = payload is null
                ? fileSystem.ReadBytes(path, section.Offset, section.Length)
                : payload.AsMemory((int)section.Offset, section.Length);

            if (!string.Equals(section.Hash, ObjectAssetHashUtility.ComputeSha256Hex(bytes.Span), StringComparison.OrdinalIgnoreCase))
            {
                logger.LogInformation("ignoring object asset cache section {SectionKind} with hash mismatch", section.Kind);
                continue;
            }

            result.Add(kind, new(section.Count, bytes) { AwaitingNativePaths = section.AwaitingNativePaths });
        }
    }

    public bool Contains(ObjectAssetCacheFile file)
        => FindPayload(file) is not null;

    private string? FindPayload(ObjectAssetCacheFile file)
    {
        string path = Path.Combine(rootPath, file.CacheFileName);
        try
        {
            if (fileSystem.GetFileLength(path) == file.PayloadLength)
                return path;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }

        logger.LogInformation("ignoring object asset cache with unexpected payload length");
        return null;
    }

    public ObjectAssetCacheFile Write(ObjectAssetCacheSerializedData data)
    {
        string name = $"assets.{Guid.NewGuid():N}.cache";
        fileSystem.WriteAllBytesAtomic(Path.Combine(rootPath, name), data.Chunks);
        return new(name, data.PayloadLength, data.Sections);
    }

    public void DeleteUnused(List<ObjectAssetCacheFile> files)
    {
        try
        {
            foreach (string path in fileSystem.EnumerateFiles(rootPath, "assets.*.cache"))
            {
                string name = Path.GetFileName(path);
                if (ObjectAssetCacheDirectory.IsPayloadFileName(name)
                    && !files.Exists(file => string.Equals(file.CacheFileName, name, StringComparison.OrdinalIgnoreCase)))
                    fileSystem.DeleteFile(Path.Combine(rootPath, name));
            }

            fileSystem.DeleteFile(Path.Combine(rootPath, "assets.cache"));
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "failed to remove unused object asset cache payloads");
        }
    }
}
