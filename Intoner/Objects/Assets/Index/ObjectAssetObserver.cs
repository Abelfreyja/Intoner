using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.System.Resource;
using FFXIVClientStructs.FFXIV.Client.System.Resource.Handle;
using InteropGenerator.Runtime;
using Intoner.Objects.Resources;
using Intoner.Scene;
using Intoner.Services.Interop;
using Intoner.Utils;
using Microsoft.Extensions.Logging;
using Penumbra.Api.Enums;
using System.Collections.Concurrent;
using SceneVfxObject = FFXIVClientStructs.FFXIV.Client.Graphics.Scene.VfxObject;

namespace Intoner.Objects.Assets;

internal enum ObjectAssetObservationKind
{
    ResourceLoad,
    StaticVfxCreate,
    ActorVfxCreate,
}

internal readonly record struct ObjectAssetObservation(ObjectAssetObservationKind Kind, string Path, uint TerritoryId = 0);

internal sealed unsafe class ObjectAssetObserver : IDisposable
{
    private delegate nint ActorVfxCreateDelegate(byte* path, nint a2, nint a3, float a4, byte a5, ushort a6, byte a7);

    private readonly ILogger<ObjectAssetObserver>                  _logger;
    private readonly ISceneLocationService                         _locations;
    private readonly ConcurrentQueue<ObjectAssetObservation>       _queue = [];
    private readonly Action<IReadOnlyList<ObjectAssetObservation>> _observeBatch;

    private readonly InteropHookCollection _hooks;

    private readonly Hook<ObjectResourceHooks.GetResourceSyncDelegate>?  _getResourceSyncHook;
    private readonly Hook<ObjectResourceHooks.GetResourceAsyncDelegate>? _getResourceAsyncHook;
    private readonly Hook<SceneVfxObject.Delegates.Create>?              _staticVfxCreateHook;
    private readonly Hook<ActorVfxCreateDelegate>?                       _actorVfxCreateHook;

    private readonly DisposalState _disposeState = new();
    private readonly Lock _drainLock = new();
    private Task? _drainTask;
    private volatile bool _dispatchEnabled;

