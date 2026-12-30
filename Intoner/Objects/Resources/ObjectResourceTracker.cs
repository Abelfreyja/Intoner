using FFXIVClientStructs.FFXIV.Client.System.Resource.Handle;
using Intoner.Objects.Utils;
using Microsoft.Extensions.Logging;

namespace Intoner.Objects.Resources;

/// <summary> one tracked object resource handle scope </summary>
internal readonly record struct ObjectResourceScope
{
    internal ObjectResourceScope(string resourceCollectionId, string resolvedPath, long resourceScopeId = 0)
    {
        if (ObjectScopedResourcePathUtility.TryParse(resolvedPath, out ObjectScopedResourcePath scopedPath))
        {
            if (resourceScopeId != 0 && resourceScopeId != scopedPath.ResourceScopeId)
            {
                throw new ArgumentException("resource scope id must match the generation declared by the path", nameof(resourceScopeId));
            }

            resourceScopeId = scopedPath.ResourceScopeId;
            resolvedPath = scopedPath.Path;
        }

        string normalizedPath = ObjectScopedResourcePathUtility.Create(0, resolvedPath);
        ResourceCollectionId = ObjectCollectionKeyUtility.NormalizeCollectionId(resourceCollectionId);
        ResolvedPath = normalizedPath.Length > 0 ? normalizedPath : resolvedPath;
        ResourceScopeId = resourceScopeId;
    }

    public string ResourceCollectionId { get; } = string.Empty;
    public string ResolvedPath { get; } = string.Empty;
    public long ResourceScopeId { get; }

    public bool IsScoped => ResourceScopeId > 0 || !string.IsNullOrEmpty(ResourceCollectionId);

    public static ObjectResourceScope FromCollection(ObjectCollectionResolveData? collection, string path)
        => new(collection?.CollectionId ?? string.Empty, path, collection?.ResourceScopeId ?? 0);

    public ObjectResourceScope WithPrimaryPath(string path)
    {
        if (ObjectScopedResourcePathUtility.IsForeignScopedPath(path))
            return default;

        if (ObjectScopedResourcePathUtility.IsObjectScopedPath(path))
        {
            if (!ObjectScopedResourcePathUtility.TryParse(path, out ObjectScopedResourcePath scoped)
                || ResourceScopeId != 0 && scoped.ResourceScopeId != ResourceScopeId)
                return default;

            return new(ResourceCollectionId, scoped.Path, scoped.ResourceScopeId);
        }

        ObjectResourceScope primary = new(ResourceCollectionId, path, ResourceScopeId);
        return MatchesActualPath(primary.ResolvedPath) ? this : primary;
    }

    public bool Equals(ObjectResourceScope other)
        => ResourceScopeId == other.ResourceScopeId && MatchesResource(other);

    public bool MatchesCollection(string collectionId)
        => string.Equals(ResourceCollectionId, collectionId, StringComparison.OrdinalIgnoreCase);

    public bool MatchesResource(ObjectResourceScope other)
        => MatchesCollection(other.ResourceCollectionId) && string.Equals(ResolvedPath, other.ResolvedPath, StringComparison.OrdinalIgnoreCase);

    public override int GetHashCode()
        => HashCode.Combine(ResourceScopeId,
            StringComparer.OrdinalIgnoreCase.GetHashCode(ResourceCollectionId ?? string.Empty),
            StringComparer.OrdinalIgnoreCase.GetHashCode(ResolvedPath ?? string.Empty));

    public bool MatchesPath(string path)
    {
        if (ObjectScopedResourcePathUtility.IsForeignScopedPath(path))
        {
            return false;
        }

        if (ObjectScopedResourcePathUtility.IsObjectScopedPath(path))
        {
            return ObjectScopedResourcePathUtility.TryParse(path, out ObjectScopedResourcePath declared) && MatchesPath(declared);
        }

        return MatchesActualPath(ObjectScopedResourcePathUtility.Create(0, path));
    }

    public bool MatchesPath(ObjectScopedResourcePath path)
        => path.ResourceScopeId == ResourceScopeId && string.Equals(path.Path, ResolvedPath, StringComparison.OrdinalIgnoreCase);

    private bool MatchesActualPath(string path)
        => path.Length > 0
            && (string.Equals(path, ResolvedPath, StringComparison.OrdinalIgnoreCase)
                || ObjectMemoryResourcePathUtility.TryParse(ResolvedPath, out ObjectMemoryResourcePath memoryPath)
                    && string.Equals(path, memoryPath.GamePath, StringComparison.OrdinalIgnoreCase));
}

