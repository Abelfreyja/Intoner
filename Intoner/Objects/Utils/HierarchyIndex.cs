namespace Intoner.Objects.Utils;

/// <summary> indexes a rooted hierarchy while preserving the caller's node order </summary>
internal sealed class HierarchyIndex<TId, TNode>
    where TId : notnull
{
    private readonly IReadOnlyDictionary<TId, TNode> _nodes;
    private readonly IReadOnlyDictionary<TId, IReadOnlyList<TNode>> _children;
    private readonly IReadOnlyDictionary<TId, TId> _parents;
    private readonly Func<TNode, TId> _getId;
    private readonly IEqualityComparer<TId> _comparer;

    private HierarchyIndex(
        IReadOnlyDictionary<TId, TNode> nodes,
        IReadOnlyDictionary<TId, IReadOnlyList<TNode>> children,
        IReadOnlyDictionary<TId, TId> parents,
        Func<TNode, TId> getId,
        IEqualityComparer<TId> comparer,
        TId rootId)
    {
        _nodes = nodes;
        _children = children;
        _parents = parents;
        _getId = getId;
        _comparer = comparer;
        RootId = rootId;
    }

    public TId RootId { get; }

    public IReadOnlyList<TNode> Roots
        => GetChildren(RootId);

    public TId GetId(TNode node)
        => _getId(node);

    public bool Contains(TId id)
        => _nodes.ContainsKey(id);

    public bool TryGetNode(TId id, out TNode node)
        => _nodes.TryGetValue(id, out node!);

    public IReadOnlyList<TNode> GetChildren(TId parentId)
        => _children.GetValueOrDefault(parentId) ?? [];

    public IReadOnlyList<TNode> GetDescendants(TId parentId)
        => EnumerateDescendants(parentId).ToArray();

    public IReadOnlyList<TNode> GetSubtree(TId id)
        => _nodes.TryGetValue(id, out TNode? node) ? [node, .. EnumerateDescendants(id)] : [];

    public bool IsDescendantOf(TId candidateId, TId ancestorId)
    {
        if (_comparer.Equals(candidateId, ancestorId))
        {
            return false;
        }

        while (_parents.TryGetValue(candidateId, out TId? parentId))
        {
            if (_comparer.Equals(parentId, ancestorId))
            {
                return true;
            }

            candidateId = parentId;
        }

        return false;
    }

    /// <summary> builds each node once from its children, preserving sibling and root order </summary>
    public IReadOnlyList<TResult> BuildTree<TResult>(Func<TNode, IReadOnlyList<TResult>, TResult> build)
    {
        ArgumentNullException.ThrowIfNull(build);
        var traversal = GetDescendants(RootId);
        Stack<TResult> pending = [];

        // reverse traversal leaves the first child on top when we reach its parent
        for (int i = traversal.Count - 1; i >= 0; --i)
        {
            TNode node = traversal[i];
            int count = GetChildren(GetId(node)).Count;
            TResult[] children = count == 0 ? [] : new TResult[count];
            for (int child = 0; child < count; ++child)
                children[child] = pending.Pop();

            pending.Push(build(node, children));
        }

        return pending.ToArray();
    }

    public static bool TryCreate(
        IEnumerable<TNode> nodes,
        Func<TNode, TId> getId,
        Func<TNode, TId> getParentId,
        TId rootId,
        IEqualityComparer<TId>? comparer,
        out HierarchyIndex<TId, TNode> index,
        out IReadOnlySet<TId> invalidIds)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(getId);
        ArgumentNullException.ThrowIfNull(getParentId);

        comparer ??= EqualityComparer<TId>.Default;
        IReadOnlyList<TNode> orderedNodes = nodes as IReadOnlyList<TNode> ?? nodes.ToArray();
        Dictionary<TId, TNode> byId = new(comparer);
        Dictionary<TId, List<TNode>> children = new(comparer);
        Dictionary<TId, TId> parents = new(comparer);
        HashSet<TId> invalid = new(comparer);

        foreach (TNode node in orderedNodes)
        {
            TId id = getId(node);
            if (comparer.Equals(id, rootId) || !byId.TryAdd(id, node))
            {
                _ = invalid.Add(id);
            }
        }

        foreach (TNode node in orderedNodes)
        {
            TId id = getId(node);
            if (invalid.Contains(id))
            {
                continue;
            }

            TId parentId = getParentId(node);
            if (!children.TryGetValue(parentId, out List<TNode>? siblings))
            {
                siblings = [];
                children.Add(parentId, siblings);
            }

            siblings.Add(node);
            parents.Add(id, parentId);
        }

        var childrenById = children.ToDictionary(
            static pair => pair.Key,
            static pair => (IReadOnlyList<TNode>)pair.Value.AsReadOnly(),
            comparer);
        var candidate = new HierarchyIndex<TId, TNode>(byId, childrenById, parents, getId, comparer, rootId);

        if (candidate.EnumerateDescendants(rootId).Count() != byId.Count)
        {
            invalid.UnionWith(byId.Keys);
            foreach (TNode node in candidate.EnumerateDescendants(rootId))
                invalid.Remove(getId(node));
        }

        invalidIds = invalid;
        index = invalid.Count == 0 ? candidate : null!;
        return invalid.Count == 0;
    }

    private IEnumerable<TNode> EnumerateDescendants(TId parentId)
    {
        Stack<TNode> pending = [];
        PushChildren(parentId);

        while (pending.TryPop(out TNode? node))
        {
            yield return node;
            PushChildren(GetId(node));
        }

        void PushChildren(TId id)
        {
            IReadOnlyList<TNode> children = GetChildren(id);
            for (int index = children.Count - 1; index >= 0; --index)
                pending.Push(children[index]);
        }
    }
}
