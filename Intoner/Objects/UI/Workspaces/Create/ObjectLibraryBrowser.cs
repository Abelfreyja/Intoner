using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Intoner.Objects.Catalog;
using Intoner.Objects.Library;
using Intoner.Objects.Models;
using Intoner.Objects.UI.Components;
using Intoner.Objects.UI.Services;
using System.Numerics;

namespace Intoner.Objects.UI;

internal sealed partial class ObjectLibraryBrowser
{
    private readonly ObjectEditorCatalog _catalogInfo;
    private readonly IObjectLibrary _objectLibrary;
    private readonly LibraryPresetMenu _presetMenu;
    private readonly LibraryDialogs _dialogs;
    private readonly IObjectClipboardService _objectClipboard;
    private readonly SceneListRow _sceneListRow;
    private readonly EditorFilterBar _filterBar;
    private readonly ObjectBrowserRowRenderer _browserRows;
    private readonly CreateBrowserSelection _browserSelection;
    private readonly ObjectCreationDraft _draft;
    private readonly ObjectCreateActions _createActions;
    private readonly ObjectBrowserPanel _browserPanel;
    private readonly CatalogLibraryStatus _libraryStatus;
    private LibraryKindCountsCache? _libraryKindCountsCache;

    public ObjectLibraryBrowser(
        ObjectEditorCatalog catalogInfo,
        IObjectLibrary objectLibrary,
        LibraryPresetMenu presetMenu,
        LibraryDialogs dialogs,
        IObjectClipboardService objectClipboard,
        SceneListRow sceneListRow,
        EditorFilterBar filterBar,
        ObjectBrowserRowRenderer browserRows,
        CreateBrowserSelection browserSelection,
        ObjectCreationDraft draft,
        ObjectCreateActions createActions,
        ObjectBrowserPanel browserPanel,
        CatalogLibraryStatus libraryStatus)
    {
        _catalogInfo           = catalogInfo;
        _objectLibrary         = objectLibrary;
        _presetMenu            = presetMenu;
        _dialogs               = dialogs;
        _objectClipboard       = objectClipboard;
        _sceneListRow          = sceneListRow;
        _filterBar             = filterBar;
        _browserRows           = browserRows;
        _browserSelection      = browserSelection;
        _draft                 = draft;
        _createActions         = createActions;
        _browserPanel          = browserPanel;
        _libraryStatus         = libraryStatus;
    }

    private (EditorBadge? Badge, uint? ItemIconId) ResolveLibraryRowMetadata(ObjectLibraryPreset preset)
    {
        if (preset.Model is LightModel light
         && ObjectEditorCatalog.FindLightCatalogEntry(light.LightType) is { } lightEntry)
        {
            return (ObjectEditorCatalog.ResolveLightTypeBadge(lightEntry), null);
        }

        if (preset.Model is BgObjectModel bgObject
         && _catalogInfo.ResolveBgObjectCatalogInfo(bgObject.ModelPath) is { } info)
        {
            return (_libraryStatus.CreateTerritoryUsageBadge(info), null);
        }

        if (preset.Model is FurnitureModel furniture
         && _catalogInfo.FindFurnitureCatalogVariant(furniture) is { } variant)
        {
            return (FurnitureDataTooltip.CreateBadge(variant), variant.IconId);
        }

        return default;
    }

    internal sealed record LibraryKindCountsCache(
        long Revision,
        IReadOnlyList<ObjectCatalogFilterCount> Counts);

    internal void DrawObjectLibraryBrowser(int catalogCount)
    {
        const string Id = "##objectLibrary";
        ObjectLibrarySnapshot library = _objectLibrary.Current;
        _browserSelection.Library.Prune(library);

        LibraryBrowserView view = _browserSelection.Library.GetView(library);
        IReadOnlyList<ObjectCatalogFilterCount> kindCounts = ResolveLibraryKindCounts(library);
        bool paste = false;
        float actionEdge = EditorIconButton.MeasureMaxEdge(FontAwesomeIcon.FolderPlus);
        bool filterChanged = _browserPanel.DrawBrowserHeader(
            new(Id, "Object Library", "search saved objects, folders, and prefabs"),
            new(library.Entries.Count, view.VisibleEntryCount, catalogCount),
            ref _browserSelection.Library.Filter,
            () => _filterBar.DrawCatalogFilterButtons("objectLibraryKinds", ref _browserSelection.Library.KindFilter, kindCounts),
            (new Vector2(EditorLayout.ResolveActionStripWidth(actionEdge, 2), actionEdge), () =>
            {
                bool canPasteLibraryGroup = _objectClipboard.CanPasteLibraryGroup();
                using (ImRaii.Disabled(!canPasteLibraryGroup))
                {
                    paste = EditorIconButton.DrawAccent(
                        "objectLibraryPaste",
                        FontAwesomeIcon.Paste,
                        canPasteLibraryGroup
                            ? "Paste a Library folder or prefab from the clipboard"
                            : "The clipboard does not contain a Library folder or prefab",
                        ThemeColors.AccentPrimary,
                        actionEdge);
                }

                ImGui.SameLine();
                if (EditorIconButton.DrawAccent(
                        "objectLibraryCreateFolder",
                        FontAwesomeIcon.FolderPlus,
                        "Create a Library folder",
                        ThemeColors.AccentPrimary,
                        actionEdge))
                {
                    _dialogs.CreateFolder();
                }
            }));

        if (paste)
        {
            PasteLibraryGroupFromClipboard();
        }

        if (paste || filterChanged)
        {
            view = _browserSelection.Library.GetView(_objectLibrary.Current);
        }

        _browserPanel.DrawCatalogEntriesPanel(
            Id,
            view.VisibleRowCount,
            "No saved objects, folders, or prefabs match this search.",
            () => DrawLibraryRows(view));
    }

    private void PasteLibraryGroupFromClipboard()
    {
        if (_objectClipboard.TryPasteLibraryGroup(out ObjectLibraryPasteResult result))
        {
            _browserSelection.Library.RevealPastedGroup(result);
        }
    }

    private IReadOnlyList<ObjectCatalogFilterCount> ResolveLibraryKindCounts(ObjectLibrarySnapshot library)
    {
        if (_libraryKindCountsCache is { } cache && cache.Revision == library.Revision)
        {
            return cache.Counts;
        }

        IReadOnlyList<ObjectCatalogFilterCount> counts = BuildLibraryKindCounts(library.Entries);
        _libraryKindCountsCache = new LibraryKindCountsCache(library.Revision, counts);
        return counts;
    }

    private static IReadOnlyList<ObjectCatalogFilterCount> BuildLibraryKindCounts(IReadOnlyList<ObjectLibraryEntry> entries)
        => Enum.GetValues<ObjectKind>()
            .Where(static kind => kind is ObjectKind.Furniture or ObjectKind.Light or ObjectKind.Vfx or ObjectKind.BgObject)
            .Select(kind => new ObjectCatalogFilterCount(
                kind.GetDisplayName(),
                entries.Count(entry => entry.Preset.Kind == kind)))
            .Where(static count => count.Count > 0)
            .ToArray();
}
