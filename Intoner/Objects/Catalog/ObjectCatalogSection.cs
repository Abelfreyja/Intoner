using Intoner.Objects.Assets;
using Intoner.Objects.Utils;
using Intoner.Services.Loading;
using System.Diagnostics.CodeAnalysis;

namespace Intoner.Objects.Catalog;

internal sealed class ObjectCatalogSection
{
    private readonly Lock _cacheLock = new();
    private readonly CatalogEntryResults _allEntries;
    private ObjectCatalogSearchIndex? _searchIndex;
    private readonly ObjectCatalogEntry[] _entries;
    private readonly Dictionary<string, int> _entriesByPlacementPath;
    private readonly CatalogFurnitureSearch.DefaultBrowse? _defaultFurnitureResults;
    private readonly EntrySearch _entrySearch;
    private readonly FurnitureSearch _furnitureSearch;
    private readonly CatalogFurnitureModels? _furnitureModels;
    private readonly CatalogFurnitureModels.Alias[][] _modelAliases = [];

    public ObjectCatalogSection(ObjectCatalogKind kind, string displayName, IReadOnlyList<ObjectCatalogEntry> entries)
    {
        Kind = kind;
        DisplayName = displayName;
        _entries = entries as ObjectCatalogEntry[] ?? entries.ToArray();
        _allEntries = new(_entries);
        _entriesByPlacementPath = new Dictionary<string, int>(_entries.Length, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < _entries.Length; ++i)
        {
            _entriesByPlacementPath[GameAssetPathRules.NormalizeGamePath(_entries[i].PlacementPath)] = i;
        }

        if (kind == ObjectCatalogKind.Furniture)
        {
            _furnitureModels = new(_entries);
            _defaultFurnitureResults = new(_entries);
        }

        _entrySearch = new(this);
        _furnitureSearch = new(this);
        FilterOptions = kind switch
        {
            ObjectCatalogKind.Furniture => BuildCategoryFilterCounts(_entries),
            ObjectCatalogKind.BgObject or ObjectCatalogKind.Vfx => BuildFilterCounts(_entries),
            _ => [],
        };
    }

    private ObjectCatalogSection(ObjectCatalogSection models, CatalogFurnitureModels.Alias[][] aliases)
    {
        Kind = models.Kind;
        DisplayName = models.DisplayName;
        _entries = models._entries;
        _allEntries = models._allEntries;
        _entriesByPlacementPath = models._entriesByPlacementPath;
        FilterOptions = models.FilterOptions;
        _defaultFurnitureResults = models._defaultFurnitureResults;
        _searchIndex = Volatile.Read(ref models._searchIndex);
        _modelAliases = aliases;
        _entrySearch = new(this);
        _furnitureSearch = new(this);
    }

    private ObjectCatalogSection(
        ObjectCatalogSection furniture,
        ObjectCatalogEntry[] entries,
        int[] updatedIds,
        CancellationToken cancellationToken,
        out HashSet<string> updatedModelPaths)
    {
        Kind = furniture.Kind;
        DisplayName = furniture.DisplayName;
        _entries = entries;
        _allEntries = new(entries);
        _entriesByPlacementPath = furniture._entriesByPlacementPath;
        FilterOptions = furniture.FilterOptions;
        _defaultFurnitureResults = furniture._defaultFurnitureResults!.WithEntries(entries);
        _furnitureModels = furniture._furnitureModels!.WithPreviewUpdates(
            furniture._entries, entries, updatedIds, cancellationToken, out updatedModelPaths);
        _entrySearch = new(this);
        _furnitureSearch = new(this);
        _searchIndex = Volatile.Read(ref furniture._searchIndex)?.WithEntries(entries);
    }

    public ObjectCatalogKind Kind { get; }
    public string DisplayName { get; }
    public IReadOnlyList<ObjectCatalogEntry> Entries => _entries;
    public IReadOnlyList<ObjectCatalogFilterCount> FilterOptions { get; }
    public int Count => _entries.Length;

    public bool TryResolveEntry(string placementPath, [NotNullWhen(true)] out ObjectCatalogEntry? entry)
    {
        if (_entriesByPlacementPath.TryGetValue(GameAssetPathRules.NormalizeGamePath(placementPath), out int index))
        {
            entry = _entries[index];
            return true;
        }

        entry = null;
        return false;
    }

    public IReadOnlyList<ObjectCatalogFurnitureResult> FindFurnitureByModel(string modelPath)
        => _furnitureModels?.Find(modelPath) ?? [];

