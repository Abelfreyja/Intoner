using Intoner.Objects.Api;
using System.Collections.Frozen;
using System.Collections.Immutable;

namespace Intoner.Scene;

[Flags]
internal enum EnvironmentOutput
{
    None = 0,
    Atmosphere = 1,
    Moon = 2,
    IndoorBrightness = 4,
    IndoorContactShadows = 8,
    Time = 16,
    Weather = 32,
}

internal enum EnvironmentProperty
{
    SunlightColor = 0,
    MoonlightColor = 1,
    AmbientColor = 2,
    AmbientIntensity = 3,
    AmbientSaturation = 4,
    SkyTexture = 5,
    SunVisibility = 6,
    CloudColor = 7,
    CloudSideColor = 8,
    CloudHeight = 9,
    CloudShadowStop = 10,
    CloudTexture = 11,
    CloudSideTexture = 12,
    StarCount = 13,
    StarIntensity = 14,
    ConstellationCount = 15,
    ConstellationIntensity = 16,
    GalaxyIntensity = 17,
    MoonColor = 18,
    MoonBrightness = 19,
    FogColor = 20,
    FogDistance = 21,
    FogThickness = 22,
    FogOpacity = 23,
    SkyFogStart = 24,
    SkyFogOpacity = 25,
    RainIntensity = 26,
    RainThickness = 27,
    RainWeight = 28,
    RainScatter = 29,
    Raindrops = 30,
    RainColor = 31,
    WindDirection = 32,
    WindAngle = 33,
    WindSpeed = 34,
    ParticleTexture = 35,
    ParticleIntensity = 36,
    ParticleSize = 37,
    ParticleWeight = 38,
    ParticleSpread = 39,
    ParticleSpeed = 40,
    ParticleColor = 41,
    ParticleGlow = 42,
    ParticleSpin = 43,
    MoonPhase = 44,
    IndoorBrightness = 45,
    IndoorContactShadows = 46,
    AmbientDirectionality = 47,
    AmbientHue = 48,
    DirectionalLightFadeRate = 49,
    DirectionalLightFadeStart = 50,
}

internal enum EnvironmentGroup { Lighting, Sky, Stars, Fog, Rain, Wind, Particles, Housing }

internal enum EnvironmentInput { Number, Degrees, Rgb, Rgba, Texture, MoonPhase, Toggle }

