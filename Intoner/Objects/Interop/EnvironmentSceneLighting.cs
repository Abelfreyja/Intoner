using Dalamud.Plugin.Services;
using Dalamud.Utility;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Graphics.Environment;
using FFXIVClientStructs.FFXIV.Client.Graphics.PostEffect;
using FFXIVClientStructs.FFXIV.Client.Graphics.Render;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using Intoner.Scene;
using Intoner.Services.Interop;
using Microsoft.Extensions.Logging;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Interop;

/// <summary> applies the time of day, moon phase, and indoor lighting to the scene and its fixtures </summary>
[SuppressMessage("Security", "S6640", Justification = "Only the current graphics and indoor layout instances are accessed on the framework thread")]
internal sealed unsafe class EnvironmentSceneLighting : IDisposable
{
    internal readonly record struct Values(float? MoonPhase, float? IndoorBrightness, bool? IndoorContactShadows)
    {
        internal bool HasIndoorLighting => IndoorBrightness.HasValue || IndoorContactShadows.HasValue;
    }

    private delegate void UpdateClockDelegate(nint instance);
    private delegate void UpdateObjectBehaviorDelegate(nint instance, byte weather, float seconds, byte reset);
    private delegate void IndoorLightingDelegate(OutdoorAreaLayoutData* area, float brightness);
    private delegate nint ContactShadowsDelegate(byte enabled);

    private readonly IClientState                                     _client;
    private readonly OptionalNativeHook<UpdateClockDelegate>          _clock;
    private readonly OptionalNativeHook<UpdateObjectBehaviorDelegate> _objectBehavior;
    private readonly OptionalNativeHook<IndoorLightingDelegate>       _brightness;
    private readonly OptionalNativeHook<ContactShadowsDelegate>       _shadows;

    private Values _settings;
    private int? _minuteOfDay;
    private ulong? _house;
    private FixtureBrightness _fixtureBrightness;
    private RenderValue<float> _moon = new();
    private RenderValue<bool> _contactShadows = new();

    internal EnvironmentSceneLighting(
        IGameInteropProvider interop,
        ISigScanner scanner,
        IClientState client,
        ILogger logger)
    {
        _client         = client;
        _clock          = new(interop, scanner, logger, IntonerSignatures.EnvironmentUpdateClock, UpdateClock);
        _objectBehavior = new(interop, scanner, logger, IntonerSignatures.UpdateObjectBehaviorEnvironment, UpdateObjectBehavior);
        _brightness     = new(interop, scanner, logger, IntonerSignatures.ApplyIndoorLighting, ApplyIndoorLighting);
        _shadows        = new(interop, scanner, logger, IntonerSignatures.SetHousingContactShadows, SetContactShadows);
    }

    internal bool IsDisposed => _clock.Callbacks.IsDisposed && _objectBehavior.Callbacks.IsDisposed && _brightness.Callbacks.IsDisposed && _shadows.Callbacks.IsDisposed;
    internal EnvironmentOutput UnavailableOutputs =>
        (_settings.MoonPhase is not null && !_clock.Enabled ? EnvironmentOutput.Moon : EnvironmentOutput.None)
        | (_settings.IndoorBrightness is not null && !_brightness.Enabled ? EnvironmentOutput.IndoorBrightness : EnvironmentOutput.None)
        | (_settings.IndoorContactShadows is not null && !_shadows.Enabled ? EnvironmentOutput.IndoorContactShadows : EnvironmentOutput.None);

    internal void Set(int? minuteOfDay, Values settings)
    {
        ulong? house = settings.HasIndoorLighting ? CurrentHouse() : null;

        if (_minuteOfDay == minuteOfDay && _settings == settings && _house == house)
            return;

        if (_house != house || settings.IndoorBrightness is null)
            ReleaseBrightness();

        _minuteOfDay = minuteOfDay;
        _settings = settings;
        _house = house;

        if (settings.MoonPhase is null && _clock.Enabled)
            _moon.Release(MoonOutput());

        if (settings.IndoorContactShadows is null && _shadows.Enabled)
            _contactShadows.Release(ShadowOutput());

        _clock.SetEnabled(settings.MoonPhase is not null);
        _objectBehavior.SetEnabled(minuteOfDay.HasValue);
        _brightness.SetEnabled(settings.IndoorBrightness is not null);
        _shadows.SetEnabled(settings.IndoorContactShadows is not null);
    }

