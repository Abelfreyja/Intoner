using Intoner.Displays;
using Intoner.Objects.Models;
using Intoner.Objects.Runtime;
using Intoner.Objects.UI.Services;
using Intoner.Objects.Utils;
using Intoner.Scene;

namespace Intoner.Objects.UI;

internal sealed class EditorSceneGroups
{
    public static readonly EditorSceneGroups Empty = new([], []);

    private readonly Dictionary<Guid, (Guid? LayoutId, List<ObjectSnapshot> Items)> _members = [];
    private readonly Dictionary<Guid, Guid> _owners = [];
    private readonly HashSet<Guid> _locked = [];

    public IReadOnlyList<SceneGroupSnapshot> Items { get; }
    public IReadOnlySet<Guid> WithLockedMembers => _locked;

    public EditorSceneGroups(IReadOnlyList<SceneGroupSnapshot> groups, IReadOnlyList<ObjectSnapshot> objects)
    {
        Items = groups;
        if (groups.Count == 0)
            return;

        foreach (var group in groups)
            _members.Add(group.Id, (group.LayoutId, []));

        foreach (var item in objects)
        {
            if (item.GroupId is not { } id || !_members.TryGetValue(id, out var group) || group.LayoutId != item.LayoutId)
                continue;

            group.Items.Add(item);
            _owners.Add(item.Id, id);
            if (item.Locked)
                _locked.Add(id);
        }
    }

    public IReadOnlyList<ObjectSnapshot> Members(Guid id)
        => _members.TryGetValue(id, out var group) ? group.Items : [];

    public bool TryGetOwner(Guid id, out Guid groupId)
        => _owners.TryGetValue(id, out groupId);
}

internal sealed class EditorSceneState
{
    private readonly ISceneItemService          _sceneItemService;
    private readonly EditorSelectionService     _selection;
    private readonly PlacementValidationService _placementValidationService;

    public IReadOnlyDictionary<Guid, PlacementEvaluation> PlacementEvaluations { get; private set; }
        = new Dictionary<Guid, PlacementEvaluation>();

    private EditorSceneData _editorSceneData = new();
    private EditorSceneData? _selectedScene;
    private int _selectedRevision;
    private IReadOnlyList<SceneItemSnapshot>? _selectedItems;
    private bool _canCopySelection;
    private IReadOnlyList<SceneItemSnapshot>? _selectedActiveItems;

    public EditorSceneState(
        ISceneItemService sceneItemService,
        EditorSelectionService selection,
        PlacementValidationService placementValidationService)
    {
        _sceneItemService           = sceneItemService;
        _selection                  = selection;
        _placementValidationService = placementValidationService;
    }

    public void EvaluatePlacement(IReadOnlyList<ObjectSnapshot> objects, IReadOnlyList<ObjectBoundsSnapshot> bounds)
        => PlacementEvaluations = _placementValidationService.Evaluate(objects, bounds);

    internal sealed class EditorSceneData
    {
        public long PersistentRevision { get; init; } = long.MinValue;
        public long ActiveRevision { get; init; } = long.MinValue;
        public IReadOnlyList<ObjectSnapshot> Objects { get; init; } = [];
        public IReadOnlyList<ObjectSnapshot> CurrentObjects { get; init; } = [];
        public IReadOnlyList<DisplaySnapshot> Displays { get; init; } = [];
        public IReadOnlyList<ObjectSnapshot> ActiveObjects { get; init; } = [];
        public IReadOnlyDictionary<Guid, SceneItemSnapshot> ItemLookup { get; init; }
            = new Dictionary<Guid, SceneItemSnapshot>();
        public IReadOnlyDictionary<Guid, SceneItemSnapshot> ActiveItemLookup { get; init; }
            = new Dictionary<Guid, SceneItemSnapshot>();
        public IReadOnlySet<Guid> ActiveObjectIds { get; init; } = new HashSet<Guid>();
        public EditorSceneGroups Groups { get; init; } = EditorSceneGroups.Empty;

        public SceneItemSnapshot? FindCurrentItem(Guid itemId, bool activeOnly = false)
        {
            if (activeOnly)
                return ActiveItemLookup.GetValueOrDefault(itemId);

            return ItemLookup.TryGetValue(itemId, out var item) ? ActiveItemLookup.GetValueOrDefault(itemId) ?? item : null;
        }

        public IReadOnlyList<SceneItemSnapshot> ResolveSelectedItems(IReadOnlyList<Guid> ids, bool activeOnly = false)
        {
            List<SceneItemSnapshot> items = new(ids.Count);
            foreach (Guid id in ids)
            {
                if (FindCurrentItem(id, activeOnly) is not { } item)
                    continue;

                var members = Groups.Members(id);
                int start = items.Count;
                for (int i = 0; i < members.Count; ++i)
                {
                    if (FindCurrentItem(members[i].Id, activeOnly) is not { } member)
                        break;

                    items.Add(member);
                }

                if (items.Count - start == members.Count)
                    items.Add(item);
                else
                    items.RemoveRange(start, items.Count - start);
            }

            return items.AsReadOnly();
        }

