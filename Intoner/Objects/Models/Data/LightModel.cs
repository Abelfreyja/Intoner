using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using Intoner.Objects.Assets;
using Intoner.Objects.Utils;
using System.Numerics;

namespace Intoner.Objects.Models;

internal enum LightType : uint
{
    WorldLight = 1,
    AreaLight = 2,
    SpotLight = 3,
    FlatLight = 4,
}

internal enum LightFalloffType : uint
{
    Linear = 0,
    Quadratic = 1,
    Cubic = 2,
}

internal sealed record LightFlags
{
    public bool EnableMaterialReflection { get; init; } = true;
    public bool EnableDynamicLighting { get; init; }
    public bool EnableCharacterShadow { get; init; }
    public bool EnableObjectShadow { get; init; }
}

internal sealed record LightShape
{
    public float Range { get; init; } = 35f;
    public float Falloff { get; init; } = 1f;
    public float LightAngle { get; init; } = 45f;
    public float FalloffAngle { get; init; } = 0.5f;
    public Vector2 AngleDegrees { get; init; } = Vector2.Zero;
}

internal sealed record LightShadow
{
    public float CharacterShadowRange { get; init; } = 110f;
    public float ShadowPlaneNear { get; init; } = 0.01f;
    public float ShadowPlaneFar { get; init; } = 17f;
}

internal sealed record LightModel : ObjectData
{
    private const float DisplayColorScale = 6f;
    public const float MaxColorComponent = 50f;
    public static readonly float MaxDisplayColorComponent = MathF.Sqrt(MaxColorComponent / DisplayColorScale);
    public static readonly Vector3 DefaultColor = new(20f, 20f, 20f);

    internal override ObjectKind Kind => ObjectKind.Light;
    internal override string RootResourcePath { get => ProjectionTexturePath; init => ProjectionTexturePath = value; }

    public Vector3 Color { get; init; } = DefaultColor;
    public LightType LightType { get; init; } = LightType.SpotLight;
    public LightFalloffType FalloffType { get; init; } = LightFalloffType.Quadratic;
    public LightFlags Flags { get; init; } = new();
    public float Intensity { get; init; } = 1f;
    public LightShape Shape { get; init; } = new();
    public LightShadow Shadow { get; init; } = new();
    public string ProjectionTexturePath { get; init; } = string.Empty;

    public Vector3 GetDisplayColor()
        => Vector3.SquareRoot(Color / DisplayColorScale);

    public LightModel WithDisplayColor(Vector3 displayColor)
    {
        Vector3 current = GetDisplayColor();
        Vector3 raw = Color;
        for (int channel = 0; channel < 3; ++channel)
        {
            if (BitConverter.SingleToInt32Bits(displayColor[channel]) != BitConverter.SingleToInt32Bits(current[channel]))
            {
                raw[channel] = displayColor[channel] * displayColor[channel] * DisplayColorScale;
            }
        }

        return this with { Color = raw };
    }

    public LightModel WithLightType(LightType type)
        => this with
        {
            LightType = type,
            ProjectionTexturePath = GetProjectionTextureType(type) is { } textureType && textureType == GetProjectionTextureType(LightType)
                ? ProjectionTexturePath : string.Empty,
        };

    public static TextureFlags? GetProjectionTextureType(LightType type)
        => type switch
        {
            LightType.AreaLight => TextureFlags.TextureTypeCube,
            LightType.SpotLight or LightType.FlatLight => TextureFlags.TextureType2D,
            _ => null,
        };

    internal override LightModel? Sanitize()
    {
        if (Flags is null || Shape is null || Shadow is null || !Enum.IsDefined(LightType) || !Enum.IsDefined(FalloffType)
         || !string.IsNullOrEmpty(ProjectionTexturePath) && (!GetProjectionTextureType(LightType).HasValue
            || !GameAssetPathRules.IsFileKind(ProjectionTexturePath, GameAssetFileKind.Tex))
         || !NumericsUtility.IsFinite(Color) || !float.IsFinite(Intensity)
         || !float.IsFinite(Shape.Range) || !float.IsFinite(Shape.Falloff) || !float.IsFinite(Shape.LightAngle)
         || !float.IsFinite(Shape.FalloffAngle) || !NumericsUtility.IsFinite(Shape.AngleDegrees)
         || !float.IsFinite(Shadow.CharacterShadowRange) || !float.IsFinite(Shadow.ShadowPlaneNear) || !float.IsFinite(Shadow.ShadowPlaneFar))
            return null;

        return this with
        {
            Color = Vector3.Clamp(Color, Vector3.Zero, new(MaxColorComponent)),
            Intensity = Math.Clamp(Intensity, 0f, 100f),
            Shape = Shape with
            {
                Range = Math.Clamp(Shape.Range, 0.01f, 900f),
                Falloff = Math.Clamp(Shape.Falloff, 0f, 1000f),
                LightAngle = Math.Clamp(Shape.LightAngle, 0f, 180f),
                FalloffAngle = Math.Clamp(Shape.FalloffAngle, 0f, 180f),
                AngleDegrees = Vector2.Clamp(Shape.AngleDegrees, new(-90f), new(90f)),
            },
            Shadow = Shadow with
            {
                CharacterShadowRange = Math.Clamp(Shadow.CharacterShadowRange, 0f, 1000f),
                ShadowPlaneNear = Math.Clamp(Shadow.ShadowPlaneNear, 0.001f, 100f),
                ShadowPlaneFar = Math.Clamp(Shadow.ShadowPlaneFar, 0.01f, 1000f),
            },
        };
    }
}
