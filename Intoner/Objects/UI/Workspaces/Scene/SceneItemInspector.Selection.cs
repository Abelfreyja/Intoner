using Dalamud.Bindings.ImGui;
using Intoner.Objects.Models;
using Intoner.Objects.UI.Components;
using Intoner.Scene;

namespace Intoner.Objects.UI;

internal sealed partial class SceneItemInspector
{
    private IReadOnlyList<SceneItemSnapshot>? _selectionSource;
    private int _selectionRevision = -1;
    private int _lastInspectorFrame = -1;
    private bool _inputScope;
    private MultiSelection? _multiSelection;
    private (SceneCreationContext[] Locations, EditorBadge[] Badges) _locationMetadata = ([], []);
    private bool _locationsAssigned;

    private sealed record MultiSelection(
        InspectorTransformTargets Transforms,
        InspectorTransformTargets? Pivots,
        InspectorSelection<ObjectSnapshot>? Objects,
        InspectorSelection<ObjectSnapshot>[] Kinds,
        EditorBadge[] Badges)
    {
        public bool GroupsOnly => Objects is null;
    }

    internal void ResetSelection()
    {
        _selectionSource = null;
        _multiSelection = null;
        _locationMetadata = ([], []);
        _selectionRevision = -1;
        _selectionRows.Reset();
        _models.Reset();
        _transformEditor.Reset();
    }

    private void RefreshInspectorSelection(EditorSceneState.EditorSceneData scene)
    {
        int revision = _interaction.Selection.Revision;
        int frame = ImGui.GetFrameCount();

        if (_selectionRevision != revision || frame > _lastInspectorFrame + 1)
        {
            ResetSelection();
            _selectionRevision = revision;
            _inputScope = !_inputScope;
        }

        _lastInspectorFrame = frame;
        IReadOnlyList<SceneItemSnapshot>? previousSource = _selectionSource;
        IReadOnlyList<SceneItemSnapshot> source = _sceneState.ResolveSelectedCurrentItems(scene);
        _selectionSource = source;

        if (ReferenceEquals(previousSource, source)
            || (previousSource is not null && _multiSelection?.Transforms is { } previous
                && (!previous.Revision.HasValue || previous.Revision == scene.PersistentRevision)
                && source.SequenceEqual(previousSource, ReferenceEqualityComparer.Instance)))
            return;

        _locationsAssigned = source.Count > 0 && source.All(static item => item is ObjectSceneItemSnapshot { CreatedIn.IsAssigned: true });
        _multiSelection = _interaction.Selection.Count > 1 ? BuildMultiSelection(source, scene.PersistentRevision) : null;
    }

    private MultiSelection? BuildMultiSelection(IReadOnlyList<SceneItemSnapshot> source, long revision)
    {
        if (source.Any(static item => item is not ObjectSceneItemSnapshot))
            return null;

        IReadOnlyList<Guid> selected = _interaction.Selection.SelectedItemIds;
        var affected = new InspectorSelection<ObjectSceneItemSnapshot>(source.Cast<ObjectSceneItemSnapshot>().ToArray(), _historyCoordinator);
        var roots = affected.Matching(item => _interaction.Selection.IsExplicitlySelected(item.Id));
        if (roots is null || roots.Items.Count != selected.Count)
            return null;

        var groups = roots.Matching(static item => item is SceneGroupSnapshot);
        Guid[] ids = selected.ToArray();
        long? membershipRevision = groups is null ? null : revision;
        InspectorTransformTargets transforms = new(roots, affected, ids, membershipRevision);
        InspectorTransformTargets? pivots = groups is null ? null : new(groups, groups, ids, membershipRevision, pivot: true);

        ObjectSnapshot[] objects = roots.Items.OfType<ObjectSnapshot>().ToArray();
        InspectorSelection<ObjectSnapshot>? models = objects.Length == 0 ? null : new(objects, _historyCoordinator);
        InspectorSelection<ObjectSnapshot>[] kinds = [];
        if (models is not null)
            kinds = models.TryGet(static item => item.Kind, out _) ? [models]
                : objects.GroupBy(item => item.Kind).Select(group => new InspectorSelection<ObjectSnapshot>(group.ToArray(), _historyCoordinator)).ToArray();

        List<EditorBadge> badges = new(kinds.Length + 1);
        if (groups is not null)
            badges.Add(SceneItemPresentation.KindBadge(null, groups.CountLabel));
        foreach (var kind in kinds)
            badges.Add(SceneItemPresentation.KindBadge(kind.Items[0].Kind, kind.CountLabel));

        SceneCreationContext[] locations = roots.Items.Select(x => x.CreatedIn).Distinct().ToArray();

        if (!_locationMetadata.Locations.AsSpan().SequenceEqual(locations))
            _locationMetadata = (locations, SceneItemPresentation.BuildLocationBadges(locations, _sceneLocationService));

        return new(transforms, pivots, models, kinds, badges.ToArray());
    }
}
