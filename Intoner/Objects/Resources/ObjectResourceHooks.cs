using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.System.Resource;
using FFXIVClientStructs.FFXIV.Client.System.Resource.Handle;
using FFXIVClientStructs.FFXIV.Client.System.Scheduler.Base;
using FFXIVClientStructs.FFXIV.Client.System.Scheduler.Instance;
using FFXIVClientStructs.FFXIV.Client.System.Scheduler.Resource;
using Intoner.Services.Interop;
using Microsoft.Extensions.Logging;
using System.Runtime.InteropServices;
using SceneBgObject = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.BgObject;

namespace Intoner.Objects.Resources;

[StructLayout(LayoutKind.Explicit)]
internal struct ObjectGetResourceParameters
{
    [FieldOffset(16)] public uint SegmentOffset;
    [FieldOffset(20)] public uint SegmentLength;

    public bool IsPartialRead
        => SegmentOffset != 0 || SegmentLength != 0;
}

internal sealed unsafe class ObjectResourceHooks(ILogger logger) : IDisposable
{
    public delegate ResourceHandle* GetResourceSyncDelegate(
        ResourceManager* resourceManager,
        ResourceHandleType* handleType,
        uint* resourceType,
        uint* resourceHash,
        byte* path,
        ObjectGetResourceParameters* getResourceParameters,
        byte* file,
        uint line);

    public delegate ResourceHandle* GetResourceAsyncDelegate(
        ResourceManager* resourceManager,
        ResourceHandleType* handleType,
        uint* resourceType,
        uint* resourceHash,
        byte* path,
        ObjectGetResourceParameters* getResourceParameters,
        byte hasHandleLock,
        byte* file,
        uint line);

    public delegate nint ResourceHandleDestructorDelegate(ResourceHandle* handle);
    public delegate SchedulerResource* GetCachedScheduleResourceDelegate(
        SchedulerResourceManagement* resourceManagement,
        ScheduleResourceLoadData* loadData,
        byte useMap);

    private readonly InteropHookCollection _hooks = new(logger);
    private readonly InteropHookCollection _sharedGroupHooks = new(logger);

    public Hook<GetResourceSyncDelegate>? GetResourceSyncHook { get; private set; }
    public Hook<GetResourceAsyncDelegate>? GetResourceAsyncHook { get; private set; }
    public Hook<ResourceHandle.Delegates.Load>? ModelResourceLoadHook { get; private set; }
    public Hook<ModelResourceHandle.Delegates.LoadMaterials>? ModelResourceLoadMaterialsHook { get; private set; }
    public Hook<MaterialResourceHandle.Delegates.LoadTexFiles>? MaterialResourceLoadTexFilesHook { get; private set; }
    public Hook<MaterialResourceHandle.Delegates.LoadShpkFiles>? MaterialResourceLoadShpkFilesHook { get; private set; }
    public Hook<ResourceHandle.Delegates.Load>? ApricotResourceLoadHook { get; private set; }
    public Hook<SceneBgObject.Delegates.LoadAnimationData>? BgObjectLoadAnimationDataHook { get; private set; }
    public Hook<ResourceEventListener.Delegates.Load>? SharedGroupLayoutResourceLoadHook { get; private set; }
    public Hook<LayoutSharedGroupObject.Delegates.InsertObject>? LayoutSharedGroupInsertObjectHook { get; private set; }
    public Hook<ResourceHandle.Delegates.IncRef>? ResourceHandleIncRefHook { get; private set; }
    public Hook<ResourceHandleDestructorDelegate>? ResourceHandleDestructorHook { get; private set; }
    public Hook<SchedulerTimeline.Delegates.LoadTimelineResources>? SchedulerTimelineLoadResourcesHook { get; private set; }
    public Hook<GetCachedScheduleResourceDelegate>? GetCachedScheduleResourceHook { get; private set; }

