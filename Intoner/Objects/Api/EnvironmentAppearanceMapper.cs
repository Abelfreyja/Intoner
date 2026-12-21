using Intoner.Scene;
using System.Collections.Immutable;
using static Intoner.Scene.EnvironmentProperty;

namespace Intoner.Objects.Api;

internal static class EnvironmentAppearanceMapper
{
    internal static WorldEnvironmentAppearance? ToApi(EnvironmentAppearance? appearance)
    {
        if (appearance is null || appearance.IsEmpty)
            return null;

        Span<bool> active = stackalloc bool[EnvironmentField.PropertyCount];
        active.Clear();
        appearance.MarkProperties(active);

        return new()
        {
            Lighting = EnvironmentField.CountActive(active, EnvironmentGroup.Lighting) > 0 ? new()
            {
                SunlightColor = Rgb(SunlightColor),
                MoonlightColor = Rgb(MoonlightColor),
                AmbientColor = Rgb(AmbientColor),
                AmbientDirectionality = appearance.Number(AmbientDirectionality),
                AmbientIntensity = appearance.Number(AmbientIntensity),
                AmbientSaturation = appearance.Number(AmbientSaturation),
                AmbientHue = appearance.Number(AmbientHue),
                DirectionalLightFadeRate = appearance.Number(DirectionalLightFadeRate),
                DirectionalLightFadeStart = appearance.Number(DirectionalLightFadeStart),
            } : null,
            Sky = EnvironmentField.CountActive(active, EnvironmentGroup.Sky) > 0 ? new()
            {
                Texture = appearance.Texture(SkyTexture),
                SunVisibility = appearance.Number(SunVisibility),
                CloudColor = Rgb(CloudColor),
                CloudSideColor = Rgb(CloudSideColor),
                CloudHeight = appearance.Number(CloudHeight),
                CloudShadowStop = appearance.Number(CloudShadowStop),
                CloudTexture = appearance.Texture(CloudTexture),
                CloudSideTexture = appearance.Texture(CloudSideTexture),
            } : null,
            Stars = EnvironmentField.CountActive(active, EnvironmentGroup.Stars) > 0 ? new()
            {
                StarCount = appearance.Number(StarCount),
                StarIntensity = appearance.Number(StarIntensity),
                ConstellationCount = appearance.Number(ConstellationCount),
                ConstellationIntensity = appearance.Number(ConstellationIntensity),
                GalaxyIntensity = appearance.Number(GalaxyIntensity),
                MoonColor = appearance.Color(MoonColor),
                MoonBrightness = appearance.Number(MoonBrightness),
                MoonPhase = (int?)appearance.Number(MoonPhase),
            } : null,
            Fog = EnvironmentField.CountActive(active, EnvironmentGroup.Fog) > 0 ? new()
            {
                Color = appearance.Color(FogColor),
                Distance = appearance.Number(FogDistance),
                Thickness = appearance.Number(FogThickness),
                Opacity = appearance.Number(FogOpacity),
                SkyFogStart = appearance.Number(SkyFogStart),
                SkyFogOpacity = appearance.Number(SkyFogOpacity),
            } : null,
            Rain = EnvironmentField.CountActive(active, EnvironmentGroup.Rain) > 0 ? new()
            {
                Intensity = appearance.Number(RainIntensity),
                Thickness = appearance.Number(RainThickness),
                Weight = appearance.Number(RainWeight),
                Scatter = appearance.Number(RainScatter),
                Raindrops = appearance.Number(Raindrops),
                Color = appearance.Color(RainColor),
            } : null,
            Wind = EnvironmentField.CountActive(active, EnvironmentGroup.Wind) > 0 ? new()
            {
                Direction = appearance.Number(WindDirection),
                Angle = appearance.Number(WindAngle),
                Speed = appearance.Number(WindSpeed),
            } : null,
            Particles = EnvironmentField.CountActive(active, EnvironmentGroup.Particles) > 0 ? new()
            {
                Texture = appearance.Texture(ParticleTexture),
                Intensity = appearance.Number(ParticleIntensity),
                Size = appearance.Number(ParticleSize),
                Weight = appearance.Number(ParticleWeight),
                Spread = appearance.Number(ParticleSpread),
                Speed = appearance.Number(ParticleSpeed),
                Color = appearance.Color(ParticleColor),
                Glow = appearance.Number(ParticleGlow),
                Spin = appearance.Number(ParticleSpin),
            } : null,
            Housing = EnvironmentField.CountActive(active, EnvironmentGroup.Housing) > 0 ? new()
            {
                Brightness = appearance.Number(IndoorBrightness),
                ContactShadows = appearance.Number(IndoorContactShadows) switch { null => null, 1f => true, _ => false },
            } : null,
        };

        ObjectVector3? Rgb(EnvironmentProperty id) => appearance.Color(id) is { } color ? new(color.X, color.Y, color.Z) : null;
    }

