using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Intoner.Objects.Api;
using Intoner.Objects.Utils;
using Intoner.Scene;
using System.Collections.Immutable;
using System.Numerics;

namespace Intoner.Objects.UI.Components
{
    internal sealed class SceneWorldSelector
    {
        private readonly ISceneLocationService _locations;
        private readonly Selection[] _selections;
        private readonly Dictionary<uint, DataCenterRow> _dataCenters;
        private int _visibleRows;
        private string _filter = string.Empty;
        private readonly Dictionary<ushort, bool?> _worldStates = [];
        private string _worldPreview = string.Empty;

        public SceneWorldSelector(ISceneLocationService locations, IEnumerable<ObjectWorldSelection?> originals)
        {
            _locations = locations;
            _selections = originals.Distinct().Select(static original => new Selection(original)).ToArray();
            _dataCenters = locations.PublicWorlds.GroupBy(static world => world.DataCenterId)
                .ToDictionary(static group => group.Key, static group => new DataCenterRow(group.ToArray()));
            _visibleRows = locations.PublicWorlds.Count + _dataCenters.Count;

            if (_selections.Length > 1)
            {
                foreach (DataCenterRow row in _dataCenters.Values)
                    row.Expanded = _selections.Any(selection => !selection.AllDataCenters && selection.DataCenterState(row.Worlds) != false);
            }

            RefreshWorldChange();
            OriginalLabel = _worldPreview;
        }

        public bool Changed { get; private set; }
        public bool HasInvalidSelection { get; private set; }
        public string OriginalLabel { get; }

        public ObjectWorldSelection? GetChange(ObjectWorldSelection? original)
        {
            if (!Changed)
            {
                return null;
            }

            Selection selection = _selections.First(candidate => candidate.Original == original);
            return selection.Value == original ? null : selection.Value;
        }

        public bool? AllDataCentersState { get; private set; }

        public bool? GetDataCenterState(uint id) => _dataCenters[id].Included;

        public bool? GetWorldState(SceneWorldInfo world)
        {
            if (!_worldStates.TryGetValue(world.Id, out bool? state))
            {
                state = SharedState(world, static (selection, row) => selection.IncludesWorld(row));
                _worldStates.Add(world.Id, state);
            }

            return state;
        }

        private bool? SharedState<TRow>(TRow row, Func<Selection, TRow, bool?> read)
        {
            bool? first = read(_selections[0], row);
            for (int i = 1; first.HasValue && i < _selections.Length; ++i)
            {
                if (read(_selections[i], row) != first)
                    return null;
            }

            return first;
        }

        public void SelectAllDataCenters(bool selected)
        {
            foreach (Selection selection in _selections)
            {
                selection.AllDataCenters = selected;
                selection.DataCenters.Clear();
                selection.Worlds.Clear();
                RefreshSelection(selection);
            }

            RefreshWorldChange();
        }

        public void SelectDataCenter(uint id, bool selected)
        {
            if (!_dataCenters.TryGetValue(id, out DataCenterRow? row))
            {
                return;
            }

            foreach (Selection selection in _selections)
            {
                if (selection.DataCenterState(row.Worlds) == selected)
                {
                    continue;
                }

                ExpandAllDataCenters(selection);
                foreach (SceneWorldInfo world in row.Worlds)
                {
                    selection.Worlds.Remove(world.Id);
                }

                if (selected)
                {
                    selection.DataCenters.Add(id);
                }
                else
                {
                    selection.DataCenters.Remove(id);
                }

                RefreshSelection(selection);
            }

            RefreshWorldChange();
        }

        public void SelectWorld(ushort id, bool selected)
        {
            if (!_locations.TryResolveWorld(id, out SceneWorldInfo? world)
                || !_dataCenters.TryGetValue(world.DataCenterId, out DataCenterRow? row))
            {
                return;
            }

            foreach (Selection selection in _selections)
            {
                if (selection.IncludesWorld(world) == selected)
                {
                    continue;
                }

                ExpandAllDataCenters(selection);

                if (selection.DataCenters.Remove(world.DataCenterId))
                {
                    foreach (SceneWorldInfo sibling in row.Worlds)
                    {
                        selection.Worlds.Add(sibling.Id);
                    }
                }

                if (selected)
                {
                    selection.Worlds.Add(id);
                }
                else
                {
                    selection.Worlds.Remove(id);
                }

                RefreshSelection(selection);
            }

            RefreshWorldChange();
        }

