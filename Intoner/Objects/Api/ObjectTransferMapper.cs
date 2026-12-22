using Intoner.Objects.Models;
using Intoner.Objects.Utils;
using Intoner.Scene;
using System.Collections.Immutable;

namespace Intoner.Objects.Api;

internal enum ObjectPasteDestinationKind
{
    KeepOrganization,
    Ungrouped,
    Folder,
}

internal readonly record struct ObjectPasteDestination(ObjectPasteDestinationKind Kind, string FolderPath = "")
{
    public static ObjectPasteDestination KeepOrganization { get; } = new(ObjectPasteDestinationKind.KeepOrganization);
    public static ObjectPasteDestination Ungrouped { get; } = new(ObjectPasteDestinationKind.Ungrouped);

    public static ObjectPasteDestination Folder(string folderPath)
        => new(ObjectPasteDestinationKind.Folder, folderPath);

    public bool TryResolve(string? folderName, IEnumerable<string> paths, IReadOnlyDictionary<string, string> colors,
        IReadOnlyList<string> existingFolders, out IReadOnlyList<ObjectFolderSnapshot> folders, out Func<string, string> map)
    {
        folders = [];
        map = static path => path;
        string target = Kind == ObjectPasteDestinationKind.Folder ? ObjectFolderUtility.SanitizeFolderPath(FolderPath) : string.Empty;
        if (Kind == ObjectPasteDestinationKind.Folder && target.Length == 0)
            return false;

        if (folderName is null)
        {
            if (Kind == ObjectPasteDestinationKind.KeepOrganization)
                folders = ObjectFolderUtility.FromFolderColorMap(paths, colors);
            else
            {
                if (Kind is not (ObjectPasteDestinationKind.Folder or ObjectPasteDestinationKind.Ungrouped))
                    return false;
                map = _ => target;
                if (target.Length > 0)
                    folders = [new(target)];
            }
            return true;
        }

        string root = ObjectFolderUtility.SanitizeFolderPath(folderName);
        if (root.Length == 0 || paths.Any(path => !ObjectFolderUtility.IsSameOrDescendant(path, root)))
            return false;
        string preferred = Kind switch
        {
            ObjectPasteDestinationKind.KeepOrganization => root,
            ObjectPasteDestinationKind.Ungrouped => ObjectFolderUtility.GetFolderName(root),
            ObjectPasteDestinationKind.Folder => ObjectFolderUtility.CombineFolderPath(target, ObjectFolderUtility.GetFolderName(root)),
            _ => string.Empty,
        };
        string nextRoot = ObjectFolderUtility.ResolveAvailableFolderPath(preferred, existingFolders);
        if (nextRoot.Length == 0)
            return false;

        string Rebase(string path) => ObjectFolderUtility.RebaseFolderPath(path, root, nextRoot);
        map = Rebase;
        folders = ObjectFolderUtility.OrderFolderEntries(ObjectFolderUtility.FromFolderColorMap(paths.Append(root), colors)
            .Select(folder => folder with { Path = Rebase(folder.Path) }));
        return true;
    }
}

internal sealed record ObjectTransferImport(bool IsFolderTransfer) : ObjectSceneContent;

/// <summary> maps scene object transfers and persistent snapshots </summary>
internal static class ObjectTransferMapper
{
    public static bool TryCreateDocument(
        IReadOnlyList<SceneItemSnapshot> snapshots,
        IReadOnlyList<ObjectFolderSnapshot> folders,
        out ObjectTransferDocument document)
        => TryCreateDocument(snapshots, folders, null, null, out document);

    public static bool TryCreateEnvironmentsDocument(
        IReadOnlyList<SceneEnvironment> environments,
        out ObjectTransferDocument document)
    {
        document = null!;

        if (environments.Count is 0 or > ObjectTransferCodec.MaximumObjectCount)
            return false;

        HashSet<Guid> ids = new(environments.Count);
        EnvironmentTransfer[] entries = new EnvironmentTransfer[environments.Count];
        for (int index = 0; index < entries.Length; ++index)
        {
            SceneEnvironment entry = environments[index];

            if (entry.Id == Guid.Empty)
                return false;

            Guid id = entry.ReserveId(ids);
            entries[index] = ToEnvironmentTransfer(id == entry.Id ? entry : entry with { Id = id });
        }

        return TryCreateDocument([], [], null, entries, out document);
    }

