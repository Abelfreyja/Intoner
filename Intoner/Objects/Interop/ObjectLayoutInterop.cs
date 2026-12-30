using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Group;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Layer;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Node;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;
using InteropGenerator.Runtime;
using Intoner.Objects.Models;
using Intoner.Objects.Resources;
using Intoner.Scene;
using Intoner.Utils;
using System.Numerics;
using SceneObject = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.Object;

namespace Intoner.Objects.Interop;

/// <summary>
/// Provides native layout instance helpers shared by the object runtime.
/// </summary>
internal static unsafe class ObjectLayoutInterop
{
    private static readonly int PageSize = Environment.SystemPageSize;
    private static readonly InstanceType[] ColliderOwnerTypes =
    [
        InstanceType.BgPart,
        InstanceType.SharedGroup,
        InstanceType.CollisionBox,
        InstanceType.SphereCastRange,
        InstanceType.IndoorObject,
        InstanceType.OutdoorObject,
        InstanceType.WaterRange,
        InstanceType.ShowHideRange,
        InstanceType.GameContentsRange,
        InstanceType.EventEffectRange,
    ];

    private const int SharedGroupPlacementCategoryOffset = 0x00;
    private const int SharedGroupPlacementFlagsOffset = 0xC4;
    private const byte SharedGroupTabletopCategory = 0x0E;
    private const byte SharedGroupWallCategory = 0x0F;
    private const ushort SharedGroupTabletopPlacementFlag = 0x0400;
    private const ushort SharedGroupWallPlacementFlag = 0x0800;

    public static bool IsSharedGroup(InstanceType type)
        => type is InstanceType.SharedGroup or InstanceType.HelperObject;

    public static bool TryGetInstancePath(CStringPointer pointer, out ReadOnlySpan<byte> bytes)
    {
        bytes = default;
        byte* path = pointer;

        if (path == null)
            return true;

        const int capacity = ObjectResourcePathEncoding.MaxNativePathByteCount;
        int pageOffset = (int)((nuint)path & (nuint)(PageSize - 1));
        int available = Math.Min(capacity, PageSize - pageOffset);
        int length = new ReadOnlySpan<byte>(path, available).IndexOf((byte)0);

        if (length < 0)
        {
            if (available == capacity
             || !PtrGuard.TryGetReadableRegionSize((nint)(path + available), (nuint)(capacity - available), out nuint size))
                return false;

            int remaining = new ReadOnlySpan<byte>(path + available, (int)size).IndexOf((byte)0);

            if (remaining < 0)
                return false;

            length = available + remaining;
        }

        bytes = new ReadOnlySpan<byte>(path, length);
        return true;
    }

    /// <summary>
    /// Creates a native layout transform from one object transform snapshot.
    /// </summary>
    /// <param name="transform">The object transform to convert.</param>
    /// <returns>The native layout transform.</returns>
    public static Transform CreateTransform(SceneTransform transform)
        => new()
        {
            Translation = transform.Position,
            Rotation = SceneTransformMath.CreateRotationQuaternion(transform.RotationDegrees),
            Scale = transform.Scale,
        };

    /// <summary>
    /// Applies one object transform to a layout instance.
    /// </summary>
    /// <param name="instance">The layout instance to update.</param>
    /// <param name="transform">The object transform to apply.</param>
    public static void ApplyTransform(ILayoutInstance* instance, SceneTransform transform)
    {
        var layoutTransform = CreateTransform(transform);
        instance->SetTransformImpl(&layoutTransform);

        if (IsSharedGroup(instance->Id.Type))
        {
            SharedGroupLayoutInstance* group = (SharedGroupLayoutInstance*)instance;

            if (UsesControllerTransform(group))
            {
                ApplyChildTransforms(group);
            }
            else
            {
                RefreshControlledChildren(group);
            }
        }
    }

    /// <summary>
    /// Checks whether the sgb's primary resource has loaded.
    /// </summary>
    /// <remarks>Child graphics can still be loading after the primary resource becomes available.</remarks>
    /// <param name="instance">The sgb layout instance to inspect.</param>
    /// <returns><see langword="false"/> when the instance, vfunc or primary resource is unavailable.</returns>
    public static bool IsPrimaryLoaded(SharedGroupLayoutInstance* instance)
    {
        ILayoutInstance* layout = (ILayoutInstance*)instance;
        return layout != null && layout->VirtualTable != null
            && layout->VirtualTable->IsPrimaryLoaded != null && layout->IsPrimaryLoaded();
    }