        private void ExpandAllDataCenters(Selection selection)
        {
            if (selection.AllDataCenters)
            {
                selection.DataCenters.UnionWith(_dataCenters.Keys);
                selection.AllDataCenters = false;
            }
        }

        private void RefreshSelection(Selection selection)
        {
            selection.Value = null;

            if (selection.AllDataCenters || selection.DataCenters.Count != 0 || selection.Worlds.Count != 0)
            {
                ObjectWorldSelection candidate = new(selection.AllDataCenters, selection.DataCenters.ToImmutableArray(), selection.Worlds.ToImmutableArray());

                if (_locations.IsValidWorldSelection(candidate))
                {
                    selection.Value = candidate;
                }
            }

            selection.Invalid = selection.Value is null;
        }

        private void RefreshWorldChange()
        {
            foreach (DataCenterRow row in _dataCenters.Values)
                row.Included = SharedState(row.Worlds, static (selection, worlds) => selection.DataCenterState(worlds));

            _worldStates.Clear();
            bool all = _selections[0].AllDataCenters;
            AllDataCentersState = _selections.All(selection => selection.AllDataCenters == all) ? all : null;
            HasInvalidSelection = _selections.Any(static selection => selection.Invalid);
            Changed = HasInvalidSelection || _selections.Any(static selection => selection.Original != selection.Value);
            _worldPreview = DescribeSelection();
        }

        private string DescribeSelection()
        {
            return string.Join(" / ", _selections.Select(DescribeValue).Distinct(StringComparer.Ordinal));

            string DescribeValue(Selection selection)
            {
                if (selection.Invalid)
                {
                    return "Select worlds";
                }

                return selection.AllDataCenters
                    ? "All data centers"
                    : SceneItemPresentation.DescribeWorldSelection(selection.Value, _locations).Worlds;
            }
        }

        public bool Draw(string label)
        {
            Vector2 popupSize = EditorContextMenu.ApplyPopupConstraints(
                280f * ImGuiHelpers.GlobalScale, minimumWidth: ImGui.CalcItemWidth());
            using var appearance = IntonerTooltip.PushStyle(new IntonerTooltipOptions
            {
                Accent = ThemeColors.AccentPrimary,
                ItemSpacing = new(0f, 2f),
            });
            using var comboPadding = ImRaii.PushStyle(ImGuiStyleVar.FramePadding,
                new Vector2(ImGui.GetStyle().WindowPadding.X, ImGui.GetStyle().FramePadding.Y));
            using var combo = ImRaii.Combo(label, _worldPreview);

            if (!combo)
            {
                IntonerTooltip.Attach(_worldPreview);
                return false;
            }

            IntonerTooltipContent.Header(FontAwesomeIcon.Globe, "Worlds");

            bool appearing = ImGui.IsWindowAppearing();

            if (appearing)
            {
                if (_filter.Length != 0)
                {
                    _filter = string.Empty;
                    UpdateFilter();
                }

                ImGui.SetKeyboardFocusHere();
            }

            bool filterChanged = EditorSearchField.Draw("worldSearch", ref _filter,
                new EditorSearchFieldOptions("Search worlds or DCs", ThemeColors.AccentPrimary));

            if (filterChanged)
                UpdateFilter();

            bool changed = false;
            ImGui.Dummy(new Vector2(0f, MathF.Max(0f,
                ImGui.GetStyle().WindowPadding.Y - (ImGui.GetStyle().ItemSpacing.Y * 2f))));

            float availableHeight = popupSize.Y - (ImGui.GetCursorScreenPos().Y - ImGui.GetWindowPos().Y) - ImGui.GetStyle().WindowPadding.Y;
            float listHeight = MathF.Max(1f, MathF.Min(availableHeight,
                Math.Min(1 + _visibleRows, 8) * (EditorContextMenu.ItemHeight + ImGui.GetStyle().ItemSpacing.Y) + EditorContextMenu.SeparatorHeight));
            using var background = ImRaii.PushColor(ImGuiCol.ChildBg, Vector4.Zero);
            using var listPadding = ImRaii.PushStyle(ImGuiStyleVar.WindowPadding, Vector2.Zero);
            using var list = EditorScrollList.Begin("worldChoices", new Vector2(0f, listHeight),
                EditorScrollListOptions.Panel(ThemeColors.WindowBg, 4f * ImGuiHelpers.GlobalScale, ThemeColors.AccentPrimary) with { HideEdgeFade = true });

            if (!list)
            {
                return changed;
            }

            if (filterChanged || appearing)
            {
                ImGui.SetScrollY(0f);
            }

            bool? allDataCenters = AllDataCentersState;

            if (EditorContextMenu.DrawChoice("allDataCenters", "All data centers", allDataCenters,
                    ThemeColors.AccentPrimary, closeOnActivation: false))
            {
                SelectAllDataCenters(allDataCenters != true);
                changed = true;
            }

            EditorContextMenu.DrawSeparator();

            if (_visibleRows == 0)
            {
                EditorContextMenu.DrawHint("No matching worlds");
            }

            foreach ((uint id, DataCenterRow row) in _dataCenters)
            {
                if (row.VisibleWorlds.Length == 0)
                    continue;

                using var dataCenterId = ImRaii.PushId((int)id);
                bool? selected = row.Included;

                if (EditorContextMenu.DrawTreeChoice("includeDataCenter", row.Worlds[0].DataCenterName,
                        selected, ref row.Expanded, ThemeColors.AccentPrimary))
                {
                    SelectDataCenter(id, selected != true);
                    changed = true;
                }

                if (!row.Expanded)
                    continue;

                using var indent = ImRaii.PushIndent(EditorContextMenu.ChildIndent, scaled: false);
                foreach (SceneWorldInfo world in row.VisibleWorlds)
                {
                    bool? included = GetWorldState(world);

                    if (EditorContextMenu.DrawChoice(world.Name, world.Name, included,
                            ThemeColors.AccentPrimary, closeOnActivation: false))
                    {
                        SelectWorld(world.Id, included != true);
                        changed = true;
                    }
                }
            }

            return changed;
        }

