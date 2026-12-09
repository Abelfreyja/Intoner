using Intoner.Objects.Models;
using Intoner.Objects.Utils;
using Intoner.Scene;
using System.Numerics;

namespace Intoner.Objects.Runtime;

internal static class LightGeometry
{
    public const float OriginRadius = 0.25f;

    public static void AppendDraw(ObjectSnapshot snapshot, SceneSelectionCollector collector)
    {
        SceneTransform transform = snapshot.Transform;
        if (collector.Purpose == SceneGeometryPurpose.Selection)
        {
            collector.AddPrimitive(snapshot, SceneSelectionPrimitiveKind.Sphere,
                Matrix4x4.CreateScale(OriginRadius) * Matrix4x4.CreateTranslation(transform.Position));
            return;
        }

        LightModel light = (LightModel)snapshot.Model;
        LightShape shape = light.Shape;
        if (light.LightType == LightType.FlatLight)
        {
            collector.AddPrimitive(snapshot, SceneSelectionPrimitiveKind.Box,
                ObjectShapeMath.CreateForwardSkewedBoxTransform(transform, shape.Range, shape.AngleDegrees));
            return;
        }

        float range = MathF.Max(0.25f, shape.Range);
        SceneSelectionPrimitiveKind kind = SceneSelectionPrimitiveKind.Sphere;
        Vector3 scale = new(light.LightType == LightType.AreaLight ? range : 2f);
        if (light.LightType == LightType.SpotLight)
        {
            float radius = MathF.Max(0.1f, ObjectShapeMath.ConeBaseRadius(range, MathF.Max(1f, shape.LightAngle)));
            scale = new(radius, radius, range);
            kind = SceneSelectionPrimitiveKind.Cone;
        }

        collector.AddPrimitive(snapshot, kind, SceneTransformMath.CreateWorldTransform(transform.Position,
            SceneTransformMath.CreateRotationQuaternion(transform.RotationDegrees), transform.Scale * scale));
    }
}