    internal void Update(EnvManager* manager)
    {
        if (_clock.Enabled)
            _moon.Set(MoonOutput(), OrientMoonPhase(manager, _settings.MoonPhase));

        if (!_settings.HasIndoorLighting)
            return;

        bool indoors = manager != null && IsCurrentHouse;
        if (_shadows.Enabled)
            _contactShadows.Set(ShadowOutput(), indoors ? _settings.IndoorContactShadows : null);

        if (!indoors || !_brightness.Enabled || _settings.IndoorBrightness is not float brightness)
        {
            ReleaseBrightness();
            return;
        }

        LayoutWorld* world = LayoutWorld.Instance();
        LayoutManager* layout = ReadyIndoorLayout(world, manager);
        if (layout != null && _fixtureBrightness.TrySelect(world, layout, brightness))
            _brightness.Original(layout->OutdoorAreaData, brightness);
    }

    private void UpdateObjectBehavior(nint instance, byte weather, float seconds, byte reset)
    {
        using var callback = _objectBehavior.Callbacks.EnterCallback();
        if (_objectBehavior.Enabled && EnvironmentFrame.CurrentMinute(_client, _minuteOfDay) is int minute)
            seconds = minute * 60f;

        _objectBehavior.Original(instance, weather, seconds, reset);
    }

    private void UpdateClock(nint instance)
    {
        using var callback = _clock.Callbacks.EnterCallback();
        _clock.Original(instance);

        if (_clock.Enabled && ThreadSafety.IsMainThread)
            _moon.Set(MoonOutput(), OrientMoonPhase(EnvironmentFrame.GameplayManager(_client), _settings.MoonPhase), naturalUpdate: true);
    }

    private nint SetContactShadows(byte enabled)
    {
        using var callback = _shadows.Callbacks.EnterCallback();
        nint result = _shadows.Original(enabled);

        if (_shadows.Enabled && ThreadSafety.IsMainThread)
        {
            bool indoors = EnvironmentFrame.InGameplay(_client) && IsCurrentHouse;
            _contactShadows.Set(ShadowOutput(), indoors ? _settings.IndoorContactShadows : null, naturalUpdate: true);
        }

        return result;
    }

    private void ApplyIndoorLighting(OutdoorAreaLayoutData* area, float brightness)
    {
        using var callback = _brightness.Callbacks.EnterCallback();

        if (_brightness.Enabled && ThreadSafety.IsMainThread)
        {
            LayoutManager* layout = EnvironmentFrame.InGameplay(_client) ? CurrentRoom(LayoutWorld.Instance()) : null;
            if (layout != null && layout->OutdoorAreaData == area && _settings.IndoorBrightness is float selected)
            {
                _fixtureBrightness = new((nint)area, selected);
                brightness = selected;
            }
            else if (_fixtureBrightness.Owns(area))
            {
                // the game is already restoring this room or another tool has taken over in /gpose
                _fixtureBrightness = default;
            }
        }

        _brightness.Original(area, brightness);
    }

    private void ReleaseBrightness()
    {
        if (_fixtureBrightness.Area == 0)
            return;

        FixtureBrightness previous = _fixtureBrightness;
        _fixtureBrightness = default;
        if (!_client.IsLoggedIn)
            return;

        LayoutWorld* world = LayoutWorld.Instance();
        LayoutManager* layout = CurrentRoom(world);
        if (layout != null && previous.Owns(layout->OutdoorAreaData) && CanRefreshFixtures(world, layout))
            _brightness.Original(layout->OutdoorAreaData, layout->IndoorAreaData->LightLevel);
    }

    private LayoutManager* CurrentRoom(LayoutWorld* world)
    {
        LayoutManager* layout = ReadyIndoorLayout(world, EnvManager.Instance());
        return layout != null && IsCurrentHouse ? layout : null;
    }

    internal static LayoutManager* ReadyIndoorLayout(LayoutWorld* world, EnvManager* environment)
    {
        LayoutManager* layout = world != null ? world->ActiveLayout : null;

        if (layout == null || layout->InitState != 7 || layout->HousingType == 0 || layout->IndoorAreaData == null
            || layout->OutdoorAreaData == null || environment == null || environment->EnvScene == null)
            return null;

        return layout;
    }