    /// <summary>
    /// Checks whether one collider belongs to a shared group or any of its children.
    /// </summary>
    /// <param name="sharedGroupAddress">The shared group layout instance address.</param>
    /// <param name="colliderAddress">The native collider address to check.</param>
    /// <returns>true when the collider belongs to the shared group tree.</returns>
    public static bool SharedGroupContainsCollider(nint sharedGroupAddress, nint colliderAddress)
    {
        if (sharedGroupAddress == 0 || colliderAddress == 0)
        {
            return false;
        }

        ILayoutInstance* root = (ILayoutInstance*)sharedGroupAddress;
        Collider* collider = (Collider*)colliderAddress;
        return InstanceTreeContainsCollider(root, collider)
            || (TryResolveColliderLayoutInstance(collider, out ILayoutInstance* owner)
                && InstanceTreeContainsInstance(root, owner));
    }

    /// <summary>
    /// Tries to resolve one layout instance world transform.
    /// </summary>
    /// <param name="instance">The layout instance to inspect.</param>
    /// <param name="worldTransform">The resolved world transform when available.</param>
    /// <returns>true when the layout instance reported a transform.</returns>
    public static bool TryGetWorldTransform(ILayoutInstance* instance, out Matrix4x4 worldTransform)
    {
        worldTransform = default;
        if (instance == null)
        {
            return false;
        }

        Transform transform = default;
        if (instance->GetTransform(&transform) == null)
        {
            return false;
        }

        worldTransform = transform.Compose();
        return true;
    }

    /// <summary>
    /// gets native placement surface support for one sgb
    /// </summary>
    /// <param name="instance">the sgb layout instance to inspect</param>
    /// <returns>the placement surfaces exposed by the shared group</returns>
    public static ObjectPlacementSurfaceSupport GetSharedGroupPlacementSurfaceSupport(SharedGroupLayoutInstance* instance)
    {
        if (instance == null || instance->StainInfo == null)
        {
            return ObjectPlacementSurfaceSupport.None;
        }

        byte* stainInfo = (byte*)instance->StainInfo;
        byte category = stainInfo[SharedGroupPlacementCategoryOffset];
        ushort placementFlags = *(ushort*)(stainInfo + SharedGroupPlacementFlagsOffset);
        ObjectPlacementSurfaceSupport support = ObjectPlacementSurfaceSupport.None;

        // native housing placement reads category +0 and the high flags byte at +0xc5
        if (category == SharedGroupTabletopCategory
            || (placementFlags & SharedGroupTabletopPlacementFlag) != 0)
        {
            support |= ObjectPlacementSurfaceSupport.Tabletop;
        }

        if (category == SharedGroupWallCategory
            || (placementFlags & SharedGroupWallPlacementFlag) != 0)
        {
            support |= ObjectPlacementSurfaceSupport.Wall;
        }

        return support;
    }

    public static void ApplyInstanceSound(ILayoutInstance* instance, bool enabled)
    {
        if (instance == null)
        {
            return;
        }

        if (instance->Id.Type == InstanceType.Sound)
        {
            SoundLayoutInstance* sound = (SoundLayoutInstance*)instance;

            if (sound->PathCrc == 0)
            {
                return;
            }

            if (!enabled)
            {
                if (sound->SoundData != null)
                {
                    sound->SoundData->Stop(0);
                }

                if (sound->SoundData != null || sound->ResourceHandle != null)
                {
                    instance->DestroyPrimary();
                }
            }
            else if (sound->ResourceHandle == null)
            {
                CStringPointer path = instance->GetPrimaryPath();

                if (path.HasValue && *path.Value != 0)
                {
                    instance->CreatePrimary(&sound->Transform, &path);
                }
            }

            return;
        }

        if (!IsSharedGroup(instance->Id.Type))
        {
            return;
        }

        foreach (var child in ((SharedGroupLayoutInstance*)instance)->Instances.Instances.AsSpan())
        {
            if (child.Value != null)
            {
                ApplyInstanceSound(child.Value->Instance, enabled);
            }
        }
    }

    public static void ApplySharedGroupVisibility(SharedGroupLayoutInstance* instance, bool visible)
    {
        if (instance != null)
        {
            ApplyInstanceVisibility((ILayoutInstance*)instance, visible);
        }
    }

    public static void ApplyInstanceGraphicsVisibility(ILayoutInstance* instance, bool visible)
    {
        SceneObject* primary = instance->GetGraphics();
        ApplyGraphicsVisibility(primary, visible);
        SceneObject* secondary = instance->GetGraphics2();

        if (secondary != primary)
        {
            ApplyGraphicsVisibility(secondary, visible);
        }
    }

    private static void ApplyInstanceVisibility(ILayoutInstance* instance, bool visible)
    {
        visible &= instance->IsActive;
        ApplyInstanceGraphicsVisibility(instance, visible);

        if (instance->Id.Type is InstanceType.IndoorObject or InstanceType.OutdoorObject)
        {
            ILayoutInstance* group = *(ILayoutInstance**)((byte*)instance + 0x90);
            if (group != null)
            {
                ApplyInstanceVisibility(group, visible);
            }

            return;
        }

        if (!IsSharedGroup(instance->Id.Type))
        {
            return;
        }

        foreach (var child in ((SharedGroupLayoutInstance*)instance)->Instances.Instances.AsSpan())
        {
            if (child.Value != null && child.Value->Instance != null)
            {
                ApplyInstanceVisibility(child.Value->Instance, visible);
            }
        }
    }

