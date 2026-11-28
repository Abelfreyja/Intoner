using Intoner.Services.Storage;
using Microsoft.Extensions.Logging;
using System.Collections.Immutable;
using System.Text;
using System.Text.Json;

namespace Intoner.Objects.Assets.Cache;

/// <summary> loads and saves object asset cache snapshots owned by the objects subsystem </summary>
internal interface IObjectAssetCacheService
{
    /// <summary> loads reusable cache sections while holding the publication mutex </summary>
    /// <param name="request">the current build identity and requested sections</param>
    /// <returns>the loaded snapshot data and loaded section flags</returns>
    ObjectAssetCacheSnapshot Load(ObjectAssetCacheLoadRequest request);

    /// <summary> saves selected object asset cache sections </summary>
    /// <param name="snapshot">the section data and build identity to persist</param>
    /// <returns>the section hashes represented by the caller's state after publication</returns>
    ImmutableDictionary<ObjectAssetCacheSectionKind, string> Save(ObjectAssetCacheSnapshot snapshot);
}

internal sealed class ObjectAssetCacheService : IObjectAssetCacheService
{
    internal const int SchemaVersion = 3;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private readonly ILogger<ObjectAssetCacheService> _logger;
    private readonly IPluginStoragePaths _pathService;
    private readonly IPluginFileSystem _fileSystem;
    private readonly ObjectAssetCachePayloadStore _payloads;
    private readonly string _publicationMutexName;

    public ObjectAssetCacheService(
        ILogger<ObjectAssetCacheService> logger,
        IPluginStoragePaths pathService,
        IPluginFileSystem fileSystem)
    {
        _logger = logger;
        _pathService = pathService;
        _fileSystem = fileSystem;
        _payloads = new(fileSystem, pathService.AssetCacheRootPath, logger);
        _publicationMutexName = GetPublicationMutexName(pathService.AssetCacheRootPath);
    }

    private ObjectAssetCacheDirectory? TryLoadManifestLocked()
    {
        string json;
        try
        {
            json = _fileSystem.ReadAllText(_pathService.AssetCacheManifestPath);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;

            if (root.ValueKind != JsonValueKind.Object
             || !TryReadVersion(root, "schemaVersion", out int schemaVersion)
             || !TryReadVersion(root, "formatVersion", out int formatVersion))
            {
                return DiscardManifestLocked("missing or invalid version metadata");
            }

            if (schemaVersion != SchemaVersion)
            {
                return DiscardManifestLocked($"unsupported schema version {schemaVersion}");
            }

            if (formatVersion != ObjectAssetCacheSerializer.FormatVersion)
            {
                return DiscardManifestLocked($"unsupported format version {formatVersion}");
            }

            ObjectAssetCacheManifest? manifest = root.Deserialize<ObjectAssetCacheManifest>(JsonOptions);

            if (manifest is null)
                return DiscardManifestLocked("missing manifest");

            return new ObjectAssetCacheDirectory(manifest);
        }
        catch (InvalidDataException ex)
        {
            return DiscardManifestLocked($"invalid section metadata: {ex.Message}");
        }
        catch (JsonException ex)
        {
            return DiscardManifestLocked("invalid JSON data", ex);
        }
    }

    private ObjectAssetCacheDirectory? DiscardManifestLocked(string reason, Exception? exception = null)
    {
        _fileSystem.DeleteFile(_pathService.AssetCacheManifestPath);

        if (exception is null)
        {
            _logger.LogInformation("discarded object asset cache manifest: {Reason}", reason);
        }
        else
        {
            _logger.LogWarning(exception, "discarded invalid object asset cache manifest: {Reason}", reason);
        }

        return null;
    }

    private static bool TryReadVersion(JsonElement root, string name, out int version)
    {
        version = 0;
        return root.TryGetProperty(name, out JsonElement value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out version);
    }

