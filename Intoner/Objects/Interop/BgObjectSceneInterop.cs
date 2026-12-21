using FFXIVClientStructs.STD;
using Intoner.Objects.Models;
using Intoner.Objects.Utils;
using Intoner.Scene;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using AxisAlignedBounds = FFXIVClientStructs.FFXIV.Common.Math.AxisAlignedBounds;
using DrawObject = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.DrawObject;
using ObjectType = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.ObjectType;
using SceneBgObject = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.BgObject;

namespace Intoner.Objects.Interop;

/// <summary> raw scene bgobject helpers for placed runtime objects </summary>
internal sealed unsafe partial class BgObjectSceneInterop(nint boundsManagerAddress)
{
    private const byte DestroyFlagsFree = 1;
    private const byte ModelResourceLoadedState = 7;

    private static ReadOnlySpan<byte> PoolName
        => "Intoner.BgObject\0"u8;

    public static SceneBgObject* Create(string modelPath)
    {
        Span<byte> pathBytes = stackalloc byte[Encoding.UTF8.GetByteCount(modelPath) + 1];
        Encoding.UTF8.GetBytes(modelPath, pathBytes);
        pathBytes[^1] = 0;

        fixed (byte* pathPtr = pathBytes)
        fixed (byte* poolPtr = PoolName)
        {
            return SceneBgObject.Create(pathPtr, poolPtr);
        }
    }

    public void Destroy(SceneBgObject* bgObject)
    {
        if (bgObject == null)
        {
            return;
        }

        CancelPendingBounds(bgObject);
        bgObject->CleanupRender();
        bgObject->Dtor(DestroyFlagsFree);
    }

    internal void CancelPendingBounds(SceneBgObject* bgObject)
    {
        if (bgObject == null || boundsManagerAddress == 0)
        {
            return;
        }

        BoundsManager* manager = *(BoundsManager**)boundsManagerAddress;
        if (manager == null)
        {
            return;
        }

        EnterCriticalSection(manager->Lock);
        try
        {
            ref StdVector<BoundsEntry> pending = ref manager->Pending;
            if (pending.First == null || pending.First >= pending.Last || pending.Last > pending.End
                || (nuint)pending.First % (nuint)sizeof(nint) != 0
                || ((byte*)pending.Last - (byte*)pending.First) % sizeof(BoundsEntry) != 0
                || ((byte*)pending.End - (byte*)pending.First) % sizeof(BoundsEntry) != 0)
            {
                return;
            }

            for (long i = pending.LongCount - 1; i >= 0; --i)
            {
                if (pending[i].Object == bgObject)
                {
                    pending.RemoveAt(i);
                }
            }
        }
        finally
        {
            LeaveCriticalSection(manager->Lock);
        }
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct BoundsManager
    {
        [FieldOffset(0x08)] public StdVector<BoundsEntry> Pending;
        [FieldOffset(0x98)] public fixed byte Lock[40];
    }

    [StructLayout(LayoutKind.Explicit, Size = 0x30)]
    private struct BoundsEntry
    {
        [FieldOffset(0)] public SceneBgObject* Object;
    }

    [LibraryImport("kernel32.dll")]
    private static partial void EnterCriticalSection(void* criticalSection);

    [LibraryImport("kernel32.dll")]
    private static partial void LeaveCriticalSection(void* criticalSection);

    public static void ApplyRuntimeState(SceneBgObject* bgObject, ObjectSnapshot snapshot)
    {
        if (bgObject == null)
        {
            return;
        }

        bgObject->Position = snapshot.Transform.Position;
        bgObject->Rotation = SceneTransformMath.CreateRotationQuaternion(snapshot.Transform.RotationDegrees);
        bgObject->Scale = snapshot.Transform.Scale;

        var drawObject = (DrawObject*)bgObject;
        drawObject->IsVisible = snapshot.Visible;
        drawObject->NotifyTransformChanged();

        if (IsModelLoaded(bgObject))
        {
            drawObject->UpdateTransforms(false);
        }
    }

    public static bool TryApplyVisualState(SceneBgObject* bgObject, BgObjectModel model)
    {
        if (bgObject == null)
        {
            return false;
        }

        var drawObject = (DrawObject*)bgObject;
        drawObject->IsCoveredFromRain = model.IsCoveredFromRain;

        if (!ObjectSceneInterop.TryApplyTransparency(drawObject, ObjectType.BgObject, model.Transparency))
        {
            return false;
        }

        ApplyDyeColor(bgObject, model.DyeColor);
        return true;
    }

    public static bool IsModelLoaded(SceneBgObject* bgObject)
        => ObjectSceneInterop.IsDrawObjectLoaded((DrawObject*)bgObject)
            && bgObject->ModelResourceHandle != null
            && bgObject->ModelResourceHandle->ReadState == 2
            && bgObject->ModelResourceHandle->LoadState == ModelResourceLoadedState;

    public static AxisAlignedBounds* GetModelBounds(SceneBgObject* graphics)
        => IsModelLoaded(graphics) ? graphics->ModelResourceHandle->AxisAlignedBounds : null;

    public static ModelLoadState GetModelLoadState(SceneBgObject* bgObject)
    {
        var handle = bgObject->ModelResourceHandle;

        return new ModelLoadState((nint)handle, bgObject->LoadState,
            handle != null ? handle->ReadState : byte.MaxValue,
            handle != null ? handle->LoadState : byte.MaxValue,
            handle != null ? *(uint*)((byte*)handle + 0x6C) : uint.MaxValue,
            handle != null ? *((byte*)handle + 0x298) : (byte)0);
    }

    public static byte GetCurrentLod(SceneBgObject* bgObject)
        => *((byte*)bgObject + 0xCC);

    [StructLayout(LayoutKind.Auto)]
    public readonly record struct ModelLoadState(nint Handle, byte DrawState, byte ReadState,
        byte LoadState, uint ResourceLodBytes, byte LodCount);

    private static void ApplyDyeColor(SceneBgObject* bgObject, Vector4 dyeColor)
    {
        var srgbColor = new Vector4(
            MathF.Sqrt(Math.Clamp(dyeColor.X, 0f, 1f)),
            MathF.Sqrt(Math.Clamp(dyeColor.Y, 0f, 1f)),
            MathF.Sqrt(Math.Clamp(dyeColor.Z, 0f, 1f)),
            Math.Clamp(dyeColor.W, 0f, 1f));

        bgObject->TrySetStainColor(ColorUtility.ToByteColor(srgbColor));
    }
}
