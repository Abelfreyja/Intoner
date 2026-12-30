using System.Numerics;

namespace Intoner.Objects.Models;

/// <summary> changes to one object model </summary>
internal interface IObjectDataPatch
{
    /// <summary> whether the patch specifies any values </summary>
    bool HasChanges { get; }

    /// <summary> applies the specified values, leaving other model types unchanged </summary>
    ObjectData Apply(ObjectData source);
}

internal abstract record ObjectDataPatch<TModel> : IObjectDataPatch where TModel : ObjectData
{
    public abstract bool HasChanges { get; }

    ObjectData IObjectDataPatch.Apply(ObjectData source)
        => source is TModel model ? Apply(model) : source;

    protected abstract TModel Apply(TModel model);
}

internal sealed record BgObjectModelPatch : ObjectDataPatch<BgObjectModel>
{
    public string? ModelPath { get; init; }
    public BgColliderDefinition? ColliderDefinition { get; init; }
    public bool ClearColliderDefinition { get; init; }
    public bool? CameraCollision { get; init; }
    public MaterialEmission? Emission { get; init; }
    public float? Transparency { get; init; }
    public Vector4? DyeColor { get; init; }
    public bool? IsCoveredFromRain { get; init; }

    public override bool HasChanges
        => ModelPath is not null
           || ColliderDefinition is not null
           || ClearColliderDefinition
           || CameraCollision.HasValue
           || Emission.HasValue
           || Transparency.HasValue
           || DyeColor.HasValue
           || IsCoveredFromRain.HasValue;

    protected override BgObjectModel Apply(BgObjectModel model)
    {
        var collider = ColliderDefinition ?? model.ColliderDefinition;

        if (ClearColliderDefinition || ColliderDefinition is null && ModelPath is not null
            && !string.Equals(ModelPath, model.ModelPath, StringComparison.OrdinalIgnoreCase))
            collider = null;

        return model with
        {
            ModelPath = ModelPath ?? model.ModelPath,
            CameraCollision = CameraCollision ?? model.CameraCollision,
            ColliderDefinition = collider,
            Emission = Emission ?? model.Emission,
            Transparency = Transparency ?? model.Transparency,
            DyeColor = DyeColor ?? model.DyeColor,
            IsCoveredFromRain = IsCoveredFromRain ?? model.IsCoveredFromRain,
        };
    }
}

internal sealed record FurnitureColorPatch
{
    public byte? StainId { get; init; }
    public bool? UseCustomColor { get; init; }
    public Vector4? CustomColor { get; init; }

    public bool HasChanges
        => StainId.HasValue
           || UseCustomColor.HasValue
           || CustomColor.HasValue;

    public FurnitureColorModel Apply(FurnitureColorModel model)
        => model with
        {
            StainId = StainId ?? model.StainId,
            UseCustomColor = UseCustomColor ?? model.UseCustomColor,
            CustomColor = CustomColor ?? model.CustomColor,
        };
}

internal sealed record FurnitureModelPatch : ObjectDataPatch<FurnitureModel>
{
    public string? SharedGroupPath { get; init; }
    public bool? CameraCollision { get; init; }
    public bool? SoundEnabled { get; init; }
    public FurnitureColorPatch? Color { get; init; }
    public MaterialEmission? Emission { get; init; }
    public float? Transparency { get; init; }
    public ObjectOutlineColor? OutlineColor { get; init; }

    public override bool HasChanges
        => SharedGroupPath is not null
           || CameraCollision.HasValue
           || SoundEnabled.HasValue
           || Emission.HasValue
           || Transparency.HasValue
           || OutlineColor.HasValue
           || Color?.HasChanges == true;

    protected override FurnitureModel Apply(FurnitureModel model)
        => model with
        {
            SharedGroupPath = SharedGroupPath ?? model.SharedGroupPath,
            CameraCollision = CameraCollision ?? model.CameraCollision,
            SoundEnabled = SoundEnabled ?? model.SoundEnabled,
            Color = Color?.Apply(model.Color) ?? model.Color,
            Emission = Emission ?? model.Emission,
            Transparency = Transparency ?? model.Transparency,
            OutlineColor = OutlineColor ?? model.OutlineColor,
        };
}

internal sealed record VfxModelPatch : ObjectDataPatch<VfxModel>
{
    public string? VfxPath { get; init; }
    public Vector4? Color { get; init; }
    public float? Speed { get; init; }
    public bool? Paused { get; init; }
    public bool? SoundEnabled { get; init; }
    public float? FadeInSeconds { get; init; }
    public bool? ReplayOnTransform { get; init; }
    public bool? Loop { get; init; }
    public int? LoopIntervalSeconds { get; init; }

    public override bool HasChanges
        => VfxPath is not null
           || Color.HasValue
           || Speed.HasValue
           || Paused.HasValue
           || SoundEnabled.HasValue
           || FadeInSeconds.HasValue
           || ReplayOnTransform.HasValue
           || Loop.HasValue
           || LoopIntervalSeconds.HasValue;