    internal ObjectCatalogSection WithFurnitureAliases(
        ObjectCatalogSection furniture,
        CancellationToken cancellationToken = default,
        HashSet<string>? updatedPaths = null)
    {
        CatalogFurnitureModels models = furniture._furnitureModels!;
        CatalogFurnitureModels.Alias[][] aliases = updatedPaths is null
            ? models.GetAliases(_entriesByPlacementPath, _entries.Length, cancellationToken)
            : models.WithUpdatedAliases(_modelAliases, _entriesByPlacementPath, _entries.Length, updatedPaths, cancellationToken);
        return ReferenceEquals(aliases, _modelAliases) ? this : new(this, aliases);
    }

    /// <summary> replaces completed previews while preserving furniture identity, order and variants </summary>
    internal ObjectCatalogSection WithFurniturePreviewUpdates(
        IReadOnlyDictionary<string, ObjectCatalogEntry> updates,
        CancellationToken cancellationToken,
        out HashSet<string> updatedModelPaths)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (updates.Count == 0)
        {
            updatedModelPaths = new(StringComparer.OrdinalIgnoreCase);
            return this;
        }

        ObjectCatalogEntry[] entries = (ObjectCatalogEntry[])_entries.Clone();
        int[] ids = new int[updates.Count];
        int offset = 0;
        foreach ((string path, ObjectCatalogEntry entry) in updates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int id = _entriesByPlacementPath[path];
            entries[id] = entry;
            ids[offset++] = id;
        }

