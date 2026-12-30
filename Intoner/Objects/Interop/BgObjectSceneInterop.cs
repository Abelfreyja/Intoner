using FFXIVClientStructs.FFXIV.Client.System.Resource.Handle;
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
            && ObjectSceneInterop.IsResourceLoaded((ResourceHandle*)bgObject->ModelResourceHandle);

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

    [StructLayout(LayoutKind.Auto)]
    internal struct EmissionState
    {
        private const int PowerOffset = 0xCD;

        private MaterialEmission _settings;
        private byte _originalPower;
        private byte _appliedPower;
        private Tint _originalTint;
        private Tint _appliedTint;

        public readonly bool Active => !_settings.IsDefault;

        public void Update(SceneBgObject* graphics, MaterialEmission settings)
        {
            ref byte power = ref ((byte*)graphics)[PowerOffset];
            bool powerChanged = _settings.Strength.HasValue && power != _appliedPower;
            if (powerChanged || !Nullable.Equals(settings.Strength, _settings.Strength))
            {
                if (powerChanged || !_settings.Strength.HasValue)
                    _originalPower = power;

                _appliedPower = settings.Strength is { } fraction ? (byte)MathF.Round(_originalPower * fraction) : _originalPower;
                if (power != _appliedPower)
                    power = _appliedPower;
            }

            if (settings.Color.HasValue || _settings.Color.HasValue)
            {
                Tint current = new(graphics->Color.RGBA, graphics->ColorIntensity);
                if (!_settings.Color.HasValue || current != _appliedTint)
                    _originalTint = current;

                if (_settings.Color != settings.Color)
                    _appliedTint = settings.Color is { } color ? Tint.Encode(color) : _originalTint;

                if (current != _appliedTint)
                {
                    graphics->ColorIntensity = _appliedTint.Intensity;
                    graphics->Color.RGBA = _appliedTint.Rgba;
                }
            }

            _settings = settings;
        }

        [StructLayout(LayoutKind.Auto)]
        private readonly record struct Tint(uint Rgba, byte Intensity)
        {
            public static Tint Encode(Vector4 color)
            {
                Vector3 rgb = Vector3.SquareRoot(new(color.X, color.Y, color.Z));
                byte scale = (byte)Math.Clamp(MathF.Ceiling(Math.Max(rgb.X, Math.Max(rgb.Y, rgb.Z))), 1f, 255f);
                return new(ColorUtility.ToByteColor(new(rgb / scale, color.W)).RGBA, scale);
            }
        }
    }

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
