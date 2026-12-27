using Intoner.Objects.Models;
using Intoner.Objects.Utils;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Resources;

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
