using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.FFXIV.Client.System.Resource.Handle;
using Intoner.Objects.Utils;
using AxisAlignedBounds = FFXIVClientStructs.FFXIV.Common.Math.AxisAlignedBounds;
using OrientedBounds = FFXIVClientStructs.FFXIV.Common.Math.OrientedBounds;
using SceneObject = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.Object;

namespace Intoner.Objects.Interop;

internal static unsafe class ObjectSceneInterop
{
    private const byte DrawObjectLoadedState = 3;

    public static bool IsDrawObjectLoaded(DrawObject* drawObject)
        => drawObject != null && drawObject->LoadState == DrawObjectLoadedState;

    public static bool IsResourceLoaded(ResourceHandle* handle)
        => handle != null && handle->ReadState == 2 && handle->LoadState == 7;

    public static ApricotResourceHandle* GetVfxResourceHandle(VfxObject* vfx)
        => vfx != null && vfx->VfxResourceInstance != null && vfx->VfxResourceInstance->VfxResourceObject != null
            ? vfx->VfxResourceInstance->VfxResourceObject->ApricotResourceHandle : null;

    public static void UpdateCulling(DrawObject* drawObject)
        => drawObject->UpdateCulling();

    public static void UpdateMaterials(DrawObject* drawObject)
        => drawObject->UpdateMaterials();

    public static bool TryApplyTransparency(DrawObject* drawObject, ObjectType type, float transparency)
    {
        bool ready = type == ObjectType.BgObject
            ? BgObjectSceneInterop.IsModelLoaded((BgObject*)drawObject)
            : IsDrawObjectLoaded(drawObject);

        if (!ready)
        {
            return false;
        }

        drawObject->SetTransparency(transparency);
        drawObject->UpdateMaterials();
        drawObject->UpdateCulling();
        return true;
    }

    public static DrawObject* GetDrawObject(SceneObject* graphics, out ObjectType type)
    {
        type = graphics == null ? default : graphics->GetObjectType();
        return graphics != null && IsDrawObject(type) ? (DrawObject*)graphics : null;
    }

    public static bool IsDrawObject(ObjectType type)
        => type is ObjectType.Terrain or ObjectType.BgObject or ObjectType.CharacterBase or ObjectType.VfxObject
            or ObjectType.Light or ObjectType.EnvSpace or ObjectType.EnvLocation;

    public static bool TryGetDrawObjectOrientedBounds(DrawObject* drawObject, out OrientedBounds bounds)
    {
        bounds = default;

        if (!IsDrawObjectLoaded(drawObject))
        {
            return false;
        }

        OrientedBounds result = default;

        if (drawObject->ComputeOrientedBounds(&result) == null || !ObjectShapeMath.IsValidBounds(result))
        {
            return false;
        }

        bounds = result;
        return true;
    }

    public static bool TryGetDrawObjectBounds(DrawObject* drawObject, out AxisAlignedBounds bounds)
    {
        bounds = default;

        if (!IsDrawObjectLoaded(drawObject))
        {
            return false;
        }

        AxisAlignedBounds result = default;

        if (drawObject->ComputeAxisAlignedBounds(&result) == null || !ObjectShapeMath.IsValidBounds(result))
        {
            return false;
        }

        bounds = result;
        return true;
    }
}