        public bool CanMoveToPlayer(IReadOnlyList<SceneItemSnapshot> items)
        {
            foreach (SceneItemSnapshot item in items)
            {
                if (item.Locked || (item is not DisplaySnapshot && !ActiveItemLookup.ContainsKey(item.Id)))
                    return false;
            }

            return items.Count > 0;
        }
    }

    internal IReadOnlyList<SceneItemSnapshot> ResolveSelectedCurrentItems(EditorSceneData? scene = null, bool activeOnly = false)
    {
        if (_selection.Items.Count == 0)
        {
            _selectedScene = null;
            _selectedItems = null;
            _selectedActiveItems = null;
            return [];
        }

        scene ??= GetEditorSceneData();

        if (_selectedScene != scene || _selectedRevision != _selection.Revision)
        {
            _selectedScene = scene;
            _selectedRevision = _selection.Revision;
            _selectedItems = null;
            _selectedActiveItems = null;
        }

        if (activeOnly)
            return _selectedActiveItems ??= scene.ResolveSelectedItems(_selection.Items.Ids, activeOnly: true);

        if (_selectedItems is null)
        {
            _selectedItems = scene.ResolveSelectedItems(_selection.Items.Ids);
            _canCopySelection = ObjectOrganizationUtility.AreAllObjects(_selectedItems)
                && _selectedItems.Count(item => _selection.Items.Contains(item.Id)) == _selection.Items.Count;
        }
        return _selectedItems;
    }

    internal IEnumerable<ObjectSnapshot> ResolveExplicitlySelectedObjects()
        => ResolveSelectedCurrentItems().OfType<ObjectSnapshot>().Where(item => _selection.Items.Contains(item.Id));

    internal EditorSceneData GetEditorSceneData()
    {
        while (true)
        {
            SceneRevisions revisions = _sceneItemService.GetRevisions();
            if (_editorSceneData.PersistentRevision == revisions.Persistent
                && _editorSceneData.ActiveRevision == revisions.Active)
                return _editorSceneData;

            bool persistentChanged = _editorSceneData.PersistentRevision != revisions.Persistent;
            IReadOnlyList<SceneItemSnapshot> items = persistentChanged ? _sceneItemService.GetPlacedItems() : [];
            IReadOnlyDictionary<Guid, SceneItemSnapshot> itemLookup = persistentChanged
                ? _sceneItemService.GetPlacedItemsById()
                : _editorSceneData.ItemLookup;
            IReadOnlyList<ObjectSnapshot> objects = persistentChanged ? [.. items.OfType<ObjectSnapshot>()] : _editorSceneData.Objects;
            IReadOnlyList<SceneItemSnapshot> activeItems = _sceneItemService.GetActiveItems();
            Dictionary<Guid, SceneItemSnapshot> activeItemLookup = new(activeItems.Count);
            List<ObjectSnapshot> activeObjects = new(Math.Min(objects.Count, activeItems.Count));
            HashSet<Guid> activeObjectIds = new(Math.Min(objects.Count, activeItems.Count));
            foreach (SceneItemSnapshot active in activeItems)
            {
                if (!itemLookup.ContainsKey(active.Id))
                    continue;
                activeItemLookup.Add(active.Id, active);
                if (active is ObjectSnapshot snapshot)
                {
                    activeObjects.Add(snapshot);
                    activeObjectIds.Add(snapshot.Id);
                }
            }

            SceneRevisions current = _sceneItemService.GetRevisions();
            if (current.Persistent != revisions.Persistent || current.Active != revisions.Active)
                continue;

            var currentObjects = new ObjectSnapshot[objects.Count];
            for (int index = 0; index < objects.Count; ++index)
            {
                ObjectSnapshot snapshot = objects[index];
                currentObjects[index] = activeItemLookup.TryGetValue(snapshot.Id, out SceneItemSnapshot? active)
                    ? (ObjectSnapshot)active
                    : snapshot;
            }

            _editorSceneData = new EditorSceneData
            {
                PersistentRevision = revisions.Persistent,
                ActiveRevision = revisions.Active,
                Objects = objects,
                CurrentObjects = currentObjects,
                Displays = persistentChanged ? [.. items.OfType<DisplaySnapshot>()] : _editorSceneData.Displays,
                ActiveObjects = activeObjects,
                ItemLookup = itemLookup,
                ActiveItemLookup = activeItemLookup,
                ActiveObjectIds = activeObjectIds,
                Groups = persistentChanged ? new([.. itemLookup.Values.OfType<SceneGroupSnapshot>()], objects) : _editorSceneData.Groups,
            };

            if (persistentChanged)
                _selection.Items.UpdateGroups(_editorSceneData.Groups);

            return _editorSceneData;
        }
    }

    internal bool HasSelectedClipboardObjects()
        => _selection.Environments.Count > 0 || ResolveSelectedCurrentItems().Count > 0 && _canCopySelection;
}