    public static void AppendGraphicsObjects(ILayoutInstance* instance, HashSet<nint> graphics)
    {
        if (instance == null)
        {
            return;
        }

        SceneObject* primary = instance->GetGraphics();
        SceneObject* secondary = instance->GetGraphics2();

        if (primary != null)
        {
            graphics.Add((nint)primary);
        }

        if (secondary != null)
        {
            graphics.Add((nint)secondary);
        }

        if (IsSharedGroup(instance->Id.Type))
        {
            foreach (var child in ((SharedGroupLayoutInstance*)instance)->Instances.Instances.AsSpan())
            {
                if (child.Value != null)
                {
                    AppendGraphicsObjects(child.Value->Instance, graphics);
                }
            }
        }
    }

    private static void ApplyGraphicsVisibility(SceneObject* graphics, bool visible)
    {
        var drawObject = ObjectSceneInterop.GetDrawObject(graphics, out _);

        if (drawObject != null)
        {
            drawObject->Flags = (byte)(visible ? drawObject->Flags | 1 : drawObject->Flags & ~1);
        }
    }

    public static void ApplyChildTransforms(SharedGroupLayoutInstance* instance)
    {
        instance->Instances.ApplyTransforms();
        RefreshControlledChildren(instance);
    }

    private static bool UsesControllerTransform(SharedGroupLayoutInstance* instance)
    {
        SGActionController* controller = instance->ActionController1;
        return controller != null
            && ((delegate* unmanaged<SGActionController*, byte>)((nint*)controller->VirtualTable)[5])(controller) != 0;
    }

    private static void RefreshControlledChildren(SharedGroupLayoutInstance* instance)
    {
        foreach (var child in instance->Instances.Instances.AsSpan())
        {
            ILayoutInstance* layout = child.Value != null ? child.Value->Instance : null;

            if (layout == null || !IsSharedGroup(layout->Id.Type))
            {
                continue;
            }

            SharedGroupLayoutInstance* group = (SharedGroupLayoutInstance*)layout;

            if (UsesControllerTransform(group))
            {
                group->Instances.ApplyTransforms();
            }

            RefreshControlledChildren(group);
        }
    }

    private static bool InstanceTreeContainsCollider(ILayoutInstance* instance, Collider* collider)
    {
        if (instance == null || collider == null)
        {
            return false;
        }

        if (InstanceUsesCollider(instance, collider)
            || InstanceMatchesColliderLayoutId(instance, collider->LayoutObjectId))
        {
            return true;
        }

        return IsSharedGroup(instance->Id.Type)
            && ChildContainerContainsCollider(&((SharedGroupLayoutInstance*)instance)->Instances, collider);
    }

    private static bool InstanceUsesCollider(ILayoutInstance* instance, Collider* collider)
        => instance->GetCollider() == collider
           || instance->GetCollider2() == collider;

    private static bool InstanceMatchesColliderLayoutId(ILayoutInstance* instance, ulong layoutObjectId)
    {
        if (layoutObjectId == 0)
        {
            return false;
        }

        uint instanceKey = (uint)layoutObjectId;
        uint subId = (uint)(layoutObjectId >> 32);
        return instance->Id.InstanceKey == instanceKey
            && (subId == 0 || instance->SubId == subId);
    }

    private static bool ChildContainerContainsCollider(ChildNodeContainer* container, Collider* collider)
    {
        foreach (var child in container->Instances)
        {
            var node = child.Value;
            if (node == null || node->Instance == null)
            {
                continue;
            }

            if (InstanceTreeContainsCollider(node->Instance, collider))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryResolveColliderLayoutInstance(Collider* collider, out ILayoutInstance* instance)
    {
        instance = null;
        if (collider == null)
        {
            return false;
        }

        foreach (InstanceType type in ColliderOwnerTypes)
        {
            instance = LayoutWorld.GetColliderLayoutInstance(type, collider);
            if (instance != null)
            {
                return true;
            }
        }

        return false;
    }

    private static bool InstanceTreeContainsInstance(ILayoutInstance* instance, ILayoutInstance* target)
    {
        if (instance == null || target == null)
        {
            return false;
        }

        if (instance == target)
        {
            return true;
        }

        return IsSharedGroup(instance->Id.Type)
            && ChildContainerContainsInstance(&((SharedGroupLayoutInstance*)instance)->Instances, target);
    }

    private static bool ChildContainerContainsInstance(ChildNodeContainer* container, ILayoutInstance* target)
    {
        foreach (var child in container->Instances)
        {
            var node = child.Value;
            if (node == null || node->Instance == null)
            {
                continue;
            }

            if (InstanceTreeContainsInstance(node->Instance, target))
            {
                return true;
            }
        }

        return false;
    }
}