    public ObjectAssetObserver(
        ILogger<ObjectAssetObserver> logger,
        IGameInteropProvider gameInteropProvider,
        ISigScanner sigScanner,
        ISceneLocationService locations,
        Action<IReadOnlyList<ObjectAssetObservation>> observeBatch)
    {
        _logger       = logger;
        _observeBatch = observeBatch;
        _locations    = locations;

        _hooks = new InteropHookCollection(logger);

        try
        {
            lock (_hooks.RegistrationLock)
            {
                _getResourceSyncHook  = _hooks.Add(InteropHookUtility.CreateHookFromAddress<ObjectResourceHooks.GetResourceSyncDelegate>(
                    _logger,
                    gameInteropProvider,
                    IntonerSignatures.ResourceSync,
                    GetResourceSyncDetour));
                _getResourceAsyncHook = _hooks.Add(InteropHookUtility.CreateHookFromAddress<ObjectResourceHooks.GetResourceAsyncDelegate>(
                    _logger,
                    gameInteropProvider,
                    IntonerSignatures.ResourceAsync,
                    GetResourceAsyncDetour));
                _staticVfxCreateHook  = _hooks.Add(InteropHookUtility.CreateHookFromAddress<SceneVfxObject.Delegates.Create>(
                    _logger,
                    gameInteropProvider,
                    IntonerSignatures.AssetStaticVfxCreate,
                    StaticVfxCreateDetour));
                _actorVfxCreateHook   = _hooks.Add(InteropHookUtility.CreateHook<ActorVfxCreateDelegate>(
                    _logger,
                    gameInteropProvider,
                    sigScanner,
                    IntonerSignatures.AssetActorVfxCreate,
                    ActorVfxCreateDetour));
            }

            if (!_hooks.Enable())
            {
                throw new InvalidOperationException("asset observer hooks could not be enabled");
            }

            _dispatchEnabled = true;

            if (!_queue.IsEmpty)
            {
                ScheduleDrain();
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        if (!_disposeState.TryBeginDispose() && _hooks.IsDisposed)
        {
            return;
        }

        _dispatchEnabled = false;
        try
        {
            _hooks.Dispose();
        }
        finally
        {
            Task? drainTask;
            lock (_drainLock)
            {
                drainTask = _drainTask;
            }

            try
            {
                drainTask?.GetAwaiter().GetResult();
            }
            finally
            {
                _queue.Clear();
            }
        }
    }

    private ResourceHandle* GetResourceSyncDetour(ResourceManager* resourceManager, ResourceHandleType* handleType, uint* type, uint* hash, byte* pathPointer, ObjectGetResourceParameters* getResourceParameters, byte* file, uint line)
    {
        using InteropHookCollection.CallbackScope callback = _hooks.EnterCallback();
        if (!callback.IsActive || IsDisposing || !CanCaptureResource(type))
        {
            return _getResourceSyncHook!.OriginalDisposeSafe(resourceManager, handleType, type, hash, pathPointer, getResourceParameters, file, line);
        }

        uint observedTerritoryId = _locations.ObservedTerritoryId;
        var path = ReadNativePath(pathPointer);
        var result = _getResourceSyncHook!.OriginalDisposeSafe(resourceManager, handleType, type, hash, pathPointer, getResourceParameters, file, line);
        Observe((nint)result, ObjectAssetObservationKind.ResourceLoad, path, observedTerritoryId);
        return result;
    }

    private ResourceHandle* GetResourceAsyncDetour(ResourceManager* resourceManager, ResourceHandleType* handleType, uint* type, uint* hash, byte* pathPointer, ObjectGetResourceParameters* getResourceParameters, byte hasHandleLock, byte* file, uint line)
    {
        using InteropHookCollection.CallbackScope callback = _hooks.EnterCallback();
        if (!callback.IsActive || IsDisposing || !CanCaptureResource(type))
        {
            return _getResourceAsyncHook!.OriginalDisposeSafe(resourceManager, handleType, type, hash, pathPointer, getResourceParameters, hasHandleLock, file, line);
        }

        uint observedTerritoryId = _locations.ObservedTerritoryId;
        var path = ReadNativePath(pathPointer);
        var result = _getResourceAsyncHook!.OriginalDisposeSafe(resourceManager, handleType, type, hash, pathPointer, getResourceParameters, hasHandleLock, file, line);
        Observe((nint)result, ObjectAssetObservationKind.ResourceLoad, path, observedTerritoryId);
        return result;
    }

    private SceneVfxObject* StaticVfxCreateDetour(CStringPointer path, CStringPointer pool)
    {
        using InteropHookCollection.CallbackScope callback = _hooks.EnterCallback();
        if (!callback.IsActive || IsDisposing)
        {
            return _staticVfxCreateHook!.OriginalDisposeSafe(path, pool);
        }

        var normalizedPath = ReadNativePath(path);
        var result = _staticVfxCreateHook!.OriginalDisposeSafe(path, pool);
        Observe((nint)result, ObjectAssetObservationKind.StaticVfxCreate, normalizedPath);
        return result;
    }

    private nint ActorVfxCreateDetour(byte* path, nint a2, nint a3, float a4, byte a5, ushort a6, byte a7)
    {
        using InteropHookCollection.CallbackScope callback = _hooks.EnterCallback();
        if (!callback.IsActive || IsDisposing)
        {
            return _actorVfxCreateHook!.OriginalDisposeSafe(path, a2, a3, a4, a5, a6, a7);
        }

        var normalizedPath = ReadNativePath(path);
        var result = _actorVfxCreateHook!.OriginalDisposeSafe(path, a2, a3, a4, a5, a6, a7);
        Observe(result, ObjectAssetObservationKind.ActorVfxCreate, normalizedPath);
        return result;
    }

    private static bool CanCaptureResource(uint* type)
        => type == null || (ResourceType)(*type) is ResourceType.Unknown or ResourceType.Mdl or ResourceType.Sgb
            or ResourceType.Avfx or ResourceType.Tmb;

    private void Observe(nint handle, ObjectAssetObservationKind kind, string rawPath, uint observedTerritoryId = 0)
    {
        if (handle == 0 || IsDisposing)
        {
            return;
        }

        string path = NormalizeObservedPath(rawPath);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        uint territoryId = 0;
        if (kind == ObjectAssetObservationKind.ResourceLoad)
        {
            AssetPathKind pathKind = ObjectAssetPathRules.ClassifyKnownAssetPath(path);
            if (!ObjectAssetPathRules.IsRuntimeCaptureKind(pathKind))
            {
                return;
            }

            if (pathKind is AssetPathKind.Model or AssetPathKind.SharedGroup)
            {
                territoryId = observedTerritoryId;
            }
        }

        _queue.Enqueue(new ObjectAssetObservation(kind, path, territoryId));
        ScheduleDrain();
    }

    private void ScheduleDrain()
    {
        if (!_dispatchEnabled || Volatile.Read(ref _drainTask) is { IsCompleted: false })
        {
            return;
        }

        lock (_drainLock)
        {
            if (IsDisposing || _drainTask is { IsCompleted: false })
            {
                return;
            }

            _drainTask = Task.Run(DrainQueue);
        }
    }

    private void DrainQueue()
    {
        try
        {
            while (!IsDisposing && _queue.TryDequeue(out var observation))
            {
                var batch = new List<ObjectAssetObservation>();
                var seenObservations = new HashSet<ObjectAssetObservation>(ObjectAssetObservationComparer.Instance);
                do
                {
                    if (IsDisposing)
                    {
                        return;
                    }

                    if (seenObservations.Add(observation))
                    {
                        batch.Add(observation);
                    }
                }
                while (_queue.TryDequeue(out observation));

                _observeBatch(batch);
            }
        }
        catch (OperationCanceledException ex) when (ex.CancellationToken.IsCancellationRequested)
        {
            // canceled during disposal
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "object catalog asset observer failed while processing observations");
        }
        finally
        {
            lock (_drainLock)
            {
                _drainTask = null;

                if (!_queue.IsEmpty && !IsDisposing)
                {
                    _drainTask = Task.Run(DrainQueue);
                }
            }
        }
    }

    private bool IsDisposing
        => _disposeState.IsDisposing;

    private static string NormalizeObservedPath(string path)
    {
        string normalizedPath = ObjectResourcePathUtility.NormalizeTrackedPath(path);
        return ObjectMemoryResourcePathUtility.GetGamePathOrSelf(normalizedPath);
    }

    private static string ReadNativePath(byte* pathPointer)
        => ObjectResourcePathEncoding.TryReadNativePath(pathPointer, out string path) ? path : string.Empty;

    private sealed class ObjectAssetObservationComparer : IEqualityComparer<ObjectAssetObservation>
    {
        public static ObjectAssetObservationComparer Instance { get; } = new();

        public bool Equals(ObjectAssetObservation left, ObjectAssetObservation right)
            => left.Kind == right.Kind && left.TerritoryId == right.TerritoryId
            && string.Equals(left.Path, right.Path, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode(ObjectAssetObservation observation)
            => HashCode.Combine(
                observation.Kind, observation.TerritoryId,
                StringComparer.OrdinalIgnoreCase.GetHashCode(observation.Path));
    }
}
