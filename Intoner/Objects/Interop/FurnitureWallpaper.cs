using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Group;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Layer;
using Intoner.Objects.Assets;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Interop
{
    /// <summary> applies wallpaper to material slot zero and retries while the furniture model loads </summary>
    [SuppressMessage("Security", "S6640", Justification = "wallpaper updates require the layout and material slot")]
    internal unsafe struct FurnitureWallpaper
    {
        private const ushort Pending = 0x8000;

        [StructLayout(LayoutKind.Explicit, Size = 0xE0)]
        private struct MaterialState
        {
            [FieldOffset(0xC8)] public uint Type;
            [FieldOffset(0xCC)] public ushort Slot0;
        }

        private enum Target { Loading, Ready, Unsupported }

        private ushort _applied;
        private bool _invalidated;

        public bool NeedsApply { get; private set; }

        public ushort Variant
        {
            get;
            set
            {
                field = value;
                NeedsApply = _invalidated || value != _applied;
            }
        }

        public void Invalidate()
        {
            _invalidated = _applied != 0;
            NeedsApply = _invalidated || Variant != 0;
        }

        public void Apply(SharedGroupLayoutInstance* instance, delegate* unmanaged<SharedGroupLayoutInstance*, uint, ushort, byte> setMaterial)
        {
            if (!NeedsApply || instance == null || instance->StainInfo == null)
            {
                return;
            }

            var handle = instance->ResourceHandle;

            if (handle == null || handle->ReadState != 2 || handle->LoadState > 7)
            {
                return;
            }

            MaterialState* state = (MaterialState*)instance->StainInfo;

            if (setMaterial == null || Variant > HousingMaterialUtility.MaxWallpaperVariant || (state->Type & 0xF) != 7)
            {
                NeedsApply = false;
                return;
            }

            ReadOnlySpan<byte> data = handle->GetDataSpan();

            if (data.IsEmpty)
            {
                return;
            }

            Target target = CheckTarget(instance, HousingMaterialUtility.GetWallpaperInstanceId(data));

            if (target != Target.Ready)
            {
                NeedsApply = target == Target.Loading;
                return;
            }

            // force a refresh for replaced graphics, even when the variant is unchanged
            ushort previous = state->Slot0;
            state->Slot0 = (ushort)(Variant | Pending);
            bool accepted = setMaterial(instance, 0, Variant) != 0;

            NeedsApply = accepted && state->Slot0 != Variant;

            if (!accepted || NeedsApply)
            {
                state->Slot0 = previous;
                return;
            }

            _applied = Variant;
            _invalidated = false;
        }

        private static Target CheckTarget(SharedGroupLayoutInstance* instance, byte id)
        {
            if (id == 0)
            {
                return Target.Unsupported;
            }

            foreach (var node in instance->Instances.Instances.AsSpan())
            {
                ILayoutInstance* child = node.Value == null ? null : node.Value->Instance;

                // the setter dereferences every entry up to the target
                if (child == null)
                {
                    return Target.Loading;
                }

                if (child->Id.Type != InstanceType.BgPart)
                {
                    continue;
                }

                if (child->NestingLevel is < 1 or > 4)
                {
                    return Target.Unsupported;
                }

                if ((byte)(child->SubId >> (8 * (4 - child->NestingLevel))) != id)
                {
                    continue;
                }

                if (!child->IsPrimaryLoaded())
                {
                    return Target.Loading;
                }

                var graphics = ((BgPartsLayoutInstance*)child)->GraphicsObject;
                return BgObjectSceneInterop.IsModelLoaded(graphics) && graphics->ModelResourceHandle->ModelData != null
                    && graphics->StainBuffer != null ? Target.Ready : Target.Loading;
            }

            return Target.Unsupported;
        }
    }
}
