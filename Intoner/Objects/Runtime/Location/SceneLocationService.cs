using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using Intoner.Objects.Api;
using Intoner.Objects.Runtime;
using Intoner.Objects.Utils;
using Intoner.Utils;
using System.Diagnostics.CodeAnalysis;
using World = Lumina.Excel.Sheets.World;
using WorldDCGroupType = Lumina.Excel.Sheets.WorldDCGroupType;

namespace Intoner.Scene;

internal sealed class SceneLocationService : ISceneLocationService, IDisposable
{
    private readonly IDataManager _gameData;
    private readonly IClientState _clientState;
    private readonly ICondition _condition;
    private readonly IFramework _framework;
    private readonly IPlayerState _playerState;
    private readonly Dictionary<ushort, SceneWorldInfo> _worlds = [];
    private readonly Dictionary<uint, string> _dataCenters = [];

    private volatile uint _observedTerritoryId;
    private bool _locationInvalidationScheduled;
    private bool _territoryRetryScheduled;
    private bool _isLoggingOut;
    private bool _isTransitioning;
    private bool _disposed;

    public SceneLocationService(
        IDataManager gameData,
        IClientState clientState,
        ICondition condition,
        IFramework framework,
        IPlayerState playerState)
    {
        _gameData = gameData;
        _clientState = clientState;
        _condition = condition;
        _framework = framework;
        _playerState = playerState;
        PublicWorlds = BuildWorldCatalog();

        _condition.ConditionChange += HandleConditionChange;
        _clientState.TerritoryChanged += HandleTerritoryChanged;
        _clientState.Login += HandleLogin;
        _clientState.Logout += HandleLogout;
        _ = _framework.RunOnTick(PublishInitialLocation, delayTicks: 1);
    }

    public event Action? TransitionStarted;
    public event Action? LocationInvalidated;

    public uint ObservedTerritoryId => _observedTerritoryId;

    public IReadOnlyList<SceneWorldInfo> PublicWorlds { get; }

    public bool TryResolveWorld(ushort worldId, [NotNullWhen(true)] out SceneWorldInfo? world)
        => _worlds.TryGetValue(worldId, out world);

    public bool TryResolveDataCenter(uint dataCenterId, [NotNullWhen(true)] out string? name)
        => _dataCenters.TryGetValue(dataCenterId, out name);

    public bool IsValidWorldSelection(ObjectWorldSelection? selection)
    {
        if (selection is null)
        {
            return true;
        }

        foreach (uint id in selection.DataCenterIds.AsSpan())
        {
            if (!_dataCenters.ContainsKey(id))
            {
                return false;
            }
        }

        foreach (ushort id in selection.WorldIds.AsSpan())
        {
            if (!_worlds.ContainsKey(id))
            {
                return false;
            }
        }

        return true;
    }

    public bool MatchesLocation(SceneCreationContext location, SceneLocationScope current)
        => location.MatchesLocation(current, TryResolveWorld(current.WorldId, out SceneWorldInfo? world) ? world.DataCenterId : 0);

    public ObjectTerritoryMetadata GetTerritoryMetadata(uint territoryId)
        => ObjectTerritoryMetadata.FromId(territoryId, _gameData);

    public SceneCreationContext GetCurrentCreationContext()
        => FrameworkThreadUtility.Run(_framework, BuildCurrentCreationContext);

