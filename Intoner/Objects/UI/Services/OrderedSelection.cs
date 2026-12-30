namespace Intoner.Objects.UI.Services;

/// <summary> keeps selected ids in order with the most recently selected id last </summary>
internal class OrderedSelection<T> where T : struct
{
    private readonly HashSet<T> _selected = [];
    private readonly List<T> _order = [];
    private T? _anchor;

    public event Action? Changed;

    public OrderedSelection()
        => Ids = _order.AsReadOnly();

    public IReadOnlyList<T> Ids { get; }
    public int Count => _order.Count;
    public T? Primary => _order.Count > 0 ? _order[^1] : null;
    public T? Single => _order.Count == 1 ? _order[0] : null;

    public bool Contains(T id) => _selected.Contains(id);

    public virtual bool Includes(T id) => Contains(id);

    public bool TrySelectForContextMenu(T id) => !Includes(id) && TrySelect(id);

    public bool TrySelect(T id, bool toggleSelection = false)
    {
        _anchor = id;
        if (toggleSelection)
        {
            if (_selected.Remove(id))
            {
                _order.Remove(id);
                return Publish();
            }

            RemoveConflicts(id);
            Compact(_order);
        }
        else
        {
            if (_order.Count == 1 && Contains(id))
                return false;

            _selected.Clear();
            _order.Clear();
        }

        _selected.Add(id);
        _order.Add(id);
        return Publish();
    }

    public bool TrySelectRange(T target, IReadOnlyList<T> rows, bool preserveSelection)
    {
        int end = IndexOf(rows, target);
        if (end < 0)
            return false;

        int start = _anchor is { } anchor ? IndexOf(rows, anchor) : -1;
        if (start < 0)
            return TrySelect(target);

        if (start > end)
            (start, end) = (end, start);

        List<T> next = new((preserveSelection ? Count : 0) + end - start + 1);
        if (preserveSelection)
        {
            next.AddRange(_order);
            next.Remove(target);
        }

        T? endParent = ParentOf(rows[end]);
        var comparer = EqualityComparer<T>.Default;
        int index = start;
        while (index <= end)
        {
            T id = rows[index++];

            if (endParent is { } parent && comparer.Equals(parent, id))
                continue;

            if (!comparer.Equals(id, target) && (!preserveSelection || !Contains(id)))
                next.Add(id);

            while (index <= end && ParentOf(rows[index]) is { } owner && comparer.Equals(owner, id))
                ++index;
        }

        next.Add(target);
        return Apply(next);
    }

    public bool TryReplace(IEnumerable<T> ids)
        => Apply(ids.Distinct().ToList(), updateAnchor: true);

    public bool TryToggle(IEnumerable<T> ids)
    {
        HashSet<T> toggled = [];
        List<T> next = [.. _order];
        foreach (T id in ids)
        {
            if (!toggled.Add(id) || Contains(id))
                continue;

            next.Add(id);
        }

        if (toggled.Count == 0)
            return false;

        next.RemoveAll(id => Contains(id) && toggled.Contains(id));
        return Apply(next, updateAnchor: true);
    }

    public bool TryPrune<TState>(TState state, Func<TState, T, bool> keep)
    {
        foreach (T id in _order)
        {
            if (keep(state, id))
                continue;

            _selected.Remove(id);
            if (EqualityComparer<T?>.Default.Equals(_anchor, id))
                _anchor = null;
        }

        return Compact(_order) && Publish();
    }

    public bool TryClear() => Clear(notify: true);

    public void ClearSilently() => Clear(notify: false);

    private bool Clear(bool notify)
    {
        _anchor = null;

        if (Count == 0)
            return false;

        _selected.Clear();
        _order.Clear();
        return Publish(notify);
    }

    private protected virtual void Invalidate() { }

    private protected virtual T? ParentOf(T id) => null;

    private protected virtual void RemoveConflicts(T id) { }

    private protected void Exclude(T id) => _selected.Remove(id);

    private bool Apply(List<T> next, bool updateAnchor = false)
    {
        if (updateAnchor)
            _anchor = next.Count > 0 ? next[^1] : null;

        _selected.Clear();
        foreach (T id in next)
        {
            RemoveConflicts(id);
            _selected.Add(id);
        }

        Compact(next);
        if (_order.SequenceEqual(next))
            return false;

        _order.Clear();
        _order.AddRange(next);
        return Publish();
    }

    private bool Compact(List<T> order)
        => order.Count != _selected.Count && order.RemoveAll(id => !_selected.Contains(id)) > 0;

    private bool Publish(bool notify = true)
    {
        Invalidate();

        if (notify)
            Changed?.Invoke();

        return true;
    }

    private static int IndexOf(IReadOnlyList<T> rows, T id)
    {
        for (int i = 0; i < rows.Count; ++i)
            if (EqualityComparer<T>.Default.Equals(rows[i], id))
                return i;

        return -1;
    }
}
