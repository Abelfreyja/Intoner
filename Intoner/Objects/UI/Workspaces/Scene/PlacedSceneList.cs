using Dalamud.Interface;
using Intoner.Objects.Catalog;
using Intoner.Objects.Models;
using Intoner.Objects.Runtime;
using Intoner.Objects.UI.Components;
using Intoner.Objects.UI.Services;
using Intoner.Scene;
using System.Collections.Immutable;

namespace Intoner.Objects.UI;

internal sealed class PlacedSceneList(
    IObjectFolderService folders,
    IObjectLayoutManager layouts,
    IObjectRevisionTracker revisions,
    IObjectSceneView sceneView,
    ISceneItemService items,
    ISceneLocationService locations)
{
    private readonly HashSet<string> _collapsedFolders = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _expandedGroups = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<Guid> _collapsedLayouts = [];
    private SceneListSource _source;
    private RowOrder? _order;
    private bool _sections;

    public Guid? LayoutId
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            _order = null;
        }
    }

    public IReadOnlyList<SceneListState> Owners { get; private set; } = [];
    public IReadOnlyList<EditorTabBar.Tab> Tabs { get; private set; } = [];
    public IReadOnlyList<ObjectCatalogFilterCount> KindCounts { get; private set; } = [];
    public IReadOnlyList<EditorBadge> HeaderCounts { get; private set; } = [];
    public IReadOnlyList<EditorBadge> CompactHeaderCounts { get; private set; } = [];
    public IReadOnlySet<Guid> ActiveObjectIds => _source.Scene.ActiveObjectIds;

    public sealed record RowOrder(IReadOnlyList<Guid> Items, IReadOnlyList<(Guid? LayoutId, Guid Id)> Environments);

    public IReadOnlyList<SceneListState> Update(EditorSceneState.EditorSceneData scene, string filter, ObjectKind? kind)
    {
        SceneListSource source = new(scene)
        {
            SavedLayoutsRevision = revisions.GetSavedLayoutsRevision(),
            Filter = filter,
            KindFilter = kind,
            Accent = ThemeColors.AccentPrimary,
            DisabledText = ThemeColors.TextDisabled,
        };
        if (Owners.Count == 0 || !_source.CanReuse(source))
        {
            Rebuild(source);
            _order = null;
        }

        _source = source;
        return Owners;
    }

    private void Rebuild(SceneListSource source)
    {
        SceneListBuilder builder = new(source);
        List<SceneListState> owners = [];
        AddOwner(null, ObjectDestinationMenu.UnassignedLabel, sceneView.GetPlacedEnvironments(null));

        foreach (ObjectLayoutSnapshot layout in layouts.GetEnabledLayouts())
            AddOwner(layout.Id, layout.Name, layout.Environments);

        _collapsedFolders.RemoveWhere(folder => !builder.ContainerIds.Contains(folder));
        _expandedGroups.RemoveWhere(group => !builder.ContainerIds.Contains(group));
        _collapsedLayouts.RemoveWhere(id => !owners.Any(owner => (owner.LayoutId ?? Guid.Empty) == id));
        if (!owners.Any(owner => owner.LayoutId == LayoutId))
            LayoutId = null;
        Tabs = owners.Select(owner => new EditorTabBar.Tab(
            owner.LayoutId?.ToString("N") ?? "standalone", owner.LayoutId.HasValue ? FontAwesomeIcon.LayerGroup : FontAwesomeIcon.Cubes,
            owner.Name, owner.Count.ToString(), Badges: owner.ObjectCountBadges,
            Accent: owner.LayoutId.HasValue ? null : ThemeColors.AccentRose)).ToList();
        KindCounts = owners.Count == 1 ? owners[0].KindCounts : SceneListBuilder.BuildKindCounts(source.Scene.Objects);
        int itemCount = owners.Sum(static owner => owner.Count);
        EditorBadge itemCountBadge = EditorBadge.Count(null, itemCount, "item", "items", ThemeColors.TextDisabled);
        HeaderCounts = owners.Count > 1
            ? [itemCountBadge,
               EditorBadge.Count(null, owners.Count - 1, "layout", "layouts", ThemeColors.AccentPrimary) with { Tooltip = "Enabled layouts" }]
            : [itemCountBadge];
        CompactHeaderCounts = owners.Count > 1
            ? [EditorBadge.Label(itemCount.ToString(), FontAwesomeIcon.Cubes, ThemeColors.TextDisabled, "Placed items"),
               EditorBadge.Label((owners.Count - 1).ToString(), FontAwesomeIcon.LayerGroup, ThemeColors.AccentPrimary, "Enabled layouts")]
            : [EditorBadge.Label(itemCount.ToString(), FontAwesomeIcon.Cubes, ThemeColors.TextDisabled, "Placed items")];
        Owners = owners;

        void AddOwner(Guid? id, string name, ImmutableArray<SceneEnvironment> entries)
        {
            var rows = source.KindFilter.HasValue ? [] : SceneItemPresentation.FilterEnvironments(entries, builder.SearchTokens, locations);
            owners.Add(builder.Build(id, name, folders.GetExplicitFolders(id), entries, rows));
        }
    }

    public PlacedObjectsClearTargets? CaptureClearTargets(SceneListState? owner)
    {
        if (owner?.LayoutId is Guid id && !layouts.IsLayoutEnabled(id))
            return null;

        long revision = items.GetRevisions().Persistent;
        long stored = items.GetStoredRevision();
        var targets = items.GetPlacedItems().OfType<ObjectSceneItemSnapshot>()
            .Where(item => owner is null || item.LayoutId == owner.LayoutId).ToArray();
        var state = sceneView.CaptureContent(owner is null ? null : [owner.LayoutId]);
        return new(revision, stored, targets, state);
    }

    public bool IsCollapsed(Guid id) => _collapsedLayouts.Contains(id);

    public bool IsCollapsed(PlacedTreeNode node)
        => node.SceneGroup is null ? _collapsedFolders.Contains(node.Id) : !_expandedGroups.Contains(node.Id);

    public void Toggle(Guid id) => Toggle(_collapsedLayouts, id);

    public void Toggle(PlacedTreeNode node) => Toggle(node.SceneGroup is null ? _collapsedFolders : _expandedGroups, node.Id);

    private void Toggle<T>(HashSet<T> states, T id)
    {
        if (!states.Add(id))
            states.Remove(id);
        _order = null;
    }

    public RowOrder GetRowOrder(bool sections)
    {
        if (_sections != sections)
        {
            _sections = sections;
            _order = null;
        }

        return _order ??= BuildRowOrder();
    }

    private RowOrder BuildRowOrder()
    {
        List<Guid> itemIds = [];
        List<(Guid? LayoutId, Guid Id)> environmentIds = [];
        foreach (var owner in Owners)
        {
            if (_sections ? IsCollapsed(owner.LayoutId ?? Guid.Empty) : owner.LayoutId != LayoutId)
                continue;

            AddRows(owner.LayoutId, owner.RootItems, owner.RootNodes);
        }

        return new(itemIds, environmentIds);

        void AddRows(Guid? layout, IReadOnlyList<SceneListItem> rows, IReadOnlyList<PlacedTreeNode> children)
        {
            foreach (var row in rows)
            {
                if (row.Snapshot is { Locked: false } item)
                    itemIds.Add(item.Id);
                else if (row.Environment?.Environment is { Locked: false } preset)
                    environmentIds.Add((layout, preset.Id));
            }

            foreach (var node in children)
            {
                if (node.SceneGroup is { Locked: false } group)
                    itemIds.Add(group.Id);
                if (!IsCollapsed(node))
                    AddRows(layout, node.VisibleItems, node.Children);
            }
        }
    }
}
