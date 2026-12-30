using Dalamud.Interface;
using Intoner.Displays;
using Intoner.Objects.Catalog;
using Intoner.Objects.Models;
using Intoner.Objects.UI.Components;
using Intoner.Objects.UI.Services;
using Intoner.Objects.Utils;
using Intoner.Scene;
using System.Collections.Immutable;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Intoner.Objects.UI;

internal readonly record struct SceneListSource(EditorSceneState.EditorSceneData Scene)
{
    public long SavedLayoutsRevision { get; init; }
    public string Filter { get; init; } = string.Empty;
    public ObjectKind? KindFilter { get; init; }
    public Vector4 Accent { get; init; }
    public Vector4 DisabledText { get; init; }

    public bool CanReuse(SceneListSource next)
    {
        if (this with { Scene = next.Scene } != next)
            return false;

        if (Scene == next.Scene)
            return true;

        if (Scene.PersistentRevision != next.Scene.PersistentRevision || Scene.Objects != next.Scene.Objects
            || Scene.Displays != next.Scene.Displays || Scene.Groups != next.Scene.Groups
            || !Scene.ActiveObjectIds.SetEquals(next.Scene.ActiveObjectIds))
            return false;

        for (int i = 0; i < Scene.Groups.Items.Count; ++i)
        {
            Guid id = Scene.Groups.Items[i].Id;
            if (Scene.ActiveItemLookup.ContainsKey(id) != next.Scene.ActiveItemLookup.ContainsKey(id))
                return false;
        }

        return true;
    }
}

[StructLayout(LayoutKind.Auto)]
internal readonly record struct SceneListItem(SceneItemSnapshot? Snapshot, SceneItemPresentation.EnvironmentRow? Environment);

internal sealed record PlacedTreeNode(
    Guid? LayoutId,
    string FolderKey,
    string DisplayLabel,
    string ColorValue,
    IReadOnlyList<ObjectSnapshot> AllObjects,
    IReadOnlyList<SceneListItem> VisibleItems,
    IReadOnlyList<PlacedTreeNode> Children)
{
    public required string Id { get; init; }
    public SceneListRow.Status? Status { get; init; }
    public required string RowId { get; init; }
    public bool AllVisible { get; init; }
    public bool AllLocked { get; init; }
    public int EnvironmentCount { get; init; }
    public int MemberCount => AllObjects.Count + EnvironmentCount;
    public bool HasLockedEnvironment { get; init; }
    public string Detail { get; init; } = string.Empty;
    public SceneGroupSnapshot? SceneGroup { get; init; }
    public Vector4 Accent => SceneGroup is null ? EditorColors.FolderAccent(ColorValue) : EditorColors.GroupAccent;
    public IReadOnlyList<SceneGroupSnapshot> Groups { get; init; } = [];
    public IReadOnlyList<SceneItemSnapshot> GetActionItems() => Groups.Count == 0 ? AllObjects : [.. AllObjects, .. Groups];
    public SceneListRow.FolderAction[] Actions { get; init; } = [];
}

internal sealed record SceneListState(
    Guid? LayoutId,
    EditorTabBar.Tab Header,
    IReadOnlyList<SceneListItem> RootItems,
    IReadOnlyList<PlacedTreeNode> RootNodes,
    IEnumerable<SceneItemSnapshot> SelectionRoots,
    ImmutableArray<SceneEnvironment> Environments)
{
    public Vector4 Accent => Header.Accent ?? ThemeColors.AccentPrimary;
    public int Count { get; init; }
    public bool HasClearableItems { get; init; }
    public bool HasVisibleItems => RootItems.Count > 0 || RootNodes.Count > 0;
    public IReadOnlyList<ObjectCatalogFilterCount> KindCounts { get; init; } = [];
    public IReadOnlyList<EditorBadge> Badges { get; init; } = [];
}

internal sealed class SceneListBuilder(SceneListSource source)
{
    private readonly ILookup<Guid?, ObjectSnapshot> _objects = source.Scene.Objects.ToLookup(static item => item.LayoutId);
    private readonly ILookup<Guid?, SceneGroupSnapshot> _groups = source.Scene.Groups.Items.ToLookup(static item => item.LayoutId);

