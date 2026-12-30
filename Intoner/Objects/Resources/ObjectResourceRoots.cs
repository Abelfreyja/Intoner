using Intoner.Objects.Models;
using Intoner.Objects.Utils;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Resources;

internal readonly record struct ObjectResourceKey(string Path, string CollectionId, long Revision)
{
    public static ObjectResourceKey? Resolve(IObjectResolvedCollectionStore collections, string path, string collectionId)
    {
        path = ObjectResolvedPath.FromGamePath(path).Path.ToLowerInvariant();
        if (path.Length == 0)
            return null;

        if (collectionId.Length == 0)
            return new(path, string.Empty, 0);

        return collections.TryGetCollection(collectionId, out var collection) && collection.GetResourceRevision(path) is { } revision
            ? new(path, collection.CollectionId, revision) : null;
    }

    public bool IsCurrent(IObjectResolvedCollectionStore collections)
        => CollectionId is "" || collections.TryGetCollection(CollectionId, out var collection) && Matches(collection);

    public bool Matches(ObjectCollectionResolveData? collection)
        => collection is null
            ? CollectionId is ""
            : string.Equals(collection.CollectionId, CollectionId, StringComparison.Ordinal) && collection.GetResourceRevision(Path) == Revision;
}

internal readonly record struct ObjectResourceRoots(string Primary, string Collision)
{
    public static ObjectResourceRoots FromModel(ObjectData model)
        => new(ObjectSnapshotUtility.GetRootResourcePath(model),
            model is BgObjectModel { ColliderDefinition: { Kind: BgCollisionKind.Mesh } definition } ? definition.PcbPath : string.Empty);

    public bool IsEmpty => Primary.Length == 0 && Collision.Length == 0;

    public ObjectResourceRevision MissingCollectionRevision
        => new(0, Collision.Length == 0 ? 0 : null);

    public long? GetCollisionRevision(string collectionId, ObjectCollectionResolveData? collection)
    {
        if (collectionId.Length == 0)
            return 0;

        return collection is null ? MissingCollectionRevision.Collision : collection.GetResourceRevision(Collision);
    }

    public ObjectResourceRevision? GetLoadedRevision(string collectionId, ObjectCollectionResolveData? collection, out long? collisionRevision)
    {
        collisionRevision = GetCollisionRevision(collectionId, collection);

        if (collectionId.Length == 0 || collection is null || IsEmpty)
        {
            return new(0, collisionRevision);
        }

        return collection.GetResourceRevision(Primary) is { } primary
            ? new(primary, collisionRevision) { UsesResourceScope = collection.Redirects.Count > 0 } : null;
    }

    public override string ToString()
        => $"{Primary}|{Collision}";
}

[StructLayout(LayoutKind.Auto)]
internal readonly record struct ObjectResourceRevision(long Primary, long? Collision)
{
    public static ObjectResourceRevision GameResources { get; } = new(0, 0);

    public bool UsesResourceScope { get; init; }
}
