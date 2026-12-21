using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.Graphics.Environment;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using Intoner.Logging;
using Intoner.Objects.Runtime;
using Intoner.Scene;
using Intoner.Services.Interop;
using Microsoft.Extensions.Logging;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Interop;

/// <summary> applies environment settings when the game updates the scene and ambient sounds </summary>
internal interface IEnvironmentPresentationService
{
    /// <summary> whether visual sampling is available </summary>
    bool IsAvailable { get; }
    /// <summary> requested outputs that the hooks or current scene cannot apply </summary>
    EnvironmentOutput UnavailableOutputs { get; }
    /// <summary> reads the current scene on the framework thread without activating visual hooks </summary>
    SceneEnvironmentReading? Read(SceneLocationScope location);
    /// <summary> overrides the supplied settings and leaves the rest to the game </summary>
    void Set(int? minuteOfDay, byte? weatherId, EnvironmentAppearance? appearance);
}

/// <summary> coordinates presentation hooks </summary>
[SuppressMessage("Security", "S6640", Justification = "The graphics calls borrow the live environment for a synchronous render pass")]
internal sealed unsafe class EnvironmentPresentationService(
    IFramework framework,
    IClientState client,
    IGameInteropProvider interop,
    ISigScanner scanner,
    ILogger<EnvironmentPresentationService> logger) : FrameworkNativeService(framework, logger), IEnvironmentPresentationService
{
    private delegate void UpdateEnvironmentDelegate(EnvManager* manager);
    private delegate void SampleEnvironmentDelegate(nint instance, float seconds, EnvState* inherited);
    private delegate nint FindWeatherDelegate(nint table, byte weatherId);
    private delegate void SampleAmbientDelegate(nint ambient, float seconds);
    private delegate void SimulateLightingDelegate(EnvSimulator* simulator, float seconds, EnvState* state);
    private delegate void RenderLightingDelegate(EnvManager* manager, float seconds, float delta);

    private delegate nint CopyEnvironmentDelegate(EnvState* destination, EnvState* source);
    private delegate nint BlendEnvironmentDelegate(EnvState* destination, EnvState* source, float amount);

    private sealed record Settings(int? MinuteOfDay, byte? WeatherId, EnvironmentVisualEdits? Edits);

    [StructLayout(LayoutKind.Auto)]
    private struct RenderPass
    {
        public EnvironmentFrame Frame;
        public EnvironmentVisualEdits.Frame Appearance;
        public EnvironmentFrame.RenderByteOverride AmbientFill;
        public nint WeatherTable;
    }

    [ThreadStatic] private static RenderPass _pass;
    internal static ref readonly EnvironmentFrame CurrentFrame => ref _pass.Frame;

    private readonly EnvironmentAudio         _audio           = new(interop, scanner, client, logger);
    private readonly InteropHookCollection    _appearanceHooks = new(logger);
    private readonly EnvironmentSceneLighting _sceneLighting   = new(interop, scanner, client, logger);

    private Hook<CopyEnvironmentDelegate>?   _copy;
    private Hook<BlendEnvironmentDelegate>?  _blend;
    private Hook<UpdateEnvironmentDelegate>? _update;
    private Hook<SampleEnvironmentDelegate>? _sample;
    private Hook<FindWeatherDelegate>?       _findWeather;
    private Hook<SampleAmbientDelegate>?     _ambient;
    private Hook<SimulateLightingDelegate>?  _simulate;
    private Hook<RenderLightingDelegate>?    _render;

    private volatile Settings? _settings;

    // the atmosphere is restored when the render pass returns
    private Settings? _renderedSettings;
    private EnvironmentFrame _renderedFrame;
    private EnvState _renderedState;
    private bool _renderedAmbientFill;

    protected override bool HooksDisposed => base.HooksDisposed && _appearanceHooks.IsDisposed && _sceneLighting.IsDisposed && _audio.IsDisposed;

    public bool IsAvailable { get; private set; } = true;
    public EnvironmentOutput UnavailableOutputs
    {
        get
        {
            EnvironmentOutput unavailable = _sceneLighting.UnavailableOutputs;
            if (_settings?.Edits is { Count: > 0 } && !_appearanceHooks.IsEnabled)
                unavailable |= EnvironmentOutput.Atmosphere;

            if (_renderedFrame.UnavailableOutputs != EnvironmentOutput.None && ThreadSafety.IsMainThread && HasRenderedFrame)
                unavailable |= _renderedFrame.UnavailableOutputs;

            return unavailable;
        }
    }

    private bool HasRenderedFrame
        => _renderedSettings is not null && ReferenceEquals(_settings, _renderedSettings) && _renderedFrame.IsCurrent;

    public SceneEnvironmentReading? Read(SceneLocationScope location)
    {
        EnvManager* manager = IsDisposing ? null : EnvironmentFrame.GameplayManager(client);
        if (manager == null)
            return null;

        bool rendered = HasRenderedFrame;
        float seconds = rendered && _renderedFrame.Seconds is float selectedTime ? selectedTime : manager->DayTimeSeconds;
        byte weather = rendered && _renderedFrame.WeatherId != 0 ? _renderedFrame.WeatherId : *((byte*)manager + 0x26);
        var lighting = _sceneLighting.Read(manager, ObjectHousingAddress.HasInteriorLighting(location.Address));
        bool fill = rendered ? _renderedAmbientFill : EnvironmentFrame.HasAmbientFill(manager);
        ref EnvState state = ref (rendered ? ref _renderedState : ref manager->EnvState);
        var appearance = EnvironmentVisualEdits.Read(in state, fill, lighting);
        return new(location, seconds is >= 0f and < 86400f ? (int)(seconds / 60f) : null,
            weather == 0 ? null : weather, appearance);
    }

    public void Set(int? minuteOfDay, byte? weatherId, EnvironmentAppearance? appearance)
    {
        if (IsDisposing || !IsAvailable)
            return;

        try
        {
            Settings? previous = _settings;
            bool enabled = minuteOfDay.HasValue || weatherId.HasValue || appearance is not null;
            if (previous is null && !enabled)
                return;

            if (_update is null)
            {
                StartAsync().GetAwaiter().GetResult();
                if (_update is null)
                    return;
            }

            EnvironmentVisualEdits? edits = previous?.Edits;
            if (edits?.Source != appearance)
            {
                edits = appearance is null ? null : new EnvironmentVisualEdits(appearance);
                bool needsHooks = edits is { Count: > 0 };
                if (needsHooks != _appearanceHooks.IsEnabled)
                    _appearanceHooks.SetOptionalEnabled(needsHooks, "Environment appearance", RegisterAppearance);
            }

            _sceneLighting.Set(minuteOfDay, edits?.Lighting ?? default);
            if (previous?.MinuteOfDay == minuteOfDay && previous?.WeatherId == weatherId && ReferenceEquals(previous?.Edits, edits))
                return;

            _audio.Set(minuteOfDay, weatherId.HasValue);
            if (!enabled)
            {
                _settings = null;
                _renderedSettings = null;
                Hooks.Disable();
                return;
            }

            if (previous is null && !Hooks.Enable())
                throw new InvalidOperationException("Environment visual hooks could not be enabled.");

            _settings = new(minuteOfDay, weatherId, edits);
        }
        catch (Exception ex)
        {
            IsAvailable = false;
            DiagnosticLog.Write(logger, LogLevel.Warning, ex, "Environment overrides are unavailable");
            DisposeCore();
        }
    }

    private void RegisterAppearance()
    {
        _copy = _appearanceHooks.CreateRequired<CopyEnvironmentDelegate>(interop, scanner, IntonerSignatures.EnvironmentCopyState, CopyState);
        _blend = _appearanceHooks.CreateRequired<BlendEnvironmentDelegate>(interop, scanner, IntonerSignatures.EnvironmentBlendState, BlendState);
    }

    protected override void InitializeCore()
    {
        _findWeather = Hooks.CreateRequired<FindWeatherDelegate>(interop, scanner, IntonerSignatures.EnvironmentFindWeather, FindWeather);
        _sample      = Hooks.CreateRequired<SampleEnvironmentDelegate>(interop, scanner, IntonerSignatures.EnvironmentSample, Sample);
        _ambient     = Hooks.CreateRequired<SampleAmbientDelegate>(interop, scanner, IntonerSignatures.EnvironmentSampleAmbient, SampleAmbient);
        _simulate    = Hooks.CreateRequired<SimulateLightingDelegate>(interop, scanner, IntonerSignatures.EnvironmentSimulateLighting, SimulateLighting);
        _render      = Hooks.CreateRequired<RenderLightingDelegate>(interop, scanner, IntonerSignatures.EnvironmentRenderLighting, RenderLighting);
        _update      = Hooks.CreateRequired<UpdateEnvironmentDelegate>(interop, scanner, IntonerSignatures.EnvironmentUpdate, Update);
    }

    [SuppressMessage("Major Code Smell", "S2696", Justification = "Nested render callbacks on this thread share one frame")]
    private void Update(EnvManager* manager)
    {
        using var callback = Hooks.EnterCallback();
        var previous = _pass;
        try
        {
            _pass = default;
            bool active = callback.IsActive && Hooks.IsEnabled && ThreadSafety.IsMainThread && manager != null && manager == EnvManager.Instance();
            Settings? settings = active && manager->EnvScene != null && EnvironmentFrame.InGameplay(client) ? _settings : null;
            if (settings is not null)
                _pass.Frame = new(manager, settings.MinuteOfDay, settings.WeatherId);

            if (active)
                _sceneLighting.Update(settings is null ? null : manager);

            if (_appearanceHooks.IsEnabled && settings?.Edits is { Count: > 0 } edits)
            {
                uint* originals = stackalloc uint[edits.Count];
                _pass.Appearance = new(edits, &manager->EnvState, originals);
            }

            _update!.OriginalDisposeSafe(manager);

            if (settings is not null && _pass.Frame.IsCurrent)
            {
                _renderedState = manager->EnvState;
                _renderedFrame = _pass.Frame;
                _renderedAmbientFill = _pass.Appearance.OverridesAmbientFill(&manager->EnvState) || EnvironmentFrame.HasAmbientFill(manager);
                _renderedSettings = settings;
            }
            else if (active)
                _renderedSettings = null;
        }
        finally
        {
            if (_pass.Frame.IsCurrent)
                _pass.Appearance.Restore();
            _pass = previous;
        }
    }

    [SuppressMessage("Major Code Smell", "S2696", Justification = "Only the nested lookup on this thread reads the visual set's table")]
    private void Sample(nint instance, float seconds, EnvState* inherited)
    {
        using var callback = Hooks.EnterCallback();
        nint previous = _pass.WeatherTable;
        try
        {
            // loading an ambient set also uses FindWeather to build every weather row
            bool active = callback.IsActive && _pass.Frame.IsCurrent;
            _pass.WeatherTable = active && _pass.Frame.WeatherId != 0 ? instance + 0x10 : 0;
            if (active)
                seconds = _pass.Frame.Seconds ?? seconds;

            _sample!.OriginalDisposeSafe(instance, seconds, inherited);
        }
        finally
        {
            _pass.WeatherTable = previous;
        }
    }

    private nint CopyState(EnvState* destination, EnvState* source)
    {
        using var callback = _appearanceHooks.EnterCallback();
        nint result = _copy!.OriginalDisposeSafe(destination, source);

        if (callback.IsActive && _pass.Frame.IsCurrent)
            _pass.Appearance.Apply(destination);

        return result;
    }

    private nint BlendState(EnvState* destination, EnvState* source, float amount)
    {
        using var callback = _appearanceHooks.EnterCallback();
        nint result = _blend!.OriginalDisposeSafe(destination, source, amount);

        if (callback.IsActive && _pass.Frame.IsCurrent)
            _pass.Appearance.Apply(destination);

        return result;
    }

    private nint FindWeather(nint table, byte weatherId)
    {
        using var callback = Hooks.EnterCallback();
        if (callback.IsActive && table != 0 && table == _pass.WeatherTable && _pass.Frame.IsCurrent)
            weatherId = _pass.Frame.WeatherId;

        return _findWeather!.OriginalDisposeSafe(table, weatherId);
    }

    private void SampleAmbient(nint ambient, float seconds)
    {
        using var callback = Hooks.EnterCallback();
        if (!callback.IsActive || !_pass.Frame.IsCurrent)
        {
            _ambient!.OriginalDisposeSafe(ambient, seconds);
            return;
        }

        using var probes = _pass.AmbientFill.UseOriginal();
        using var weather = _pass.Frame.UseAmbientWeather();
        _ambient!.OriginalDisposeSafe(ambient, _pass.Frame.Seconds ?? seconds);
    }

    [SuppressMessage("Major Code Smell", "S2696", Justification = "Nested location samples borrow the original ambient mode on this thread")]
    private void SimulateLighting(EnvSimulator* simulator, float seconds, EnvState* state)
    {
        using var callback = Hooks.EnterCallback();
        bool owned = callback.IsActive && _pass.Frame.Owns(simulator, state);
        if (owned)
            seconds = _pass.Frame.Seconds ?? seconds;

        var previous = _pass.AmbientFill;
        using var fill = owned && _pass.Appearance.OverridesAmbientFill(state) ? _pass.Frame.UseAmbientFill(simulator) : default;
        try
        {
            if (fill.Active)
                _pass.AmbientFill = fill;
            _simulate!.OriginalDisposeSafe(simulator, seconds, state);
        }
        finally
        {
            _pass.AmbientFill = previous;
        }
    }

    private void RenderLighting(EnvManager* manager, float seconds, float delta)
    {
        using var callback = Hooks.EnterCallback();
        if (callback.IsActive && _pass.Frame.Owns(manager))
            seconds = _pass.Frame.Seconds ?? seconds;

        _render!.OriginalDisposeSafe(manager, seconds, delta);
    }

    protected override void DisposeCore()
    {
        _settings = null;
        _renderedSettings = null;
        _renderedFrame = default;
        using var appearance = _appearanceHooks;
        using var audio = _audio;
        try
        {
            _sceneLighting.Dispose();
        }
        finally
        {
            base.DisposeCore();
        }
    }
}

