using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Intoner.Objects.Runtime;
using Intoner.Scene;
using System.Globalization;

namespace Intoner.Objects.UI.Components
{
    internal sealed class SceneLocationEditor
    {
        private readonly ISceneLocationService                  _locations;
        private readonly SceneCreationContext[]                 _originals;
        private readonly bool                                   _mixedTerritory;
        private readonly EditorChoiceCombo<SceneTerritoryInfo>? _territorySelector;
        private readonly IReadOnlyList<SceneTerritoryInfo>      _territories = [];

        private SceneCreationContext? _currentLocation;
        private SceneCreationContext? _selectedAddress;
        private SceneTerritoryInfo? _selectedTerritory;
        private HousingField? _ward;
        private HousingField? _plot;
        private HousingField? _room;
        private bool _canEditSubdivision;
        private bool? _originalSubdivision;

        public readonly SceneWorldSelector Worlds;

        public SceneLocationEditor(
            ISceneLocationService locations,
            IReadOnlyList<SceneCreationContext> originals,
            bool allowTerritoryChange = false)
        {
            _locations = locations;
            _originals = originals.Distinct().ToArray();
            Worlds     = new(locations, _originals.Select(static original => original.Worlds));

            if (allowTerritoryChange && _originals.Length > 0)
            {
                _territorySelector = new(static territory => territory.ChoiceLabel, search: new("territorySearch", "Search territories", ClearOnOpen: true));
                _territories = locations.Territories;
                uint first = _originals[0].TerritoryId;
                _mixedTerritory = _originals.Any(original => original.TerritoryId != first);
                if (!_mixedTerritory)
                    _selectedTerritory = _territories.FirstOrDefault(territory => territory.Id == first);
            }

            SetHousingFields(_originals, originals.Count > 1);
        }

        private void SetHousingFields(IReadOnlyList<SceneCreationContext> addresses, bool multiple)
        {
            _ward = null;
            _plot = null;
            _room = null;
            _canEditSubdivision = false;
            _originalSubdivision = null;
            Subdivision = null;

            if (!addresses.All(static address => ObjectHousingAddress.TryResolveHousingTerritory(address.Address, out _)))
            {
                return;
            }

            _ward = new("##housingWard", "Ward", ObjectHousingAddress.WardCount, multiple, addresses.Select(static address => address.WardId));

            if (addresses.All(static address => address.HouseId is >= 1 and <= ObjectHousingAddress.PlotsPerWard))
            {
                _plot = new("##housingPlot", "Plot", ObjectHousingAddress.PlotsPerWard, multiple, addresses.Select(static address => address.HouseId));
            }

            _canEditSubdivision = addresses.All(static address => address.HouseId == ObjectHousingAddress.ApartmentHouseId)
                || _territorySelector is not null && addresses.All(static address => address.HouseId == 0);

            if (_canEditSubdivision)
            {
                bool subdivision = addresses[0].DivisionId == 2;
                _originalSubdivision = addresses.All(address => (address.DivisionId == 2) == subdivision) ? subdivision : null;
                Subdivision = _originalSubdivision;
            }

            if (addresses.All(static address => address.RoomId > 0))
            {
                int maximum = addresses.Any(static address => address.HouseId == ObjectHousingAddress.ApartmentHouseId)
                    ? ObjectHousingAddress.ApartmentsPerDivision : ObjectHousingAddress.ChambersPerHouse;
                _room = new("##housingRoom", "Room", maximum, multiple, addresses.Select(static address => address.RoomId));
            }
        }

        public int? Ward
        {
            get => _ward?.Value;
            set => _ward?.Value = value;
        }

        public int? House
        {
            get => _plot?.Value;
            set => _plot?.Value = value;
        }

        public int? Room
        {
            get => _room?.Value;
            set => _room?.Value = value;
        }

        public bool? Subdivision { get; set; }

        public EditorDialog.FormContent Form => new(Draw, _ => RowCount * EditorPropertyTable.FramedRowHeight, () => CanApply);

        public static bool DrawBadges(string id, EditorBadge[] badges, string help, string? unavailable)
        {
            EditorBadge edit = EditorBadge.IconOnly(FontAwesomeIcon.Pen, "Edit location", unavailable ?? help,
                unavailable is null ? ThemeColors.AccentPrimary : ThemeColors.TextDisabled);
            return EditorBadgeRenderer.DrawInline(badges, wrap: true,
                action: new EditorBadgeRenderer.InlineAction(id, edit, unavailable is null));
        }

        public EditorDialog.Request CreateDialog(string id, string detail,
            Func<IReadOnlyDictionary<SceneCreationContext, SceneLocationChange>, bool> apply)
            => EditorDialog.Request.Form(id, "Edit Location", "Apply", Form, () => TryGetChanges(out var changes) && apply(changes)) with
            {
                Detail = detail,
                FailureMessage = "The location could not be saved. Close and reopen this editor to try again.",
            };

