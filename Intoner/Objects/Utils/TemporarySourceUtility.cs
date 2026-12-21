using Intoner.Objects.Models;
using System.Collections.Immutable;

namespace Intoner.Objects.Utils;

internal static class TemporarySourceUtility
{
    public static string NormalizeKey(string? sourceKey)
        => TextUtility.TrimOrEmpty(sourceKey);

    public static bool IsValidWrite(string sourceKey, Guid sessionId, long revision)
        => sourceKey.Length > 0 && sessionId != Guid.Empty && revision > 0;

    public static string ResolveName(string? existingName, string requestedName, string fallback)
    {
        string normalizedName = TextUtility.TrimOrEmpty(requestedName);
        return normalizedName.Length > 0
            ? normalizedName
            : TextUtility.TrimOrFallback(existingName, fallback);
    }

    public static (ImmutableArray<ObjectSnapshot> Objects, ImmutableArray<ObjectSnapshot> RuntimeObjects) PrepareObjects(
        string sourceKey, IEnumerable<ObjectSnapshot> objects)
    {
        var ordered = objects.OrderBy(static snapshot => snapshot.CreatedAtUtc).ToImmutableArray();
        if (ordered.IsEmpty)
            return ([], []);

        Dictionary<Guid, Guid>? ids = ordered.Any(static item => item.Model is FurnitureModel { AttachmentParentId: not null })
            ? ordered.ToDictionary(static item => item.Id, item => ObjectIdentityUtility.CreateTemporaryObjectId(sourceKey, item.Id))
            : null;
        var runtime = ImmutableArray.CreateBuilder<ObjectSnapshot>(ordered.Length);
        foreach (ObjectSnapshot snapshot in ordered)
        {
            runtime.Add(snapshot with
            {
                Id = ids?[snapshot.Id] ?? ObjectIdentityUtility.CreateTemporaryObjectId(sourceKey, snapshot.Id),
                LayoutId = null,
                Model = ids != null && snapshot.Model is FurnitureModel { AttachmentParentId: { } parent } furniture
                    ? ObjectSnapshotUtility.RemapFurnitureAttachment(furniture, parent, ids) : snapshot.Model,
                CollectionId = snapshot.CollectionId.Length == 0
                    ? string.Empty
                    : ObjectIdentityUtility.CreateTemporaryCollectionId(sourceKey, snapshot.CollectionId),
            });
        }

        return (ordered, runtime.MoveToImmutable());
    }
}