    public SceneLocationScope GetCurrentLocationScope()
        => FrameworkThreadUtility.Run(_framework, BuildCurrentLocationScope);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _observedTerritoryId = 0;
        _condition.ConditionChange -= HandleConditionChange;
        _clientState.TerritoryChanged -= HandleTerritoryChanged;
        _clientState.Login -= HandleLogin;
        _clientState.Logout -= HandleLogout;
    }

    private SceneCreationContext BuildCurrentCreationContext()
    {
        SceneLocationScope scope = BuildCurrentLocationScope();
        return SceneCreationContext.FromScope(scope, GetTerritoryMetadata(scope.TerritoryId).TerritoryName);
    }

    private unsafe SceneLocationScope BuildCurrentLocationScope()
    {
        if (_isTransitioning || IsBetweenAreas())
        {
            return default;
        }

        uint territoryId = _clientState.TerritoryType;
        uint divisionId = 0;
        uint wardId = 0;
        uint houseId = 0;
        uint roomId = 0;

        HousingManager* housingManager = HousingManager.Instance();
        if (housingManager != null)
        {
            bool inside = housingManager->IsInside();

            if (inside || housingManager->IsInWorkshop())
            {
                HouseId house = inside ? housingManager->GetCurrentIndoorHouseId() : housingManager->WorkshopTerritory->HouseId;

                if (house.Id == ulong.MaxValue)
                {
                    return default;
                }

                if (inside)
                {
                    territoryId = HousingManager.GetOriginalHouseTerritoryTypeId();
                    roomId = (uint)house.RoomNumber;
                }

                wardId = house.WardIndex + 1u;
                houseId = house.PlotIndex + 1u;
                divisionId = ObjectHousingAddress.GetPlotDivision(houseId);

                if (house.IsApartment)
                {
                    houseId = ObjectHousingAddress.ApartmentHouseId;
                    divisionId = house.ApartmentDivision + 1u;
                }
            }
            else if (housingManager->IsOutside())
            {
                HouseId house = housingManager->OutdoorTerritory->HouseId;
                wardId = house.WardIndex + 1u;
                divisionId = housingManager->GetCurrentDivision();
            }
        }

        return new SceneLocationScope(
            (ushort)_playerState.CurrentWorld.RowId,
            territoryId,
            divisionId,
            wardId,
            houseId,
            roomId);
    }

    private IReadOnlyList<SceneWorldInfo> BuildWorldCatalog()
    {
        List<SceneWorldInfo> publicWorlds = [];
        var dataCenters = _gameData.GetExcelSheet<WorldDCGroupType>(_gameData.Language);
        foreach (World world in _gameData.GetExcelSheet<World>(_gameData.Language))
        {
            // Unknown0 is the logical DC. DataCenter groups worlds for regional matching.
            if (world.RowId == 0 || world.RowId > ushort.MaxValue || !dataCenters.TryGetRow(world.Unknown0, out WorldDCGroupType logicalDc))
            {
                continue;
            }

            string name = world.Name.ToString();
            string dataCenterName = logicalDc.Name.ToString();
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(dataCenterName))
            {
                continue;
            }

            SceneWorldInfo info = new((ushort)world.RowId, name, logicalDc.RowId, dataCenterName);
            _worlds.Add(info.Id, info);
            _dataCenters.TryAdd(info.DataCenterId, info.DataCenterName);
            if (world.IsPublic)
            {
                publicWorlds.Add(info);
            }
        }

        return publicWorlds.OrderBy(static world => world.DataCenterName, StringComparer.Ordinal)
            .ThenBy(static world => world.Name, StringComparer.Ordinal)
            .ToArray();
    }

    private void PublishInitialLocation()
    {
        if (_disposed)
        {
            return;
        }

        RefreshTransition();
        PublishObservedTerritory();
    }

    private void HandleConditionChange(ConditionFlag flag, bool _)
    {
        if (_disposed || flag is not (ConditionFlag.BetweenAreas or ConditionFlag.BetweenAreas51))
        {
            return;
        }

        RefreshTransition();
    }

    public bool RefreshTransition()
    {
        bool isTransitioning = IsBetweenAreas();

        if (_isTransitioning == isTransitioning)
        {
            return isTransitioning;
        }

        _isTransitioning = isTransitioning;
        if (isTransitioning)
        {
            _observedTerritoryId = 0;
            TransitionStarted?.Invoke();
        }
        else
        {
            ScheduleLocationInvalidation();
        }

        return isTransitioning;
    }

    private void ScheduleLocationInvalidation()
    {
        if (_disposed
            || _locationInvalidationScheduled
            || _isTransitioning)
        {
            return;
        }

        _locationInvalidationScheduled = true;
        _ = _framework.RunOnTick(PublishLocationInvalidation, delayTicks: 1);
    }

    private void PublishLocationInvalidation()
    {
        _locationInvalidationScheduled = false;

        if (_disposed || _isTransitioning || RefreshTransition())
        {
            return;
        }

        PublishObservedTerritory();
        LocationInvalidated?.Invoke();
    }

    private void HandleLogin()
    {
        _isLoggingOut = false;
        _ = _framework.RunOnTick(PublishObservedTerritory, delayTicks: 1);
    }

    private void HandleLogout(int type, int code)
    {
        _isLoggingOut = true;
        _observedTerritoryId = 0;
    }

    private void HandleTerritoryChanged(uint territoryId)
        => PublishObservedTerritory();

    private void PublishObservedTerritory()
    {
        if (_disposed || _isLoggingOut || !_clientState.IsLoggedIn)
        {
            _observedTerritoryId = 0;
            return;
        }

        if (_locationInvalidationScheduled)
        {
            return;
        }

        _observedTerritoryId = BuildCurrentLocationScope().TerritoryId;
        if (_observedTerritoryId == 0 && !_territoryRetryScheduled && !_isTransitioning && !IsBetweenAreas())
        {
            _territoryRetryScheduled = true;
            _ = _framework.RunOnTick(RetryObservedTerritory, delay: TimeSpan.FromMilliseconds(250));
        }
    }

    private void RetryObservedTerritory()
    {
        _territoryRetryScheduled = false;
        if (_observedTerritoryId == 0)
        {
            PublishObservedTerritory();
        }
    }

    private bool IsBetweenAreas()
        => _condition[ConditionFlag.BetweenAreas] || _condition[ConditionFlag.BetweenAreas51];
}
