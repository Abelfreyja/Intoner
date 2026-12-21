using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Intoner.UI.Performance;
using System.Numerics;

namespace Intoner.Objects.UI.Components
{
    internal sealed class EditorOverflowMenu<TItem>
    {
        private readonly Func<TItem, string>                  _getId;
        private readonly EditorSearchField.LabelFilter<TItem> _choices;
        private readonly StringComparison                     _idComparison;

        private string _search = string.Empty;

        public EditorOverflowMenu(Func<TItem, string> getId, Func<TItem, string> getLabel,
            StringComparison idComparison = StringComparison.Ordinal)
        {
            _getId        = getId;
            _choices      = new(getLabel);
            _idComparison = idComparison;
        }

        public string Draw(string id, IReadOnlyList<TItem> items, string selectedId, bool open,
            Vector2 min, Vector2 max, Vector4 accent, string searchHint,
            Func<TItem, bool, Vector4, float, bool> drawItem, IUiOverlayTarget? overlayTarget = null)
        {
            if (!open && !ImGui.IsPopupOpen(id))
            {
                return selectedId;
            }

            if (open)
            {
                _search = string.Empty;
            }

            float popupWidth = MathF.Min(max.X - min.X, EditorLayout.Scaled(292f));
            Vector2 anchor = new(max.X - popupWidth, max.Y + EditorLayout.Scaled(4f));
            using ImRaii.ColorDisposable background = ImRaii.PushColor(ImGuiCol.PopupBg, ThemeColors.WindowBg with { W = 1f })
                .Push(ImGuiCol.Border, ThemeColors.Border with { W = 0.85f });
            using ImRaii.StyleDisposable popupStyle = ImRaii.PushStyle(ImGuiStyleVar.PopupRounding, EditorLayout.Scaled(6f))
                .Push(ImGuiStyleVar.PopupBorderSize, EditorLayout.Scaled(1f));
            using EditorContextMenu.PopupScope popup = EditorContextMenu.BeginDropdown(id, open, anchor, popupWidth);

            if (!popup)
            {
                return selectedId;
            }

            if (ImGui.IsKeyPressed(ImGuiKey.Escape) && !ImGui.GetIO().WantTextInput
                && ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows))
            {
                ImGui.CloseCurrentPopup();
                return selectedId;
            }

            float inset = EditorLayout.Scaled(4f);
            float contentWidth = MathF.Max(1f, ImGui.GetContentRegionAvail().X - inset * 2f);
            Vector2 searchStart = ImGui.GetCursorScreenPos() + new Vector2(inset);
            ImGui.SetCursorScreenPos(searchStart);
            bool filterChanged = EditorSearchField.Draw("overflowSearch", ref _search,
                new EditorSearchFieldOptions(searchHint, accent, Width: contentWidth));
            var matches = _choices.Match(items, _search);

            float rowHeight = EditorContextMenu.ItemHeight;
            float rowSpacing = EditorLayout.Scaled(2f);
            float listHeight = MathF.Max(EditorLayout.Scaled(120f), Math.Min(8, items.Count) * (rowHeight + rowSpacing));
            bool revealSelected = ImGui.IsWindowAppearing();
            Vector2 listStart = new(searchStart.X, ImGui.GetItemRectMax().Y + EditorLayout.Scaled(9f));
            float availableHeight = ImGui.GetWindowViewport().WorkPos.Y + ImGui.GetWindowViewport().WorkSize.Y
                - listStart.Y - EditorLayout.Scaled(12f);
            listHeight = MathF.Min(listHeight, MathF.Max(rowHeight, availableHeight));
            ImGui.SetCursorScreenPos(listStart);
            using ImRaii.ColorDisposable childBackground = ImRaii.PushColor(ImGuiCol.ChildBg, Vector4.Zero);
            using ImRaii.StyleDisposable listPadding = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, Vector2.Zero);
            using (EditorScrollList.EditorScrollListScope list = EditorScrollList.Begin("overflowResults", new Vector2(contentWidth, listHeight),
                       EditorScrollListOptions.Panel(ThemeColors.WindowBg, EditorLayout.Scaled(6f), accent) with { OverlayTarget = overlayTarget }))
            {
                if (list)
                {
                    if (filterChanged)
                    {
                        ImGui.SetScrollY(0f);
                    }

                    int focusIndex = revealSelected && !filterChanged ? FindSelectedIndex(matches, selectedId) : -1;

                    if (matches.Count == 0)
                    {
                        EditorEmptyState.Draw("No matching items", listHeight);
                    }

                    using UiVirtualList.Scope rows = UiVirtualList.Begin(matches.Count,
                        UiVirtualListOptions.Rows(rowHeight, rowSpacing) with { FocusIndex = focusIndex });

                    while (rows.Step())
                    {
                        for (int index = rows.DisplayStart; index < rows.DisplayEnd; ++index)
                        {
                            TItem item = matches[index];
                            string itemId = _getId(item);

                            bool selected = string.Equals(itemId, selectedId, _idComparison);

                            if (drawItem(item, selected, accent, rowHeight))
                            {
                                selectedId = itemId;
                            }

                            if (revealSelected && selected)
                            {
                                ImGui.SetKeyboardFocusHere(-1);
                            }

                            rows.FinishItem(index);
                        }
                    }
                }
            }

            overlayTarget?.CaptureCurrentWindow();
            return selectedId;
        }

        private int FindSelectedIndex(IReadOnlyList<TItem> matches, string selectedId)
        {
            for (int index = 0; index < matches.Count; ++index)
            {
                if (string.Equals(_getId(matches[index]), selectedId, _idComparison))
                {
                    return index;
                }
            }

            return -1;
        }
    }
}