    private readonly struct FolderContents
    {
        public readonly List<ObjectSnapshot>     Objects;
        public readonly List<SceneGroupSnapshot> Groups;
        public readonly int                      EnvironmentCount;
        public readonly bool                     HasLockedEnvironment;

        public PlacedTreeNode? Row { get; init; }

        public FolderContents(
            IEnumerable<ObjectSnapshot> objects,
            IEnumerable<SceneGroupSnapshot> groups,
            IEnumerable<SceneEnvironment> environments,
            IReadOnlyList<FolderContents> children)
        {
            EnvironmentCount     = 0;
            HasLockedEnvironment = false;
            Objects              = [.. objects];
            Groups               = [.. groups];

            foreach (var entry in environments)
            {
                ++EnvironmentCount;
                HasLockedEnvironment |= entry.Locked;
            }

            foreach (var child in children)
            {
                Objects.AddRange(child.Objects);
                Groups.AddRange(child.Groups);
                EnvironmentCount += child.EnvironmentCount;
                HasLockedEnvironment |= child.HasLockedEnvironment;
            }
        }

        public bool HasItems => Objects.Count + Groups.Count > 0;
        public bool AllVisible => HasItems && Objects.TrueForAll(static item => item.Visible) && Groups.TrueForAll(static group => group.Visible);
        public bool AllLocked => HasItems && Objects.TrueForAll(static item => item.Locked) && Groups.TrueForAll(static group => group.Locked);
    }

    private readonly HashSet<string> _containerIds = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlySet<string> ContainerIds => _containerIds;
    public string[] SearchTokens { get; } = SearchTermUtility.BuildSearchTokens(source.Filter);