internal sealed record EnvironmentField(
    EnvironmentProperty Id,
    EnvironmentGroup Group,
    string Label,
    string Description,
    EnvironmentInput Input,
    float Min = 0f,
    float Max = 1f,
    float Initial = 1f)
{
    internal EnvironmentOutput Output { get; private init; } = EnvironmentOutput.Atmosphere;

    internal static readonly ImmutableArray<EnvironmentField> All =
    [
        new(EnvironmentProperty.SunlightColor, EnvironmentGroup.Lighting, "Sunlight", "Sets the color of sunlight.", EnvironmentInput.Rgb),
        new(EnvironmentProperty.MoonlightColor, EnvironmentGroup.Lighting, "Moonlight", "Sets the color of moonlight.", EnvironmentInput.Rgb),
        new(EnvironmentProperty.AmbientColor, EnvironmentGroup.Lighting, "Ambient", "Sets the color of the light that fills the scene.", EnvironmentInput.Rgb),
        new(EnvironmentProperty.AmbientDirectionality, EnvironmentGroup.Lighting, "Directionality", "0% lights all sides evenly. At 100%, the fill follows the camera.", EnvironmentInput.Number, Initial: 0.5f),
        new(EnvironmentProperty.AmbientIntensity, EnvironmentGroup.Lighting, "Ambient intensity", "Changes the strength of the light that fills the scene.", EnvironmentInput.Number, 0f, 5f, 1f),
        new(EnvironmentProperty.AmbientSaturation, EnvironmentGroup.Lighting, "Ambient saturation", "Changes the saturation of the ambient light.", EnvironmentInput.Number, -2.5f, 2.5f, 1f),
        new(EnvironmentProperty.AmbientHue, EnvironmentGroup.Lighting, "Ambient hue", "Shifts the hue of the ambient light.", EnvironmentInput.Degrees, -180f, 180f, 0f),
        new(EnvironmentProperty.DirectionalLightFadeRate, EnvironmentGroup.Lighting, "Light fade rate", "Controls how quickly directional light fades with distance.", EnvironmentInput.Number, 0f, 100f, 2.5f),
        new(EnvironmentProperty.DirectionalLightFadeStart, EnvironmentGroup.Lighting, "Light fade start", "Sets where directional light starts fading, in yalms.", EnvironmentInput.Number, 0f, 1000f, 75f),
        new(EnvironmentProperty.SkyTexture, EnvironmentGroup.Sky, "Sky texture", "Changes the texture drawn behind the clouds and stars.", EnvironmentInput.Texture, 0f, 599f, 1f),
        new(EnvironmentProperty.SunVisibility, EnvironmentGroup.Sky, "Sun visibility", "Changes how visible the sun appears.", EnvironmentInput.Number, 0f, 1f, 1f),
        new(EnvironmentProperty.CloudColor, EnvironmentGroup.Sky, "Cloud color", "Sets the color of the clouds overhead.", EnvironmentInput.Rgb),
        new(EnvironmentProperty.CloudSideColor, EnvironmentGroup.Sky, "Cloud side color", "Sets the color of the clouds at the horizon.", EnvironmentInput.Rgb),
        new(EnvironmentProperty.CloudHeight, EnvironmentGroup.Sky, "Cloud height", "Raises or lowers the cloud layer.", EnvironmentInput.Number, 0f, 2f, 1f),
        new(EnvironmentProperty.CloudShadowStop, EnvironmentGroup.Sky, "Cloud shadow stop", "Adjusts where cloud shadows fade out.", EnvironmentInput.Number, 0f, 2f, 1f),
        new(EnvironmentProperty.CloudTexture, EnvironmentGroup.Sky, "Cloud texture", "Changes the texture of the clouds overhead.", EnvironmentInput.Texture, 0f, 30f, 1f),
        new(EnvironmentProperty.CloudSideTexture, EnvironmentGroup.Sky, "Cloud side texture", "Changes the texture of the clouds at the horizon.", EnvironmentInput.Texture, 0f, 70f, 1f),
        new(EnvironmentProperty.StarCount, EnvironmentGroup.Stars, "Star count", "Changes how many stars appear in the sky.", EnvironmentInput.Number, 0f, 20f, 1f),
        new(EnvironmentProperty.StarIntensity, EnvironmentGroup.Stars, "Star intensity", "Changes the brightness of the stars.", EnvironmentInput.Number, 0f, 2.5f, 1f),
        new(EnvironmentProperty.ConstellationCount, EnvironmentGroup.Stars, "Constellation count", "Changes how many constellations appear in the sky.", EnvironmentInput.Number, 0f, 10f, 1f),
        new(EnvironmentProperty.ConstellationIntensity, EnvironmentGroup.Stars, "Constellation intensity", "Changes the brightness of the constellations.", EnvironmentInput.Number, 0f, 2.5f, 1f),
        new(EnvironmentProperty.GalaxyIntensity, EnvironmentGroup.Stars, "Galaxy intensity", "Changes the brightness of the galaxy in the night sky.", EnvironmentInput.Number, 0f, 10f, 1f),
        new(EnvironmentProperty.MoonColor, EnvironmentGroup.Stars, "Moon color", "Sets the color of the visible moon.", EnvironmentInput.Rgba),
        new(EnvironmentProperty.MoonBrightness, EnvironmentGroup.Stars, "Moon brightness", "Changes the brightness of the visible moon.", EnvironmentInput.Number, 0f, 1f, 1f),
        new(EnvironmentProperty.MoonPhase, EnvironmentGroup.Stars, "Moon phase", "Selects the phase shown by the moon.", EnvironmentInput.MoonPhase, 0f, 7f, 4f) { Output = EnvironmentOutput.Moon },
        new(EnvironmentProperty.FogColor, EnvironmentGroup.Fog, "Color", "Sets the color of the scene fog.", EnvironmentInput.Rgba),
        new(EnvironmentProperty.FogDistance, EnvironmentGroup.Fog, "Distance", "Sets the fog distance in yalms.", EnvironmentInput.Number, 0f, 2100f, 100f),
        new(EnvironmentProperty.FogThickness, EnvironmentGroup.Fog, "Thickness", "Changes how thick the scene fog appears.", EnvironmentInput.Number, 0f, 200f, 1f),
        new(EnvironmentProperty.FogOpacity, EnvironmentGroup.Fog, "Opacity", "Changes how much the scene fog obscures the view.", EnvironmentInput.Number, 0f, 10f, 1f),
        new(EnvironmentProperty.SkyFogStart, EnvironmentGroup.Fog, "Sky fog start distance", "Sets how far away sky fog begins, in yalms.", EnvironmentInput.Number, 0f, 3000f, 100f),
        new(EnvironmentProperty.SkyFogOpacity, EnvironmentGroup.Fog, "Sky fog opacity", "Changes how much fog obscures the sky.", EnvironmentInput.Number, 0f, 10f, 1f),
        new(EnvironmentProperty.RainIntensity, EnvironmentGroup.Rain, "Intensity", "Changes the strength of the rain effect.", EnvironmentInput.Number, 0f, 1f, 1f),
        new(EnvironmentProperty.RainThickness, EnvironmentGroup.Rain, "Thickness", "Changes the thickness of the visible rain.", EnvironmentInput.Number, 0f, 1f, 1f),
        new(EnvironmentProperty.RainWeight, EnvironmentGroup.Rain, "Weight", "Adjusts the weight of the rain effect.", EnvironmentInput.Number, -10f, 20f, 1f),
        new(EnvironmentProperty.RainScatter, EnvironmentGroup.Rain, "Scattering", "Changes how widely the rain is scattered.", EnvironmentInput.Number, 0f, 10f, 1f),
        new(EnvironmentProperty.Raindrops, EnvironmentGroup.Rain, "Raindrops", "Changes the amount of visible raindrops.", EnvironmentInput.Number, 0f, 1f, 1f),
        new(EnvironmentProperty.RainColor, EnvironmentGroup.Rain, "Color", "Sets the color of the rain effect.", EnvironmentInput.Rgba),
        new(EnvironmentProperty.WindDirection, EnvironmentGroup.Wind, "Direction", "Sets the horizontal direction of the wind.", EnvironmentInput.Degrees, 0f, 360f, 0f),
        new(EnvironmentProperty.WindAngle, EnvironmentGroup.Wind, "Inclination", "Sets the vertical angle of the wind.", EnvironmentInput.Degrees, 0f, 180f, 0f),
        new(EnvironmentProperty.WindSpeed, EnvironmentGroup.Wind, "Speed", "Changes the speed of the wind.", EnvironmentInput.Number, 0f, 100f, 1f),
        new(EnvironmentProperty.ParticleTexture, EnvironmentGroup.Particles, "Particle texture", "Changes the texture used for weather particles.", EnvironmentInput.Texture, 0f, 13f, 1f),
        new(EnvironmentProperty.ParticleIntensity, EnvironmentGroup.Particles, "Intensity", "Changes the strength of the particle effect.", EnvironmentInput.Number, 0f, 1f, 1f),
        new(EnvironmentProperty.ParticleSize, EnvironmentGroup.Particles, "Size", "Changes the size of the particles.", EnvironmentInput.Number, 0f, 100f, 1f),
        new(EnvironmentProperty.ParticleWeight, EnvironmentGroup.Particles, "Weight", "Adjusts the weight of the particles.", EnvironmentInput.Number, -8f, 10f, 1f),
        new(EnvironmentProperty.ParticleSpread, EnvironmentGroup.Particles, "Spread", "Changes how widely the particles are scattered.", EnvironmentInput.Number, 0f, 20f, 1f),
        new(EnvironmentProperty.ParticleSpeed, EnvironmentGroup.Particles, "Speed", "Changes how fast the particles move.", EnvironmentInput.Number, 0f, 4f, 1f),
        new(EnvironmentProperty.ParticleColor, EnvironmentGroup.Particles, "Color", "Sets the color of the particles.", EnvironmentInput.Rgba),
        new(EnvironmentProperty.ParticleGlow, EnvironmentGroup.Particles, "Glow", "Changes how brightly the particles glow.", EnvironmentInput.Number, 0f, 10f, 1f),
        new(EnvironmentProperty.ParticleSpin, EnvironmentGroup.Particles, "Spin", "Changes how fast the particles rotate.", EnvironmentInput.Number, 0f, 10f, 1f),
        new(EnvironmentProperty.IndoorBrightness, EnvironmentGroup.Housing, "Interior brightness", "Sets the brightness of the interior lighting.", EnvironmentInput.Number) { Output = EnvironmentOutput.IndoorBrightness },
        new(EnvironmentProperty.IndoorContactShadows, EnvironmentGroup.Housing, "Contact shadows", "Turns contact shadows on or off inside the room.", EnvironmentInput.Toggle) { Output = EnvironmentOutput.IndoorContactShadows },
    ];

    internal static readonly FrozenDictionary<EnvironmentProperty, EnvironmentField> ById = All.ToFrozenDictionary(field => field.Id);

    internal static readonly OrderedDictionary<EnvironmentGroup, EnvironmentField[]> Groups = new(
        All.GroupBy(static field => field.Group).Select(static group => KeyValuePair.Create(group.Key, group.ToArray())));

    internal static readonly int PropertyCount = All.Max(static field => (int)field.Id) + 1;

    internal static int CountActive(ReadOnlySpan<bool> active, EnvironmentGroup group)
    {
        int count = 0;
        foreach (var field in Groups[group])
            if (active[(int)field.Id])
                ++count;

        return count;
    }

    internal bool IsColor => Input is EnvironmentInput.Rgb or EnvironmentInput.Rgba;

    internal bool AcceptsNumber(float value)
        => Input is EnvironmentInput.Number or EnvironmentInput.Degrees or EnvironmentInput.MoonPhase or EnvironmentInput.Toggle
            && Accepts(value);

    internal bool AcceptsColor(ObjectVector4 color)
        => IsColor && Accepts(color.X) && Accepts(color.Y) && Accepts(color.Z) && Accepts(color.W)
            && (Input == EnvironmentInput.Rgba || color.W >= 1f);

    private bool Accepts(float value) => float.IsFinite(value) && value >= Min && value <= Max
        && (Input is not (EnvironmentInput.MoonPhase or EnvironmentInput.Toggle) || float.IsInteger(value));

    internal bool AcceptsTexture(int id) => Input == EnvironmentInput.Texture && Accepts(id) && (Id switch
    {
        EnvironmentProperty.SkyTexture => id == 0 || id % 100 != 0,
        EnvironmentProperty.ParticleTexture => id != 2,
        _ => true,
    });

    internal string TexturePath(int id) => Id switch
    {
        EnvironmentProperty.SkyTexture => $"bgcommon/nature/sky/texture/sky_{id:D3}.tex",
        EnvironmentProperty.CloudTexture => $"bgcommon/nature/cloud/texture/cloud_{id:D3}.tex",
        EnvironmentProperty.CloudSideTexture => $"bgcommon/nature/cloud/texture/cloudside_{id:D3}.tex",
        EnvironmentProperty.ParticleTexture when id == 1 => "bgcommon/nature/snow/texture/snow.tex",
        EnvironmentProperty.ParticleTexture => $"bgcommon/nature/dust/texture/dust_{id - 2:D3}.tex",
        _ => throw new InvalidOperationException("This Environment property has no texture."),
    };
}

