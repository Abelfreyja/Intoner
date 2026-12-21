using Intoner.Objects.Library;
using Intoner.Objects.Models;
using Intoner.Objects.Runtime;
using Intoner.Scene;
using System.Numerics;

namespace Intoner.Objects.UI;

internal sealed partial class ObjectCreateActions
{
    internal bool CanPlaceEnvironment => _sceneView.GetCurrentLocationContext().IsAssigned;

    internal bool TryPlaceEnvironment(SceneEnvironment environment)
        => _sceneCommands.TryPlaceEnvironment(environment, ResolvePlacementDestination());

    // library snapshots validate prefab relationships before publication
    internal bool CanPlaceLibraryPrefab(ObjectLibraryPrefab prefab, IReadOnlyList<ObjectLibraryEntry> entries)
    {
        if (entries.Count == 0 || entries.Count != prefab.EntryIds.Count)
            return false;

        ObjectHousingModeState housing = _housingModePolicy.GetState();
        int objects = 0;
        for (int index = 0; index < entries.Count; ++index)
        {
            ObjectLibraryEntry entry = entries[index];

            if (entry.Id != prefab.EntryIds[index])
                return false;

            if (entry.Environment is not null)
                continue;

            if (entry.Preset is not { } preset || !_objectKindService.CanCreate(preset.Kind) || !housing.TryValidateModel(preset.Model, out _))
                return false;

            ++objects;
        }

        return (objects == entries.Count || CanPlaceEnvironment) && (objects == 0 || HasHousingFurnitureCapacity(housing, objects));
    }

    internal bool TryPlaceLibraryPrefab(ObjectLibraryPrefab prefab, IReadOnlyList<ObjectLibraryEntry> entries,
        bool atPlayer, PrefabPlacementContainer container)
    {
        if (!CanPlaceLibraryPrefab(prefab, entries))
            return false;

        Vector3? anchor = null;
        if (atPlayer)
        {
            if (!_scenePlacementService.TryResolveFromPlayer(out SceneTransform player))
                return false;

            anchor = player.Position;
        }

        if (!ObjectLibraryPrefabPlacementResolver.TryResolve(entries, anchor, out IReadOnlyList<ObjectSnapshot> snapshots))
            return false;

        ObjectLibraryPrefabSource source = new(prefab.CapturedIn, snapshots)
        {
            Color = prefab.Color,
            Environments = entries.Select(static entry => entry.Environment).OfType<SceneEnvironment>().ToArray(),
        };
        return _sceneCommands.TryPlacePrefab(prefab.Name, source, ResolvePlacementDestination(), container);
    }
}
