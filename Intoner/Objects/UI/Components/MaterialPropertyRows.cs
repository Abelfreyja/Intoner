using Intoner.Objects.Assets;
using Intoner.Objects.Models;

namespace Intoner.Objects.UI.Components;

internal static class MaterialPropertyRows<TModel> where TModel : MaterialModel
{
    public static ModelScalarProperty<TModel> Transparency(ObjectKind kind)
        => new(new("Transparency", $"{kind}Transparency", $"Change {kind.GetDisplayName()} Transparency", static model => model.Transparency,
            static (model, value) => model with { Transparency = value }), 0f, 1f);

    internal static readonly ModelScalarProperty<TModel> Strength = new(
        new("Emission", "EmissionStrength", "Change Emission", model => model.Emission.Strength ?? 1f,
            (model, value) => model with { Emission = model.Emission.WithStrength(value) }), 0f, 1f);

    internal static readonly ModelProperty<TModel, bool> Tint = new(
        "Tint Emission", "TintEmission", "Toggle Emission Tint", model => model.Emission.Color.HasValue,
        (model, value) =>
        {
            var current = model.Emission;
            return model with { Emission = current with { Color = value ? current.Tint : null } };
        });

    internal static readonly ModelColorProperty<TModel> Color = new(
        new("Emission Color", "EmissionColor", "Change Emission Color", model => model.Emission.Tint,
            (model, value) => model with { Emission = model.Emission.WithColor(value) }),
        MaxComponent: MaterialEmission.MaxColorComponent);

    internal static readonly ModelScalarProperty<TModel> Blend = new(
        new("Color Blend", "EmissionBlend", "Change Emission Blend", model => model.Emission.Tint.W,
            (model, value) => model with { Emission = model.Emission.WithBlend(value) }), 0f, 1f);

    private static MaterialEmissionSupport Controls(TModel model, AssetFeatures features)
    {
        if (model.Emission.Color.HasValue)
            return MaterialEmissionSupport.Color;

        return model.Emission.Strength.HasValue && features.Emission == MaterialEmissionSupport.None
            ? MaterialEmissionSupport.Strength : features.Emission;
    }

    public static void Draw(ModelPropertyEditor<TModel> rows, AssetFeatures features)
    {
        var controls = Controls(rows.Model, features);
        if (controls == MaterialEmissionSupport.None)
            return;

        rows.Scalar(Strength);
        if (controls == MaterialEmissionSupport.Color)
        {
            rows.Toggle(Tint);
            if (Tint.Read(rows.Model))
                DrawColor(rows);
        }
    }

    public static void DrawSelection(SelectionModelRows<TModel> rows, Func<ObjectSnapshot, AssetFeatures> features)
    {
        var emitting = rows.Matching(features, static (item, read) => Controls((TModel)item.Model, read(item)) != MaterialEmissionSupport.None);
        if (emitting is null)
            return;

        emitting.Scalar(Strength);
        var tintable = emitting.Matching(features, static (item, read) => Controls((TModel)item.Model, read(item)) == MaterialEmissionSupport.Color);
        tintable?.Toggle(Tint);
        if (tintable?.MatchingModels(Tint.Read) is { } tinted)
            DrawColor(tinted);
    }

    private static void DrawColor<TRows>(TRows rows) where TRows : IModelPropertyRows<TModel>, allows ref struct
    {
        rows.Color(Color);
        rows.Scalar(Blend);
    }
}