    public static bool TryCreateFolderDocument(
        IReadOnlyList<SceneItemSnapshot> snapshots,
        string folderPath,
        IReadOnlyList<ObjectFolderSnapshot> folders,
        out ObjectTransferDocument document,
        IReadOnlyList<SceneEnvironment>? environments = null)
    {
        string normalizedFolder = ObjectFolderUtility.SanitizeFolderPath(folderPath);
        if (normalizedFolder.Length == 0
            || snapshots.Any(snapshot => snapshot is not ObjectSceneItemSnapshot item || !ObjectFolderUtility.IsSameOrDescendant(
                item.FolderPath,
                normalizedFolder)))
        {
            document = null!;
            return false;
        }

        return TryCreateDocument(
            snapshots,
            folders.Where(folder => ObjectFolderUtility.IsSameOrDescendant(folder.Path, normalizedFolder))
                .Append(new ObjectFolderSnapshot(normalizedFolder)),
            normalizedFolder,
            environments is null ? null : ObjectFolderUtility.EnvironmentsInFolder(environments, normalizedFolder).Select(ToEnvironmentTransfer).ToArray(),
            out document);
    }

    internal readonly record struct SceneContents(SceneObjectTransfer Source, IReadOnlyList<ObjectSnapshot> Objects,
        IReadOnlyList<SceneGroupSnapshot> Groups, ImmutableArray<SceneEnvironment> Environments);

    internal static bool TryReadScene(ObjectTransferDocument document, Guid? layoutId, out SceneContents contents)
    {
        contents = default;

        if (document is not
            {
                Kind: ObjectTransferKind.SceneObjects or ObjectTransferKind.SceneWithEnvironments,
                SceneObjects: { } candidate,
                ObjectLibrary: null,
                Transform: null,
            }
            || candidate.Content is not { Objects: { } objects, Groups: { } sourceGroups, Folders: { } folders, FolderColors: { } colors })
        {
            return false;
        }

        int environmentCount = candidate.Environments?.Count ?? 0;
        long memberCount = (long)objects.Count + sourceGroups.Count + environmentCount;

        if ((document.Kind == ObjectTransferKind.SceneWithEnvironments) != (environmentCount > 0)
            || memberCount > ObjectTransferCodec.MaximumObjectCount
            || memberCount == 0 && candidate.FolderName is null
            || folders.Count > ObjectTransferCodec.MaximumObjectCount
            || colors.Count > ObjectTransferCodec.MaximumObjectCount
            || !TryReadEnvironments(candidate.Environments, out ImmutableArray<SceneEnvironment> environments)
            || !ObjectApiMapper.TryToPersistentSet(candidate.Content, layoutId, out List<ObjectSnapshot> snapshots, out _, out List<SceneGroupSnapshot> groups))
        {
            return false;
        }

        contents = new(candidate, snapshots, groups, environments);
        return true;
    }

    public static bool TryPrepareImport(
        ObjectTransferDocument document,
        SceneCreationContext createdIn,
        Guid? layoutId,
        IReadOnlyList<string> existingFolders,
        ObjectPasteDestination destination,
        out ObjectTransferImport import)
    {
        import = null!;

        if (!TryReadScene(document, layoutId, out SceneContents contents)
            || !contents.Environments.IsEmpty && !createdIn.IsAssigned
            || !ObjectSnapshotUtility.TryCopyWithNewIds(contents.Objects, contents.Groups,
                out List<ObjectSnapshot> snapshots, out List<SceneGroupSnapshot> groups))
        {
            return false;
        }

        DateTime createdAtUtc = DateTime.UtcNow;
        PersistentObjectSet source = contents.Source.Content;
        IEnumerable<string> paths = source.Folders.Concat(snapshots.Select(item => item.FolderPath))
            .Concat(groups.Select(group => group.FolderPath)).Concat(contents.Environments.Select(entry => entry.FolderPath));

        if (!destination.TryResolve(contents.Source.FolderName, paths, source.FolderColors, existingFolders, out var folders, out var map))
            return false;

        for (int i = 0; i < snapshots.Count; ++i)
            snapshots[i] = snapshots[i] with { CreatedAtUtc = createdAtUtc, CreatedIn = createdIn, FolderPath = map(snapshots[i].FolderPath) };
        for (int i = 0; i < groups.Count; ++i)
            groups[i] = groups[i] with { CreatedAtUtc = createdAtUtc, CreatedIn = createdIn, FolderPath = map(groups[i].FolderPath) };
        if (!SceneGroupUtility.TryValidateOwner(layoutId, snapshots, groups, out _))
            return false;

        import = new(contents.Source.FolderName is not null)
        {
            Objects = snapshots,
            Folders = folders,
            Groups = groups,
            Environments = contents.Environments.Select(entry => entry.CopyTo(createdIn, map(entry.FolderPath))).ToImmutableArray(),
        };
        return true;
    }

