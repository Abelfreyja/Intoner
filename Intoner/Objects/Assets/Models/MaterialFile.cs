using Intoner.Objects.Resources;
using Intoner.Objects.Utils;
using Penumbra.GameData.Files.Materials;
using System.Numerics;

namespace Intoner.Objects.Assets;

internal enum MaterialEmissionSupport
{
    None,
    Strength,
    Color,
}

internal static class MaterialFile
{
    internal const uint EmissiveColorId = 0x38A64362;
    internal const uint MultiEmissiveColorId = 0xAA676D0F;

    public static (MaterialEmissionSupport Support, bool Complete) ReadEmission(
        IObjectAssetFiles gameData, ObjectResolvedPath path, CancellationToken cancellationToken)
    {
        var (material, complete) = Read(gameData, path, cancellationToken);
        if (material is null)
            return (MaterialEmissionSupport.None, complete);

        var support = GetEmissionSupport(material);
        return (support.GetValueOrDefault(), complete && support.HasValue);
    }

    private static MaterialEmissionSupport? GetEmissionSupport(MtrlFile material)
    {
        bool? primary = null;
        bool? secondary = null;
        foreach (var constant in material.ShaderPackage.Constants)
        {
            if (constant.Id is not (EmissiveColorId or MultiEmissiveColorId))
                continue;

            ref bool? channel = ref (constant.Id == EmissiveColorId ? ref primary : ref secondary);
            ReadOnlySpan<float> values = material.GetConstantValue<float>(constant);

            if (channel.HasValue || values.Length < 3 || constant.ByteOffset % sizeof(float) != 0 || constant.ByteSize % sizeof(float) != 0)
                return null;

            Vector3 color = new(values);

            if (!NumericsUtility.IsFinite(color))
                return null;

            float sum = color.X + color.Y + color.Z;
            channel = float.IsFinite(sum) && sum > 0f;
        }

        string shader = ObjectResolvedPath.FromGamePath(material.ShaderPackage.Name).Path;
        if (shader is not ("bg.shpk" or "bgcolorchange.shpk" or "bguvscroll.shpk" or "bgprop.shpk" or "bgcrestchange.shpk" or "crystal.shpk"))
            return MaterialEmissionSupport.None;

        // only the primary color blends with the instance tint
        if (primary == true)
            return MaterialEmissionSupport.Color;

        return secondary == true ? MaterialEmissionSupport.Strength : MaterialEmissionSupport.None;
    }

    public static (MtrlFile? Material, bool Complete) Read(
        IObjectAssetFiles gameData, ObjectResolvedPath path, CancellationToken cancellationToken)
    {
        using ObjectAssetFileData file = ResolvedAssetReader.Full.Read(gameData, path, cancellationToken);
        // material validation requires directories; the native loader also accepts dummy.tex :)
        return file.Parse(static data => data.IsEmpty ? null : new MtrlFile(data.Span), cancellationToken);
    }
}
