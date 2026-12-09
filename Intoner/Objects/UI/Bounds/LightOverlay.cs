using Intoner.Objects.Models;
using Intoner.Objects.Rendering.Drawing;
using Intoner.Objects.Runtime;
using Intoner.Objects.Utils;
using Intoner.Scene;
using System.Numerics;

namespace Intoner.Objects.UI.Bounds;

internal static class LightOverlay
{
    public static void DrawOrigin(DrawBatch batch, SceneTransform transform, Vector4 color, float thickness)
        => ShapeBuilder.AddSphere(batch, ObjectShapeMath.CreateRigidTransform(transform.Position, transform.RotationDegrees),
            LightGeometry.OriginRadius, color, thickness);

    public static void DrawRange(DrawBatch batch, SceneTransform transform, LightModel light, float thickness)
    {
        if (light.LightType == LightType.WorldLight)
            return;

        LightShape shape = light.Shape;
        float range = MathF.Max(shape.Range, 0.01f);
        Vector3 rgb = light.GetDisplayColor();
        rgb /= MathF.Max(1f, MathF.Max(rgb.X, MathF.Max(rgb.Y, rgb.Z)));
        Vector4 color = new(Vector3.Lerp(Vector3.One, rgb, 0.75f), 0.7f);
        Vector4 falloff = color with { W = color.W * 0.4f };

        if (light.LightType == LightType.FlatLight)
        {
            ShapeBuilder.AddBox(batch, ObjectShapeMath.CreateForwardSkewedBoxTransform(transform, range, shape.AngleDegrees), color, thickness);
            float padding = shape.FalloffAngle / 50f;
            if (padding > 0.0001f)
                ShapeBuilder.AddBox(batch, ObjectShapeMath.CreateForwardSkewedBoxTransform(transform, range, shape.AngleDegrees, padding), falloff, thickness);
            return;
        }

        Matrix4x4 rigid = ObjectShapeMath.CreateRigidTransform(transform.Position, transform.RotationDegrees);
        if (light.LightType == LightType.AreaLight)
            ShapeBuilder.AddSphere(batch, rigid, range, color, thickness);
        else if (light.LightType == LightType.SpotLight)
        {
            float angle = Math.Clamp(shape.LightAngle, 0f, 180f);
            ShapeBuilder.AddCone(batch, rigid, range, angle, color, thickness);
            float outerAngle = Math.Clamp(angle + shape.FalloffAngle, 0f, 180f);
            if (outerAngle > angle + 0.01f)
                ShapeBuilder.AddCone(batch, rigid, range, outerAngle, falloff, thickness);
        }
    }
}
