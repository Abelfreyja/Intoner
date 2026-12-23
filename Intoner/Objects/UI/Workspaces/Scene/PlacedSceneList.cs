using Dalamud.Interface;
using Intoner.Objects.Catalog;
using Intoner.Objects.Models;
using Intoner.Objects.Runtime;
using Intoner.Objects.UI.Components;
using Intoner.Objects.UI.Services;
using Intoner.Scene;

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
    private SceneListState? _selected;

    public SceneListState Selected => _selected ?? Owners[0];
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

    public void SelectTab(string id)
    {
        _selected = Owners.FirstOrDefault(owner => string.Equals(owner.Header.Id, id, StringComparison.Ordinal));
        _order = null;
    }

    private void Rebuild(SceneListSource source)
    {
        SceneListBuilder builder = new(source);
        var enabled = layouts.GetEnabledLayouts();
        List<SceneListState> owners = new(enabled.Count + 1);
        AddOwner(null);

        foreach (ObjectLayoutSnapshot layout in enabled)
            AddOwner(layout);

        _collapsedFolders.RemoveWhere(folder => !builder.ContainerIds.Contains(folder));
        _expandedGroups.RemoveWhere(group => !builder.ContainerIds.Contains(group));
        _collapsedLayouts.RemoveWhere(id => !owners.Any(owner => (owner.LayoutId ?? Guid.Empty) == id));
        Owners = owners;
        if (_selected is { } selected)
            SelectTab(selected.Header.Id);

        Tabs = owners.ConvertAll(static owner => owner.Header);
        KindCounts = enabled.Count == 0 ? owners[0].KindCounts : SceneListBuilder.BuildKindCounts(source.Scene.Objects);
        int itemCount = owners.Sum(static owner => owner.Count);
        var compactCount = EditorBadge.Label(itemCount.ToString(), FontAwesomeIcon.Cubes, source.DisabledText, "Placed items");
        HeaderCounts = enabled.Count == 0
            ? owners[0].Badges
            : [EditorBadge.Count(null, itemCount, "item", "items", source.DisabledText),
                EditorBadge.Count(null, enabled.Count, "layout", "layouts", source.Accent) with { Tooltip = "Enabled layouts" }];
        CompactHeaderCounts = enabled.Count == 0
            ? [compactCount]
            : [compactCount, EditorBadge.Label(enabled.Count.ToString(), FontAwesomeIcon.LayerGroup, source.Accent, "Enabled layouts")];

        void AddOwner(ObjectLayoutSnapshot? layout)
        {
            var entries = layout?.Environments ?? sceneView.GetPlacedEnvironments(null);
            var rows = source.KindFilter.HasValue ? [] : SceneItemPresentation.FilterEnvironments(entries, builder.SearchTokens, locations);
            owners.Add(builder.Build(layout, layout?.Folders ?? folders.GetExplicitFolders(null), entries, rows));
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
            if (_sections ? IsCollapsed(owner.LayoutId ?? Guid.Empty) : !ReferenceEquals(owner, Selected))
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