    public ObjectAssetCacheSnapshot Load(ObjectAssetCacheLoadRequest request)
    {
        if (request.Sections == ObjectAssetCacheSectionSet.None)
        {
            return ObjectAssetCacheSnapshot.Empty;
        }

        try
        {
            using PublicationMutex publicationMutex = new(_publicationMutexName, _logger);
            ObjectAssetCacheDirectory? directory = TryLoadManifestLocked();
            ObjectAssetCacheSectionSet sections = request.GetReusableSections(directory);
            return directory is not null && sections != ObjectAssetCacheSectionSet.None
                ? LoadSectionsLocked(directory, sections)
                : ObjectAssetCacheSnapshot.Empty;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "failed to load object asset cache sections");
            return ObjectAssetCacheSnapshot.Empty;
        }
    }

    private ObjectAssetCacheSnapshot LoadSectionsLocked(ObjectAssetCacheDirectory directory, ObjectAssetCacheSectionSet sections)
    {
        var sectionPayloads = _payloads.ReadSections(directory, sections, continueOnReadFailure: true);
        ObjectAssetCacheSnapshot snapshot = ObjectAssetCacheSectionReader.ReadSnapshot(directory.Manifest, sectionPayloads);
        foreach (ObjectAssetCacheSectionKind kind in sectionPayloads.Keys.Where(kind => !snapshot.Sections.Contains(kind)))
        {
            _logger.LogInformation("ignoring object asset cache section {SectionKind} with invalid encoded data", kind);
        }

        if (snapshot.Sections == ObjectAssetCacheSectionSet.None)
        {
            return ObjectAssetCacheSnapshot.Empty;
        }

        _logger.LogInformation(
            "loaded object asset cache sections {LoadedSections} with {StaticCollisionCount} static collision paths, {StaticBgObjectCount} static bg objects, {StaticVfxCount} static resolved vfx paths, {BgModelCount} bg models, {VfxCount} runtime vfx paths, and {TimelinePathCount} timeline referenced vfx paths",
            snapshot.Sections,
            snapshot.StaticCollisionPaths.Count,
            snapshot.StaticGameDataBgObjects.Count,
            snapshot.StaticResolvedVfxEntries.Count,
            snapshot.BgModels.Count,
            snapshot.RuntimeVfxAssets.Count,
            snapshot.TimelineReferencedVfxEntries.Count);
        return snapshot with
        {
            SectionHashes = directory.Sections.Where(pair => snapshot.Sections.Contains(pair.Key))
                .ToImmutableDictionary(static pair => pair.Key, static pair => pair.Value.Hash),
        };
    }

    public ImmutableDictionary<ObjectAssetCacheSectionKind, string> Save(ObjectAssetCacheSnapshot snapshot)
    {
        if (!Enum.IsDefined(snapshot.Language))
        {
            throw new ArgumentOutOfRangeException(nameof(snapshot), snapshot.Language, "invalid client language");
        }

        using PublicationMutex publicationMutex = new(_publicationMutexName, _logger);
        return SaveLocked(snapshot);
    }

    internal static string GetPublicationMutexName(string cacheRoot)
    {
        string normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(cacheRoot)).ToUpperInvariant();
        return $"Local\\Intoner.AssetCache.{ObjectAssetHashUtility.ComputeSha256Hex(Encoding.UTF8.GetBytes(normalizedRoot))}";
    }

    private ImmutableDictionary<ObjectAssetCacheSectionKind, string> SaveLocked(ObjectAssetCacheSnapshot snapshot)
    {
        ObjectAssetCacheDirectory? previous = TryLoadManifestLocked();
        if (previous is not null && !previous.Manifest.MatchesSaveIdentity(snapshot))
            previous = null;

        ObjectAssetCacheSectionSet merged = ObjectAssetCacheSectionSet.None;
        if (previous is not null)
        {
            var conflicts = previous.GetConflictingObservations(snapshot);
            if (conflicts != ObjectAssetCacheSectionSet.None)
            {
                var published = ObjectAssetCacheSectionReader.ReadSnapshot(previous.Manifest, _payloads.ReadSections(previous, conflicts));
                snapshot = snapshot.MergeObservations(published);
                merged = published.Sections;
            }
        }

        List<ObjectAssetCacheFile> files = new(2);
        if (PrepareFile(snapshot, previous, ObjectAssetCacheSectionSet.AllStatic) is { } staticFile)
            files.Add(staticFile);
        if (PrepareFile(snapshot, previous, ObjectAssetCacheSectionSet.RuntimeOverlay) is { } runtimeFile)
            files.Add(runtimeFile);

        ObjectAssetCacheManifest manifest = ObjectAssetCacheManifest.Create(snapshot, files);
        _fileSystem.WriteAllTextAtomic(_pathService.AssetCacheManifestPath, JsonSerializer.Serialize(manifest, JsonOptions));
        _payloads.DeleteUnused(files);

        var hashes = snapshot.SectionHashes;
        foreach (var section in files.SelectMany(static file => file.Sections))
        {
            ObjectAssetCacheSectionKind kind = section.SectionKind;
            if (!snapshot.Sections.Contains(kind) || section.AwaitingNativePaths != snapshot.AwaitingNativePaths.Contains(kind))
                continue;

            if (!merged.Contains(kind))
                hashes = hashes.SetItem(kind, section.Hash);
            else if (kind != ObjectAssetCacheSectionKind.StaticResolvedVfx)
                hashes = hashes.Remove(kind);
        }

        return hashes;
    }

    private ObjectAssetCacheFile? PrepareFile(ObjectAssetCacheSnapshot snapshot, ObjectAssetCacheDirectory? previous, ObjectAssetCacheSectionSet group)
    {
        ObjectAssetCacheSectionSet changed = group & snapshot.Sections;
        ObjectAssetCacheSectionSet reusable = previous?.GetReusableSections(group) ?? ObjectAssetCacheSectionSet.None;
        if ((changed | reusable) == ObjectAssetCacheSectionSet.None)
            return null;

        var retainedFile = previous?.Manifest.Files.FirstOrDefault(file => file.SectionSet == reusable);
        if (changed == ObjectAssetCacheSectionSet.None && retainedFile is not null)
            return _payloads.Contains(retainedFile) ? retainedFile : null;

        var retain = reusable & ~changed;
        if (previous is not null)
            retain |= changed & snapshot.AwaitingNativePaths & previous.CompleteSections;

        var sections = previous is null ? [] : _payloads.ReadSections(previous, retain);
        foreach (var section in retain.EnumerateDescriptors())
        {
            if (!sections.TryGetValue(section.Kind, out var payload))
                continue;

            if (ObjectAssetCacheSectionReader.IsValid(section.Kind, payload))
                changed &= ~section.SectionSet;
            else
                sections.Remove(section.Kind);
        }

        if (changed != ObjectAssetCacheSectionSet.None)
            ObjectAssetCacheSerializer.SerializeSections(snapshot with { Sections = changed }, sections);
        else if (retainedFile is not null && sections.Count == retainedFile.Sections.Count)
            return retainedFile;

        return sections.Count == 0 ? null : _payloads.Write(ObjectAssetCacheSerializer.BuildSerializedData(sections));
    }

    private sealed class PublicationMutex : IDisposable
    {
        private readonly Mutex _mutex;

        public PublicationMutex(string name, ILogger logger)
        {
            _mutex = new Mutex(false, name);
            try
            {
                _ = _mutex.WaitOne();
            }
            catch (AbandonedMutexException ex)
            {
                try
                {
                    logger.LogWarning(ex, "previous object asset cache transaction was interrupted");
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }
            catch
            {
                _mutex.Dispose();
                throw;
            }
        }

        public void Dispose()
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            finally
            {
                _mutex.Dispose();
            }
        }
    }
}
