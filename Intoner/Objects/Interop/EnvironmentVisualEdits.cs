using FFXIVClientStructs.FFXIV.Client.Graphics.Environment;
using Intoner.Objects.Api;
using Intoner.Scene;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Interop;

/// <summary> converts appearance settings to the values used by EnvState and scene lighting </summary>
internal sealed class EnvironmentVisualEdits
{
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Word(int Offset, uint Value);
    private readonly Word[] _words;
    private readonly bool _overridesAmbientFill;

    internal EnvironmentAppearance Source { get; }
    internal EnvironmentSceneLighting.Values Lighting { get; }
    internal int Count { get; }

    internal EnvironmentVisualEdits(EnvironmentAppearance appearance)
    {
        Source = appearance;
        _words = new Word[appearance.Numbers.Count + appearance.Colors.Count * 4 + appearance.Textures.Count];
        int count = 0;

        foreach (var (id, value) in appearance.Numbers)
        {
            var field = EnvironmentField.ById[id];
            switch (field.Output)
            {
                case EnvironmentOutput.Moon:
                    Lighting = Lighting with { MoonPhase = value / 8f };
                    continue;
                case EnvironmentOutput.IndoorBrightness:
                    Lighting = Lighting with { IndoorBrightness = value };
                    continue;
                case EnvironmentOutput.IndoorContactShadows:
                    Lighting = Lighting with { IndoorContactShadows = value != 0f };
                    continue;
            }

            if (id == EnvironmentProperty.AmbientDirectionality)
                _overridesAmbientFill = true;

            float native = id switch
            {
                // the renderer rotates hue by two turns per unit, centered on 0.5
                EnvironmentProperty.AmbientHue => 0.5f + value / 720f,
                _ when field.Input == EnvironmentInput.Degrees => float.DegreesToRadians(value),
                _ => value,
            };
            AddFloat(GetOffset(id), native);
        }

        foreach (var (id, color) in appearance.Colors)
        {
            int offset = GetOffset(id);
            AddFloat(offset, color.X);
            AddFloat(offset + 4, color.Y);
            AddFloat(offset + 8, color.Z);

            if (EnvironmentField.ById[id].Input == EnvironmentInput.Rgba)
                AddFloat(offset + 12, color.W);
        }

        foreach (var (id, texture) in appearance.Textures)
            _words[count++] = new(GetOffset(id), (uint)texture);

        Count = count;

        void AddFloat(int offset, float value) => _words[count++] = new(offset, BitConverter.SingleToUInt32Bits(value));
    }

    /// <summary> reads the current appearance in the units shown in the properties </summary>
    internal static EnvironmentAppearance Read(in EnvState state, bool ambientFill, EnvironmentSceneLighting.Values lighting)
    {
        var bytes = MemoryMarshal.AsBytes(new ReadOnlySpan<EnvState>(in state));
        var numbers = ImmutableSortedDictionary.CreateBuilder<EnvironmentProperty, float>();
        var colors = ImmutableSortedDictionary.CreateBuilder<EnvironmentProperty, ObjectVector4>();
        var textures = ImmutableSortedDictionary.CreateBuilder<EnvironmentProperty, int>();

        foreach (EnvironmentField field in EnvironmentField.All)
        {
            if (field.Id == EnvironmentProperty.AmbientDirectionality && !ambientFill)
                continue;

            float? value;
            switch (field.Output)
            {
                case EnvironmentOutput.Moon:
                    value = lighting.MoonPhase is float phase ? (int)MathF.Round(phase * 8f) % 8 : null;
                    break;
                case EnvironmentOutput.IndoorBrightness:
                    value = lighting.IndoorBrightness;
                    break;
                case EnvironmentOutput.IndoorContactShadows:
                    if (lighting.IndoorContactShadows is not bool enabled)
                        continue;
                    value = enabled ? 1f : 0f;
                    break;
                default:
                    var bytesAtField = bytes[GetOffset(field.Id)..];
                    if (field.Input == EnvironmentInput.Texture)
                    {
                        int texture = MemoryMarshal.Read<int>(bytesAtField);
                        if (field.AcceptsTexture(texture))
                            textures.Add(field.Id, texture);
                        continue;
                    }

                    var slot = MemoryMarshal.Cast<byte, float>(bytesAtField);
                    if (field.IsColor)
                    {
                        ObjectVector4 rgba = new(slot[0], slot[1], slot[2], field.Input == EnvironmentInput.Rgba ? slot[3] : 1f);
                        if (float.IsFinite(rgba.X) && float.IsFinite(rgba.Y) && float.IsFinite(rgba.Z) && float.IsFinite(rgba.W))
                            colors.Add(field.Id, rgba);
                        continue;
                    }
                    value = field.Id switch
                    {
                        EnvironmentProperty.AmbientHue => (slot[0] - 0.5f) * 720f,
                        _ when field.Input == EnvironmentInput.Degrees => float.RadiansToDegrees(slot[0]),
                        _ => slot[0],
                    };
                    break;
            }
            if (value is float number && float.IsFinite(number))
                numbers.Add(field.Id, number);
        }
        return new() { Numbers = numbers.ToImmutable(), Colors = colors.ToImmutable(), Textures = textures.ToImmutable() };
    }

