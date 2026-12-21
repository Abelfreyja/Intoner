using Intoner.Objects.Api;
using Intoner.Objects.Utils;
using System.Diagnostics.CodeAnalysis;

namespace Intoner.Scene;

/// <summary> resolves the current scene location and creation context </summary>
internal interface ISceneLocationService
{
    /// <summary> raised when the game starts changing location </summary>
    event Action? TransitionStarted;

    /// <summary> raised after a game location transition may have changed the current scope </summary>
    event Action? LocationInvalidated;

    /// <summary> samples the transition flags on the framework thread and publishes changes </summary>
    bool RefreshTransition();

    /// <summary> last territory published by the framework, or zero while logged out or changing location </summary>
    uint ObservedTerritoryId { get; }

    /// <summary> gets public worlds ordered by data center and world name </summary>
    IReadOnlyList<SceneWorldInfo> PublicWorlds { get; }

    /// <summary> gets named territories ordered by their localized display name </summary>
    IReadOnlyList<SceneTerritoryInfo> Territories { get; }

    /// <summary> resolves a world and its data center from the game sheets </summary>
    /// <param name="worldId">the world row id</param>
    /// <param name="world">the resolved world when found</param>
    /// <returns>true when the world has a name and a valid data center</returns>
    bool TryResolveWorld(ushort worldId, [NotNullWhen(true)] out SceneWorldInfo? world);

    /// <summary> resolves a data center name from the game sheets </summary>
    bool TryResolveDataCenter(uint dataCenterId, [NotNullWhen(true)] out string? name);

    /// <summary> checks the world selection against the game sheets </summary>
    bool IsValidWorldSelection(ObjectWorldSelection? selection);

    /// <summary> matches an authored location against the current world and address </summary>
    bool MatchesLocation(SceneCreationContext location, SceneLocationScope current);

    /// <summary> resolves the territory name and search terms from the game sheets </summary>
    ObjectTerritoryMetadata GetTerritoryMetadata(uint territoryId);

    /// <summary> resolves a weather name and icon in the client language </summary>
    SceneWeatherInfo GetWeather(byte weatherId);

    /// <summary> resolves the territory's supported weather, with forecast choices first </summary>
    Task<TerritoryWeather> GetTerritoryWeatherAsync(uint territoryId);

    /// <summary> gets the current creation context for new placed items </summary>
    SceneCreationContext GetCurrentCreationContext();

    /// <summary> gets the current location scope used for item activation </summary>
    SceneLocationScope GetCurrentLocationScope();
}