        private void UpdateFilter()
        {
            string[] tokens = SearchTermUtility.BuildSearchTokens(_filter);

            _visibleRows = 0;
            foreach (DataCenterRow row in _dataCenters.Values)
            {
                row.Filter(tokens);
                if (row.VisibleWorlds.Length == 0)
                    continue;

                _visibleRows += row.VisibleWorlds.Length + 1;
                if (_filter.Length > 0)
                    row.Expanded = true;
            }
        }

        private sealed class DataCenterRow(SceneWorldInfo[] worlds)
        {
            public readonly SceneWorldInfo[] Worlds = worlds;
            public SceneWorldInfo[] VisibleWorlds { get; private set; } = worlds;
            public bool Expanded;
            public bool? Included;
            private string[]? _searchText;

            public void Filter(string[] tokens)
            {
                if (tokens.Length == 0)
                {
                    VisibleWorlds = Worlds;
                    return;
                }

                _searchText ??= Array.ConvertAll(Worlds, static world =>
                    SearchTermUtility.NormalizeSearchText(SearchTermUtility.BuildSearchText([world.Name, world.DataCenterName])));
                VisibleWorlds = Worlds.Where((_, index) => SearchTermUtility.MatchesNormalizedSearchText(_searchText[index], tokens)).ToArray();
            }
        }

        private sealed class Selection(ObjectWorldSelection? original)
        {
            public readonly ObjectWorldSelection? Original = original;
            public readonly HashSet<uint> DataCenters = original?.DataCenterIds.ToHashSet() ?? [];
            public readonly HashSet<ushort> Worlds = original?.WorldIds.ToHashSet() ?? [];
            public bool AllDataCenters = original?.AllDataCenters == true;
            public ObjectWorldSelection? Value = original;
            public bool Invalid;

            public bool? DataCenterState(ReadOnlySpan<SceneWorldInfo> worlds)
            {
                if (IncludesDataCenter(worlds[0].DataCenterId))
                    return true;

                foreach (var world in worlds)
                    if (Worlds.Contains(world.Id))
                        return null;

                return false;
            }

            private bool IncludesDataCenter(uint id)
                => AllDataCenters || DataCenters.Contains(id);

            public bool IncludesWorld(SceneWorldInfo world)
                => IncludesDataCenter(world.DataCenterId) || Worlds.Contains(world.Id);
        }
    }
}