        return new(this, entries, ids, cancellationToken, out updatedModelPaths);
    }

    internal void PrepareSearchIndex(LoadProgress progress)
        => _ = GetSearchIndex(progress);

    private ObjectCatalogSearchIndex GetSearchIndex(LoadProgress progress = default)
    {
        progress.CancellationToken.ThrowIfCancellationRequested();

        if (Volatile.Read(ref _searchIndex) is { } ready)
        {
            progress.Report(1d);
            progress.CancellationToken.ThrowIfCancellationRequested();
            return ready;
        }

        lock (_cacheLock)
        {
            ObjectCatalogSearchIndex result = _searchIndex ?? ObjectCatalogSearchIndex.Build(_entries, progress);
            progress.CancellationToken.ThrowIfCancellationRequested();
            Volatile.Write(ref _searchIndex, result);
            return result;
        }
    }

    public IReadOnlyList<ObjectCatalogEntry> Filter(string searchText, string selectedFilter = "")
        => _entrySearch.Filter(searchText, selectedFilter);

    public IReadOnlyList<ObjectCatalogFurnitureResult> FilterFurniture(string searchText, string category)
        => _furnitureSearch.Filter(searchText, category);

    private abstract class SectionSearch<T>(ObjectCatalogSection section, IReadOnlyList<T> all)
    {
        protected ObjectCatalogSection Section { get; } = section;
        protected IReadOnlyList<T> All { get; } = all;
        private string? _searchText;
        private string? _selectedFilter;
        private CatalogEntryResults? _paths;
        private IReadOnlyList<T>? _results;

        public IReadOnlyList<T> Filter(string searchText, string selectedFilter)
        {
            searchText = TextUtility.TrimOrEmpty(searchText);
            selectedFilter = TextUtility.TrimOrEmpty(selectedFilter);

            if (searchText.Length == 0 && selectedFilter.Length == 0)
            {
                return All;
            }

            lock (Section._cacheLock)
            {
                if (!string.Equals(_searchText, searchText, StringComparison.Ordinal))
                {
                    _searchText = null;
                    _results = null;
                    ObjectCatalogSearchQuery query = ObjectCatalogSearchQuery.Parse(searchText);
                    _paths = Section.GetPathMatches(query);

                    if (_paths is null)
                    {
                        SearchText(query);
                    }

                    _searchText = searchText;
                }

                if (_results is null || !string.Equals(selectedFilter, _selectedFilter, StringComparison.OrdinalIgnoreCase))
                {
                    _results = Select(_paths, selectedFilter);
                    _selectedFilter = selectedFilter;
                }

                return _results;
            }
        }

        protected abstract void SearchText(ObjectCatalogSearchQuery query);
        protected abstract IReadOnlyList<T> Select(CatalogEntryResults? paths, string selectedFilter);
    }

    private sealed class EntrySearch(ObjectCatalogSection section) : SectionSearch<ObjectCatalogEntry>(section, section.Entries)
    {
        private ObjectCatalogSearchIndex.TextMatches? _matches;

        protected override void SearchText(ObjectCatalogSearchQuery query)
            => (_matches ??= new(Section.GetSearchIndex())).Search(query, Section._modelAliases);

        protected override IReadOnlyList<ObjectCatalogEntry> Select(CatalogEntryResults? paths, string selectedFilter)
            => paths is null ? _matches!.Filter(selectedFilter) : paths.Filter(selectedFilter);
    }

    private sealed class FurnitureSearch(ObjectCatalogSection section)
        : SectionSearch<ObjectCatalogFurnitureResult>(section, (IReadOnlyList<ObjectCatalogFurnitureResult>?)section._defaultFurnitureResults ?? [])
    {
        private CatalogFurnitureSearch? _matches;

        protected override void SearchText(ObjectCatalogSearchQuery query)
            => (_matches ??= new(Section._entries, Section.GetSearchIndex())).Search(query);

        protected override IReadOnlyList<ObjectCatalogFurnitureResult> Select(CatalogEntryResults? paths, string selectedFilter)
            => paths switch
            {
                null => _matches!.Filter(selectedFilter),
                { IsFull: true } when selectedFilter.Length == 0 => All,
                _ => CatalogFurnitureSearch.Browse(paths, selectedFilter),
            };
    }

    private CatalogEntryResults? GetPathMatches(ObjectCatalogSearchQuery query)
    {
        if (Kind == ObjectCatalogKind.Furniture && query.FileName is { } fileName)
        {
            return GetSearchIndex().FilterFileName(fileName);
        }

        if (query.Tokens.Length != 0)
        {
            return null;
        }

        if (query.PathFragment is { } fragment)
        {
            return Kind == ObjectCatalogKind.Furniture ? CatalogEntryResults.Empty : GetSearchIndex().FilterPath(fragment);
        }

        if (query.ExactPath.Length == 0)
        {
            return _allEntries;
        }

        return _entriesByPlacementPath.TryGetValue(query.ExactPath, out int id)
            ? CatalogEntryResults.Create(_entries, [id]) : CatalogEntryResults.Empty;
    }

    private static ObjectCatalogFilterCount[] BuildFilterCounts(ReadOnlySpan<ObjectCatalogEntry> entries)
    {
        Dictionary<string, int> counts = new(StringComparer.OrdinalIgnoreCase);
        foreach (ObjectCatalogEntry entry in entries)
        {
            string label = entry.FilterLabel;

            if (string.IsNullOrWhiteSpace(label))
            {
                continue;
            }

            IncrementFilterCount(counts, label);
        }

        return MaterializeFilterCounts(counts);
    }

    private static ObjectCatalogFilterCount[] BuildCategoryFilterCounts(ReadOnlySpan<ObjectCatalogEntry> entries)
    {
        Dictionary<string, int> counts = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> entryCategories = new(StringComparer.OrdinalIgnoreCase);
        foreach (ObjectCatalogEntry entry in entries)
        {
            if (entry.FurnitureInfo is not { } furniture)
            {
                continue;
            }

            entryCategories.Clear();
            IReadOnlyList<ObjectCatalogFurnitureVariant> variants = furniture.Variants;
            for (int i = 0; i < variants.Count; ++i)
            {
                string category = variants[i].Category;

                if (!string.IsNullOrWhiteSpace(category) && entryCategories.Add(category))
                {
                    IncrementFilterCount(counts, category);
                }
            }
        }

        return MaterializeFilterCounts(counts);
    }

    private static void IncrementFilterCount(Dictionary<string, int> counts, string label)
        => counts[label] = counts.TryGetValue(label, out int count)
            ? count + 1
            : 1;

    private static ObjectCatalogFilterCount[] MaterializeFilterCounts(Dictionary<string, int> counts)
    {
        if (counts.Count == 0)
        {
            return [];
        }

        ObjectCatalogFilterCount[] filterCounts = new ObjectCatalogFilterCount[counts.Count];
        var index = 0;
        foreach ((string label, int count) in counts)
        {
            filterCounts[index++] = new ObjectCatalogFilterCount(label, count);
        }

        Array.Sort(filterCounts, static (left, right) =>
        {
            var countComparison = right.Count.CompareTo(left.Count);
            return countComparison != 0
                ? countComparison
                : StringComparer.OrdinalIgnoreCase.Compare(left.Label, right.Label);
        });

        return filterCounts;
    }
}