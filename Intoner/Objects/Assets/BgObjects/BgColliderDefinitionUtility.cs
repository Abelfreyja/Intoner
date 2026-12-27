using Intoner.Objects.Models;
using Intoner.Objects.Resources;
using Intoner.Objects.Utils;
using System.Numerics;

namespace Intoner.Objects.Assets;

internal static class BgColliderDefinitionUtility
{
    public static bool SupportsCameraCollision(BgColliderDefinition definition)
    {
        if (definition.Shape is not { } shape)
        {
            return definition.Kind == BgCollisionKind.Mesh;
        }

        const float minimumLengthSquared = 1f / (1 << 23);
        Vector3 halfExtents = (shape.BoundsMax - shape.BoundsMin) * 0.5f * shape.Scale;
        Vector3 lengthsSquared = halfExtents * halfExtents;
        return NumericsUtility.IsFinite(lengthsSquared) && Vector3.GreaterThanAll(lengthsSquared, new Vector3(minimumLengthSquared));
    }

    public static bool IsValid(BgColliderDefinition definition, string modelPath)
    {
        if (definition.ModelPath is null || definition.SourcePath is null || definition.PcbPath is null
         || !Enum.IsDefined(definition.Kind)
         || !string.Equals(definition.ModelPath, modelPath, StringComparison.OrdinalIgnoreCase)
         || !GameAssetPathRules.IsFileKind(definition.ModelPath, GameAssetFileKind.Mdl))
        {
            return false;
        }

        if (definition.Kind == BgCollisionKind.Mesh)
        {
            return definition.Shape is null
                && GameAssetPathRules.IsFileKind(definition.PcbPath, GameAssetFileKind.Pcb)
                && string.Equals(ObjectResolvedPath.FromGamePath(definition.PcbPath).Path, definition.PcbPath, StringComparison.Ordinal)
                && ObjectResourcePathEncoding.TryGetPcbPathByteCount(definition.PcbPath, out _);
        }

        if (definition.PcbPath.Length != 0)
        {
            return false;
        }

        if (definition.Kind == BgCollisionKind.None)
        {
            return definition.Shape is null;
        }

        return definition.Shape is { } shape
            && NumericsUtility.IsFinite(shape.Translation)
            && NumericsUtility.IsFinite(shape.Rotation)
            && NumericsUtility.IsFinite(shape.Scale)
            && NumericsUtility.IsFinite(shape.BoundsMin)
            && NumericsUtility.IsFinite(shape.BoundsMax)
            && shape.BoundsMin.X <= shape.BoundsMax.X
            && shape.BoundsMin.Y <= shape.BoundsMax.Y
            && shape.BoundsMin.Z <= shape.BoundsMax.Z;
    }
}
