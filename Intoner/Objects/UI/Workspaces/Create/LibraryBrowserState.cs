using Intoner.Objects.Library;
using Intoner.Objects.UI.Services;
using Intoner.Objects.Utils;

namespace Intoner.Objects.UI;

internal sealed class LibraryBrowserState
{
    public EditorSelectionService Selection { get; } = new();
    public string Filter = string.Empty;
    public string KindFilter = string.Empty;
    private readonly HashSet<Guid> _expandedGroups = [];
    private long _revision = -1;
    private LibraryViewCache? _libraryViewCache;

    private sealed record LibraryViewCache(
        long Revision,
        string Filter,
        string KindFilter,
        LibraryBrowserView View);

    public LibraryBrowserView GetView(ObjectLibrarySnapshot library)
    {
        string normalizedFilter = TextUtility.TrimOrEmpty(Filter);
        string normalizedKind = TextUtility.TrimOrEmpty(KindFilter);
        if (_libraryViewCache is { } cache
         && cache.Revision == library.Revision
         && string.Equals(cache.Filter, normalizedFilter, StringComparison.Ordinal)
         && string.Equals(cache.KindFilter, normalizedKind, StringComparison.Ordinal))
        {
            return cache.View;
        }

        LibraryBrowserView view = LibraryBrowserView.Create(library, normalizedFilter, normalizedKind, _expandedGroups, ObjectEditorCatalog.BuildLibraryEntrySearchText);
        _libraryViewCache = new LibraryViewCache(
            library.Revision,
            normalizedFilter,
            normalizedKind,
            view);
        return view;
    }

    public void Prune(ObjectLibrarySnapshot library)
    {
        if (_revision == library.Revision)
        {
            return;
        }

        _revision = library.Revision;
        _ = Selection.TryPrune(library.Entries.Select(static entry => entry.Id).ToHashSet());
        HashSet<Guid> groupIds = library.Folders.Select(static folder => folder.Id)
            .Concat(library.Prefabs.Select(static prefab => prefab.Id))
            .ToHashSet();
        if (_expandedGroups.RemoveWhere(groupId => !groupIds.Contains(groupId)) > 0)
        {
            _libraryViewCache = null;
        }
    }

    public void SetExpanded(Guid groupId, bool expanded)
    {
        if (expanded ? _expandedGroups.Add(groupId) : _expandedGroups.Remove(groupId))
        {
            _libraryViewCache = null;
        }
    }

    public void Reveal(ObjectLibrarySnapshot library, ObjectLibraryEntry entry)
    {
        ClearFilters();
        ObjectLibraryHierarchy hierarchy = ObjectLibraryHierarchy.Create(library);
        Guid? groupId = hierarchy.GetEntryGroup(entry)?.Id;
        while (groupId is { } currentGroupId && hierarchy.TryGetGroup(currentGroupId, out ObjectLibraryGroup group))
        {
            SetExpanded(currentGroupId, true);
            groupId = group.ParentFolderId;
        }

        _ = Selection.TrySelect(entry.Id, toggleSelection: false);
    }

    public void RevealPastedGroup(ObjectLibraryPasteResult result)
    {
        ClearFilters();
        SetExpanded(result.Group.Id, true);
        _ = result.EntryIds.Count > 0
            ? Selection.TryReplaceSelection(result.EntryIds)
            : Selection.TryClear();
    }

    private void ClearFilters()
    {
        Filter = string.Empty;
        KindFilter = string.Empty;
    }
}