/// <summary> resolves visual and sound inputs once per environment update </summary>
[StructLayout(LayoutKind.Auto)]
[SuppressMessage("Security", "S6640", Justification = "The engine owns the graphics inputs borrowed during a render pass")]
internal readonly unsafe struct EnvironmentFrame
{
    private readonly EnvManager* _manager;
    private readonly EnvScene*   _scene;
    private readonly sbyte       _weatherIndex;

    public float? Seconds { get; }
    public byte WeatherId { get; }
    public EnvironmentOutput UnavailableOutputs { get; }

    public EnvironmentFrame(EnvManager* manager, int? minuteOfDay, byte? weatherId)
    {
        if (manager == null || manager->EnvScene == null)
            return;

        _manager      = manager;
        _scene        = manager->EnvScene;
        _weatherIndex = -1;

        Seconds = ResolveMinute(_scene, minuteOfDay) * 60f;

        if (minuteOfDay.HasValue && !Seconds.HasValue)
            UnavailableOutputs = EnvironmentOutput.Time;

        if (weatherId is not > 0)
            return;

        int index = _scene->WeatherIds.IndexOf(weatherId.Value);

        if (index < 0)
        {
            UnavailableOutputs |= EnvironmentOutput.Weather;
            return;
        }

        _weatherIndex = (sbyte)index;
        WeatherId = weatherId.Value;
    }

    internal bool IsCurrent => _manager != null && _manager == EnvManager.Instance() && _manager->EnvScene == _scene;

    internal bool Owns(EnvManager* manager) => manager == _manager && IsCurrent;

    internal bool Owns(EnvSimulator* simulator, EnvState* state)
        => IsCurrent && simulator == &_manager->EnvSimulator && state == &_manager->EnvState;

    internal bool Owns(EnvSoundState* state) => IsCurrent && state == &_manager->EnvSoundState;

    internal static bool InGameplay(IClientState client) => client.IsLoggedIn && !client.IsGPosing;

    internal static EnvManager* GameplayManager(IClientState client)
    {
        if (!ThreadSafety.IsMainThread || !InGameplay(client))
            return null;

        EnvManager* manager = EnvManager.Instance();
        return manager != null && manager->EnvScene != null ? manager : null;
    }

    internal static int? CurrentMinute(IClientState client, int? minuteOfDay)
    {
        EnvManager* manager = minuteOfDay.HasValue ? GameplayManager(client) : null;
        return manager == null ? null : ResolveMinute(manager->EnvScene, minuteOfDay);
    }

    internal static int? ResolveMinute(EnvScene* scene, int? minuteOfDay)
        => scene != null && *((byte*)scene + 0xC0) == 0 ? minuteOfDay : null;

    public RenderByteOverride UseAmbientWeather()
        => _weatherIndex < 0 || !IsCurrent ? default : new(this, (sbyte*)_manager + 0x24, _weatherIndex);

    private static sbyte* AmbientFillMode(EnvSimulator* simulator) => (sbyte*)simulator + 0x3A4;
    internal static bool HasAmbientFill(EnvManager* manager) => *AmbientFillMode(&manager->EnvSimulator) != 0;

    public RenderByteOverride UseAmbientFill(EnvSimulator* simulator)
        => IsCurrent && simulator == &_manager->EnvSimulator ? new(this, AmbientFillMode(simulator), 1) : default;

    // restore the previous value only if the same scene still has the value we set
    [StructLayout(LayoutKind.Auto)]
    internal readonly struct RenderByteOverride : IDisposable
    {
        private readonly EnvironmentFrame _owner;
        private readonly sbyte*           _slot;
        private readonly sbyte            _previous;
        private readonly sbyte            _selected;

        internal bool Active => _slot != null;
        private bool CanRestore => Active && _owner.IsCurrent && *_slot == _selected;

        internal RenderByteOverride UseOriginal() => CanRestore ? new(_owner, _slot, _previous) : default;

        internal RenderByteOverride(in EnvironmentFrame owner, sbyte* slot, sbyte selected)
        {
            if (*slot == selected)
                return;

            _owner    = owner;
            _slot     = slot;
            _previous = *slot;
            _selected = selected;

            *slot = selected;
        }

        public void Dispose()
        {
            if (CanRestore)
                *_slot = _previous;
        }
    }
}
