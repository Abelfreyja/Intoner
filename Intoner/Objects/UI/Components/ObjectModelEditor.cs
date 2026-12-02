using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Intoner.Objects.Catalog;
using Intoner.Objects.Models;
using Intoner.Objects.Resources;
using System.Numerics;

namespace Intoner.Objects.UI.Components;

/// <summary> edits object models in a property table supplied by the caller </summary>
/// <remarks> callbacks receive the edit id, history title, updated model, and whether to record immediately </remarks>
internal static class ObjectModelEditor
{
    private static readonly ModelScalarProperty<BgObjectModel> BgTransparencyProperty = new(
        new("Transparency", "BgObjectTransparency", "Change BgObject Transparency", static model => model.Transparency,
            static (model, value) => model with { Transparency = value }), 0f, 1f);

    private static readonly ModelColorProperty<BgObjectModel> BgDyeColorProperty = new(
        new("Dye Color", "BgObjectDyeColor", "Change BgObject Dye Color", static model => model.DyeColor,
            static (model, value) => model with { DyeColor = value }), Alpha: true);

    private static readonly ModelProperty<BgObjectModel, bool> BgRainCoverageProperty = new(
        "Covered From Rain", "BgObjectCoveredFromRain", "Change Rain Coverage", static model => model.IsCoveredFromRain,
        static (model, value) => model with { IsCoveredFromRain = value });

    internal static readonly ModelProperty<BgObjectModel, BgColliderDefinition?> BgColliderProperty = new(
        "Camera Collider", "BgCollider", "Change Camera Collider", static model => model.ColliderDefinition,
        static (model, value) => model with { ColliderDefinition = value });

    internal static void DrawBgSurface<TRows>(TRows rows) where TRows : IModelPropertyRows<BgObjectModel>, allows ref struct
    {
        rows.Scalar(BgTransparencyProperty);
        rows.Color(BgDyeColorProperty);
        rows.Toggle(BgRainCoverageProperty);
    }

    public static void DrawBgObjectRows(ModelPropertyEditor<BgObjectModel> rows, ObjectCatalogBgObjectInfo? catalogInfo)
    {
        DrawBgSurface(rows);
        IReadOnlyList<BgColliderDefinition> definitions = catalogInfo?.ColliderDefinitions ?? [];
        BgColliderDefinition? availableCollider = ResolveBgCameraCollider(rows.Model, catalogInfo);
        using (ImRaii.Disabled(availableCollider is null))
            rows.Toggle(CameraCollisionProperty(_ => availableCollider));

        IntonerTooltip.Attach(rows.Model.ColliderDefinition switch
        {
            { Kind: not BgCollisionKind.None } => "Stops the camera at this object's set collision. Player collision is unchanged!",
            _ when availableCollider is not null => "Enable camera collision to use this collider.",
            _ when definitions.Count > 1 => "Select a collider below to enable camera collision.",
            _ when catalogInfo is { ColliderDefinitionsComplete: false } => "Collision discovery is incomplete.",
            _ => "No authored collision is available for this model.",
        });

        BgColliderDefinition? selectedDefinition = BgColliderProperty.Read(rows.Model);

        if (DrawBgColliderRow(definitions, ref selectedDefinition))
        {
            rows.Apply(BgColliderProperty, selectedDefinition, immediate: true);
        }
    }

    internal static ModelProperty<BgObjectModel, bool> CameraCollisionProperty(Func<BgObjectModel, BgColliderDefinition?> resolve)
        => new("Camera Collision", "BgCameraCollision", "Change Camera Collision",
            static model => model.CameraCollision && model.ColliderDefinition is { Kind: not BgCollisionKind.None },
            (model, enabled) => model with { ColliderDefinition = resolve(model), CameraCollision = enabled });

    public static BgColliderDefinition? ResolveBgCameraCollider(BgObjectModel model, ObjectCatalogBgObjectInfo? catalogInfo)
        => model.ColliderDefinition is { Kind: not BgCollisionKind.None } current ? current : catalogInfo?.SingleColliderDefinition;

