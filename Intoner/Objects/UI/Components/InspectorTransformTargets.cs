using Intoner.Objects.Models;
using Intoner.Objects.Utils;
using Intoner.Scene;
using System.Collections.Frozen;
using System.Numerics;

namespace Intoner.Objects.UI.Components;

/// <summary> maps inspector transform fields to the scene items moved by each selected group </summary>
internal sealed class InspectorTransformTargets
{
    public InspectorSelection<ObjectSceneItemSnapshot> Roots { get; }
    public InspectorSelection<ObjectSceneItemSnapshot> Affected { get; }
    public IReadOnlyList<Guid> SelectionIds { get; }
    public long? Revision { get; }
    public bool Locked { get; }
    public bool Pivot { get; }
    public bool CanScale { get; }
    public bool RequiresUniformScale { get; }
    private readonly Dictionary<Guid, List<ObjectSnapshot>> _members;
    private IReadOnlySet<Guid>? _scalable;
    private float _minimumGroupScaleDelta = float.NegativeInfinity;
    private readonly Dictionary<Func<ObjectSceneItemSnapshot, Vector3>, InspectorAxes> _axes = [];

    public InspectorTransformTargets(InspectorSelection<ObjectSceneItemSnapshot> roots, InspectorSelection<ObjectSceneItemSnapshot> affected,
        IReadOnlyList<Guid> selectionIds, long? revision, bool pivot = false)
    {
        Roots = roots;
        SelectionIds = selectionIds;
        Revision = revision;
        Pivot = pivot;
        Affected = affected;
        CanScale = !pivot && roots.Items.All(GizmoScaling.SupportsInspectorScale);
        RequiresUniformScale = CanScale && roots.Items.Any(static x => x is SceneGroupSnapshot);
        Locked = SceneSelectionTransformMath.HasLockedItems(affected.Items);
        _members = ReferenceEquals(roots, affected) ? [] : roots.Items.OfType<SceneGroupSnapshot>()
            .ToDictionary(static group => group.Id, static _ => new List<ObjectSnapshot>());
        if (_members.Count == 0)
            return;

        foreach (var item in affected.Items)
        {
            if (item is ObjectSnapshot { GroupId: { } id } member && _members.TryGetValue(id, out var members))
                members.Add(member);
        }
    }

    public InspectorAxes GetAxes(Func<ObjectSceneItemSnapshot, Vector3> read)
    {
        if (_axes.TryGetValue(read, out InspectorAxes axes))
            return axes;

        axes = InspectorAxes.Read(Roots.Items, read);
        _axes.Add(read, axes);
        return axes;
    }

    public IReadOnlyList<ObjectSnapshot> GetGroupMembers(Guid id)
        => _members.TryGetValue(id, out var members) ? members : [];

    public float ClampGroupScaleDrag(float delta, Func<SceneItemSnapshot, bool> supportsScale)
    {
        if (delta >= 0f || _members.Count == 0)
            return delta;

        ResolveScalableMembers(supportsScale);
        return Math.Max(delta, _minimumGroupScaleDelta);
    }

    private void ResolveScalableMembers(Func<SceneItemSnapshot, bool> supportsScale)
    {
        if (_scalable is not null)
            return;

        HashSet<Guid> scalable = [];
        foreach (var group in Roots.Items)
        {
            if (!_members.TryGetValue(group.Id, out var members))
                continue;

            float factor = 0f;
            foreach (var member in members)
            {
                if (!supportsScale(member))
                    continue;

                scalable.Add(member.Id);
                factor = MathF.Max(factor, SceneTransformMath.MinimumUniformScaleFactor(member.Transform.Scale));
            }

            float minimumDelta = SceneTransformMath.MinimumUniformScaleDelta(group.Transform.Scale.X, factor);
            _minimumGroupScaleDelta = MathF.Max(_minimumGroupScaleDelta, minimumDelta);
        }

        _scalable = scalable;
    }

    public bool TryExpand(ObjectSceneItemSnapshot[] roots, Func<SceneItemSnapshot, bool> supportsScale, out IReadOnlyList<SceneItemSnapshot> changes)
    {
        changes = roots;
        if (_members.Count == 0)
            return true;

        var expanded = new List<SceneItemSnapshot>(Affected.Items.Count);
        for (int i = 0; i < roots.Length; ++i)
        {
            if (Roots.Items[i] is SceneGroupSnapshot group && _members.TryGetValue(group.Id, out var members))
            {
                if (group.Transform == roots[i].Transform)
                {
                    expanded.AddRange(members);
                    expanded.Add(group);
                    continue;
                }

                if (group.Transform.Scale != roots[i].Transform.Scale)
                    ResolveScalableMembers(supportsScale);
                if (!SceneGroupUtility.TryTransform(group, roots[i].Transform, members, _scalable ?? FrozenSet<Guid>.Empty, out var transformed))
                    return false;

                expanded.AddRange(transformed);
            }
            else
            {
                expanded.Add(roots[i]);
            }
        }
        changes = expanded;
        return true;
    }
}
