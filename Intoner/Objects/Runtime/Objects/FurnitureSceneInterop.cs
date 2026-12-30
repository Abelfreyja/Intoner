using FFXIVClientStructs.FFXIV.Client.Graphics;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Group;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Node;
using InteropGenerator.Runtime;
using Intoner.Objects.Interop;
using Intoner.Objects.Models;
using Intoner.Objects.Resources;
using Intoner.Objects.Utils;
using Intoner.Scene;
using DrawObject = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.DrawObject;
using GraphicsSceneObject = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.Object;
using ObjectHighlightColor = FFXIVClientStructs.FFXIV.Client.Game.Object.ObjectHighlightColor;

namespace Intoner.Objects.Runtime;

internal enum FurnitureDyeState
{
    Pending,
    Submitted,
    Applied,
}

internal static unsafe class FurnitureSceneInterop
{
    public static void AppendSelectionDraws(SharedGroupLayoutInstance* instance, ObjectSnapshot snapshot, SceneSelectionCollector collector)
    {
        if (instance == null)
        {
            return;
        }

        AppendSelectionDraws(&instance->Instances, snapshot, collector);
    }

    public static bool ApplyRuntimeState(FurnitureNativeInstance native, ObjectSnapshot snapshot)
    {
        SharedGroupLayoutInstance* instance = native.Instance;
        ObjectLayoutInterop.ApplyTransform((ILayoutInstance*)instance, snapshot.Transform);
        FurnitureModel model = (FurnitureModel)snapshot.Model;
        native.SetParticipation(snapshot.Visible, model.CameraCollision);
        native.SetSoundEnabled(model.SoundEnabled);

        ObjectLayoutInterop.ApplySharedGroupVisibility(instance, native.Visible);
        return ObjectLayoutInterop.IsPrimaryLoaded(instance);
    }

    public static void RefreshVisualState(FurnitureNativeInstance native)
    {
        SharedGroupLayoutInstance* instance = native.Instance;
        if (instance == null)
        {
            return;
        }

        ObjectLayoutInterop.ApplyChildTransforms(instance);
        if (native.Instance == instance)
        {
            ObjectLayoutInterop.ApplySharedGroupVisibility(instance, native.Visible);
        }
    }

    public static bool TryApplyDrawState(SharedGroupLayoutInstance* instance, FurnitureModel model)
    {
        if (!ObjectLayoutInterop.IsPrimaryLoaded(instance) || instance->Instances.Instances.Count == 0)
        {
            return false;
        }

        // wait for every child to accept transparency before changing outlines
        return ApplyChildVisuals(&instance->Instances, model, outline: false)
            && ApplyChildVisuals(&instance->Instances, model, outline: true);
    }

    public static FurnitureDyeState ApplyDye(SharedGroupLayoutInstance* instance, FurnitureColorModel color, FurnitureDyeState previous)
    {
        SharedGroupStainInfo* state = instance->StainInfo;

        if (color.UseCustomColor)
        {
            if (state != null)
            {
                state->Flags &= ~SharedGroupStainFlags.StainModified;
            }

            ByteColor custom = ColorUtility.ToOpaqueByteColor(color.CustomColor);
            instance->ApplyStain(&custom);
            return FurnitureDyeState.Applied;
        }

        if (color.StainId >= SharedGroupLayoutInstance.ObjectStainCount
            || color.StainId == 0 && (state == null || state->DefaultStainIndex is 0 or byte.MaxValue))
        {
            return FurnitureDyeState.Applied;
        }

        if (state != null)
        {
            if (previous == FurnitureDyeState.Submitted && state->ChosenStainIndex == color.StainId)
            {
                if ((state->Flags & SharedGroupStainFlags.StainModified) == SharedGroupStainFlags.None)
                {
                    return FurnitureDyeState.Applied;
                }

                instance->ReapplyStain();
            }
            else if (!instance->TryApplyStain(color.StainId))
            {
                return FurnitureDyeState.Pending;
            }

            return (state->Flags & SharedGroupStainFlags.StainModified) == SharedGroupStainFlags.None
                ? FurnitureDyeState.Applied
                : FurnitureDyeState.Submitted;
        }

        ByteColor* native = SharedGroupLayoutInstance.GetObjectStainColorByIndex(color.StainId);
        if (native == null)
        {
            return FurnitureDyeState.Pending;
        }

        ByteColor fallback = *native;
        instance->ApplyStain(&fallback);
        return FurnitureDyeState.Applied;
    }

    private static void AppendSelectionDraws(ChildNodeContainer* container, ObjectSnapshot snapshot, SceneSelectionCollector collector)
    {
        foreach (var child in container->Instances.AsSpan())
        {
            var node = child.Value;
            if (node == null || node->Instance == null)
            {
                continue;
            }

            var instance = node->Instance;
            if (ObjectLayoutInterop.TryGetWorldTransform(instance, out var worldTransform))
            {
                var primaryGraphics = instance->GetGraphics();
                if (primaryGraphics != null)
                {
                    collector.AddModel(snapshot, GetInstancePath(instance->GetPrimaryPath()), worldTransform);
                }

                var secondaryGraphics = instance->GetGraphics2();
                if (secondaryGraphics != null && secondaryGraphics != primaryGraphics)
                {
                    collector.AddModel(snapshot, GetInstancePath(instance->GetSecondaryPath()), worldTransform);
                }
            }

            if (ObjectLayoutInterop.IsSharedGroup(instance->Id.Type))
            {
                var childGroup = (SharedGroupLayoutInstance*)instance;
                AppendSelectionDraws(&childGroup->Instances, snapshot, collector);
            }
        }
    }

    private static bool ApplyChildVisuals(ChildNodeContainer* container, FurnitureModel model, bool outline)
    {
        bool applied = true;
        foreach (var child in container->Instances.AsSpan())
        {
            ILayoutInstance* instance = child.Value == null ? null : child.Value->Instance;

            if (instance == null)
            {
                applied = false;
                continue;
            }

            GraphicsSceneObject* primary = instance->GetGraphics();
            applied &= Apply(primary);
            GraphicsSceneObject* secondary = instance->GetGraphics2();

            if (secondary != null && secondary != primary)
            {
                applied &= Apply(secondary);
            }

            if (ObjectLayoutInterop.IsSharedGroup(instance->Id.Type))
            {
                applied &= ApplyChildVisuals(&((SharedGroupLayoutInstance*)instance)->Instances, model, outline);
            }
        }

        return applied;

        bool Apply(GraphicsSceneObject* graphics)
        {
            DrawObject* draw = ObjectSceneInterop.GetDrawObject(graphics, out var type);

            if (draw == null || draw->LoadState == 4)
            {
                return true;
            }

            if (!outline)
            {
                return ObjectSceneInterop.TryApplyTransparency(draw, type, model.Transparency);
            }

            draw->OutlineColor = (ObjectHighlightColor)model.OutlineColor;
            return true;
        }
    }

    private static string GetInstancePath(CStringPointer path)
        => ObjectLayoutInterop.TryGetInstancePath(path, out var bytes) && ObjectResourcePathEncoding.TryDecodeUtf8(bytes, out string value)
            ? value : string.Empty;
}