    public static bool DrawBgColliderRow(IReadOnlyList<BgColliderDefinition> definitions,
        ref BgColliderDefinition? current, bool mixed = false)
    {
        if (definitions.Count < 2)
            return false;

        EditorPropertyTable.NextRow(BgColliderProperty.Label);
        using var modelId = ImRaii.PushId(definitions[0].ModelPath);
        using var combo = EditorFieldFrame.Combo($"##{BgColliderProperty.EditId}", mixed ? null : DefinitionLabel(current));

        if (!combo)
        {
            return false;
        }

        for (int index = 0; index < definitions.Count; ++index)
        {
            BgColliderDefinition definition = definitions[index];
            bool selected = !mixed && current == definition;
            bool pressed = ImGui.Selectable($"{index + 1}. {DefinitionLabel(definition)}##{index}", selected);
            IntonerTooltip.Attach(definition.SourcePath);

            if (selected)
            {
                ImGui.SetItemDefaultFocus();
            }

            if (pressed && !selected)
            {
                current = definition;
                return true;
            }
        }

        return false;
    }

    private static string DefinitionLabel(BgColliderDefinition? definition)
    {
        if (definition is null)
        {
            return "Select collider";
        }

        string kind = definition.Kind == BgCollisionKind.None ? "No collision" : definition.Kind.ToString();
        return definition.SourcePath.Length > 0 ? $"{kind} | {Path.GetFileName(definition.SourcePath)}" : kind;
    }

    private static readonly ModelColorProperty<VfxModel> VfxTintProperty = new(
        new("Tint", "VfxColor", "Change VFX Tint", static model => model.Color, static (model, value) => model with { Color = value }), Alpha: true);

    private static readonly ModelProperty<VfxModel, bool> VfxSoundProperty = new(
        "Sound", "VfxSound", "Change VFX Sound", static model => model.SoundEnabled,
        static (model, value) => model with { SoundEnabled = value });

    private static readonly ModelProperty<VfxModel, bool> VfxPausedProperty = new(
        "Paused", "VfxPaused", "Change VFX Playback", static model => model.Paused, static (model, value) => model with { Paused = value }, static value => value ? "Pause VFX" : "Resume VFX");

    private static readonly ModelScalarProperty<VfxModel> VfxSpeedProperty = new(
        new("Speed", "VfxSpeed", "Change VFX Speed", static model => model.Speed,
            static (model, value) => model with { Speed = VfxModel.ClampSpeed(value) }),
        VfxModel.MinSpeed, VfxModel.MaxSpeed, 0.01f, "%.2fx");

    private static readonly ModelScalarProperty<VfxModel> VfxFadeInProperty = new(
        new("Fade In", "VfxFadeIn", "Change VFX Fade In", static model => model.FadeInSeconds,
            static (model, value) => model with { FadeInSeconds = VfxModel.ClampFadeInSeconds(value) }),
        VfxModel.MinFadeInSeconds, VfxModel.MaxFadeInSeconds, 0.05f, "%.2f seconds");

    private static readonly ModelProperty<VfxModel, bool> VfxReplayProperty = new(
        "Replay on Transform", "VfxReplayOnTransform", "Change VFX Transform Replay", static model => model.ReplayOnTransform,
        static (model, value) => model with { ReplayOnTransform = value }, static value => value ? "Enable VFX Transform Replay" : "Disable VFX Transform Replay");

    private static readonly ModelProperty<VfxModel, bool> VfxLoopProperty = new(
        "Loop", "VfxLoop", "Change VFX Loop", static model => model.Loop, static (model, value) => model with { Loop = value }, static value => value ? "Enable VFX Loop" : "Disable VFX Loop");

    private static readonly ModelProperty<VfxModel, int> VfxLoopIntervalProperty = new(
        "Loop Interval", "VfxLoopInterval", "Change VFX Loop Interval", static model => model.LoopIntervalSeconds,
        static (model, value) => model with { LoopIntervalSeconds = VfxModel.ClampLoopIntervalSeconds(value) });

    public static void DrawVfxRows(ModelPropertyEditor<VfxModel> rows, bool canUseReplayLoop, bool hasSound)
    {
        rows.Color(VfxTintProperty);

        if (hasSound)
            rows.Toggle(VfxSoundProperty);

        DrawVfxPlayback(rows);

        if (canUseReplayLoop)
            DrawVfxLoop(rows);
    }

    public static void DrawVfxRows(SelectionModelRows<VfxModel> rows, SelectionModelRows<VfxModel>? audible, SelectionModelRows<VfxModel>? loopable)
    {
        rows.Color(VfxTintProperty);
        audible?.Toggle(VfxSoundProperty);
        DrawVfxPlayback(rows);

        if (loopable is not null)
            DrawVfxLoop(loopable);
    }