internal sealed record EnvironmentAppearance
{
    internal static readonly EnvironmentAppearance Empty = new();

    public ImmutableSortedDictionary<EnvironmentProperty, float> Numbers { get; init; } = ImmutableSortedDictionary<EnvironmentProperty, float>.Empty;
    public ImmutableSortedDictionary<EnvironmentProperty, ObjectVector4> Colors { get; init; } = ImmutableSortedDictionary<EnvironmentProperty, ObjectVector4>.Empty;
    public ImmutableSortedDictionary<EnvironmentProperty, int> Textures { get; init; } = ImmutableSortedDictionary<EnvironmentProperty, int>.Empty;

    internal int Count => Numbers.Count + Colors.Count + Textures.Count;

    internal void MarkProperties(Span<bool> active, bool includeHousing = true)
    {
        foreach (var (id, _) in Numbers)
            if (includeHousing || EnvironmentField.ById[id].Group != EnvironmentGroup.Housing)
                active[(int)id] = true;
        foreach (var (id, _) in Colors)
            active[(int)id] = true;
        foreach (var (id, _) in Textures)
            active[(int)id] = true;
    }

    internal bool HasIndoorLighting => IndoorCount > 0;
    internal bool HasOutdoorProperties => Count > IndoorCount;

    private static readonly EnvironmentProperty[] IndoorFields = EnvironmentField.Groups[EnvironmentGroup.Housing]
        .Select(static field => field.Id).ToArray();

