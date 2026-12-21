using Dalamud.Plugin;
using Dalamud.Plugin.Ipc;
using Dalamud.Plugin.Services;
using Intoner.Objects.Interop;
using Intoner.Objects.Runtime;
using System.Collections.Immutable;
using System.Runtime.InteropServices;

namespace Intoner.Scene;

internal sealed record SceneEnvironmentReading(
    SceneLocationScope Location,
    int? MinuteOfDay,
    byte? WeatherId,
    EnvironmentAppearance Appearance);

[StructLayout(LayoutKind.Auto)]
internal readonly record struct SceneEnvironmentActivity
{
    public SceneLocationScope Location { get; init; }
    public uint DataCenterId { get; init; }
    public SceneEnvironmentComposition? Applied { get; init; }
    public bool SuspendedInGPose { get; init; }
    public bool Paused { get; init; }
    public bool OverrideAvailable { get; init; }
    public EnvironmentOutput UnavailableOutputs { get; init; }
    public WeatherLoadState WeatherState { get; init; }
    public EnvironmentOutput ExternalOutputs { get; init; }

    public bool Contributes(Guid? layoutId, Guid id)
        => Applied is { } applied && applied.TryGetContribution(layoutId, id, out var fields) && IsActive(fields.Outputs);

    public bool IsActive(EnvironmentOutput outputs)
        => OverrideAvailable && (outputs & ~(UnavailableOutputs | ExternalOutputs)) != EnvironmentOutput.None;
}

/// <summary> applies the environment settings for the current location outside /gpose </summary>
internal interface ISceneEnvironmentRuntime
{
    /// <summary> the current location, active environments, and settings controlled by other plugins </summary>
    SceneEnvironmentActivity Activity { get; }
    /// <summary> pending inspector edits, applied at the same priority as the saved environments </summary>
    SceneEnvironmentPreview? Preview { get; set; }
    /// <summary> requests live values and returns the latest reading if it matches the requested location </summary>
    SceneEnvironmentReading? Inspect(SceneCreationContext location);
    /// <summary> requests a pause or resume on the next framework update </summary>
    bool IsPaused { get; set; }
    /// <summary> updates the active environments on the framework thread </summary>
    void Update();
    /// <summary> clears environment overrides and previews on a location change or shutdown </summary>
    void Clear();
}

