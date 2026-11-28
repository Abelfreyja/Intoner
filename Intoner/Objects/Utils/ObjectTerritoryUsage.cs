namespace Intoner.Objects.Utils;

internal readonly record struct ObjectTerritoryUsage(IReadOnlyList<uint> Ids, IReadOnlyList<string> Names)
{
    public void AddSearchTerms(HashSet<string> terms)
    {
        if (Ids.Count > 0)
        {
            HashSet<string>.AlternateLookup<ReadOnlySpan<char>> lookup = terms.GetAlternateLookup<ReadOnlySpan<char>>();
            for (int i = 0; i < Ids.Count; ++i)
            {
                _ = SearchTermUtility.AddTerm(lookup, Ids[i]);
            }
        }

        _ = SearchTermUtility.AddTerms(terms, Names);
    }

    internal struct Builder()
    {
        private uint _firstId;
        private HashSet<uint>? _territoryIds;
        private DistinctStringSet _names = new();

        public bool Add(in ObjectTerritoryMetadata territoryMetadata)
        {
            bool addedId = AddId(territoryMetadata.TerritoryId);
            return _names.Add(territoryMetadata.TerritoryName) || addedId;
        }

        public bool UnionWith(ObjectTerritoryUsage usage)
        {
            bool changed = false;
            for (int i = 0; i < usage.Ids.Count; ++i)
            {
                changed |= AddId(usage.Ids[i]);
            }

            for (int i = 0; i < usage.Names.Count; ++i)
            {
                changed |= _names.Add(usage.Names[i]);
            }

            return changed;
        }

        private bool AddId(uint id)
        {
            if (id == 0 || id == _firstId)
            {
                return false;
            }

            if (_firstId == 0)
            {
                _firstId = id;
                return true;
            }

            return (_territoryIds ??= [_firstId]).Add(id);
        }

        public readonly ObjectTerritoryUsage Build()
            => new(BuildStableIds(), _names.ToSortedArray());

        private readonly uint[] BuildStableIds()
        {
            if (_territoryIds is null)
            {
                return _firstId == 0 ? [] : [_firstId];
            }

            uint[] ids = _territoryIds.ToArray();
            Array.Sort(ids);
            return ids;
        }
    }
}