internal enum ObjectResourceRegistrationKind
{
    Handle,
    Instance,
}

/// <summary> tracked native object root resource registration </summary>
internal struct ObjectResourceRegistration
{
    private nint _address;
    private Guid _ownerId;
    private ObjectResourceScope _scope;
    private ObjectResourceRegistrationKind _kind;

    public readonly nint Address => _address;
    public readonly bool IsRegistered => Address != 0;

    public void UpdateRootHandle(ObjectResourceTracker tracker, nint handle, ObjectResourceScope scope)
        => Update(tracker, ObjectResourceRegistrationKind.Handle, handle, scope);

    public void UpdateRootInstance(ObjectResourceTracker tracker, nint instance, ObjectResourceScope scope)
        => Update(tracker, ObjectResourceRegistrationKind.Instance, instance, scope);

    public void Clear(ObjectResourceTracker tracker)
    {
        if (!IsRegistered)
            return;

        using ObjectResourceLog.WriteScope logWrites = ObjectResourceLog.DeferWrites();

        tracker.RemoveRootScope(_kind, _address, _ownerId);

        _address = nint.Zero;
        _scope = default;
        _kind = default;
    }

    private void Update(
        ObjectResourceTracker tracker,
        ObjectResourceRegistrationKind kind,
        nint address,
        ObjectResourceScope scope)
    {
        if (address == nint.Zero || !scope.IsScoped || string.IsNullOrEmpty(scope.ResolvedPath))
        {
            Clear(tracker);
            return;
        }

        if (_address == address && _kind == kind && _scope == scope)
            return;

        using ObjectResourceLog.WriteScope logWrites = ObjectResourceLog.DeferWrites();

        if (_ownerId == Guid.Empty)
            _ownerId = Guid.NewGuid();

        bool registered = tracker.RegisterOrUpdateRootScope(kind, address, _ownerId, scope);

        if (!registered || _address != address || _kind != kind)
            Clear(tracker);

        if (!registered)
            return;

        _address = address;
        _kind = kind;
        _scope = scope;
    }
}

/// <summary> retains collection generations for native roots and dependent resource loads </summary>
internal sealed class ObjectResourceTracker : IDisposable
{
    private sealed class TrackedResourceScopes : IDisposable
    {
        public readonly Dictionary<Guid, ObjectResourceScope> RootScopes = [];
        public readonly HashSet<ObjectResourceScope> RedirectedScopes = [];
        public readonly Dictionary<long, ObjectResourceCollectionLease> Leases = [];

        public void ReleaseIfUnused(long generation)
        {
            foreach (ObjectResourceScope root in RootScopes.Values)
            {
                if (root.ResourceScopeId == generation)
                    return;
            }

            foreach (ObjectResourceScope handle in RedirectedScopes)
            {
                if (handle.ResourceScopeId == generation)
                    return;
            }

            if (Leases.Remove(generation, out ObjectResourceCollectionLease? lease))
                lease.Dispose();
        }

        public bool TryResolve(out ObjectResourceScope scope)
        {
            scope = default;

            if (RedirectedScopes.Count > 1)
                return false;

            foreach (ObjectResourceScope handle in RedirectedScopes)
                scope = handle;

            foreach (ObjectResourceScope root in RootScopes.Values)
            {
                if (scope.IsScoped && scope != root)
                {
                    scope = default;
                    return false;
                }

                scope = root;
            }

            return scope.IsScoped;
        }

