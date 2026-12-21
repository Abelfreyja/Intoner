using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility.Raii;
using Intoner.UI.Performance;
using System.Numerics;

namespace Intoner.Objects.UI.Components;

internal readonly record struct EditorComboSearch(string Id, string Hint, bool ClearOnOpen = false);

/// <summary> lays out property choices with optional search and reveals the selection on open </summary>
internal sealed class EditorChoiceCombo<T>(Func<T, string> label, Func<T, EditorImage?>? image = null,
    Func<T, string>? rowId = null, EditorComboSearch? search = null) where T : class
{
    public Func<T, string>? GroupLabel { get; init; }
    public string EmptyText { get; init; } = "No matches";

    private List<(T? Choice, string? Heading)>? _grouped;
    private EditorSearchField.LabelFilter<T>? _filter;
    private string _search = string.Empty;
    private float _maximumHeight;
    private UiVirtualListOptions _rows;
    private T? _selected;
    private (T Item, EditorImage? Image)? _preview;

    private static float Inset => EditorLayout.Scaled(10f);

    public ImRaii.ComboDisposable Begin(string id, T? selected, string? preview = "")
    {
        _selected = selected;
        _preview = null;
        ImGuiViewportPtr viewport = ImGui.GetWindowViewport();
        Vector2 margin = ImGui.GetStyle().DisplaySafeAreaPadding;
        float width = MathF.Min(MathF.Max(ImGui.CalcItemWidth(), EditorLayout.Scaled(260f)), MathF.Max(1f, viewport.WorkSize.X - 2f * margin.X));
        float top = ImGui.GetCursorScreenPos().Y - viewport.WorkPos.Y;
        float below = viewport.WorkSize.Y - top - ImGui.GetFrameHeight();
        _maximumHeight = MathF.Max(1f, MathF.Floor(MathF.Max(top, below) - margin.Y));
        ImGui.SetNextWindowSizeConstraints(new Vector2(width, 0f), new Vector2(width, _maximumHeight));

        // ImGui uses the field's horizontal frame padding for the combo window
        using var padding = ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(Inset, ImGui.GetStyle().FramePadding.Y))
            .Push(ImGuiStyleVar.WindowPadding, new Vector2(Inset));
        using var background = ImRaii.PushColor(ImGuiCol.PopupBg, ThemeColors.WindowBg with { W = 1f });
        return EditorFieldFrame.Combo(id, preview);
    }

    public void DrawPreview(T? selected, string fallback = "", string? tooltip = null)
    {
        if (!ImGui.IsItemVisible())
            return;

        EditorImage? itemIcon = null;
        if (selected is not null)
            itemIcon = _preview is { } preview && EqualityComparer<T>.Default.Equals(preview.Item, selected)
                ? preview.Image : image?.Invoke(selected);
        _preview = null;
        string text = selected is null ? fallback : label(selected);
        EditorFieldFrame.DrawComboPreview(text, itemIcon, tooltip);
    }

    public T? Draw<TSource>(string id, T? selected, string tooltip, TSource source, Func<TSource, IReadOnlyList<T>> getItems)
    {
        T? picked = null;
        using (var combo = Begin(id, selected, selected is null ? null : string.Empty))
        {
            if (combo)
            {
                using var list = BeginResults(getItems(source), out var matches, reserveEmptyRow: true);

                if (list)
                {
                    if (matches.Count == 0)
                        ImGui.TextDisabled(EmptyText);
                    else
                        picked = DrawChoices(matches);
                }
            }
        }

        DrawPreview(picked ?? selected, tooltip: tooltip);
        return picked;
    }

    public EditorScrollList.EditorScrollListScope BeginResults(
        IReadOnlyList<T> items, out IReadOnlyList<T> matches, int pinnedRows = 0, bool reserveEmptyRow = false)
    {
        bool opening = ImGui.IsWindowAppearing();
        bool changed = false;
        matches = items;

        if (search is { } field)
        {
            if (opening)
            {
                if (field.ClearOnOpen)
                    _search = string.Empty;

                ImGui.SetKeyboardFocusHere();
            }

            changed = EditorSearchField.Draw(field.Id, ref _search, new(field.Hint, ThemeColors.AccentPrimary));
            _filter ??= new(label);
            matches = _filter.Match(items, _search.Trim());
        }

        _rows = UiVirtualListOptions.Rows(EditorContextMenu.ItemHeight, ImGui.GetStyle().ItemSpacing.Y);

        if (GroupLabel is not null)
        {
            _grouped ??= [];
            _grouped.Clear();
            string? last = null;
            for (int i = 0; i < matches.Count; ++i)
            {
                T item = matches[i];
                string heading = GroupLabel(item);
                if (!string.Equals(heading, last, StringComparison.Ordinal))
                    _grouped.Add((null, heading));
                _grouped.Add((item, null));
                last = heading;
            }
        }

        int resultRows = _grouped?.Count ?? matches.Count;
        if (opening && _selected is not null)
        {
            for (int i = 0; i < resultRows; ++i)
            {
                if (EqualityComparer<T>.Default.Equals(_grouped is null ? matches[i] : _grouped[i].Choice, _selected))
                {
                    _rows = _rows with { FocusIndex = i };
                    break;
                }
            }
        }

        if (reserveEmptyRow)
            resultRows = Math.Max(1, resultRows);
        int visibleRows = Math.Clamp(resultRows + pinnedRows, 1, 12);
        float height = visibleRows * _rows.ItemHeight + (visibleRows - 1) * _rows.ItemSpacingY;
        float available = _maximumHeight - ImGui.GetCursorPosY() - Inset;
        var list = EditorScrollList.Begin("##results", new Vector2(0f, MathF.Max(1f, MathF.Min(MathF.Ceiling(height), available))),
            EditorScrollListOptions.Panel(ThemeColors.WindowBg, EditorLayout.Scaled(4f), ThemeColors.AccentPrimary));

        if (list.Success && (changed || opening && _rows.FocusIndex < 0))
            ImGui.SetScrollY(0f);

        return list;
    }

    public T? DrawChoices(IReadOnlyList<T> matches)
    {
        T? picked = null;
        using var rows = UiVirtualList.Begin(_grouped?.Count ?? matches.Count, _rows);
        while (rows.Step())
        {
            for (int i = rows.DisplayStart; i < rows.DisplayEnd; ++i)
            {
                var (item, heading) = _grouped is null ? (matches[i], null) : _grouped[i];
                if (item is null)
                {
                    float padding = _rows.ItemHeight - ImGui.GetTextLineHeight();
                    float top = MathF.Floor(padding / 2f);
                    ImGui.Dummy(new Vector2(0, top));
                    EditorContextMenu.DrawFirstSectionLabel(heading!);
                    ImGui.Dummy(new Vector2(0, padding - top));
                }
                else
                {
                    string text = label(item);
                    bool selected = EqualityComparer<T>.Default.Equals(item, _selected);
                    EditorImage? icon = image?.Invoke(item);
                    if (EditorContextMenu.DrawChoice(rowId?.Invoke(item) ?? text, text, selected,
                            ThemeColors.AccentPrimary, height: _rows.ItemHeight, itemIcon: icon))
                    {
                        picked = item;
                        _preview = (item, icon);
                    }
                    else if (selected && picked is null)
                    {
                        _preview = (item, icon);

                        if (search is null && i == _rows.FocusIndex)
                            ImGui.SetItemDefaultFocus();
                    }
                }

                rows.FinishItem(i);
            }
        }

        return picked;
    }
}