    protected override VfxModel Apply(VfxModel model)
        => model with
        {
            VfxPath = VfxPath ?? model.VfxPath,
            Color = Color ?? model.Color,
            Speed = Speed is { } speed ? VfxModel.ClampSpeed(speed) : model.Speed,
            Paused = Paused ?? model.Paused,
            SoundEnabled = SoundEnabled ?? model.SoundEnabled,
            FadeInSeconds = FadeInSeconds is { } fadeInSeconds ? VfxModel.ClampFadeInSeconds(fadeInSeconds) : model.FadeInSeconds,
            ReplayOnTransform = ReplayOnTransform ?? model.ReplayOnTransform,
            Loop = Loop ?? model.Loop,
            LoopIntervalSeconds = LoopIntervalSeconds is { } loopIntervalSeconds ? VfxModel.ClampLoopIntervalSeconds(loopIntervalSeconds) : model.LoopIntervalSeconds,
        };
}

internal sealed record LightFlagsPatch
{
    public bool? EnableMaterialReflection { get; init; }
    public bool? EnableDynamicLighting { get; init; }
    public bool? EnableCharacterShadow { get; init; }
    public bool? EnableObjectShadow { get; init; }

    public bool HasChanges
        => EnableMaterialReflection.HasValue
           || EnableDynamicLighting.HasValue
           || EnableCharacterShadow.HasValue
           || EnableObjectShadow.HasValue;

    public LightFlags Apply(LightFlags model)
        => model with
        {
            EnableMaterialReflection = EnableMaterialReflection ?? model.EnableMaterialReflection,
            EnableDynamicLighting = EnableDynamicLighting ?? model.EnableDynamicLighting,
            EnableCharacterShadow = EnableCharacterShadow ?? model.EnableCharacterShadow,
            EnableObjectShadow = EnableObjectShadow ?? model.EnableObjectShadow,
        };
}

internal sealed record LightShapePatch
{
    public float? Range { get; init; }
    public float? Falloff { get; init; }
    public float? LightAngle { get; init; }
    public float? FalloffAngle { get; init; }
    public Vector2? AngleDegrees { get; init; }

    public bool HasChanges
        => Range.HasValue
           || Falloff.HasValue
           || LightAngle.HasValue
           || FalloffAngle.HasValue
           || AngleDegrees.HasValue;

    public LightShape Apply(LightShape model)
        => model with
        {
            Range = Range ?? model.Range,
            Falloff = Falloff ?? model.Falloff,
            LightAngle = LightAngle ?? model.LightAngle,
            FalloffAngle = FalloffAngle ?? model.FalloffAngle,
            AngleDegrees = AngleDegrees ?? model.AngleDegrees,
        };
}

internal sealed record LightShadowPatch
{
    public float? CharacterShadowRange { get; init; }
    public float? ShadowPlaneNear { get; init; }
    public float? ShadowPlaneFar { get; init; }

    public bool HasChanges
        => CharacterShadowRange.HasValue
           || ShadowPlaneNear.HasValue
           || ShadowPlaneFar.HasValue;

    public LightShadow Apply(LightShadow model)
        => model with
        {
            CharacterShadowRange = CharacterShadowRange ?? model.CharacterShadowRange,
            ShadowPlaneNear = ShadowPlaneNear ?? model.ShadowPlaneNear,
            ShadowPlaneFar = ShadowPlaneFar ?? model.ShadowPlaneFar,
        };
}

internal sealed record LightModelPatch : ObjectDataPatch<LightModel>
{
    public Vector3? Color { get; init; }
    public LightType? LightType { get; init; }
    public LightFalloffType? FalloffType { get; init; }
    public LightFlagsPatch? Flags { get; init; }
    public float? Intensity { get; init; }
    public LightShapePatch? Shape { get; init; }
    public LightShadowPatch? Shadow { get; init; }
    public string? ProjectionTexturePath { get; init; }

    public override bool HasChanges
        => Color.HasValue
           || LightType.HasValue
           || FalloffType.HasValue
           || Intensity.HasValue
           || Flags?.HasChanges == true
           || Shape?.HasChanges == true
           || Shadow?.HasChanges == true
           || ProjectionTexturePath is not null;

    protected override LightModel Apply(LightModel model)
        => model with
        {
            Color = Color ?? model.Color,
            LightType = LightType ?? model.LightType,
            FalloffType = FalloffType ?? model.FalloffType,
            Flags = Flags?.Apply(model.Flags) ?? model.Flags,
            Intensity = Intensity ?? model.Intensity,
            Shape = Shape?.Apply(model.Shape) ?? model.Shape,
            Shadow = Shadow?.Apply(model.Shadow) ?? model.Shadow,
            ProjectionTexturePath = ProjectionTexturePath ?? model.ProjectionTexturePath,
        };
}