    public void Register(ObjectResourceLoader loader, IGameInteropProvider interop, ISigScanner scanner)
    {
        lock (_sharedGroupHooks.RegistrationLock)
        {
            SharedGroupLayoutResourceLoadHook = _sharedGroupHooks.Add(InteropHookUtility.CreateHook<ResourceEventListener.Delegates.Load>(
                logger, interop, scanner, IntonerSignatures.SharedGroupLayoutResourceLoadHook, loader.SharedGroupLayoutResourceLoadDetour));
        }

        lock (_hooks.RegistrationLock)
        {
            GetResourceSyncHook = _hooks.Add(InteropHookUtility.CreateHookFromAddress<GetResourceSyncDelegate>(
                logger, interop, IntonerSignatures.ResourceSync, loader.GetResourceSyncDetour));
            GetResourceAsyncHook = _hooks.Add(InteropHookUtility.CreateHookFromAddress<GetResourceAsyncDelegate>(
                logger, interop, IntonerSignatures.ResourceAsync, loader.GetResourceAsyncDetour));
            ModelResourceLoadHook = _hooks.Add(InteropHookUtility.CreateHook<ResourceHandle.Delegates.Load>(
                logger, interop, scanner, IntonerSignatures.ModelLoad, loader.ModelResourceLoadDetour));
            ModelResourceLoadMaterialsHook = _hooks.Add(InteropHookUtility.CreateHookFromAddress<ModelResourceHandle.Delegates.LoadMaterials>(
                logger, interop, IntonerSignatures.ModelResourceLoadMaterials, loader.ModelResourceLoadMaterialsDetour));
            MaterialResourceLoadTexFilesHook = _hooks.Add(InteropHookUtility.CreateHookFromAddress<MaterialResourceHandle.Delegates.LoadTexFiles>(
                logger, interop, IntonerSignatures.MaterialTextureLoad, loader.MaterialResourceLoadTexFilesDetour));
            MaterialResourceLoadShpkFilesHook = _hooks.Add(InteropHookUtility.CreateHookFromAddress<MaterialResourceHandle.Delegates.LoadShpkFiles>(
                logger, interop, IntonerSignatures.MaterialShaderLoad, loader.MaterialResourceLoadShpkFilesDetour));
            ApricotResourceLoadHook = _hooks.Add(InteropHookUtility.CreateHook<ResourceHandle.Delegates.Load>(
                logger, interop, scanner, IntonerSignatures.ApricotLoad, loader.ApricotResourceLoadDetour));
            BgObjectLoadAnimationDataHook = _hooks.Add(InteropHookUtility.CreateHookFromAddress<SceneBgObject.Delegates.LoadAnimationData>(
                logger, interop, IntonerSignatures.BgObjectAnimationLoad, loader.BgObjectLoadAnimationDataDetour));
            LayoutSharedGroupInsertObjectHook = _hooks.Add(InteropHookUtility.CreateHookFromAddress<LayoutSharedGroupObject.Delegates.InsertObject>(
                logger, interop, IntonerSignatures.LayoutSharedGroupInsertObject, loader.LayoutSharedGroupInsertObjectDetour));
            ResourceHandleIncRefHook = _hooks.Add(InteropHookUtility.CreateHookFromAddress<ResourceHandle.Delegates.IncRef>(
                logger, interop, IntonerSignatures.ResourceHandleIncRef, loader.ResourceHandleIncRefDetour));
            ResourceHandleDestructorHook = _hooks.Add(InteropHookUtility.CreateHook<ResourceHandleDestructorDelegate>(
                logger, interop, scanner, IntonerSignatures.ResourceHandleDestructor, loader.ResourceHandleDestructorDetour));
            SchedulerTimelineLoadResourcesHook = _hooks.Add(InteropHookUtility.CreateHookFromAddress<SchedulerTimeline.Delegates.LoadTimelineResources>(
                logger, interop, IntonerSignatures.SchedulerTimelineLoadResources, loader.SchedulerTimelineLoadResourcesDetour));
            GetCachedScheduleResourceHook = _hooks.Add(InteropHookUtility.CreateHook<GetCachedScheduleResourceDelegate>(
                logger, interop, scanner, IntonerSignatures.CachedScheduleResource, loader.GetCachedScheduleResourceDetour));
        }
    }

    public bool CanResolveCollectionResources(ObjectRootPathKind kind)
    {
        if (!HasCoreCollectionHooks())
        {
            return false;
        }

        return kind switch
        {
            ObjectRootPathKind.BgModel => HasModelCollectionHooks()
                && BgObjectLoadAnimationDataHook != null,
            ObjectRootPathKind.FurnitureSharedGroup => HasModelCollectionHooks()
                && ApricotResourceLoadHook != null
                && SharedGroupLayoutResourceLoadHook != null
                && LayoutSharedGroupInsertObjectHook != null
                && SchedulerTimelineLoadResourcesHook != null
                && GetCachedScheduleResourceHook != null,
            ObjectRootPathKind.Vfx => ApricotResourceLoadHook != null,
            ObjectRootPathKind.LightProjection => true,
            _ => false,
        };
    }

    public bool CanResolveResourceRequests()
        => GetResourceSyncHook != null
        && GetResourceAsyncHook != null
        && ResourceHandleDestructorHook != null;

    public bool EnableSharedGroupLoads()
        => SharedGroupLayoutResourceLoadHook != null && _sharedGroupHooks.Enable();

    public bool Enable()
        => (SharedGroupLayoutResourceLoadHook == null || EnableSharedGroupLoads()) && _hooks.Enable();

    public InteropHookCollection.CallbackScope EnterCallback()
        => _hooks.EnterCallback();

    public InteropHookCollection.CallbackScope EnterSharedGroupCallback()
        => _sharedGroupHooks.EnterCallback();

    public void Dispose()
    {
        try
        {
            _sharedGroupHooks.Dispose();
        }
        finally
        {
            _hooks.Dispose();
        }
    }

    private bool HasCoreCollectionHooks()
        => GetResourceSyncHook != null
        && GetResourceAsyncHook != null
        && ResourceHandleIncRefHook != null
        && ResourceHandleDestructorHook != null;

    private bool HasModelCollectionHooks()
        => ModelResourceLoadHook != null
        && ModelResourceLoadMaterialsHook != null
        && MaterialResourceLoadTexFilesHook != null
        && MaterialResourceLoadShpkFilesHook != null;
}

[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ScheduleResourceLoadData
{
    public byte* Path;
    public uint Id;
}