    private static bool TryReadEnvironments(
        IReadOnlyList<EnvironmentTransfer>? transfers,
        out ImmutableArray<SceneEnvironment> environments)
    {
        environments = [];

        return transfers is null || ObjectApiMapper.TryMapEnvironments(transfers, ToSceneEnvironment, out var entries)
            && SceneEnvironment.TryNormalizeEntries(entries, out environments);
    }

    internal static SceneEnvironment? ToSceneEnvironment(EnvironmentTransfer? transfer)
    {
        if (transfer?.FolderPath is null || ObjectApiMapper.ToSceneEnvironment(transfer.Preset) is not { } entry)
            return null;

        return entry with
        {
            FolderPath = transfer.FolderPath,
            Locked = transfer.Locked,
            RowColor = transfer.RowColor,
            DisabledOverrides = transfer.DisabledOverrides is { } saved ? new()
            {
                MinuteOfDay = saved.MinuteOfDay,
                WeatherId = saved.WeatherId,
                Appearance = EnvironmentAppearanceMapper.FromApi(saved.Appearance),
            } : null,
        };
    }

    internal static EnvironmentTransfer ToEnvironmentTransfer(SceneEnvironment entry)
    {
        DisabledEnvironmentOverrides? disabled = entry.DisabledOverrides;
        return new EnvironmentTransfer(ObjectApiMapper.ToWorldEnvironment(entry), entry.FolderPath, entry.Locked,
            disabled is null ? null : new DisabledEnvironmentTransfer(disabled.MinuteOfDay, disabled.WeatherId,
                EnvironmentAppearanceMapper.ToApi(disabled.Appearance)), entry.RowColor);
    }

    private static bool TryCreateDocument(
        IReadOnlyList<SceneItemSnapshot> snapshots,
        IEnumerable<ObjectFolderSnapshot> folders,
        string? folderName,
        EnvironmentTransfer[]? environments,
        out ObjectTransferDocument document)
    {
        document = null!;
        if (environments is { Length: 0 })
            environments = null;

        long count = (long)snapshots.Count + (environments?.Length ?? 0);
        if (count > ObjectTransferCodec.MaximumObjectCount || (folderName is null && count == 0))
        {
            return false;
        }

        List<SceneGroupSnapshot> groups = snapshots.OfType<SceneGroupSnapshot>().ToList();
        HashSet<Guid> groupIds = groups.Select(static group => group.Id).ToHashSet();
        List<ObjectSnapshot> objects = snapshots.OfType<ObjectSnapshot>().Select(snapshot =>
            snapshot.GroupId is Guid id && !groupIds.Contains(id) ? snapshot with { GroupId = null } : snapshot).ToList();
        if (objects.Count + groups.Count != snapshots.Count)
            return false;
        HashSet<Guid> objectIds = new(snapshots.Count);
        foreach (SceneItemSnapshot snapshot in snapshots)
        {
            if (snapshot.Id == Guid.Empty
                || !objectIds.Add(snapshot.Id)
                || snapshot.Transform is null || !snapshot.Transform.IsFinite())
            {
                return false;
            }
        }

        IReadOnlyList<ObjectFolderSnapshot> orderedFolders = ObjectFolderUtility.OrderFolderEntries(
            folders.Concat(snapshots.Select(static snapshot => new ObjectFolderSnapshot(ObjectFolderUtility.GetItemFolderPath(snapshot)))));
        document = new ObjectTransferDocument(
            environments is null ? ObjectTransferKind.SceneObjects : ObjectTransferKind.SceneWithEnvironments,
            SceneObjects: new SceneObjectTransfer(ObjectApiMapper.ToPersistentSet(objects, orderedFolders, groups), folderName, environments));
        return true;
    }
}
