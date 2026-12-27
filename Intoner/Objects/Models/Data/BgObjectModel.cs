using Intoner.Objects.Assets;
using Intoner.Objects.Utils;
using System.Numerics;

namespace Intoner.Objects.Models;

internal sealed record BgObjectModel : ObjectData
{
    private readonly bool _hasCameraCollider;

    internal override ObjectKind Kind => ObjectKind.BgObject;
    internal override string RootResourcePath { get => ModelPath; init => ModelPath = value; }

    public string ModelPath { get; init; } = string.Empty;
    public BgColliderDefinition? ColliderDefinition
    {
        get;
        init
        {
            field = value;
            _hasCameraCollider = value is not null && BgColliderDefinitionUtility.SupportsCameraCollision(value);
        }
    }

    public bool CameraCollision { get; init; } = true;
    public float Transparency { get; init; }
    public Vector4 DyeColor { get; init; } = Vector4.One;
    public bool IsCoveredFromRain { get; init; }

    internal BgColliderDefinition? CameraCollider => _hasCameraCollider ? ColliderDefinition : null;
    internal bool UsesCameraCollision => CameraCollision && _hasCameraCollider;

    public bool NeedsVisualState(BgObjectModel? previousModel)
    {
        if (!NumericsUtility.IsNearlyZero(Transparency)
         || !NumericsUtility.IsNearlyEqual(DyeColor, Vector4.One)
         || IsCoveredFromRain)
        {
            return true;
        }

        return previousModel is not null
            && (!NumericsUtility.IsNearlyEqual(previousModel.Transparency, Transparency)
                || !NumericsUtility.IsNearlyEqual(previousModel.DyeColor, DyeColor)
                || previousModel.IsCoveredFromRain != IsCoveredFromRain);
    }

    internal override BgObjectModel? Sanitize()
    {
        if (!float.IsFinite(Transparency) || !NumericsUtility.IsFinite(DyeColor)
         || ColliderDefinition is not null && !BgColliderDefinitionUtility.IsValid(ColliderDefinition, ModelPath))
            return null;

        return this with
        {
            Transparency = Math.Clamp(Transparency, 0f, 1f),
            DyeColor = ColorUtility.ClampNormalizedColor(DyeColor),
        };
    }
}
