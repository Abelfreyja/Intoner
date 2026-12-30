using Intoner.Objects.Utils;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json.Serialization;

namespace Intoner.Objects.Models;

internal abstract record MaterialModel : ObjectData
{
    public bool CameraCollision { get; init; } = true;
    public float Transparency { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public MaterialEmission Emission { get; init; }

    protected bool HasValidMaterialValues => float.IsFinite(Transparency) && Emission.IsFinite;
}

[StructLayout(LayoutKind.Auto)]
internal readonly record struct MaterialEmission(float? Strength = null, Vector4? Color = null)
{
    public const float MaxColorComponent = 50f;

    internal bool IsFinite => float.IsFinite(Strength ?? 1f) && NumericsUtility.IsFinite(Tint);
    internal bool IsDefault => !Strength.HasValue && !Color.HasValue;
    internal Vector4 Tint => Color ?? Vector4.One;

    internal MaterialEmission WithStrength(float value)
        => this with { Strength = value >= 1f ? null : Math.Max(0f, value) };

    internal MaterialEmission WithColor(Vector4 rgb)
        => this with { Color = rgb with { W = Tint.W } };

    internal MaterialEmission WithBlend(float value)
        => this with { Color = Tint with { W = value } };

    internal MaterialEmission Sanitize()
    {
        Vector4 max = new(new Vector3(MaxColorComponent), 1f);
        return WithStrength(Strength ?? 1f) with { Color = Color.HasValue ? Vector4.Clamp(Tint, Vector4.Zero, max) : null };
    }
}
