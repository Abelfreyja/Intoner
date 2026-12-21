using Intoner.Objects.Utils;
using Intoner.Scene;
using System.Collections.Immutable;

namespace Intoner.Objects.Models;

/// <summary> scene contents by layout, with Guid.Empty reserved for unassigned </summary>
internal sealed class SceneContentState(OrderedDictionary<Guid, ObjectSceneContent> owners)
{
    public static readonly SceneContentState Empty = new([]);

    public ObjectSceneContent this[Guid? owner]
        => owners.GetValueOrDefault(owner.GetValueOrDefault()) ?? ObjectSceneContent.Empty;

    public IEnumerable<Guid?> GetOwners()
        => owners.Keys.Select(static id => id == Guid.Empty ? (Guid?)null : id);

    public bool ContainsOwner(Guid? owner)
        => owners.ContainsKey(owner.GetValueOrDefault());

    public SceneContentState WithOwner(Guid? owner, ObjectSceneContent content)
        => new(new OrderedDictionary<Guid, ObjectSceneContent>(owners) { [owner.GetValueOrDefault()] = content });

    public SceneContentState WithOwners(IEnumerable<(Guid? Owner, ObjectSceneContent Content)> updates)
    {
        OrderedDictionary<Guid, ObjectSceneContent>? copy = null;
        foreach (var (owner, content) in updates)
        {
            copy ??= new(owners);
            copy[owner.GetValueOrDefault()] = content;
        }

        return copy is null ? this : new(copy);
    }
}

internal readonly record struct SceneLayoutEdits(IReadOnlyList<SceneLayoutChange> Changes, bool Forward = true)
{
    public SceneLayoutEdits Reverse() => new(Changes, !Forward);
}

internal abstract class SceneLayoutChange(Guid? layoutId)
{
    internal Guid? LayoutId { get; } = layoutId;

    internal abstract string ConflictMessage { get; }

    internal abstract ObjectSceneContent? Resolve(ObjectSceneContent current, bool forward, bool validateOnly);

    public static IReadOnlyList<SceneLayoutChange> Between(SceneContentState before, SceneContentState after)
    {
        List<SceneLayoutChange> changes = [];
        foreach (Guid? owner in after.GetOwners())
        {
            var current = before[owner];
            var next = after[owner];

            if (ReferenceEquals(current, next))
                continue;

            if (!SceneContentSection.Items.Matches(current, next))
                throw new ArgumentException("Supply object and group changes through SceneEdit.ItemChanges.", nameof(after));

            foreach (var section in SceneContentSection.LayoutEntries)
            {
                if (section.CreateEdit(owner, current, next) is { } change)
                    changes.Add(change);
            }
        }

        return changes;
    }
}

/// <summary> defines which contents a layout edit or a workspace operation owns </summary>
internal abstract class SceneContentSection
{
    internal static readonly SceneContentSection Items = new SceneItemSection();
    internal static readonly ImmutableArray<SceneLayoutSection> LayoutEntries = [new FolderSection(), new EnvironmentSection()];
    internal static readonly ImmutableArray<SceneContentSection> All = [Items, .. LayoutEntries];

    internal abstract bool Matches(ObjectSceneContent left, ObjectSceneContent right);
    internal abstract T Copy<T>(ObjectSceneContent source, T target) where T : ObjectSceneContent;
}

internal abstract class SceneLayoutSection : SceneContentSection
{
    internal abstract ObjectSceneContent Append(ObjectSceneContent current, ObjectSceneContent incoming);
    internal abstract SceneLayoutChange? CreateEdit(Guid? owner, ObjectSceneContent before, ObjectSceneContent after);
}

internal sealed class SceneItemSection : SceneContentSection
{
    internal override bool Matches(ObjectSceneContent left, ObjectSceneContent right)
        => SceneItemHistoryChanges.ItemsMatch(left.Objects, right.Objects)
        && SceneItemHistoryChanges.ItemsMatch(left.Groups, right.Groups);

    internal override T Copy<T>(ObjectSceneContent source, T target)
        => target with { Objects = source.Objects, Groups = source.Groups };
}

internal sealed class FolderSection : SceneLayoutSection
{
    internal override bool Matches(ObjectSceneContent left, ObjectSceneContent right)
        => ObjectFolderUtility.FolderEntriesMatch(left.Folders, right.Folders);

    internal override T Copy<T>(ObjectSceneContent source, T target)
        => target with { Folders = source.Folders };

    internal override ObjectSceneContent Append(ObjectSceneContent current, ObjectSceneContent incoming)
        => current.AddFolders(incoming.Folders);

    internal override SceneLayoutChange? CreateEdit(Guid? owner, ObjectSceneContent before, ObjectSceneContent after)
        => Matches(before, after) ? null : new FolderChange(owner, before.Folders, after.Folders);
}

internal sealed class FolderChange(Guid? layoutId, IReadOnlyList<ObjectFolderSnapshot> before, IReadOnlyList<ObjectFolderSnapshot> after)
    : SceneLayoutChange(layoutId)
{
    internal override string ConflictMessage => "The folders changed externally or their layout was removed.";

    internal override ObjectSceneContent? Resolve(ObjectSceneContent current, bool forward, bool validateOnly)
    {
        var (expected, replacement) = forward ? (before, after) : (after, before);

        if (!ObjectFolderUtility.FolderEntriesMatch(current.Folders, expected))
            return null;

        return validateOnly ? current : current with { Folders = replacement };
    }
}