    private static void DrawVfxPlayback<TRows>(TRows rows) where TRows : IModelPropertyRows<VfxModel>, allows ref struct
    {
        rows.Toggle(VfxPausedProperty);
        rows.Scalar(VfxSpeedProperty);
        rows.Scalar(VfxFadeInProperty);
        rows.Toggle(VfxReplayProperty);
    }

    private static void DrawVfxLoop<TRows>(TRows rows) where TRows : IModelPropertyRows<VfxModel>, allows ref struct
    {
        rows.Toggle(VfxLoopProperty);
        rows.IntervalSeconds(VfxLoopIntervalProperty, VfxModel.MinLoopIntervalSeconds, VfxModel.MaxLoopIntervalSeconds, VfxLoopProperty.Read);
    }

    private static readonly ModelProperty<LightModel, LightType> LightTypeProperty = new(
        "Light Type", "LightType", "Change Light Type", static model => model.LightType,
        static (model, value) => model.WithLightType(value));

    private static readonly ModelProperty<LightModel, string> LightProjectionProperty = new(
        "Projection Texture Path", "LightProjectionTexturePath", "Change Light Projection Texture",
        static model => model.ProjectionTexturePath, static (model, value) => model with { ProjectionTexturePath = value });

    private static readonly ModelProperty<LightModel, LightFalloffType> LightFalloffTypeProperty = new(
        "Falloff Type", "LightFalloffType", "Change Light Falloff Type", static model => model.FalloffType,
        static (model, value) => model with { FalloffType = value });

    private static readonly IReadOnlyList<ModelProperty<LightModel, bool>> LightFlagProperties =
    [
        new("Material Reflection", "LightMaterialReflection", "Toggle Light Material Reflection",
            static model => model.Flags.EnableMaterialReflection,
            static (model, value) => model with { Flags = model.Flags with { EnableMaterialReflection = value } }),
        new("Dynamic Lighting", "LightDynamicLighting", "Toggle Light Dynamic Lighting",
            static model => model.Flags.EnableDynamicLighting,
            static (model, value) => model with { Flags = model.Flags with { EnableDynamicLighting = value } }),
        new("Character Shadow", "LightCharacterShadow", "Toggle Light Character Shadow",
            static model => model.Flags.EnableCharacterShadow,
            static (model, value) => model with { Flags = model.Flags with { EnableCharacterShadow = value } }),
        new("Object Shadow", "LightObjectShadow", "Toggle Light Object Shadow", static model => model.Flags.EnableObjectShadow,
            static (model, value) => model with { Flags = model.Flags with { EnableObjectShadow = value } }),
    ];

    private static readonly ModelColorProperty<LightModel> LightColorProperty = new(
        new("Color", "LightColor", "Change Light Color", static model => new Vector4(model.GetDisplayColor(), 1f),
            static (model, value) => model.WithDisplayColor(new Vector3(value.X, value.Y, value.Z))),
        MaxComponent: LightModel.MaxDisplayColorComponent);

    private static readonly IReadOnlyList<ModelScalarProperty<LightModel>> LightShapeRows =
    [
        new(new("Intensity", "LightIntensity", "Change Light Intensity", static model => model.Intensity,
            static (model, value) => model with { Intensity = value }), 0f, 100f, 0.05f),
        new(new("Range", "LightRange", "Change Light Range", static model => model.Shape.Range,
            static (model, value) => model with { Shape = model.Shape with { Range = value } }), 0.01f, 900f, 0.1f),
        new(new("Falloff", "LightFalloff", "Change Light Falloff", static model => model.Shape.Falloff,
            static (model, value) => model with { Shape = model.Shape with { Falloff = value } }), 0f, 1000f, 0.01f),
        new(new("Light Angle", "LightAngle", "Change Light Angle", static model => model.Shape.LightAngle,
            static (model, value) => model with { Shape = model.Shape with { LightAngle = value } }), 0f, 180f, Format: LightAngleFormat,
            Applies: static model => model.LightType == LightType.SpotLight),
        new(new("Falloff Angle", "LightFalloffAngle", "Change Light Falloff Angle", static model => model.Shape.FalloffAngle,
            static (model, value) => model with { Shape = model.Shape with { FalloffAngle = value } }), 0f, 180f,
            Format: LightAngleFormat, Applies: static model => model.LightType is LightType.SpotLight or LightType.FlatLight),
    ];