        public void Dispose()
        {
            foreach (ObjectResourceCollectionLease lease in Leases.Values)
            {
                lease.Dispose();
            }
        }
    }

    private readonly ILogger<ObjectResourceTracker> _logger;
    private readonly IObjectResolvedCollectionStore _collectionStore;
    private readonly ObjectResourceLoadScope _loadScope;

    private readonly Lock _lock = new();
    private readonly Dictionary<nint, TrackedResourceScopes> _handleScopes = [];
    private readonly Dictionary<nint, TrackedResourceScopes> _instanceScopes = [];
    private bool _disposed;

    public ObjectResourceTracker(
        ILogger<ObjectResourceTracker> logger,
        IObjectResolvedCollectionStore collectionStore,
        ObjectResourceLoadScope loadScope)
    {
        _logger = logger;
        _collectionStore = collectionStore;
        _loadScope = loadScope;
    }

    public ObjectResourceLoadScopeToken EnterHandleScope(nint resourceHandleAddress, ObjectScopedResourcePath path)
    {
        ObjectResourceLoadScopeToken scope = _loadScope.EnterResourceScope(path.ResourceScopeId);
        try
        {
            if (scope.Collection is { } collection)
            {
                RegisterOrUpdateHandleScope(resourceHandleAddress, ObjectResourceScope.FromCollection(collection, path.Path));
            }

            return scope;
        }
        catch
        {
            scope.Dispose();
            throw;
        }
    }

    public void RegisterOrUpdateHandleScope(nint resourceHandleAddress, ObjectResourceScope handleScope)
    {
        ValidateArguments(resourceHandleAddress, handleScope);

        using ObjectResourceLog.WriteScope logWrites = ObjectResourceLog.DeferWrites();

        if (!TryValidateRegistration(ObjectResourceRegistrationKind.Handle, resourceHandleAddress, Guid.Empty, ref handleScope))
            return;

        lock (_lock)
        {
            if (_disposed)
                return;

            TrackedResourceScopes trackedScopes = GetOrAddTrackedScopes(_handleScopes, resourceHandleAddress);
            if (!TryRetainScope(trackedScopes, handleScope, out ObjectResourceScope retainedScope))
            {
                RemoveAddressIfEmpty(_handleScopes, resourceHandleAddress, trackedScopes);
                return;
            }

            if (!trackedScopes.RedirectedScopes.Add(retainedScope))
                return;

            LogRegistration("registered", ObjectResourceRegistrationKind.Handle, resourceHandleAddress, Guid.Empty, retainedScope);
            if (!trackedScopes.TryResolve(out _))
                LogScopeConflict(resourceHandleAddress, trackedScopes);
        }
    }

    public bool TryGetHandleScope(nint resourceHandleAddress, out ObjectResourceScope handleScope)
        => TryGetScope(_handleScopes, resourceHandleAddress, out handleScope, out _);

    public bool TryGetHandleScope(nint resourceHandleAddress, out ObjectResourceScope handleScope, out bool isTracked)
        => TryGetScope(_handleScopes, resourceHandleAddress, out handleScope, out isTracked);

    public bool TryGetInstanceScope(nint instanceAddress, out ObjectResourceScope instanceScope)
        => TryGetScope(_instanceScopes, instanceAddress, out instanceScope, out _);

    public bool TryGetInstanceScope(nint instanceAddress, out ObjectResourceScope instanceScope, out bool isTracked)
        => TryGetScope(_instanceScopes, instanceAddress, out instanceScope, out isTracked);

    public bool RemoveTrackedHandle(nint resourceHandleAddress, string reason = "removed")
        => RemoveTrackedScope(ObjectResourceRegistrationKind.Handle, resourceHandleAddress, reason);

    public bool RemoveTrackedInstance(nint instanceAddress, string reason = "removed")
        => RemoveTrackedScope(ObjectResourceRegistrationKind.Instance, instanceAddress, reason);