    public SceneListState Build(ObjectLayoutSnapshot? layout, IReadOnlyList<ObjectFolderSnapshot> folders,
        ImmutableArray<SceneEnvironment> environments,
        IEnumerable<SceneItemPresentation.EnvironmentRow> environmentRows)
    {
        Guid? layoutId = layout?.Id;
        ObjectSnapshot[] objects = _objects[layoutId].ToArray();
        var groupsByFolder = _groups[layoutId].ToLookup(static group => group.FolderPath, StringComparer.OrdinalIgnoreCase);
        bool hasGroups = _groups.Contains(layoutId);
        IReadOnlyList<DisplaySnapshot> displays = layoutId is null ? source.Scene.Displays : [];

        ILookup<string, SceneItemPresentation.EnvironmentRow> environmentRowsByFolder =
            environmentRows.ToLookup(static row => row.Environment.FolderPath, StringComparer.OrdinalIgnoreCase);
        var rootItems = objects
            .Where(static snapshot => !snapshot.GroupId.HasValue)
            .Where(static snapshot => string.IsNullOrWhiteSpace(snapshot.FolderPath))
            .Where(snapshot => Matches(snapshot, false))
            .Cast<SceneItemSnapshot>()
            .Concat(source.KindFilter.HasValue ? [] : SceneItemPresentation.FilterDisplays(displays, SearchTokens))
            .OrderBy(static snapshot => snapshot.CreatedAtUtc)
            .Select(static item => new SceneListItem(item, null))
            .Concat(EnvironmentRows(string.Empty))
            .ToArray();
        int count = objects.Length + displays.Count + environments.Length;
        EditorBadge countBadge = EditorBadge.Count(null, count, "item", "items", ThemeColors.TextDisabled);
        var objectIcon = EditorBadge.IconOnly(FontAwesomeIcon.Cubes, "Placed objects", string.Empty);
        var objectCount = EditorBadge.Label(objects.Length.ToString(), color: ThemeColors.TextDisabled);
        EditorBadge[] badges = environments.IsEmpty
            ? [objectIcon, objectCount]
            : [objectIcon, objectCount,
                EditorBadge.IconOnly(SceneEnvironmentControls.Icon, "Environment entries", string.Empty),
                EditorBadge.Label(environments.Length.ToString(), color: ThemeColors.TextDisabled)];
        var header = new EditorTabBar.Tab(layoutId?.ToString("N") ?? "standalone",
            layout is null ? FontAwesomeIcon.Cubes : FontAwesomeIcon.LayerGroup,
            layout?.Name ?? ObjectDestinationMenu.UnassignedLabel, count.ToString(), Badges: badges,
            Accent: layout is null ? ThemeColors.AccentRose : ColorUtility.ParseHexColor(layout.RowColor));
        var roots = SceneItemSelection.Roots(objects, _groups[layoutId]).Concat(displays);
        return new SceneListState(layoutId, header, rootItems, BuildRoots(), roots, environments)
        {
            Count = count,
            HasClearableItems = objects.Length > 0 || hasGroups || environments.Any(static entry => !entry.Locked),
            KindCounts = BuildKindCounts(objects),
            Badges = layoutId.HasValue
                ? [EditorBadge.Label("Layout", color: header.Accent ?? source.Accent), countBadge]
                : [countBadge],
        };

        IEnumerable<SceneListItem> EnvironmentRows(string folder)
            => environmentRowsByFolder[folder].Select(static row => new SceneListItem(null, row));

        IReadOnlyList<PlacedTreeNode> BuildRoots()
        {
            var entries = ObjectFolderUtility.ExpandFolderEntries(folders, objects, _groups[layoutId], environments);
            if (entries.Count == 0)
                return VisibleChildren([], string.Empty);

            if (!HierarchyIndex<string, ObjectFolderSnapshot>.TryCreate(entries, static folder => folder.Path,
                    static folder => ObjectFolderUtility.GetParentFolderPath(folder.Path),
                    string.Empty, StringComparer.OrdinalIgnoreCase, out var hierarchy, out _))
                return [];

            var byFolder = objects.Where(static item => !string.IsNullOrWhiteSpace(item.FolderPath))
                .ToLookup(static item => item.FolderPath, StringComparer.OrdinalIgnoreCase);
            var presets = environments.ToLookup(static entry => entry.FolderPath, StringComparer.OrdinalIgnoreCase);
            return VisibleChildren(hierarchy.BuildTree<FolderContents>(BuildFolder), string.Empty);

            PlacedTreeNode[] VisibleChildren(IReadOnlyList<FolderContents> nodes, string parent)
                => nodes.Select(static child => child.Row)
                    .Concat(groupsByFolder[parent].Select(BuildPlacedGroup))
                    .OfType<PlacedTreeNode>()
                    .ToArray();

            FolderContents BuildFolder(ObjectFolderSnapshot entry, IReadOnlyList<FolderContents> descendants)
            {
                string folder = entry.Path;
                FolderContents contents = new(byFolder[folder], groupsByFolder[folder], presets[folder], descendants);
                string id = $"{layoutId?.ToString("N") ?? "standalone"}:folder:{folder}";
                _containerIds.Add(id);
                bool folderMatchesSearch = string.IsNullOrWhiteSpace(source.Filter) || folder.Contains(source.Filter, StringComparison.OrdinalIgnoreCase);
                var children = VisibleChildren(descendants, folder);
                var visibleItems = VisibleObjects(byFolder[folder].Where(static item => !item.GroupId.HasValue), folderMatchesSearch)
                    .Concat(EnvironmentRows(folder))
                    .ToArray();
                bool includeEmptyFolder = !source.KindFilter.HasValue && folderMatchesSearch;

                if (visibleItems.Length == 0 && children.Length == 0 && !includeEmptyFolder)
                    return contents;

                bool allVisible = contents.AllVisible;
                bool allLocked = contents.AllLocked;
                string visibilityTooltip = allVisible ? "Hide folder objects" : "Show folder objects";

                if (!contents.HasItems)
                    visibilityTooltip = contents.EnvironmentCount > 0 ? "Folder has no objects" : "Folder is empty";

                var row = new PlacedTreeNode(
                    layoutId,
                    folder,
                    ObjectFolderUtility.GetFolderName(folder),
                    entry.Color ?? string.Empty,
                    contents.Objects,
                    visibleItems,
                    children)
                {
                    Id = id,
                    RowId = $"placedFolderEntry:{folder}",
                    Groups = contents.Groups,
                    AllVisible = allVisible,
                    AllLocked = allLocked,
                    EnvironmentCount = contents.EnvironmentCount,
                    HasLockedEnvironment = contents.HasLockedEnvironment,
                    Detail = CountLabel(contents.Objects, contents.EnvironmentCount),
                    Actions =
                    [
                        SceneListRow.FolderAction.Visibility($"placedFolderVisibility:{folder}", allVisible,
                            visibilityTooltip, contents.HasItems),
                        new($"placedFolderLock:{folder}",
                            allLocked ? FontAwesomeIcon.Lock : FontAwesomeIcon.Unlock,
                            allLocked ? "Unlock folder objects" : "Lock folder objects",
                            ThemeColors.AccentYellow, allLocked, contents.HasItems),
                    ],
                };
                return contents with { Row = row };
            }
        }
    }

