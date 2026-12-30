using Intoner.Services.Serialization;
using Intoner.Services.Storage;
using Microsoft.Extensions.Logging;
using System.Text.Json;

namespace Intoner.Objects.Collections;

internal sealed class ObjectCollectionStore(IPluginStoragePaths paths, IPluginFileSystem files, ILogger<ObjectCollectionStore> logger)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
    };

    private bool _canWrite;

    public IReadOnlyCollection<ObjectCollection> Load()
    {
        _canWrite = false;
        if (!files.FileExists(paths.ObjectCollectionsPath))
        {
            _canWrite = true;
            return [];
        }

        ObjectCollectionsFile? document;
        try
        {
            document = JsonSerializer.Deserialize<ObjectCollectionsFile>(JsonDocumentUtility.ReadFile(files, paths.ObjectCollectionsPath), JsonOptions);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "failed to load object collections");
            return [];
        }

        if (document is null)
            return [];

        if (document.Version != 1)
        {
            logger.LogWarning("unsupported object collections version {Version}", document.Version);
            return [];
        }

        if (document.Collections is null)
        {
            logger.LogWarning("object collections file has no collection list");
            return [];
        }

        Dictionary<string, ObjectCollection> records = new(StringComparer.OrdinalIgnoreCase);
        foreach (var record in document.Collections)
        {
            if (!ObjectCollection.TryNormalize(record, out var normalized))
                logger.LogWarning("skipping invalid persisted object collection record with collection id '{CollectionId}'", record?.CollectionId);
            else if (!records.TryAdd(normalized.CollectionId, normalized))
                logger.LogWarning("duplicate persisted object collection {CollectionId}; collection writes are disabled", normalized.CollectionId);
        }

        _canWrite = records.Count == document.Collections.Count;
        return records.Values;
    }

    public bool TrySave(IEnumerable<ObjectCollection> collections)
    {
        if (!_canWrite)
            return false;

        try
        {
            ObjectCollectionsFile document = new() { Collections = collections.Order(ObjectCollection.NameOrder).ToList() };
            JsonDocumentUtility.WriteFile(files, paths.ObjectCollectionsPath, JsonSerializer.Serialize(document, JsonOptions));
            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "failed to save object collections");
            return false;
        }
    }
}