    private static bool CanRefreshFixtures(LayoutWorld* world, LayoutManager* layout)
    {
        byte* groups = *(byte**)((byte*)world + 0x40);
        nint* groupHead = groups == null ? null : *(nint**)(groups + 0x1E8);
        if (groupHead == null || *groupHead == 0)
            return false;

        if (layout->HousingType != 2)
            return true;

        var head = layout->InstancesByType.WithOps.Tree.Head;
        if (head == null || head->_Parent == null)
            return false;

        if (!layout->InstancesByType.TryGetValue(InstanceType.BgPart, out var parts, copyCtor: false))
            return true;

        var partHead = parts.IsNull ? null : parts.Value->WithOps.Tree.Head;
        return partHead != null && partHead->_Left != null;
    }

    private bool IsCurrentHouse => _house.HasValue && _house == CurrentHouse();

    private static ulong? CurrentHouse()
    {
        HousingManager* housing = HousingManager.Instance();
        if (housing == null || housing->IndoorTerritory == null || !housing->IsInside())
            return null;

        ulong id = housing->GetCurrentIndoorHouseId().Id;
        return id == ulong.MaxValue ? null : id;
    }

    internal static float? OrientMoonPhase(EnvManager* manager, float? phase)
    {
        if (manager == null || phase is null)
            return null;

        return phase > 0f && *((byte*)manager + 0x4D8) == 0 ? 1f - phase : phase;
    }

    internal Values Read(EnvManager* manager, bool indoors)
    {
        float* output = MoonOutput();
        float? phase = output != null && *output is >= 0f and <= 1f ? OrientMoonPhase(manager, *output) : null;
        LayoutManager* layout = indoors ? ReadyIndoorLayout(LayoutWorld.Instance(), manager) : null;
        if (layout == null)
            return new(phase, null, null);

        bool* shadows = ShadowOutput();
        float brightness = _fixtureBrightness.Owns(layout->OutdoorAreaData) ? _fixtureBrightness.Level : layout->IndoorAreaData->LightLevel;
        return new(phase, brightness, shadows == null ? null : *shadows);
    }

    private static float* MoonOutput()
    {
        PostEffectManager* manager = PostEffectManager.Instance();
        return manager == null ? null : (float*)((byte*)manager + 0x4634);
    }

    private static bool* ShadowOutput()
    {
        GraphicsConfig* config = GraphicsConfig.Instance();
        return config == null ? null : &config->HousingSSAOEnable;
    }

    public void Dispose()
    {
        using (_clock.Callbacks)
        using (_objectBehavior.Callbacks)
        using (_brightness.Callbacks)
        using (_shadows.Callbacks)
            Set(null, default);
    }

    /// <summary> updates fixtures only when the room or brightness changes </summary>
    [StructLayout(LayoutKind.Auto)]
    internal record struct FixtureBrightness(nint Area, float Level)
    {
        internal readonly bool Owns(OutdoorAreaLayoutData* area) => area != null && Area == (nint)area;

        internal bool TrySelect(LayoutWorld* world, LayoutManager* layout, float level)
        {
            FixtureBrightness next = new((nint)layout->OutdoorAreaData, level);
            if (this == next || !CanRefreshFixtures(world, layout))
                return false;

            this = next;
            return true;
        }
    }

    /// <summary> keeps the game's latest value even when it matches the override </summary>
    internal struct RenderValue<T> where T : unmanaged, IEquatable<T>
    {
        private T* _target;
        private T _natural;
        private T _applied;

        internal void Set(T* target, T? value, bool naturalUpdate = false)
        {
            if (target == null || value is not T selected)
            {
                if (naturalUpdate)
                    _target = null;
                else
                    Release(target);

                return;
            }

            if (target != _target || naturalUpdate || !_applied.Equals(*target))
                _natural = *target;

            _target = target;
            _applied = selected;
            *target = selected;
        }

        internal void Release(T* current)
        {
            if (current != null && current == _target && _applied.Equals(*current))
                *current = _natural;

            _target = null;
        }
    }
}