    private const float MinFlatAngle = -90f;
    private const float MaxFlatAngle = 90f;
    private const string LightAngleFormat = "%.0f Degrees";
    private static readonly ModelProperty<LightModel, Vector2> LightFlatAngleProperty = new(
        "Flat Angle", "LightFlatAngle", "Change Light Flat Angle", static model => model.Shape.AngleDegrees,
        static (model, value) => model with { Shape = model.Shape with { AngleDegrees = value } });

    private static readonly ModelScalarProperty<LightModel> FlatAngleX = FlatAngleAxis(0, "X");
    private static readonly ModelScalarProperty<LightModel> FlatAngleY = FlatAngleAxis(1, "Y");

    private static ModelScalarProperty<LightModel> FlatAngleAxis(int axis, string name)
    {
        var angle = LightFlatAngleProperty;
        return new(new($"{angle.Label} {name}", $"{angle.EditId}{name}", $"{angle.HistoryTitle} {name}",
            model => angle.Read(model)[axis], (model, value) =>
            {
                Vector2 angles = angle.Read(model);
                angles[axis] = value;
                return angle.Write(model, angles);
            }), MinFlatAngle, MaxFlatAngle, Format: LightAngleFormat);
    }

    private static readonly IReadOnlyList<ModelScalarProperty<LightModel>> LightShadowRows =
    [
        new(new("Character Shadow Range", "LightShadowRange", "Change Light Character Shadow Range", static model => model.Shadow.CharacterShadowRange,
            static (model, value) => model with { Shadow = model.Shadow with { CharacterShadowRange = value } }), 0f, 1000f, 0.25f),
        new(new("Shadow Near", "LightShadowNear", "Change Light Shadow Near", static model => model.Shadow.ShadowPlaneNear,
            static (model, value) => model with { Shadow = model.Shadow with { ShadowPlaneNear = value } }), 0.001f, 100f, 0.001f),
        new(new("Shadow Far", "LightShadowFar", "Change Light Shadow Far", static model => model.Shadow.ShadowPlaneFar,
            static (model, value) => model with { Shadow = model.Shadow with { ShadowPlaneFar = value } }), 0.01f, 1000f, 0.05f),
    ];

    private static void DrawLightRendering<TRows>(TRows rows) where TRows : IModelPropertyRows<LightModel>, allows ref struct
    {
        rows.Choice(LightFalloffTypeProperty);
        foreach (var flag in LightFlagProperties)
            rows.Toggle(flag);
        rows.Color(LightColorProperty);
        foreach (var shape in LightShapeRows)
            rows.Scalar(shape);
    }

    public static void DrawLightSelection(SelectionModelRows<LightModel> models)
    {
        models.Choice(LightTypeProperty);
        if (models.MatchingModels(static model => LightModel.GetProjectionTextureType(model.LightType).HasValue) is { } projection)
        {
            bool compatible = projection.TryGet(static model => LightModel.GetProjectionTextureType(model.LightType), out _);
            using (ImRaii.Disabled(!compatible))
            {
                projection.AssetPath(LightProjectionProperty, ObjectRootPathKind.LightProjection);
            }

            if (!compatible)
            {
                IntonerTooltip.Attach("Select lights with the same projection texture type.");
            }
        }

        DrawLightRendering(models);

        if (models.MatchingModels(static model => model.LightType == LightType.FlatLight) is { } flat)
        {
            flat.Scalar(FlatAngleX);
            flat.Scalar(FlatAngleY);
        }

        foreach (var shadow in LightShadowRows)
            models.Scalar(shadow);
    }

    public static void DrawLightRows(ModelPropertyEditor<LightModel> rows, bool includeLightType = true)
    {
        if (includeLightType)
            rows.Choice(LightTypeProperty);
        if (LightModel.GetProjectionTextureType(rows.Model.LightType).HasValue)
            rows.Path(LightProjectionProperty);
        DrawLightRendering(rows);

        if (rows.Model.LightType == LightType.FlatLight)
        {
            Vector2 flatAngles = LightFlatAngleProperty.Read(rows.Model);
            if (EditorPropertyTable.FloatRow(LightFlatAngleProperty.EditId, LightFlatAngleProperty.Label, ref flatAngles, MinFlatAngle, MaxFlatAngle, LightAngleFormat))
            {
                rows.Apply(LightFlatAngleProperty, flatAngles);
            }
        }

        foreach (ModelScalarProperty<LightModel> property in LightShadowRows)
        {
            rows.Scalar(property);
        }
    }
}
