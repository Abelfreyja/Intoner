using Intoner.Objects.Library;
using Intoner.Objects.Models;
using Intoner.Objects.Runtime;
using Intoner.Objects.UI.Services;
using Intoner.Scene;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;

namespace Intoner.Objects.UI;

internal sealed partial class ObjectCreateActions
{
    private readonly IObjectSceneView         _sceneView;
    private readonly IHistoryCoordinator      _historyCoordinator;
    private readonly IObjectKindService       _objectKindService;
    private readonly IObjectHousingModePolicy _housingModePolicy;
    private readonly IScenePlacementService   _scenePlacementService;
    private readonly SceneEditorCommands      _sceneCommands;
    private readonly ObjectEditorCatalog      _catalogInfo;
    private readonly ObjectCreationDraft      _draft;

    private (long Revision, Guid? LayoutId, IReadOnlyList<string> Folders)? _placementFolders;

    public ObjectCreateActions(
        IObjectSceneView sceneView,
        IHistoryCoordinator historyCoordinator,
        IObjectKindService objectKindService,
        IObjectHousingModePolicy housingModePolicy,
        ObjectEditorCatalog catalogInfo,
        ObjectCreationDraft draft,
        IScenePlacementService scenePlacementService,
        SceneEditorCommands sceneCommands)
    {
        _sceneView             = sceneView;
        _historyCoordinator    = historyCoordinator;
        _objectKindService     = objectKindService;
        _housingModePolicy     = housingModePolicy;
        _scenePlacementService = scenePlacementService;
        _sceneCommands         = sceneCommands;
        _catalogInfo           = catalogInfo;
        _draft                 = draft;
    }

    internal bool CanPlaceObjectPreset(ObjectLibraryPreset preset)
        => TryResolvePlaceablePreset(preset, out _);

    private bool TryResolvePlaceablePreset(ObjectLibraryPreset preset, [NotNullWhen(true)] out ObjectLibraryPreset? resolved)
    {
        resolved = null;
        if (!_objectKindService.CanCreate(preset.Kind) || !ObjectLibraryRules.TryNormalizePreset(preset, out resolved))
        {
            return false;
        }

        ObjectHousingModeState housing = _housingModePolicy.GetState();
        return housing.TryValidateModel(resolved.Model, out _) && HasHousingFurnitureCapacity(housing, 1);
    }

    internal bool TryPlaceObjectPreset(ObjectLibraryPreset preset, SceneTransform? transform = null)
    {
        if (!TryResolvePlaceablePreset(preset, out ObjectLibraryPreset? resolved))
        {
            return false;
        }

        ObjectData model = _catalogInfo.ResolvePlacementModel(resolved.Model);
        return TryCreateFromPreset(resolved, model, transform?.Scale ?? resolved.Scale, transform);
    }

    internal bool CanPlaceDraft(ObjectKindInfo kindInfo)
    {
        if (!kindInfo.CanCreate || !_draft.HasCurrentCreateAsset())
        {
            return false;
        }

        if (kindInfo.Kind != ObjectKind.Furniture)
        {
            return true;
        }

        ObjectHousingModeState housing = _housingModePolicy.GetState();
        return housing.AllowsFurniturePath(_draft.Furniture.Model.SharedGroupPath) && HasHousingFurnitureCapacity(housing, 1);
    }

    internal bool TryPlaceDraft()
    {
        ObjectLibraryPreset preset = _draft.CaptureCreatePreset();
        return TryCreateFromPreset(preset, preset.Model, preset.Kind == ObjectKind.Light ? null : preset.Scale);
    }

    private bool TryCreateFromPreset(
        ObjectLibraryPreset preset,
        ObjectData model,
        Vector3? scale,
        SceneTransform? transform = null)
    {
        ObjectPlacementOverrides overrides = new()
        {
            Name = _catalogInfo.ResolveObjectName(model),
            Visible = preset.Visible,
            FolderPath = ResolvePlacementDestination().FolderPath,
            Position = transform?.Position,
            RotationDegrees = transform?.RotationDegrees,
            Scale = scale,
            Model = model,
        };
        return _historyCoordinator.TryCreateObject(
            ObjectEditorCatalog.ResolveCreateObjectTitle(preset.Kind),
            preset.Kind,
            overrides);
    }

    internal bool TryOpenLibraryEntry(ObjectLibrarySnapshot library, Guid entryId)
    {
        ObjectLibraryEntry? currentEntry = ObjectLibraryQuery.FindEntry(library, entryId);
        if (currentEntry is null || currentEntry.Preset is { } preset && !CanUseLibraryPreset(preset))
        {
            return false;
        }

        _draft.SelectLibraryEntry(library, currentEntry);
        return true;
    }

    internal bool CanUseLibraryPreset(ObjectLibraryPreset preset)
        => _housingModePolicy.GetState().TryValidateModel(preset.Model, out _);

    internal (Guid? LayoutId, string FolderPath) ResolvePlacementDestination()
    {
        Guid? layoutId = _sceneView.GetCreationLayoutId();
        long revision = _sceneView.GetPersistentSceneRevision();

        if (_placementFolders is not { } cached || cached.Revision != revision || cached.LayoutId != layoutId)
        {
            cached = (revision, layoutId, _sceneView.GetPlacedFolders(layoutId));
            _placementFolders = cached;
        }

        return (layoutId, _draft.ResolveCreatePlacementFolderPath(layoutId, cached.Folders));
    }

    private bool HasHousingFurnitureCapacity(ObjectHousingModeState housing, int additionalCount)
        => !housing.IsHousingMode
            || housing.AllowsFurnitureCount(HousingFurnitureCounter.Count(_sceneView.GetPlacedObjectSnapshots()), additionalCount);
}