    // offsets are relative to the final graphics EnvState, after weather and volume blending
    private static int GetOffset(EnvironmentProperty property) => property switch
    {
        EnvironmentProperty.SunlightColor => 0x020,
        EnvironmentProperty.MoonlightColor => 0x02C,
        EnvironmentProperty.AmbientColor => 0x038,
        EnvironmentProperty.AmbientDirectionality => 0x044,
        EnvironmentProperty.AmbientIntensity => 0x048,
        EnvironmentProperty.AmbientSaturation => 0x04C,
        EnvironmentProperty.AmbientHue => 0x050,
        EnvironmentProperty.DirectionalLightFadeRate => 0x054,
        EnvironmentProperty.DirectionalLightFadeStart => 0x058,
        EnvironmentProperty.SkyTexture => 0x008,
        EnvironmentProperty.SunVisibility => 0x0E4,
        EnvironmentProperty.CloudColor => 0x148,
        EnvironmentProperty.CloudSideColor => 0x154,
        EnvironmentProperty.CloudHeight => 0x164,
        EnvironmentProperty.CloudShadowStop => 0x160,
        EnvironmentProperty.CloudTexture => 0x168,
        EnvironmentProperty.CloudSideTexture => 0x16C,
        EnvironmentProperty.StarCount => 0x0A0,
        EnvironmentProperty.StarIntensity => 0x0A8,
        EnvironmentProperty.ConstellationCount => 0x09C,
        EnvironmentProperty.ConstellationIntensity => 0x098,
        EnvironmentProperty.GalaxyIntensity => 0x0A4,
        EnvironmentProperty.MoonColor => 0x0AC,
        EnvironmentProperty.MoonBrightness => 0x0BC,
        EnvironmentProperty.FogColor => 0x0C0,
        EnvironmentProperty.FogDistance => 0x0D0,
        EnvironmentProperty.FogThickness => 0x0D4,
        EnvironmentProperty.SkyFogStart => 0x0D8,
        EnvironmentProperty.SkyFogOpacity => 0x0DC,
        EnvironmentProperty.FogOpacity => 0x0E0,
        EnvironmentProperty.RainIntensity => 0x174,
        EnvironmentProperty.RainThickness => 0x184,
        EnvironmentProperty.RainWeight => 0x178,
        EnvironmentProperty.RainScatter => 0x17C,
        EnvironmentProperty.Raindrops => 0x170,
        EnvironmentProperty.RainColor => 0x188,
        EnvironmentProperty.WindDirection => 0x1D8,
        EnvironmentProperty.WindAngle => 0x1DC,
        EnvironmentProperty.WindSpeed => 0x1E0,
        EnvironmentProperty.ParticleTexture => 0x1D4,
        EnvironmentProperty.ParticleIntensity => 0x1A8,
        EnvironmentProperty.ParticleSize => 0x1B8,
        EnvironmentProperty.ParticleWeight => 0x1AC,
        EnvironmentProperty.ParticleSpread => 0x1B0,
        EnvironmentProperty.ParticleSpeed => 0x1B4,
        EnvironmentProperty.ParticleColor => 0x1BC,
        EnvironmentProperty.ParticleGlow => 0x1CC,
        EnvironmentProperty.ParticleSpin => 0x1D0,
        _ => throw new ArgumentOutOfRangeException(nameof(property)),
    };

    [SuppressMessage("Security", "S6640", Justification = "The outer graphics update owns the state and stack storage for this frame")]
    internal unsafe struct Frame(EnvironmentVisualEdits? edits, EnvState* target, uint* originals)
    {
        private bool _applied;

        internal readonly bool OverridesAmbientFill(EnvState* state) => _applied && state == target && edits!._overridesAmbientFill;

        internal void Apply(EnvState* destination)
        {
            if (_applied || edits is null || target == null || destination != target)
                return;

            for (int i = 0; i < edits.Count; ++i)
            {
                Word word = edits._words[i];
                uint* field = (uint*)((byte*)target + word.Offset);
                originals[i] = *field;
                *field = word.Value;
            }

            _applied = true;
        }

        internal void Restore()
        {
            if (!_applied)
                return;

            for (int i = 0; i < edits!.Count; ++i)
            {
                Word word = edits._words[i];
                uint* field = (uint*)((byte*)target + word.Offset);

                if (*field == word.Value)
                    *field = originals[i];
            }

            _applied = false;
        }
    }
}
