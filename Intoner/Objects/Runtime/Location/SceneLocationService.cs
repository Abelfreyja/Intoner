using Dalamud.Game.ClientState.Conditions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using Intoner.Objects.Api;
using Intoner.Objects.Assets;
using Intoner.Objects.Runtime;
using Intoner.Objects.Utils;
using Intoner.Utils;
using Lumina.Excel;
using Microsoft.Extensions.Logging;
using System.Diagnostics.CodeAnalysis;
using PlaceName = Lumina.Excel.Sheets.PlaceName;
using TerritoryType = Lumina.Excel.Sheets.TerritoryType;
using Weather = Lumina.Excel.Sheets.Weather;
using WeatherRate = Lumina.Excel.Sheets.WeatherRate;
using World = Lumina.Excel.Sheets.World;
using WorldDCGroupType = Lumina.Excel.Sheets.WorldDCGroupType;

namespace Intoner.Scene;

internal sealed class SceneLocationService : ISceneLocationService, IDisposable
{
    private readonly ILogger<SceneLocationService> _logger;
    private readonly IDataManager                  _gameData;
    private readonly IClientState                  _clientState;
    private readonly ICondition                    _condition;
    private readonly IFramework                    _framework;
    private readonly IPlayerState                  _playerState;

    private readonly Dictionary<ushort, SceneWorldInfo> _worlds = [];
    private readonly Dictionary<uint, string> _dataCenters = [];
    private readonly Dictionary<byte, SceneWeatherInfo> _weather = [];
    private readonly Dictionary<(string Path, uint Rate), Task<TerritoryWeather>> _territoryWeather = [];
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Lazy<IReadOnlyList<SceneTerritoryInfo>> _territories;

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
        IPlayerState playerState,
        ILogger<SceneLocationService> logger)
    {
        _logger      = logger;
        _gameData    = gameData;
        _clientState = clientState;
        _condition   = condition;
        _framework   = framework;
        _playerState = playerState;

        PublicWorlds = BuildWorldCatalog();
        _territories = new(BuildTerritoryCatalog);

        _condition.ConditionChange += HandleConditionChange;
        _clientState.TerritoryChanged += HandleTerritoryChanged;
        _clientState.Login += HandleLogin;
        _clientState.Logout += HandleLogout;
        _ = _framework.RunOnTick(PublishInitialLocation, delayTicks: 1, cancellationToken: _shutdown.Token);
    }

    public event Action? TransitionStarted;
    public event Action? LocationInvalidated;

    private bool CanReadLocation => !_disposed && !_isLoggingOut && _clientState.IsLoggedIn;

    public uint ObservedTerritoryId => _observedTerritoryId;

    public IReadOnlyList<SceneWorldInfo> PublicWorlds { get; }

    public IReadOnlyList<SceneTerritoryInfo> Territories => _territories.Value;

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

    public SceneWeatherInfo GetWeather(byte weatherId)
    {
        lock (_weather)
        {
            if (_weather.TryGetValue(weatherId, out var cached))
                return cached;

            if (_gameData.GetExcelSheet<Weather>(_gameData.Language)?.TryGetRow(weatherId, out Weather weather) == true
                && weather.Name.ToString() is { Length: > 0 } weatherName)
                return _weather[weatherId] = new(weatherId, weatherName, (uint)weather.Icon);

            return _weather[weatherId] = new(weatherId, $"Weather #{weatherId}", 0);
        }
    }

    public Task<TerritoryWeather> GetTerritoryWeatherAsync(uint territoryId)
    {
        if (_gameData.GetExcelSheet<TerritoryType>(_gameData.Language)?.TryGetRow(territoryId, out var territory) != true
            || territory.WeatherRate.ValueNullable is not WeatherRate rate)
            return Task.FromResult(TerritoryWeather.Empty);

        string path = GameDataAssetPathUtility.BuildTerritoryLayoutPath(territory.Bg.ExtractText());
        if (path.Length == 0)
            return Task.FromResult(TerritoryWeather.Empty);

        lock (_territoryWeather)
        {
            if (_disposed)
                return Task.FromResult(TerritoryWeather.Empty);

            var key = (path, rate.RowId);
            if (!_territoryWeather.TryGetValue(key, out var task) || task is { IsCompletedSuccessfully: true, Result.ShouldRetry: true })
                _territoryWeather[key] = task = LoadWeatherAsync(path, rate, _shutdown.Token);

            return task;
        }
    }

    private async Task<TerritoryWeather> LoadWeatherAsync(string path, WeatherRate rate, CancellationToken token)
    {
        try
        {
            return await TerritoryWeather.LoadAsync(_gameData, path, rate, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            return TerritoryWeather.Empty;
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "could not load weather for {Layout}", path);
            return new([], 0) { RetryAt = Environment.TickCount64 + (long)ObjectAssetFileUtility.AssetReadRetryDelay.TotalMilliseconds };
        }
    }

    public SceneCreationContext GetCurrentCreationContext()
        => FrameworkThreadUtility.Run(_framework, BuildCurrentCreationContext);

    public SceneLocationScope GetCurrentLocationScope()
        => FrameworkThreadUtility.Run(_framework, BuildCurrentLocationScope);

    public void Dispose()
    {
        lock (_territoryWeather)
        {
            if (_disposed)
                return;

            _disposed = true;
        }

        _shutdown.Cancel();
        _shutdown.Dispose();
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
        if (!CanReadLocation || _isTransitioning || IsBetweenAreas())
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

    private IReadOnlyList<SceneTerritoryInfo> BuildTerritoryCatalog()
    {
        if (_gameData.GetExcelSheet<TerritoryType>(_gameData.Language) is not { } territories)
            return [];

        ExcelSheet<PlaceName>? placeNames = _gameData.GetExcelSheet<PlaceName>(_gameData.Language);
        List<SceneTerritoryInfo> catalog = [];

        foreach (TerritoryType territory in territories)
        {
            if (territory.RowId == 0)
                continue;

            string name = ObjectTerritoryMetadata.GetDisplayName(territory, placeNames);

            if (!string.IsNullOrWhiteSpace(name))
                catalog.Add(new(territory.RowId, name));
        }

        return catalog.OrderBy(static territory => territory.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(static territory => territory.Id)
            .ToArray();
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
        _ = _framework.RunOnTick(PublishLocationInvalidation, delayTicks: 1, cancellationToken: _shutdown.Token);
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
        _ = _framework.RunOnTick(PublishObservedTerritory, delayTicks: 1, cancellationToken: _shutdown.Token);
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
        if (!CanReadLocation)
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
            _ = _framework.RunOnTick(RetryObservedTerritory, delay: TimeSpan.FromMilliseconds(250), cancellationToken: _shutdown.Token);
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
