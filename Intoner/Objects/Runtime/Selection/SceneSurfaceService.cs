using Dalamud.Plugin.Services;
using Intoner.Utils;
using System.Collections.Immutable;
using System.Numerics;

namespace Intoner.Scene;

/// <summary> resolves world surfaces and captures local scene geometry for surface dragging </summary>
internal interface ISceneSurfaceService
{
    /// <summary> captures active persisted item geometry while excluding the items being dragged </summary>
    SceneSurfaceTargets CaptureGeometryTargets(IReadOnlySet<Guid> excludedItemIds);

    /// <summary> resolves the nearest native world surface hit </summary>
    bool TryResolveWorldHit(Vector3 rayOrigin, Vector3 rayDirection, out SceneSurfaceHit hit);
}

internal sealed class SceneSurfaceService : ISceneSurfaceService
{
    private readonly IFramework _framework;
    private readonly ISceneItemService _sceneItems;
    private readonly ISceneSelectionGeometryProvider _geometryProvider;
    private readonly IScenePlacementService _placementService;

    public SceneSurfaceService(
        IFramework framework,
        ISceneItemService sceneItems,
        ISceneSelectionGeometryProvider geometryProvider,
        IScenePlacementService placementService)
    {
        _framework = framework;
        _sceneItems = sceneItems;
        _geometryProvider = geometryProvider;
        _placementService = placementService;
    }

    public SceneSurfaceTargets CaptureGeometryTargets(IReadOnlySet<Guid> excludedItemIds)
        => new(FrameworkThreadUtility.Run(_framework,
            () => SceneSelectionCollector.Capture(_sceneItems, SceneGeometryPurpose.SurfacePlacement, excludedItemIds)), _geometryProvider);

    public bool TryResolveWorldHit(Vector3 rayOrigin, Vector3 rayDirection, out SceneSurfaceHit hit)
        => _placementService.TryResolveFromRay(rayOrigin, rayDirection, out hit);
}

internal sealed class SceneSurfaceTargets(SceneSelectionCollector draws, ISceneSelectionGeometryProvider geometryProvider)
{
    private SceneSelectionCollector? _draws = draws;
    private readonly ImmutableArray<SceneSurfaceGeometryTarget>.Builder _targets =
        ImmutableArray.CreateBuilder<SceneSurfaceGeometryTarget>(draws.ModelDraws.Count + draws.PrimitiveDraws.Count);
    private Task<SceneSelectionGeometry?>? _loading;
    private int _nextModel;

    private ImmutableArray<SceneSurfaceGeometryTarget> _prepared;

    public bool TryGetTargets(out ImmutableArray<SceneSurfaceGeometryTarget> targets)
    {
        targets = _prepared;

        if (_draws is not { } captured)
            return true;

        while (_nextModel < captured.ModelDraws.Count)
        {
            var draw = captured.ModelDraws[_nextModel];
            _loading ??= geometryProvider.GetRaycastGeometryAsync(draw.ModelPath);

            if (!_loading.IsCompleted)
                return false;

            if (!_loading.IsCanceled && _loading.GetAwaiter().GetResult() is { } geometry)
                Add(draw.ItemId, geometry, draw.WorldTransform);

            _loading = null;
            ++_nextModel;
        }

        foreach (var draw in captured.PrimitiveDraws)
            Add(draw.ItemId, SceneSelectionPrimitiveGeometry.Resolve(draw.PrimitiveKind), draw.WorldTransform);

        targets = _prepared = _targets.DrainToImmutable();
        _draws = null;
        return true;
    }

    private void Add(Guid id, SceneSelectionGeometry geometry, Matrix4x4 transform)
    {
        if (SceneGeometryRaycaster.TryCreateTarget(geometry, transform, out var target))
            _targets.Add(new(id, target));
    }
}
