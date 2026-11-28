using Intoner.Objects.Library;
using Intoner.Objects.Models;
using Intoner.Objects.Runtime;
using Intoner.Objects.Utils;
using Intoner.Scene;
using System.Numerics;

namespace Intoner.Objects.UI;

internal sealed partial class ObjectCreateActions
{
    // library snapshots validate prefab relationships before publication
    internal bool CanPlaceLibraryPrefab(IReadOnlyList<ObjectLibraryEntry> entries)
    {
        if (entries.Count == 0)
        {
            return false;
        }

        ObjectHousingModeState housing = _housingModePolicy.GetState();
        for (int index = 0; index < entries.Count; ++index)
        {
            ObjectLibraryPreset preset = entries[index].Preset;
            if (!_objectKindService.CanCreate(preset.Kind) || !housing.TryValidateModel(preset.Model, out _))
            {
                return false;
            }
        }

        return HasHousingFurnitureCapacity(housing, entries.Count);
    }

    internal bool TryPlaceLibraryPrefab(ObjectLibraryPrefab prefab, IReadOnlyList<ObjectLibraryEntry> entries,
        bool atPlayer, PrefabPlacementContainer container)
    {
        if (!TryResolvePrefabPlacements(entries, atPlayer, out IReadOnlyList<ObjectLibraryPrefabPlacement> placements))
        {
            return false;
        }

        (Guid? layoutId, string parentFolder) = ResolvePlacementDestination();
        IReadOnlyList<ObjectSnapshot> snapshots = BuildPrefabSnapshots(placements, parentFolder, layoutId);
        return _sceneCommands.TryPlacePrefab(prefab.Name, snapshots, container, prefab.Color);
    }

    private bool TryResolvePrefabPlacements(
        IReadOnlyList<ObjectLibraryEntry> entries,
        bool atPlayer,
        out IReadOnlyList<ObjectLibraryPrefabPlacement> placements)
    {
        if (!CanPlaceLibraryPrefab(entries))
        {
            placements = [];
            return false;
        }

        Vector3? targetAnchor = null;

        if (atPlayer)
        {
            if (!_scenePlacementService.TryResolveFromPlayer(out SceneTransform playerPlacement))
            {
                placements = [];
                return false;
            }

            targetAnchor = playerPlacement.Position;
        }

        return ObjectLibraryPrefabPlacementResolver.TryResolve(entries, targetAnchor, out placements);
    }

    private static IReadOnlyList<ObjectSnapshot> BuildPrefabSnapshots(
        IReadOnlyList<ObjectLibraryPrefabPlacement> placements,
        string folderPath,
        Guid? layoutId)
    {
        Dictionary<Guid, Guid> objectIds = new(placements.Count);
        ObjectSnapshot[] result = new ObjectSnapshot[placements.Count];
        for (int index = 0; index < placements.Count; ++index)
        {
            ObjectLibraryPrefabPlacement placement = placements[index];
            ObjectLibraryEntry entry = placement.Entry;
            Guid id = Guid.NewGuid();
            objectIds.Add(entry.Id, id);
            ObjectData model = entry.Preset.Model is FurnitureModel furniture
                ? ObjectSnapshotUtility.RemapFurnitureAttachment(furniture, entry.AttachmentParentEntryId, objectIds)
                : entry.Preset.Model;

            result[index] = new ObjectSnapshot
            {
                Id = id,
                Name = entry.Name,
                Visible = entry.Preset.Visible,
                FolderPath = folderPath,
                LayoutId = layoutId,
                Transform = placement.Transform,
                Model = model,
            };
        }

        return result;
    }
}
