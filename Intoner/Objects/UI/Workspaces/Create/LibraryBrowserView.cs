using Intoner.Objects.Library;
using Intoner.Objects.Utils;
using Intoner.Scene;

namespace Intoner.Objects.UI;

internal sealed class LibraryBrowserView(
    IReadOnlyList<ObjectLibraryEntry> rootEntries,
    IReadOnlyList<LibraryBrowserView.Group> rootGroups,
    IReadOnlyList<Guid> selectableOrder)
{
    public sealed class Group(
        ObjectLibrarySnapshot library,
        ObjectLibraryGroup source,
        LibraryMemberCounts counts,
        IReadOnlyList<ObjectLibraryEntry> visibleMembers,
        IReadOnlyList<Group> children,
        bool expanded)
    {
        public bool Expanded { get; } = expanded;
        public ObjectLibraryGroup Source { get; } = source;
        public LibraryMemberCounts Counts { get; } = counts;
        public IReadOnlyList<ObjectLibraryEntry> VisibleMembers { get; } = visibleMembers;
        public IReadOnlyList<Group> Children { get; } = children;
        public int VisibleEntryCount { get; } = visibleMembers.Count + children.Sum(static child => child.VisibleEntryCount);
        public int VisibleRowCount { get; } = expanded ? 1 + visibleMembers.Count + children.Sum(static child => child.VisibleRowCount) : 1;

        public IReadOnlyList<ObjectLibraryEntry> GetEntries() => ObjectLibraryQuery.GetGroupEntries(library, Source);
    }

    public IReadOnlyList<ObjectLibraryEntry> RootEntries { get; } = rootEntries;
    public IReadOnlyList<Group> RootGroups { get; } = rootGroups;
    public IReadOnlyList<Guid> SelectableOrder { get; } = selectableOrder;
    public int VisibleEntryCount { get; } = rootEntries.Count + rootGroups.Sum(static group => group.VisibleEntryCount);
    public int VisibleRowCount { get; } = rootEntries.Count + rootGroups.Sum(static group => group.VisibleRowCount);

    public static LibraryBrowserView Create(
        ObjectLibrarySnapshot library,
        string filter,
        string kindFilter,
        IReadOnlySet<Guid> expandedGroups,
        Func<ObjectLibraryEntry, string> getSearchText)
    {
        string[] searchTokens = SearchTermUtility.BuildSearchTokens(filter);
        ObjectLibraryHierarchy hierarchy = ObjectLibraryHierarchy.Create(library);

        ObjectLibraryEntry[] rootEntries = ObjectLibraryQuery.GetDirectEntries(library, null)
            .Where(entry => MatchesKind(entry) && MatchesSearch(entry)).ToArray();
        List<Group> groups = BuildGroups(hierarchy.Roots, ancestorMatchesSearch: false, out _);
        List<Guid> selectableOrder = rootEntries.Select(static entry => entry.Id).ToList();
        foreach (Group group in groups)
        {
            AddSelectableEntries(group);
        }

        return new LibraryBrowserView(rootEntries, groups, selectableOrder);

        bool MatchesKind(ObjectLibraryEntry entry)
            => kindFilter.Length == 0
            || string.Equals(entry.Preset?.Kind.ToString() ?? SceneEnvironment.DefaultName, kindFilter, StringComparison.OrdinalIgnoreCase);

        bool MatchesSearch(ObjectLibraryEntry entry)
            => searchTokens.Length == 0
            || SearchTermUtility.MatchesSearchText(getSearchText(entry), searchTokens);

        List<Group> BuildGroups(IReadOnlyList<ObjectLibraryGroup> sources, bool ancestorMatchesSearch, out LibraryMemberCounts total)
        {
            total = default;
            List<Group> result = [];
            foreach (ObjectLibraryGroup source in sources.OrderBy(static group => group.Name, StringComparer.OrdinalIgnoreCase))
            {
                bool groupMatches = ancestorMatchesSearch
                    || searchTokens.Length == 0
                    || SearchTermUtility.MatchesSearchText(source.Name, searchTokens);
                var entries = ObjectLibraryQuery.GetDirectEntries(library, source);
                List<Group> children = BuildGroups(hierarchy.GetChildren(source.Id), groupMatches, out LibraryMemberCounts members);
                List<ObjectLibraryEntry> visibleMembers = [];
                foreach (ObjectLibraryEntry entry in entries)
                {
                    members = members.Add(entry);

                    if (MatchesKind(entry) && (groupMatches || MatchesSearch(entry)))
                        visibleMembers.Add(entry);
                }

                total = new(total.Objects + members.Objects, total.Environments + members.Environments);

                if (visibleMembers.Count > 0 || children.Count > 0 || groupMatches && kindFilter.Length == 0)
                {
                    result.Add(new Group(library, source, members, visibleMembers, children,
                        filter.Length > 0 || expandedGroups.Contains(source.Id)));
                }
            }

            return result;
        }

        void AddSelectableEntries(Group group)
        {
            if (!group.Expanded)
            {
                return;
            }

            foreach (ObjectLibraryEntry entry in group.VisibleMembers)
                selectableOrder.Add(entry.Id);

            foreach (Group child in group.Children)
            {
                AddSelectableEntries(child);
            }
        }
    }
}