        public int RowCount => 1 + (_territorySelector is null ? 0 : 1)
            + (_ward is null ? 0 : 1) + (_plot is null ? 0 : 1) + (_room is null ? 0 : 1) + (_canEditSubdivision ? 1 : 0);

        public bool HousingChanged => _ward?.Changed == true || _plot?.Changed == true || _room?.Changed == true
            || SubdivisionChanged;

        private bool SubdivisionChanged => _canEditSubdivision && Subdivision.HasValue && Subdivision != _originalSubdivision;

        private bool HasValidHousingFields => _ward?.IsValid != false && _plot?.IsValid != false && _room?.IsValid != false;

        private bool AddressChanged => _selectedAddress is not null || HousingChanged;

        public bool CanApply => (Worlds.Changed || AddressChanged) && !Worlds.HasInvalidSelection && HasValidHousingFields
            && (!AddressChanged || _originals.All(original => TryResolveHousingAddress(EditedAddress(original), out _)));

        private SceneLocationAddress EditedAddress(SceneCreationContext original) => (_selectedAddress ?? original).Address;

        public bool TryGetChanges(out IReadOnlyDictionary<SceneCreationContext, SceneLocationChange> changes)
        {
            changes = null!;

            if (Worlds.HasInvalidSelection || !HasValidHousingFields)
            {
                return false;
            }

            Dictionary<SceneCreationContext, SceneLocationChange> resolved = new(_originals.Length);
            foreach (SceneCreationContext original in _originals)
            {
                SceneLocationAddress source = EditedAddress(original);

                if (!TryResolveHousingAddress(source, out SceneLocationAddress target))
                {
                    return false;
                }

                SceneCreationContext? housing = null;

                if (target != original.Address)
                {
                    SceneCreationContext selected = _selectedAddress ?? original;
                    string territoryName = target.TerritoryId == selected.TerritoryId
                        ? selected.TerritoryName : _locations.GetTerritoryMetadata(target.TerritoryId).TerritoryName;
                    housing = original with
                    {
                        TerritoryId = target.TerritoryId,
                        TerritoryName = territoryName,
                        DivisionId = target.DivisionId,
                        WardId = target.WardId,
                        HouseId = target.HouseId,
                        RoomId = target.RoomId,
                    };
                }

                resolved.Add(original, new SceneLocationChange(Worlds.GetChange(original.Worlds), housing));
            }

            changes = resolved;
            return true;
        }

        private bool TryResolveHousingAddress(SceneLocationAddress source, out SceneLocationAddress target)
        {
            uint ward = Ward is int wardValue ? (uint)wardValue : source.WardId;
            uint house = House is int houseValue ? (uint)houseValue : source.HouseId;
            uint room = Room is int roomValue ? (uint)roomValue : source.RoomId;
            uint division = source.DivisionId;

            if (house != source.HouseId)
            {
                division = ObjectHousingAddress.GetPlotDivision(house);
            }
            else if (_canEditSubdivision && Subdivision is bool subdivision)
            {
                division = subdivision ? 2u : 1u;
            }

            target = source with { WardId = ward, HouseId = house, RoomId = room, DivisionId = division };

            if (target == source)
            {
                return true;
            }

            if (!ObjectHousingAddress.TryResolveHousingTerritory(target, out uint territoryId))
            {
                return false;
            }

            target = target with { TerritoryId = territoryId };
            return true;
        }

        public bool Draw()
        {
            using var table = EditorPropertyTable.Begin("objectLocationFields");

            if (!table)
            {
                return false;
            }

            EditorPropertyTable.NextRow("Worlds", originalValue: Worlds.Changed ? Worlds.OriginalLabel : null);
            bool changed = Worlds.Draw("##objectWorlds");

            if (_territorySelector is not null)
                changed |= DrawTerritory(_territorySelector);

            changed |= _ward?.Draw() == true;

            if (_canEditSubdivision)
            {
                string? original = SubdivisionChanged ? _originalSubdivision switch
                {
                    true => "Subdivision",
                    false => "Main division",
                    _ => "Main division / Subdivision",
                } : null;
                bool subdivision = Subdivision.GetValueOrDefault();

                if (EditorPropertyTable.Checkbox("housingSubdivision", "Subdivision", ref subdivision, mixed: !Subdivision.HasValue, originalValue: original))
                {
                    Subdivision = subdivision;
                    changed = true;
                }
            }

            if (_plot is not null)
            {
                changed |= _plot.Draw();

                if (ImGui.IsItemHovered() && HasValidHousingFields && _originals.Any(HasDifferentInterior))
                {
                    IntonerTooltip.DrawText(_territorySelector is null
                        ? "Different interior size. Position stays unchanged." : "This plot uses a different interior size.");
                }
            }

            changed |= _room?.Draw() == true;
            return changed;
        }

