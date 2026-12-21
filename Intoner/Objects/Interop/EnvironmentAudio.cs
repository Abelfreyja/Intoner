using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Graphics.Environment;
using Intoner.Services.Interop;
using Microsoft.Extensions.Logging;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Situation = FFXIVClientStructs.FFXIV.Client.Game.BGMSystem.SituationKind;

namespace Intoner.Objects.Interop;

[SuppressMessage("Security", "S6640", Justification = "The game owns the scene and sound data for the duration of each callback")]
internal sealed unsafe class EnvironmentAudio : IDisposable
{
    private delegate void UpdateSoundDelegate(EnvSoundState* state, byte weather, float seconds);
    internal delegate SoundTrack* FindSoundWeatherDelegate(nint table, byte weather);
    private delegate byte ResolveBgmDelegate(BGMSystem.Scene* scene, ushort id, Situation situation, ushort* track, Situation* resolved);

    private readonly IClientState                                 _client;
    private readonly OptionalNativeHook<UpdateSoundDelegate>      _sound;
    private readonly OptionalNativeHook<FindSoundWeatherDelegate> _weather;
    private readonly OptionalNativeHook<ResolveBgmDelegate>       _music;

    private int? _minuteOfDay;
    [ThreadStatic] private static SoundSample _sample;

    internal EnvironmentAudio(
        IGameInteropProvider interop,
        ISigScanner scanner,
        IClientState client,
        ILogger logger)
    {
        _client  = client;
        _sound   = new(interop, scanner, logger, IntonerSignatures.EnvironmentUpdateSound, UpdateSound);
        _weather = new(interop, scanner, logger, IntonerSignatures.EnvironmentFindSoundWeather, FindSoundWeather);
        _music   = new(interop, scanner, logger, IntonerSignatures.ResolveSceneBgm, ResolveBgm);
    }

    internal bool IsDisposed => _sound.Callbacks.IsDisposed && _weather.Callbacks.IsDisposed && _music.Callbacks.IsDisposed;

    internal void Set(int? minuteOfDay, bool overrideWeather)
    {
        _minuteOfDay = minuteOfDay;
        _sound.SetEnabled(minuteOfDay.HasValue || overrideWeather);
        _weather.SetEnabled(overrideWeather && _sound.Enabled);
        _music.SetEnabled(minuteOfDay.HasValue);
    }

    [SuppressMessage("Major Code Smell", "S2696", Justification = "Only the nested area lookup on this thread uses the sound sample")]
    private void UpdateSound(EnvSoundState* state, byte weather, float seconds)
    {
        using var callback = _sound.Callbacks.EnterCallback();
        var previous = _sample;
        try
        {
            _sample = _sound.Enabled ? SoundSample.For(EnvironmentPresentationService.CurrentFrame, state, seconds) : new(0, seconds);
            _sound.Original(state, weather, _sample.Seconds);
        }
        finally
        {
            _sample = previous;
        }
    }

    private SoundTrack* FindSoundWeather(nint table, byte weather)
    {
        using var callback = _weather.Callbacks.EnterCallback();
        return _weather.Enabled ? _sample.Find(_weather.Original, table, weather) : _weather.Original(table, weather);
    }

    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct SoundSample(byte Weather, float Seconds)
    {
        internal static SoundSample For(in EnvironmentFrame frame, EnvSoundState* state, float seconds)
            => frame.Owns(state) ? new(frame.WeatherId, frame.Seconds ?? seconds) : new(0, seconds);

        internal SoundTrack* Find(FindSoundWeatherDelegate lookup, nint table, byte weather)
        {
            if (table != 0 && Weather != 0 && Weather != weather)
            {
                SoundTrack* selected = lookup(table, Weather);
                if (selected != null && selected->HasSound(Seconds))
                    return selected;
            }

            return lookup(table, weather);
        }
    }

    private byte ResolveBgm(BGMSystem.Scene* scene, ushort id, Situation situation, ushort* track, Situation* resolved)
    {
        using var callback = _music.Callbacks.EnterCallback();
        if (_music.Enabled && UsesSceneTime(scene, situation) && EnvironmentFrame.CurrentMinute(_client, _minuteOfDay) is int minute)
            situation = MusicAt(minute);

        return _music.Original(scene, id, situation, track, resolved);
    }

    // BGMScene 10 and 11 are town and territory music
    // we leave quest music, direct track changes and fades to the game to handle
    internal static bool UsesSceneTime(BGMSystem.Scene* scene, Situation situation)
        => scene != null && scene->SceneId is 10 or 11
            && situation is Situation.Daytime or Situation.Night or Situation.Daybreak or Situation.Twilight;

    // the first two minutes of each transition can have their own music
    internal static Situation MusicAt(int minuteOfDay) => minuteOfDay switch
    {
        < 360 => Situation.Night,
        < 362 => Situation.Daybreak,
        < 1080 => Situation.Daytime,
        < 1082 => Situation.Twilight,
        _ => Situation.Night,
    };

    public void Dispose()
    {
        using var sound = _sound.Callbacks;
        using var weather = _weather.Callbacks;
        using var music = _music.Callbacks;
        _minuteOfDay = null;
    }

    // ESSB sound rows contain time keys and a separate set of volume keys
    [StructLayout(LayoutKind.Explicit, Size = 0x30)]
    internal struct SoundTrack
    {
        [FieldOffset(0x10)] public SoundKey* Keys;
        [FieldOffset(0x18)] public uint Count;

        internal readonly bool HasSound(float seconds)
        {
            if (Keys == null || Count is 0 or > ushort.MaxValue)
                return false;

            // before the first key the game uses the previous day's last key
            int index = (int)Count - 1;
            if (seconds >= Keys->Seconds)
            {
                while (index > 0 && seconds < Keys[index].Seconds)
                    --index;
            }

            return Keys[index].HasSound;
        }
    }

    [StructLayout(LayoutKind.Explicit, Size = 0x30)]
    internal struct SoundKey
    {
        [FieldOffset(0x00)] public SoundPaths Paths;
        [FieldOffset(0x28)] public float Seconds;

        internal readonly bool HasSound => ((ReadOnlySpan<nint>)Paths).ContainsAnyExcept(0);
    }

    [InlineArray(5)]
    internal struct SoundPaths
    {
        public nint First;
    }
}
