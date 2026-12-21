using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Intoner.Objects.Library;
using Intoner.Objects.UI.Components;
using Intoner.Services.Configuration;
using Intoner.UI.Performance;
using System.Numerics;

namespace Intoner.Objects.UI;

internal sealed partial class ObjectLibraryBrowser
{
    private void DrawLibraryRows(LibraryBrowserView view)
    {
        SceneListRow.Metrics folderMetrics = SceneListRow.ResolveMetrics(SceneListRowSize.Compact) with
        {
            EdgeInset = 0f,
            ItemHeight = EditorLayout.Scaled(48f),
        };
        float itemSpacing = EditorLayout.ResolveObjectListItemSpacingY();
        using var zeroSpacing = ImRaii.PushStyle(
            ImGuiStyleVar.ItemSpacing,
            new Vector2(ImGui.GetStyle().ItemSpacing.X, 0f));
        ImGui.Dummy(new Vector2(0f, EditorLayout.Scaled(2f)));

        UiVirtualList.Draw(view.RootEntries, UiVirtualListOptions.Rows(folderMetrics.ItemHeight, itemSpacing),
            (entry, _) => DrawLibraryEntry(entry, view.SelectableOrder, folderMetrics));

        if (view.RootEntries.Count > 0 && view.RootGroups.Count > 0)
        {
            ImGui.Dummy(new Vector2(0f, folderMetrics.ItemSpacing));
        }

        for (int groupIndex = 0; groupIndex < view.RootGroups.Count; ++groupIndex)
        {
            DrawLibraryGroupTree(view.RootGroups[groupIndex], view.SelectableOrder, folderMetrics, depth: 0);

            if (groupIndex + 1 < view.RootGroups.Count)
            {
                ImGui.Dummy(new Vector2(0f, folderMetrics.ItemSpacing));
            }
        }
    }

    private SceneListRow.RowGeometry DrawLibraryEntry(
        ObjectLibraryEntry entry,
        IReadOnlyList<Guid> selectableOrder,
        SceneListRow.Metrics metrics,
        int depth = 0)
    {
        bool available = entry.Preset is null || _createActions.CanUseLibraryPreset(entry.Preset);
        var (badge, itemIconId) = entry.Preset is { } preset ? ResolveLibraryRowMetadata(preset) : default;
        ObjectBrowserRowRenderer.ObjectBrowserRow row = new()
        {
            Id = $"library:{entry.Id}",
            Title = entry.Name,
            TitleIcon = entry.Environment is null ? null : SceneEnvironmentControls.Icon,
            Detail = ObjectEditorCatalog.BuildLibraryEntryDetail(entry),
            TrailingBadge = badge,
            ItemIconId = itemIconId,
            Selected = _browserSelection.Library.Selection.Contains(entry.Id),
            Disabled = !available,
        };
        EditorListCard.Interaction interaction = _browserRows.DrawObjectBrowserRow(
            row,
            metrics.ItemHeight,
            () => HandleLibrarySelection(entry.Id, selectableOrder),
            metrics.LeftInset(depth),
            metrics.EdgeInset);

        using (EditorContextMenu.PopupScope contextMenu = EditorContextMenu.BeginForLastItem($"##objectLibraryEntry:{entry.Id}:context"))
        {
            if (contextMenu)
            {
                if (ImGui.IsWindowAppearing())
                    _ = _browserSelection.Library.Selection.TrySelectForContextMenu(entry.Id);

                DrawLibraryEntryContextMenu(entry);
            }
        }

        return new SceneListRow.RowGeometry(interaction.Min, interaction.Max);
    }

    private SceneListRow.RowGeometry DrawLibraryGroupTree(
        LibraryBrowserView.Group group,
        IReadOnlyList<Guid> selectableOrder,
        SceneListRow.Metrics metrics,
        int depth)
    {
        Vector4 accent = FolderColorPicker.ResolveAccent(group.Source.Color);
        bool isPrefab = group.Source is ObjectLibraryPrefab;
        SceneListRow.Folder row = new()
        {
            Id = $"objectLibraryGroup:{group.Source.Id}",
            Name = group.Source.Name,
            Detail = ObjectEditorCatalog.FormatLibraryMembers(group.Counts, saved: true),
            Accent = accent,
            TypeIcon = isPrefab ? FontAwesomeIcon.Cubes : null,
            TypeLabel = isPrefab ? "Prefab" : null,
            ChildCount = group.Counts.Total,
            Collapsed = !group.Expanded,
        };
        SceneListRow.FolderResult result = _sceneListRow.DrawFolder(
            row,
            metrics,
            (Browser: this, Group: group),
            static context => context.Browser.DrawLibraryGroupContextMenu(context.Group),
            allowCollapse: string.IsNullOrWhiteSpace(_browserSelection.Library.Filter),
            depth: depth);

        if (result.Collapsed != row.Collapsed)
            _browserSelection.Library.SetExpanded(group.Source.Id, !result.Collapsed);

        if (!result.Collapsed)
        {
            SceneListRow.DrawFolderChildren(group.VisibleMembers, group.Children, metrics, accent, depth,
                (Browser: this, Order: selectableOrder, Metrics: metrics),
                static (entry, childDepth, context) => context.Browser.DrawLibraryEntry(entry, context.Order, context.Metrics, childDepth),
                static (child, childDepth, context) => context.Browser.DrawLibraryGroupTree(child, context.Order, context.Metrics, childDepth));
        }

        return result.Geometry;
    }

    private void HandleLibrarySelection(Guid entryId, IReadOnlyList<Guid> selectableOrder)
    {
        var selection = _browserSelection.Library.Selection;
        if (!SceneListRow.Select(selection, entryId, selectableOrder) || selection.Primary is not { } primaryId)
            return;

        ObjectLibraryEntry? primary = ObjectLibraryQuery.FindEntry(_objectLibrary.Current, primaryId);
        if (primary?.Preset is { } preset && _createActions.CanUseLibraryPreset(preset))
        {
            _draft.ApplyLibraryPreset(preset);
        }
    }
}