        private bool DrawTerritory(EditorChoiceCombo<SceneTerritoryInfo> selector)
        {
            SceneCreationContext selected = _selectedAddress ?? _originals[0];
            bool mixed = _mixedTerritory && _selectedAddress is null;
            string? preview = mixed ? null : _selectedTerritory?.ChoiceLabel ?? DescribeTerritory(selected);
            string? original = null;
            if (_selectedAddress is not null && (_mixedTerritory || selected.TerritoryId != _originals[0].TerritoryId))
                original = _mixedTerritory ? "Multiple territories" : DescribeTerritory(_originals[0]);
            EditorPropertyTable.NextRow("Territory", originalValue: original);
            using var combo = selector.Begin("##territory", _selectedTerritory, preview);

            if (!combo)
                return false;

            if (ImGui.IsWindowAppearing())
                _currentLocation = _locations.GetCurrentCreationContext();

            bool hasCurrent = _currentLocation is { IsAssigned: true };
            using var list = selector.BeginResults(_territories, out var matches,
                pinnedRows: hasCurrent ? 1 : 0, reserveEmptyRow: true);

            if (!list)
                return false;

            bool currentSelected = hasCurrent && HasValidHousingFields && _originals.All(originalAddress =>
                TryResolveHousingAddress(EditedAddress(originalAddress), out var address) && address == _currentLocation!.Address);

            if (hasCurrent && EditorContextMenu.DrawChoice("currentAddress", "Use current address", currentSelected,
                    ThemeColors.AccentPrimary, height: EditorContextMenu.ItemHeight))
            {
                SceneCreationContext current = _locations.GetCurrentCreationContext();
                return current.IsAssigned && SetSelectedAddress(current, _territories.FirstOrDefault(territory => territory.Id == current.TerritoryId));
            }

            if (matches.Count == 0)
                ImGui.TextDisabled("No matching territories");

            if (selector.DrawChoices(matches) is not { } territory || !mixed && territory.Id == selected.TerritoryId)
                return false;

            SceneLocationAddress address = ObjectHousingAddress.GetDefaultAddress(territory.Id);
            return SetSelectedAddress(selected with
            {
                TerritoryId = address.TerritoryId,
                TerritoryName = territory.Name,
                DivisionId = address.DivisionId,
                WardId = address.WardId,
                HouseId = address.HouseId,
                RoomId = address.RoomId,
            }, territory);
        }

        private bool SetSelectedAddress(SceneCreationContext location, SceneTerritoryInfo? territory)
        {
            if (!HousingChanged && _originals.All(original => location.Address == EditedAddress(original)))
                return false;

            _selectedAddress = _originals.All(original => location.Address == original.Address) ? null : location;
            _selectedTerritory = territory;
            SetHousingFields([location], multiple: _originals.Length > 1);
            return true;
        }

        private static string DescribeTerritory(SceneCreationContext location)
            => string.IsNullOrWhiteSpace(location.TerritoryName) ? $"Territory #{location.TerritoryId}" : location.TerritoryName;

        private bool HasDifferentInterior(SceneCreationContext original)
        {
            SceneLocationAddress source = EditedAddress(original);
            return TryResolveHousingAddress(source, out SceneLocationAddress target) && target.TerritoryId != source.TerritoryId;
        }

        private sealed class HousingField
        {
            private readonly string _id;
            private readonly string _label;
            private readonly int _maximum;
            private readonly bool _useHint;
            private readonly int? _originalValue;
            private readonly string _originalLabel;
            private string _input = string.Empty;
            private bool _parseFailed;

            public HousingField(string id, string label, int maximum, bool useHint, IEnumerable<uint> originals)
            {
                uint[] values = originals.Distinct().ToArray();
                _id = id;
                _label = $"{label} (1–{maximum})";
                _maximum = maximum;
                _useHint = useHint;
                _originalValue = values.Length == 1 ? (int)values[0] : null;
                _originalLabel = string.Join(" / ", values.Select(static value => value.ToString(CultureInfo.InvariantCulture)));
                Value = useHint ? null : _originalValue;
            }

            public int? Value { get; set; }
            public bool Changed => Value.HasValue && Value != _originalValue;
            public bool IsValid => !_parseFailed && (Value is not int value || value >= 1 && value <= _maximum);

            public bool Draw()
            {
                EditorPropertyTable.NextRow(_label, originalValue: Changed ? _originalLabel : null);

                if (!_useHint)
                {
                    int value = Value ?? _originalValue.GetValueOrDefault();

                    if (!ImGui.InputInt(_id, ref value))
                    {
                        return false;
                    }

                    Value = value;
                    return true;
                }

                if (!ImGui.InputTextWithHint(_id, _originalLabel, ref _input, 8, ImGuiInputTextFlags.CharsDecimal))
                {
                    return false;
                }

                bool parsed = int.TryParse(_input, NumberStyles.None, CultureInfo.InvariantCulture, out int parsedValue);
                _parseFailed = _input.Length != 0 && !parsed;
                Value = parsed ? parsedValue : null;
                return true;
            }
        }
    }
}