    public void Dispose()
    {
        using ObjectResourceLog.WriteScope logWrites = ObjectResourceLog.DeferWrites();
        lock (_lock)
        {
            if (!_disposed)
            {
                int handleCount = _handleScopes.Count;
                int instanceCount = _instanceScopes.Count;
                ObjectResourceLog.Write(() => _logger.LogDebug("object resource tracker disposed; handles={HandleCount}; instances={InstanceCount}",
                    handleCount, instanceCount));
            }

            _disposed = true;
            foreach (TrackedResourceScopes scopes in _handleScopes.Values.Concat(_instanceScopes.Values))
            {
                scopes.Dispose();
            }

            _handleScopes.Clear();
            _instanceScopes.Clear();
        }
    }

    private Dictionary<nint, TrackedResourceScopes> ScopesFor(ObjectResourceRegistrationKind kind)
        => kind switch
        {
            ObjectResourceRegistrationKind.Handle => _handleScopes,
            ObjectResourceRegistrationKind.Instance => _instanceScopes,
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

    public bool RegisterOrUpdateRootScope(
        ObjectResourceRegistrationKind kind,
        nint address,
        Guid ownerId,
        ObjectResourceScope scope)
    {
        ValidateArguments(address, scope);
        if (ownerId == Guid.Empty)
        {
            throw new ArgumentException("root scope owner id must not be empty", nameof(ownerId));
        }

        using ObjectResourceLog.WriteScope logWrites = ObjectResourceLog.DeferWrites();

        var scopesByAddress = ScopesFor(kind);
        if (!TryValidateRegistration(kind, address, ownerId, ref scope))
            return false;

        lock (_lock)
        {
            if (_disposed)
            {
                return false;
            }

            TrackedResourceScopes trackedScopes = GetOrAddTrackedScopes(scopesByAddress, address);
            bool hadScope = trackedScopes.RootScopes.TryGetValue(ownerId, out ObjectResourceScope previousScope);
            bool retained = TryRetainScope(trackedScopes, scope, out ObjectResourceScope retainedScope);

            if (retained)
            {
                if (hadScope && previousScope == retainedScope)
                    return true;

                trackedScopes.RootScopes[ownerId] = retainedScope;

                if (hadScope)
                    LogRegistration("replaced", kind, address, ownerId, previousScope);

                LogRegistration("registered", kind, address, ownerId, retainedScope);
            }
            else
            {
                RejectRegistration(address, ownerId, scope, string.Empty, "collection generation unavailable, ambiguous or mismatched");

                if (trackedScopes.RootScopes.Remove(ownerId))
                    LogRegistration("removed", kind, address, ownerId, previousScope);

                RemoveAddressIfEmpty(scopesByAddress, address, trackedScopes);
            }

            if (hadScope && previousScope.ResourceScopeId != retainedScope.ResourceScopeId)
                trackedScopes.ReleaseIfUnused(previousScope.ResourceScopeId);

            if ((retained || hadScope) && !trackedScopes.TryResolve(out _))
                LogScopeConflict(address, trackedScopes);

            return retained;
        }
    }

    private unsafe bool TryValidateRegistration(ObjectResourceRegistrationKind kind, nint address, Guid ownerId, ref ObjectResourceScope scope)
    {
        if (ObjectScopedResourcePathUtility.Create(0, scope.ResolvedPath).Length == 0)
            return RejectRegistration(address, ownerId, scope, string.Empty, "invalid registration path");

        if (kind != ObjectResourceRegistrationKind.Handle)
            return true;

        if (!ObjectResourcePathEncoding.TryReadHandlePath((ResourceHandle*)address, out string handlePath))
            return true;

        if (ObjectScopedResourcePathUtility.IsForeignScopedPath(handlePath))
            return RejectRegistration(address, ownerId, scope, handlePath, "foreign private path");

        if (!ObjectScopedResourcePathUtility.IsObjectScopedPath(handlePath))
            return scope.MatchesPath(handlePath) || RejectRegistration(address, ownerId, scope, handlePath, "path mismatch");

        if (!ObjectScopedResourcePathUtility.TryParse(handlePath, out var scopedPath))
            return RejectRegistration(address, ownerId, scope, handlePath, "malformed private path");

        if (scope.ResourceScopeId != 0 && scope.ResourceScopeId != scopedPath.ResourceScopeId)
            return RejectRegistration(address, ownerId, scope, handlePath, "generation mismatch");

        if (!_collectionStore.TryGetCollectionByResourceScopeId(scopedPath.ResourceScopeId, out var collection)
            || !scope.MatchesCollection(collection.CollectionId))
            return RejectRegistration(address, ownerId, scope, handlePath, "collection unavailable or mismatched");

        if (scope.ResourceScopeId == 0)
            scope = ObjectResourceScope.FromCollection(collection, scope.ResolvedPath);

        if (!scope.MatchesPath(scopedPath))
            return RejectRegistration(address, ownerId, scope, handlePath, "path mismatch");

        return true;
    }

    private bool RejectRegistration(nint address, Guid ownerId, ObjectResourceScope scope, string nativePath, string reason)
    {
        ObjectResourceLog.Write(() => _logger.LogWarning("object resource registration rejected; reason={Reason}; address=0x{Address:X}; owner={OwnerId}; collection={CollectionId}; generation={ResourceScopeId}; path={Path}; nativePath={NativePath}",
            reason, (ulong)address, ownerId, scope.ResourceCollectionId, scope.ResourceScopeId, scope.ResolvedPath, nativePath));
        return false;
    }

    private bool TryRetainScope(TrackedResourceScopes trackedScopes, ObjectResourceScope scope, out ObjectResourceScope retainedScope)
    {
        retainedScope = default;
        long resourceScopeId = scope.ResourceScopeId;

        if (resourceScopeId == 0)
        {
            // root registration follows the generation already returned by the native loader
            foreach (var redirected in trackedScopes.RedirectedScopes)
            {
                if (!scope.MatchesResource(redirected))
                    continue;

                if (resourceScopeId != 0 && resourceScopeId != redirected.ResourceScopeId)
                    return false;

                resourceScopeId = redirected.ResourceScopeId;
            }

            if (resourceScopeId == 0 && _loadScope.TryReadActiveCollection(out var active) && scope.MatchesCollection(active.CollectionId))
                resourceScopeId = active.ResourceScopeId;
        }

        bool acquired = !trackedScopes.Leases.TryGetValue(resourceScopeId, out var lease);
        if (acquired)
        {
            lease = resourceScopeId == 0
                ? _collectionStore.AcquireCollection(scope.ResourceCollectionId)
                : _collectionStore.AcquireResourceScope(resourceScopeId);
        }

        if (lease == null)
            return false;

        if (!scope.MatchesCollection(lease.Snapshot.CollectionId))
        {
            if (acquired)
                lease.Dispose();

            return false;
        }

        resourceScopeId = lease.Snapshot.ResourceScopeId;
        if (acquired && !trackedScopes.Leases.TryAdd(resourceScopeId, lease))
            lease.Dispose();

        retainedScope = scope.ResourceScopeId == resourceScopeId
            ? scope
            : new ObjectResourceScope(scope.ResourceCollectionId, scope.ResolvedPath, resourceScopeId);
        return true;
    }

    private bool TryGetScope(
        Dictionary<nint, TrackedResourceScopes> scopesByAddress,
        nint address,
        out ObjectResourceScope scope,
        out bool isTracked)
    {
        scope = default;
        lock (_lock)
        {
            isTracked = scopesByAddress.TryGetValue(address, out TrackedResourceScopes? trackedScopes);
            if (!isTracked)
            {
                return false;
            }

            return trackedScopes!.TryResolve(out scope);
        }
    }

    public bool RemoveRootScope(ObjectResourceRegistrationKind kind, nint address, Guid ownerId)
    {
        if (address == nint.Zero || ownerId == Guid.Empty)
        {
            return false;
        }

        using ObjectResourceLog.WriteScope logWrites = ObjectResourceLog.DeferWrites();
        lock (_lock)
        {
            var scopesByAddress = ScopesFor(kind);
            if (!scopesByAddress.TryGetValue(address, out TrackedResourceScopes? trackedScopes))
            {
                return false;
            }

            if (!trackedScopes.RootScopes.Remove(ownerId, out ObjectResourceScope scope))
                return false;

            LogRegistration("removed", kind, address, ownerId, scope);
            trackedScopes.ReleaseIfUnused(scope.ResourceScopeId);
            RemoveAddressIfEmpty(scopesByAddress, address, trackedScopes);
            return true;
        }
    }

    private bool RemoveTrackedScope(ObjectResourceRegistrationKind kind, nint address, string reason)
    {
        if (address == nint.Zero)
        {
            return false;
        }

        using ObjectResourceLog.WriteScope logWrites = ObjectResourceLog.DeferWrites();
        lock (_lock)
        {
            if (!ScopesFor(kind).Remove(address, out TrackedResourceScopes? trackedScopes))
            {
                return false;
            }

            int rootCount = trackedScopes.RootScopes.Count;
            int redirectCount = trackedScopes.RedirectedScopes.Count;
            string generations = string.Join(",", trackedScopes.Leases.Keys);
            ObjectResourceLog.Write(() => _logger.LogDebug("object resource tracking removed; reason={Reason}; kind={Kind}; address=0x{Address:X}; roots={RootCount}; redirects={RedirectCount}; generations={Generations}",
                reason, kind == ObjectResourceRegistrationKind.Handle ? "handle" : "instance", (ulong)address, rootCount, redirectCount, generations));
            trackedScopes.Dispose();
            return true;
        }
    }

    private static void RemoveAddressIfEmpty(
        Dictionary<nint, TrackedResourceScopes> scopesByAddress,
        nint address,
        TrackedResourceScopes trackedScopes)
    {
        if (trackedScopes.RootScopes.Count == 0 && trackedScopes.RedirectedScopes.Count == 0)
        {
            scopesByAddress.Remove(address);
        }
    }

    private static TrackedResourceScopes GetOrAddTrackedScopes(
        Dictionary<nint, TrackedResourceScopes> scopesByAddress,
        nint address)
    {
        if (scopesByAddress.TryGetValue(address, out TrackedResourceScopes? trackedScopes))
        {
            return trackedScopes;
        }

        trackedScopes = new TrackedResourceScopes();
        scopesByAddress.Add(address, trackedScopes);
        return trackedScopes;
    }

    private static void ValidateArguments(nint address, ObjectResourceScope scope)
    {
        if (address == nint.Zero)
        {
            throw new ArgumentException("resource scope address must not be zero", nameof(address));
        }

        if (!scope.IsScoped || string.IsNullOrEmpty(scope.ResolvedPath))
        {
            throw new ArgumentException("tracked resource scope must include a generation or collection id and a resolved path", nameof(scope));
        }
    }

    private void LogRegistration(string action, ObjectResourceRegistrationKind kind, nint address, Guid ownerId, ObjectResourceScope scope)
        => ObjectResourceLog.Write(() => _logger.LogDebug("object resource registration {Action}; kind={Kind}; address=0x{Address:X}; owner={OwnerId}; collection={CollectionId}; generation={ResourceScopeId}; path={Path}",
            action, kind switch
            {
                ObjectResourceRegistrationKind.Instance => "root instance",
                _ when ownerId == Guid.Empty => "handle",
                _ => "root handle",
            }, (ulong)address, ownerId, scope.ResourceCollectionId, scope.ResourceScopeId, scope.ResolvedPath));

    private void LogScopeConflict(nint address, TrackedResourceScopes scopes)
    {
        if (scopes.RootScopes.Count + scopes.RedirectedScopes.Count > 0)
        {
            string roots = string.Join("; ", scopes.RootScopes);
            string redirects = string.Join("; ", scopes.RedirectedScopes);
            ObjectResourceLog.Write(() => _logger.LogWarning("object resource ownership conflict; address=0x{Address:X}; roots={RootScopes}; redirects={RedirectedScopes}",
                (ulong)address, roots, redirects));
        }
    }
}