    private IEnumerable<SceneListItem> VisibleObjects(IEnumerable<ObjectSnapshot> items, bool parentMatches)
        => items.Where(item => Matches(item, parentMatches)).Select(static item => new SceneListItem(item, null));

    private bool Matches(ObjectSnapshot snapshot, bool parentMatches)
        => SceneItemPresentation.MatchesObjectFilter(snapshot, source.Scene.ActiveObjectIds.Contains(snapshot.Id),
            parentMatches ? string.Empty : source.Filter, source.KindFilter);

    private PlacedTreeNode? BuildPlacedGroup(SceneGroupSnapshot group)
    {
        var members = source.Scene.Groups.Members(group.Id);
        string key = group.Id.ToString("N");
        string id = $"{group.LayoutId?.ToString("N") ?? "standalone"}:group:{key}";
        _containerIds.Add(id);
        bool matches = string.IsNullOrWhiteSpace(source.Filter) || group.Name.Contains(source.Filter, StringComparison.OrdinalIgnoreCase)
            || group.FolderPath.Contains(source.Filter, StringComparison.OrdinalIgnoreCase);
        var visible = VisibleObjects(members, matches).ToArray();

        if (visible.Length == 0 && (members.Count > 0 || source.KindFilter.HasValue || !matches))
            return null;

        return new PlacedTreeNode(group.LayoutId, key, group.Name, string.Empty, members, visible, [])
        {
            Id = id,
            RowId = $"sceneGroup:{key}",
            Status = SceneListRow.Status.Activity(source.Scene.ActiveItemLookup.ContainsKey(group.Id)),
            Actions = [SceneListRow.FolderAction.Visibility($"groupVisibility:{key}", group.Visible, group.Visible ? "Hide group" : "Show group")],
            SceneGroup = group,
            Groups = [group],
            AllVisible = group.Visible,
            AllLocked = group.Locked,
            Detail = CountLabel(members),
        };
    }

    internal static IReadOnlyList<ObjectCatalogFilterCount> BuildKindCounts(IReadOnlyList<ObjectSnapshot> objects)
        => EditorFilterBar.CountKinds(objects, static item => item.Kind, static kind => kind.ToString()).ToArray();

    private string CountLabel(IReadOnlyList<ObjectSnapshot> objects, int environmentCount = 0)
    {
        if (objects.Count == 0 && environmentCount > 0)
            return EditorTextUtility.FormatCount(environmentCount, "Environment");

        int activeCount = 0;
        int lockedCount = 0;
        for (int i = 0; i < objects.Count; ++i)
        {
            var item = objects[i];
            activeCount += source.Scene.ActiveObjectIds.Contains(item.Id) ? 1 : 0;
            lockedCount += item.Locked ? 1 : 0;
        }

        string detail = $"{objects.Count} placed | {activeCount} active";

        if (lockedCount > 0)
            detail += $" | {lockedCount} locked";

        return environmentCount == 0 ? detail : $"{detail} | {EditorTextUtility.FormatCount(environmentCount, "Environment")}";
    }
}