    private int IndoorCount
    {
        get
        {
            int count = 0;
            foreach (var id in IndoorFields)
                count += Numbers.ContainsKey(id) ? 1 : 0;

            return count;
        }
    }

    internal EnvironmentAppearance? ForLocation(bool indoors)
    {
        int excluded = indoors ? 0 : IndoorCount;
        if (excluded == Count)
            return null;

        return excluded == 0 ? this : this with { Numbers = Numbers.RemoveRange(IndoorFields) };
    }

    internal float? Number(EnvironmentProperty id) => Numbers.TryGetValue(id, out var value) ? value : null;
    internal int? Texture(EnvironmentProperty id) => Textures.TryGetValue(id, out var value) ? value : null;
    internal ObjectVector4? Color(EnvironmentProperty id) => Colors.TryGetValue(id, out var value) ? value : null;

    internal bool IsEmpty => Numbers.IsEmpty && Colors.IsEmpty && Textures.IsEmpty;

    internal bool Overlaps(EnvironmentAppearance other)
        => Numbers.Keys.Any(other.Numbers.ContainsKey) || Colors.Keys.Any(other.Colors.ContainsKey) || Textures.Keys.Any(other.Textures.ContainsKey);

    internal bool IsValid()
    {
        foreach (var (id, value) in Numbers)
            if (!EnvironmentField.ById.TryGetValue(id, out var field) || !field.AcceptsNumber(value))
                return false;

        foreach (var (id, color) in Colors)
            if (!EnvironmentField.ById.TryGetValue(id, out var field) || !field.AcceptsColor(color))
                return false;

        foreach (var (id, value) in Textures)
            if (!EnvironmentField.ById.TryGetValue(id, out var field) || !field.AcceptsTexture(value))
                return false;

        return true;
    }

    public bool Equals(EnvironmentAppearance? other)
        => ReferenceEquals(this, other) || other is not null && Numbers.SequenceEqual(other.Numbers)
            && Colors.SequenceEqual(other.Colors) && Textures.SequenceEqual(other.Textures);

    public override int GetHashCode()
    {
        HashCode hash = new();

        foreach (var entry in Numbers)
            hash.Add(entry);

        foreach (var entry in Colors)
            hash.Add(entry);

        foreach (var entry in Textures)
            hash.Add(entry);

        return hash.ToHashCode();
    }
}
