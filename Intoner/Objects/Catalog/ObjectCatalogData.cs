using Intoner.Objects.Assets;
using Intoner.Services.Loading;
using System.Diagnostics.CodeAnalysis;

namespace Intoner.Objects.Catalog;

internal sealed class ObjectCatalogData
{
    private sealed record CatalogState(ObjectCatalogSection BgObjects, ObjectCatalogSection Furniture, ObjectCatalogSection Vfx)
    {
        public int EntryCount => BgObjects.Count + Furniture.Count + Vfx.Count;
    }

    private CatalogState _state;

    public ObjectCatalogData(
        IReadOnlyList<ObjectCatalogEntry> bgObjectEntries,
        IReadOnlyList<ObjectCatalogEntry> furnitureEntries,
        IReadOnlyList<ObjectCatalogEntry> vfxEntries)
    {
        ObjectCatalogSection furniture = new(ObjectCatalogKind.Furniture, "Furniture", furnitureEntries);
        ObjectCatalogSection models = new(ObjectCatalogKind.BgObject, "BgObjects", bgObjectEntries);
        _state = new(models.WithFurnitureAliases(furniture), furniture, new(ObjectCatalogKind.Vfx, "VFX", vfxEntries));
    }

    public ObjectCatalogSection BgObjects => Volatile.Read(ref _state).BgObjects;
    public ObjectCatalogSection Furniture => Volatile.Read(ref _state).Furniture;
    public ObjectCatalogSection Vfx => Volatile.Read(ref _state).Vfx;
    public int EntryCount => Volatile.Read(ref _state).EntryCount;

    public (IReadOnlyList<ObjectCatalogFurnitureResult> Furniture, ObjectCatalogBgObjectInfo? BgObject) FindModelReferences(string modelPath)
    {
        CatalogState state = Volatile.Read(ref _state);
        state.BgObjects.TryResolveEntry(modelPath, out ObjectCatalogEntry? entry);
        return (state.Furniture.FindFurnitureByModel(modelPath), entry?.BgObjectInfo);
    }

    public void PrepareSearchIndexes(LoadProgress progress)
    {
        CatalogState state = Volatile.Read(ref _state);
        progress.CancellationToken.ThrowIfCancellationRequested();
        int totalCount = state.EntryCount;
        if (totalCount == 0)
        {
            progress.Report(1d);
            progress.CancellationToken.ThrowIfCancellationRequested();
            return;
        }

        int completedCount = 0;
        progress.Report(0d);
        Prepare(state.BgObjects);
        Prepare(state.Furniture);
        Prepare(state.Vfx);

        void Prepare(ObjectCatalogSection section)
        {
            double start = completedCount / (double)totalCount;
            completedCount += section.Count;
            section.PrepareSearchIndex(progress.Slice(start, completedCount / (double)totalCount));
        }
    }

    public void ReplaceSections(
        IReadOnlyList<ObjectCatalogEntry>? bgObjectEntries = null,
        IReadOnlyList<ObjectCatalogEntry>? vfxEntries = null,
        IReadOnlyDictionary<string, ObjectCatalogEntry>? furniturePreviewUpdates = null,
        CancellationToken cancellationToken = default)
    {
        CatalogState currentState = Volatile.Read(ref _state);
        ObjectCatalogSection nextBgObjects = Replace(currentState.BgObjects, bgObjectEntries);
        HashSet<string>? updatedModelPaths = null;
        ObjectCatalogSection nextFurniture = furniturePreviewUpdates is null
            ? currentState.Furniture
            : currentState.Furniture.WithFurniturePreviewUpdates(furniturePreviewUpdates, cancellationToken, out updatedModelPaths);
        ObjectCatalogSection nextVfx = Replace(currentState.Vfx, vfxEntries);

        if (bgObjectEntries is not null || updatedModelPaths is { Count: > 0 })
        {
            nextBgObjects = nextBgObjects.WithFurnitureAliases(
                nextFurniture, cancellationToken, bgObjectEntries is null ? updatedModelPaths : null);
        }

        CatalogState nextState = new(nextBgObjects, nextFurniture, nextVfx);
        cancellationToken.ThrowIfCancellationRequested();
        Volatile.Write(ref _state, nextState);

        ObjectCatalogSection Replace(ObjectCatalogSection current, IReadOnlyList<ObjectCatalogEntry>? entries)
        {
            if (entries is null)
            {
                return current;
            }

            ObjectCatalogSection replacement = new(current.Kind, current.DisplayName, entries);
            replacement.PrepareSearchIndex(LoadProgress.Unreported(cancellationToken));
            return replacement;
        }
    }

    public IReadOnlyList<PreviewModelInfo> ResolvePreviewModels(ObjectCatalogKind kind, string placementPath)
        => TryResolveEntry(kind, placementPath, out ObjectCatalogEntry? entry)
            ? entry.PreviewModels
            : [];

    public bool TryResolveEntry(
        ObjectCatalogKind kind,
        string placementPath,
        [NotNullWhen(true)] out ObjectCatalogEntry? entry)
    {
        CatalogState state = Volatile.Read(ref _state);
        ObjectCatalogSection? section = kind switch
        {
            ObjectCatalogKind.BgObject => state.BgObjects,
            ObjectCatalogKind.Furniture => state.Furniture,
            ObjectCatalogKind.Vfx => state.Vfx,
            _ => null,
        };

        if (section is not null)
        {
            return section.TryResolveEntry(placementPath, out entry);
        }

        entry = null;
        return false;
    }
}