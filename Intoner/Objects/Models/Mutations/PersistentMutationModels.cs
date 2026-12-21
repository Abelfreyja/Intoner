using System.Runtime.InteropServices;

namespace Intoner.Objects.Models;

[StructLayout(LayoutKind.Auto)]
internal readonly record struct ObjectRevisionSnapshot(
    long SceneRevision,
    long PersistentSceneRevision,
    long SavedLayoutsRevision);

internal enum PersistentMutationStatus
{
    Success = 0,
    InvalidRequest = 1,
    NotFound = 2,
    Conflict = 3,
    StorageFailed = 4,
    RecoveryRequired = 5,
    RuntimeApplyFailed = 6,
}

internal readonly record struct PersistentMutationResult(
    PersistentMutationStatus Status,
    bool IsAccepted,
    Guid? EntityId = null,
    string Message = "",
    ObjectRevisionSnapshot? Revisions = null)
{
    public bool IsSuccess
        => Status == PersistentMutationStatus.Success;

    public static PersistentMutationResult? CheckRevision(long expected, long current, string? name = null)
    {
        if (expected <= 0)
            return Failed(PersistentMutationStatus.InvalidRequest, $"expected {name ?? "revision"} must be positive");

        return expected == current ? null : Failed(PersistentMutationStatus.Conflict, $"{name ?? "persistent scene revision"} has changed");
    }

    public static PersistentMutationResult Success(Guid? entityId = null)
        => new(PersistentMutationStatus.Success, true, entityId);

    public static PersistentMutationResult Failed(PersistentMutationStatus status, string message)
        => new(status, false, null, message);

    public static PersistentMutationResult AcceptedRuntimeFailure(Guid? entityId, string message)
        => new(PersistentMutationStatus.RuntimeApplyFailed, true, entityId, message);
}
