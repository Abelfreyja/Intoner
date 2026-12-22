using MessagePack;

namespace Intoner.Objects.Api;

internal enum ObjectTransferKind
{
    SceneObjects = 1,
    Transform = 2,
    ObjectLibrary = 3,
    SceneWithEnvironments = 4,
    ObjectLibraryWithEnvironments = 5,
}

internal enum ObjectTransformPart
{
    Position = 1,
    Rotation = 2,
    Scale = 3,
}

[MessagePackObject(AllowPrivate = true)]
internal sealed record ObjectTransferDocument(
    [property: Key(0)] ObjectTransferKind Kind,
    [property: Key(1)] SceneObjectTransfer? SceneObjects = null,
    [property: Key(2)] ObjectLibraryTransfer? ObjectLibrary = null,
    [property: Key(3)] ObjectTransformValue? Transform = null);

[MessagePackObject(AllowPrivate = true)]
internal sealed record SceneObjectTransfer(
    [property: Key(0)] PersistentObjectSet Content,
    [property: Key(1)] string? FolderName = null,
    [property: Key(2)] IReadOnlyList<EnvironmentTransfer>? Environments = null);

[MessagePackObject(AllowPrivate = true)]
internal sealed record EnvironmentTransfer(
    [property: Key(0)] WorldEnvironment Preset,
    [property: Key(1)] string FolderPath,
    [property: Key(2)] bool Locked,
    [property: Key(3)] DisabledEnvironmentTransfer? DisabledOverrides = null,
    [property: Key(4)] string? RowColor = null);

[MessagePackObject(AllowPrivate = true)]
internal sealed record DisabledEnvironmentTransfer(
    [property: Key(0)] int? MinuteOfDay,
    [property: Key(1)] byte? WeatherId,
    [property: Key(2)] WorldEnvironmentAppearance? Appearance);

internal enum ObjectLibraryTransferKind
{
    Folder = 1,
    Prefab = 2,
}

[MessagePackObject(AllowPrivate = true)]
internal sealed record ObjectLibraryTransfer(
    [property: Key(0)] Guid RootGroupId,
    [property: Key(1)] IReadOnlyList<ObjectLibraryTransferGroup> Groups,
    [property: Key(2)] IReadOnlyList<ObjectLibraryTransferEntry> Entries);

[MessagePackObject(AllowPrivate = true)]
internal sealed record ObjectLibraryTransferGroup(
    [property: Key(0)] Guid Id,
    [property: Key(1)] ObjectLibraryTransferKind Kind,
    [property: Key(2)] string Name,
    [property: Key(3)] Guid? ParentFolderId,
    [property: Key(4)] string Color,
    [property: Key(5)] ObjectLocationData? CapturedIn,
    [property: Key(6)] IReadOnlyList<Guid> EntryIds);

[MessagePackObject(AllowPrivate = true)]
internal sealed record ObjectLibraryTransferEntry(
    [property: Key(0)] Guid Id,
    [property: Key(1)] string Name,
    [property: Key(2)] WorldObjectKind? Kind = null,
    [property: Key(3)] bool? Visible = null,
    [property: Key(4)] ObjectVector3? Scale = null,
    [property: Key(5)] WorldObjectModelData? Model = null,
    [property: Key(6)] WorldObjectTransform? WorldTransform = null,
    [property: Key(7)] Guid? AttachmentParentEntryId = null,
    [property: Key(8)] Guid? FolderId = null,
    [property: Key(9)] EnvironmentTransfer? Environment = null);

[MessagePackObject(AllowPrivate = true)]
internal sealed record ObjectTransformValue(
    [property: Key(0)] ObjectTransformPart Part,
    [property: Key(1)] ObjectVector3 Value);