    internal static EnvironmentAppearance? FromApi(WorldEnvironmentAppearance? appearance)
    {
        if (appearance is null)
            return null;

        var numbers = EnvironmentAppearance.Empty.Numbers.ToBuilder();
        var colors = EnvironmentAppearance.Empty.Colors.ToBuilder();
        var textures = EnvironmentAppearance.Empty.Textures.ToBuilder();

        if (appearance.Lighting is { } lighting)
        {
            AddRgb(SunlightColor, lighting.SunlightColor);
            AddRgb(MoonlightColor, lighting.MoonlightColor);
            AddRgb(AmbientColor, lighting.AmbientColor);
            Add(numbers, AmbientDirectionality, lighting.AmbientDirectionality);
            Add(numbers, AmbientIntensity, lighting.AmbientIntensity);
            Add(numbers, AmbientSaturation, lighting.AmbientSaturation);
            Add(numbers, AmbientHue, lighting.AmbientHue);
            Add(numbers, DirectionalLightFadeRate, lighting.DirectionalLightFadeRate);
            Add(numbers, DirectionalLightFadeStart, lighting.DirectionalLightFadeStart);
        }

        if (appearance.Sky is { } sky)
        {
            Add(textures, SkyTexture, sky.Texture);
            Add(numbers, SunVisibility, sky.SunVisibility);
            AddRgb(CloudColor, sky.CloudColor);
            AddRgb(CloudSideColor, sky.CloudSideColor);
            Add(numbers, CloudHeight, sky.CloudHeight);
            Add(numbers, CloudShadowStop, sky.CloudShadowStop);
            Add(textures, CloudTexture, sky.CloudTexture);
            Add(textures, CloudSideTexture, sky.CloudSideTexture);
        }

        if (appearance.Stars is { } stars)
        {
            Add(numbers, StarCount, stars.StarCount);
            Add(numbers, StarIntensity, stars.StarIntensity);
            Add(numbers, ConstellationCount, stars.ConstellationCount);
            Add(numbers, ConstellationIntensity, stars.ConstellationIntensity);
            Add(numbers, GalaxyIntensity, stars.GalaxyIntensity);
            Add(colors, MoonColor, stars.MoonColor);
            Add(numbers, MoonBrightness, stars.MoonBrightness);
            Add(numbers, MoonPhase, (float?)stars.MoonPhase);
        }

        if (appearance.Fog is { } fog)
        {
            Add(colors, FogColor, fog.Color);
            Add(numbers, FogDistance, fog.Distance);
            Add(numbers, FogThickness, fog.Thickness);
            Add(numbers, FogOpacity, fog.Opacity);
            Add(numbers, SkyFogStart, fog.SkyFogStart);
            Add(numbers, SkyFogOpacity, fog.SkyFogOpacity);
        }

        if (appearance.Rain is { } rain)
        {
            Add(numbers, RainIntensity, rain.Intensity);
            Add(numbers, RainThickness, rain.Thickness);
            Add(numbers, RainWeight, rain.Weight);
            Add(numbers, RainScatter, rain.Scatter);
            Add(numbers, Raindrops, rain.Raindrops);
            Add(colors, RainColor, rain.Color);
        }

        if (appearance.Wind is { } wind)
        {
            Add(numbers, WindDirection, wind.Direction);
            Add(numbers, WindAngle, wind.Angle);
            Add(numbers, WindSpeed, wind.Speed);
        }

        if (appearance.Particles is { } particles)
        {
            Add(textures, ParticleTexture, particles.Texture);
            Add(numbers, ParticleIntensity, particles.Intensity);
            Add(numbers, ParticleSize, particles.Size);
            Add(numbers, ParticleWeight, particles.Weight);
            Add(numbers, ParticleSpread, particles.Spread);
            Add(numbers, ParticleSpeed, particles.Speed);
            Add(colors, ParticleColor, particles.Color);
            Add(numbers, ParticleGlow, particles.Glow);
            Add(numbers, ParticleSpin, particles.Spin);
        }

        if (appearance.Housing is { } housing)
        {
            Add(numbers, IndoorBrightness, housing.Brightness);
            if (housing.ContactShadows is bool shadows)
                numbers.Add(IndoorContactShadows, shadows ? 1f : 0f);
        }

        return new EnvironmentAppearance
        {
            Numbers = numbers.ToImmutable(),
            Colors = colors.ToImmutable(),
            Textures = textures.ToImmutable(),
        };

        void AddRgb(EnvironmentProperty id, ObjectVector3? value)
        {
            if (value is { } color)
                colors.Add(id, new(color.X, color.Y, color.Z, 1f));
        }

        static void Add<T>(ImmutableSortedDictionary<EnvironmentProperty, T>.Builder values, EnvironmentProperty id, T? value) where T : struct
        {
            if (value.HasValue)
                values.Add(id, value.Value);
        }
    }
}