internal sealed class SceneEnvironmentRuntime(
    IObjectPersistenceState workspace,
    ITemporarySourceStore temporary,
    ISceneLocationService locations,
    IClientState client,
    IDalamudPluginInterface plugin,
    IEnvironmentPresentationService presentation) : ISceneEnvironmentRuntime
{
    private readonly ICallGateSubscriber<bool> _customTime    = plugin.GetIpcSubscriber<bool>("Weatherman.IsTimeCustom");
    private readonly ICallGateSubscriber<bool> _customWeather = plugin.GetIpcSubscriber<bool>("Weatherman.IsWeatherCustom");

    private SceneEnvironmentSources? _sources;
    private ImmutableArray<ImmutableArray<SceneEnvironment>> _temporarySources;
    private bool _hasPresets;
    private SceneLocationScope _resolvedLocation;
    private uint _dataCenterId;
    private Task<TerritoryWeather>? _weatherTask;
    private TerritoryWeather _weather = TerritoryWeather.Empty;
    private SceneEnvironmentComposition? _composition;
    private SceneEnvironmentPreview? _resolvedPreview;
    private long _nextOwnershipCheck;

    private volatile SceneCreationContext? _inspected;
    private volatile SceneEnvironmentReading? _reading;
    private long _inspectUntil;
    private long _nextRead;

    public SceneEnvironmentActivity Activity { get; private set; }

    public SceneEnvironmentPreview? Preview
    {
        get => Volatile.Read(ref field);
        set => Volatile.Write(ref field, value);
    }

    public SceneEnvironmentReading? Inspect(SceneCreationContext location)
    {
        _inspected = location;
        Volatile.Write(ref _inspectUntil, Environment.TickCount64 + 1000);
        var reading = _reading;
        return reading is not null && locations.MatchesLocation(location, reading.Location) ? reading : null;
    }

    public bool IsPaused
    {
        get => Volatile.Read(ref field);
        set => Volatile.Write(ref field, value);
    }

    public void Update()
    {
        if (locations.ObservedTerritoryId == 0)
        {
            Clear();
            return;
        }

        var preview = Preview;
        var sources = workspace.CaptureEnvironments(_sources);
        var temporarySources = temporary.GetEnvironmentSources();
        bool presetsChanged = temporarySources != _temporarySources || sources.ChangedSince(_sources, _composition?.Conflicts);
        _sources = sources;

        if (presetsChanged)
        {
            _hasPresets = sources.HasEnabledPresets(temporarySources);
            _temporarySources = temporarySources;
        }

        long now = Environment.TickCount64;
        SceneCreationContext? inspected = now < Volatile.Read(ref _inspectUntil) ? _inspected : null;
        SceneLocationScope location = !_hasPresets && inspected is null && preview is null ? default : locations.GetCurrentLocationScope().Normalize();

        if (location != _resolvedLocation)
        {
            if (location.TerritoryId != _resolvedLocation.TerritoryId)
            {
                _weatherTask = location.TerritoryId == 0 ? null : locations.GetTerritoryWeatherAsync(location.TerritoryId);
                _weather = TerritoryWeather.Empty;
            }

            _resolvedLocation = location;
            _dataCenterId = locations.TryResolveWorld(location.WorldId, out SceneWorldInfo? world) ? world.DataCenterId : 0;
            presetsChanged = true;
        }

        if (_weather.ShouldRetry)
            _weatherTask ??= locations.GetTerritoryWeatherAsync(location.TerritoryId);

        if (_weatherTask is { IsCompletedSuccessfully: true } ready)
        {
            _weather = ready.Result;
            _weatherTask = null;
            presetsChanged = true;
        }

        if (presetsChanged || !ReferenceEquals(preview, _resolvedPreview))
        {
            _composition = SceneEnvironmentComposition.Resolve(location, _dataCenterId, _weather, sources, temporarySources, preview);
            _resolvedPreview = preview;
        }

        bool inGPose = client.IsGPosing;
        SetActive(inGPose);

        if (inGPose || inspected?.MatchesLocation(location, _dataCenterId) != true)
        {
            _reading = null;
            _nextRead = 0;
        }
        else if (now >= _nextRead || _reading is { } last && last.Location != location)
        {
            _reading = presentation.Read(location);
            _nextRead = now + 250;
        }
    }

    public void Clear()
    {
        _reading = null;
        _inspected = null;
        _nextRead = 0;
        _resolvedLocation = default;
        _dataCenterId = 0;
        _weatherTask = null;
        _weather = TerritoryWeather.Empty;
        _composition = null;
        _resolvedPreview = Preview = null;
        _sources = null;
        _temporarySources = default;
        _hasPresets = false;
        _nextOwnershipCheck = 0;
        SetActive(inGPose: false);
    }

    private void SetActive(bool inGPose)
    {
        bool paused = IsPaused;
        var entry = paused || inGPose ? null : _composition;
        EnvironmentOutput external = ResolveExternalOutputs(entry);
        if (!ReferenceEquals(Activity.Applied, entry) || external != Activity.ExternalOutputs)
        {
            presentation.Set(external.HasFlag(EnvironmentOutput.Time) ? null : entry?.MinuteOfDay,
                external.HasFlag(EnvironmentOutput.Weather) ? null : entry?.WeatherId, entry?.Appearance);
        }

        Activity = new()
        {
            Location = _resolvedLocation,
            DataCenterId = _resolvedLocation.IsValid ? _dataCenterId : 0,
            Applied = entry,
            Paused = paused,
            SuspendedInGPose = inGPose,
            OverrideAvailable = presentation.IsAvailable,
            UnavailableOutputs = presentation.UnavailableOutputs,
            WeatherState = (_weatherTask, _weather.RetryAt) switch
            {
                (not null, _) => WeatherLoadState.Loading,
                (_, not null) => WeatherLoadState.Failed,
                _ => WeatherLoadState.Ready,
            },
            ExternalOutputs = external,
        };
    }

    private EnvironmentOutput ResolveExternalOutputs(SceneEnvironmentComposition? entry)
    {
        if (entry is null || entry.MinuteOfDay is null && entry.WeatherId is null)
            return EnvironmentOutput.None;

        long now = Environment.TickCount64;
        if (now < _nextOwnershipCheck && Activity.Location == _resolvedLocation && Activity.Applied is { } previous
            && previous.MinuteOfDay.HasValue == entry.MinuteOfDay.HasValue && previous.WeatherId.HasValue == entry.WeatherId.HasValue)
            return Activity.ExternalOutputs;

        _nextOwnershipCheck = now + 250;
        EnvironmentOutput controlled = EnvironmentOutput.None;
        if (entry.MinuteOfDay.HasValue && IsControlled(_customTime))
            controlled |= EnvironmentOutput.Time;
        if (entry.WeatherId.HasValue && IsControlled(_customWeather))
            controlled |= EnvironmentOutput.Weather;
        return controlled;
    }

    private static bool IsControlled(ICallGateSubscriber<bool> ipc)
    {
        try
        {
            return ipc.HasFunction && ipc.InvokeFunc();
        }
        catch (Exception)
        {
            return true;
        }
    }
}
