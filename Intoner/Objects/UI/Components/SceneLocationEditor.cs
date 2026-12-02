using Dalamud.Bindings.ImGui;
using Intoner.Objects.Runtime;
using Intoner.Scene;
using System.Globalization;

namespace Intoner.Objects.UI.Components
{
    internal sealed class SceneLocationEditor
    {
        private readonly ISceneLocationService _locations;
        private readonly SceneCreationContext[] _originals;
        private readonly HousingField? _ward;
        private readonly HousingField? _plot;
        private readonly HousingField? _room;
        private readonly bool _canEditSubdivision;
        private readonly bool? _originalSubdivision;

        public readonly SceneWorldSelector Worlds;

        public SceneLocationEditor(ISceneLocationService locations, IReadOnlyList<SceneCreationContext> originals)
        {
            _locations = locations;
            _originals = originals.Distinct().ToArray();
            Worlds = new(locations, _originals.Select(static original => original.Worlds));

            if (!_originals.All(static original => ObjectHousingAddress.TryResolveHousingTerritory(original.Address, out _)))
            {
                return;
            }

            bool multiple = originals.Count > 1;
            _ward = new("##housingWard", "Ward", ObjectHousingAddress.WardCount, multiple, _originals.Select(static original => original.WardId));

            if (_originals.All(static original => original.HouseId is >= 1 and <= ObjectHousingAddress.PlotsPerWard))
            {
                _plot = new("##housingPlot", "Plot", ObjectHousingAddress.PlotsPerWard, multiple, _originals.Select(static original => original.HouseId));
            }

            _canEditSubdivision = _originals.All(static original => original.HouseId == ObjectHousingAddress.ApartmentHouseId);

            if (_canEditSubdivision)
            {
                bool subdivision = _originals[0].DivisionId == 2;
                _originalSubdivision = _originals.All(original => (original.DivisionId == 2) == subdivision) ? subdivision : null;
                Subdivision = _originalSubdivision;
            }

            if (_originals.All(static original => original.RoomId > 0))
            {
                int maximum = _originals.Any(static original => original.HouseId == ObjectHousingAddress.ApartmentHouseId)
                    ? ObjectHousingAddress.ApartmentsPerDivision : ObjectHousingAddress.ChambersPerHouse;
                _room = new("##housingRoom", "Room", maximum, multiple, _originals.Select(static original => original.RoomId));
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

        public int RowCount => 1 + (_ward is null ? 0 : 1) + (_plot is null ? 0 : 1) + (_room is null ? 0 : 1) + (_canEditSubdivision ? 1 : 0);

        public bool HousingChanged => _ward?.Changed == true || _plot?.Changed == true || _room?.Changed == true
            || SubdivisionChanged;

        private bool SubdivisionChanged => _canEditSubdivision && Subdivision.HasValue && Subdivision != _originalSubdivision;

        private bool HasValidHousingFields => _ward?.IsValid != false && _plot?.IsValid != false && _room?.IsValid != false;

        public bool CanApply => (Worlds.Changed || HousingChanged) && !Worlds.HasInvalidSelection && HasValidHousingFields
            && (!HousingChanged || _originals.All(original => TryResolveHousingAddress(original.Address, out _)));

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
                SceneLocationAddress source = original.Address;

                if (!TryResolveHousingAddress(source, out SceneLocationAddress target))
                {
                    return false;
                }

                SceneCreationContext? housing = null;

                if (target != source)
                {
                    string territoryName = target.TerritoryId == source.TerritoryId
                        ? original.TerritoryName : _locations.GetTerritoryMetadata(target.TerritoryId).TerritoryName;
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
                    IntonerTooltip.DrawText("Different interior size. Position stays unchanged.");
                }
            }

            changed |= _room?.Draw() == true;
            return changed;
        }

        private bool HasDifferentInterior(SceneCreationContext original)
        {
            return TryResolveHousingAddress(original.Address, out SceneLocationAddress target) && target.TerritoryId != original.TerritoryId;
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
