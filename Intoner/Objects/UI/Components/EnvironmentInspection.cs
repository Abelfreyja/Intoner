using Intoner.Objects.Api;
using Intoner.Objects.Runtime;
using Intoner.Objects.UI.Services;
using Intoner.Objects.Utils;
using Intoner.Scene;
using System.Collections.Immutable;
using System.Globalization;

namespace Intoner.Objects.UI.Components;

internal sealed class EnvironmentInspection(
    ISceneLocationService locations,
    ISceneEnvironmentRuntime runtime,
    ISceneEnvironmentService environments,
    IHistoryCoordinator history)
{
    internal readonly record struct Address(Task<TerritoryWeather> Source, bool Interior, bool MatchesReading = false)
    {
        public TerritoryWeather Weather => Source.IsCompletedSuccessfully ? Source.Result : TerritoryWeather.Empty;
    }

    internal sealed record WeatherChoice(SceneWeatherInfo Weather, bool IsRegular, bool ShowId)
    {
        public string Label { get; } = ShowId ? string.Create(CultureInfo.InvariantCulture, $"{Weather.Name} (#{Weather.Id})") : Weather.Name;
    }

    private readonly bool[] _active = new bool[EnvironmentField.PropertyCount];
    private ImmutableArray<SceneEnvironmentEdit> _baseline;
    private readonly List<SceneEnvironmentEdit> _targets = [];
    private bool _edited;
    private SceneEnvironmentPreview? _preview;
    private uint _previewInput;
    private Task<TerritoryWeather[]>? _pending;
    private WeatherChoice? _unlistedWeather;
    private readonly List<Address> _addresses = [];
    private SceneCreationContext? _local;

    public (Guid? LayoutId, Guid Id)? FailedUpdate { get; set; }
    public IReadOnlyList<SceneEnvironmentEdit> Targets => _targets;
    public EnvironmentSelection Selection { get; private set; } = EnvironmentSelection.Empty;
    public SceneEnvironmentActivity Activity { get; private set; }
    public EditorBadge[] Badges { get; private set; } = [];
    public IReadOnlyList<WeatherChoice> WeatherChoices { get; private set; } = [];
    public WeatherLoadState WeatherState { get; private set; }
    public EnvironmentFieldValues<int> Time { get; } = new();
    public EnvironmentFieldValues<byte> Weather { get; } = new();
    public EnvironmentAppearanceChannel<float> Numbers { get; } = new(static a => a.Numbers, static (a, v) => a with { Numbers = v },
        static (field, local) => Math.Clamp(local ?? field.Initial, field.Min, field.Max));
    public EnvironmentAppearanceChannel<int> Textures { get; } = new(static a => a.Textures, static (a, v) => a with { Textures = v },
        static (field, local) => local is int id && field.AcceptsTexture(id) ? id : (int)field.Initial);
    public EnvironmentAppearanceChannel<ObjectVector4> Colors { get; } = new(static a => a.Colors, static (a, v) => a with { Colors = v }, InitialColor);
    public bool? CanEnableWeather { get; private set; }
    public bool HasUnavailableWeather { get; private set; }
    public int InteriorCount { get; private set; }
    public SceneEnvironmentReading? Live { get; private set; }
    public bool Away => _local is null && Activity.Location.IsValid;

    public Address this[int index] => _addresses[index];
    public SceneEnvironmentReading? ReadingAt(int index) => _addresses[index].MatchesReading ? Live : null;

    private static ObjectVector4 InitialColor(EnvironmentField field, ObjectVector4? local)
    {
        if (local is not { } value)
            return new(1f, 1f, 1f, 1f);

        var color = ObjectApiMapper.ToVector4(value);
        return ObjectApiMapper.ToObjectVector4(field.Input == EnvironmentInput.Rgba
            ? ColorUtility.ClampNormalizedColor(color) : ColorUtility.ClampOpaqueNormalizedColor(color));
    }

    public void BeginEdit()
    {
        _preview = runtime.Preview;
        bool stale = _preview is not null && !_preview.Matches(Selection.Entries);
        if (stale)
            history.CommitPendingInspectorEdits();

        ImmutableArray<SceneEnvironmentEdit> entries = stale || _preview is null ? Selection.Entries : _preview.Edits;
        bool changed = _baseline != entries;
        if (changed || _edited)
        {
            _targets.Clear();
            _targets.AddRange(entries.AsSpan());
            _baseline = entries;
            _edited = false;
        }

        if (changed)
            Array.Clear(_active);

        Time.Clear();
        Weather.Clear();
        HasUnavailableWeather = false;
        bool canEnable = true;
        for (int i = 0; i < entries.Length; ++i)
        {
            var preset = entries[i].After;
            var live = ReadingAt(i);
            Time.Add(i, new(preset.MinuteOfDay, preset.DisabledOverrides?.MinuteOfDay), live?.MinuteOfDay, live?.MinuteOfDay ?? 12 * 60);

            var available = _addresses[i].Weather;
            byte? initial = available.InitialWeather(live?.WeatherId);
            byte? saved = preset.DisabledOverrides?.WeatherId;
            Weather.Add(i, new(preset.WeatherId, saved), live?.WeatherId, initial);
            canEnable &= preset.WeatherId.HasValue || initial.HasValue && (saved is null || available.Supports(saved.Value));
            HasUnavailableWeather |= preset.WeatherId is byte id && !available.Supports(id);

            if (changed && preset.Appearance is { } appearance)
                appearance.MarkProperties(_active, _addresses[i].Interior);
        }

        CanEnableWeather = WeatherState == WeatherLoadState.Ready ? canEnable : null;
    }

    public void Edit<T>(T change, Func<SceneEnvironment, T, SceneEnvironment> apply)
    {
        for (int i = 0; i < _targets.Count; ++i)
            Set(i, apply(_targets[i].After, change));
    }

    internal void Set(int index, SceneEnvironment preset)
    {
        var target = _targets[index];
        if (ReferenceEquals(target.After, preset))
            return;

        _targets[index] = target with { After = preset };
        _edited = true;
    }

    public bool EndEdit(uint input)
    {
        var preview = _preview;
        _preview = null;
        if (!ReferenceEquals(preview, runtime.Preview))
            return false;

        bool changed = ApplyTimeAndWeather();
        bool switched = preview is not null && input != 0 && input != _previewInput;
        if (switched)
        {
            history.CommitPendingInspectorEdits();
            if (FailedUpdate.HasValue)
                return false;
        }

        if (changed && input == 0 && preview is null)
        {
            history.CommitPendingInspectorEdits();
            TrySave(_targets);
        }
        else if (changed)
        {
            if (CreatePreview(switched) is not { } draft)
                return false;

            if (preview is null || switched)
            {
                history.BeginInspectorEdit(FinishPreview);
                _previewInput = input;
            }
            runtime.Preview = draft;
        }

        if (input == 0 && preview is not null)
            history.CommitPendingInspectorEdits();

        return true;
    }

    private void FinishPreview()
    {
        if (runtime.Preview is not { } preview)
            return;

        try
        {
            TrySave(preview.Edits);
        }
        finally
        {
            runtime.Preview = null;
        }
    }

    public bool TrySave(IReadOnlyList<SceneEnvironmentEdit> edits)
    {
        bool saved = environments.TryUpdate(edits);
        FailedUpdate = saved ? null : edits[0].Key;
        return saved;
    }

    private SceneEnvironmentPreview? CreatePreview(bool switchedInput)
    {
        var edits = ImmutableArray.CreateBuilder<SceneEnvironmentEdit>(_targets.Count);
        for (int i = 0; i < _targets.Count; ++i)
        {
            var target = _targets[i];
            if (switchedInput)
                target = target with { Before = _baseline[i].After };

            if (!target.TryResolve(EnvironmentEditKind.Settings, out var entry))
                return null;

            edits.Add(target with { After = entry });
        }

        return new(edits.MoveToImmutable());
    }

    private bool ApplyTimeAndWeather()
    {
        if (!Time.Changed && !Weather.Changed)
            return _edited;

        for (int i = 0; i < _targets.Count; ++i)
        {
            var time = Time.Entries[i];
            var weather = Weather.Entries[i];

            if (!time.Changed && !weather.Changed)
                continue;

            var preset = _targets[i].After with { MinuteOfDay = time.State.Active, WeatherId = weather.State.Active };

            if (time.RememberedChanged || weather.RememberedChanged)
            {
                var saved = preset.DisabledOverrides ?? DisabledEnvironmentOverrides.Empty;
                preset = preset.WithDisabledOverrides(saved with { MinuteOfDay = time.State.Remembered, WeatherId = weather.State.Remembered });
            }

            Set(i, preset);
        }

        return _edited;
    }

    public int CountActive(EnvironmentGroup group)
        => EnvironmentField.CountActive(_active, group);

    public void Refresh(EnvironmentSelection selection)
    {
        var entries = selection.Entries;
        var previous = Selection.Entries;
        var activity = runtime.Activity;
        bool changed = previous.Length != entries.Length
            || WeatherState == WeatherLoadState.Failed && _addresses.Exists(static address => address.Weather.ShouldRetry);
        Selection = selection;

        if (previous != entries)
        {
            for (int i = 0; !changed && i < entries.Length; ++i)
                changed = previous[i].Before.Location != entries[i].Before.Location;
        }

        if (changed)
            Rebuild(entries);

        if (_pending is { IsCompletedSuccessfully: true } ready)
        {
            WeatherState = Array.Exists(ready.Result, static weather => weather.RetryAt.HasValue)
                ? WeatherLoadState.Failed : WeatherLoadState.Ready;
            _unlistedWeather = null;
            WeatherChoices = BuildWeatherChoices(ready.Result);
            _pending = null;
        }

        if (changed || Activity.Location != activity.Location || Activity.DataCenterId != activity.DataCenterId)
        {
            _local = null;
            foreach (var edit in entries.AsSpan())
            {
                if (edit.Before.Location.MatchesLocation(activity.Location, activity.DataCenterId))
                {
                    _local = edit.Before.Location;
                    break;
                }
            }
        }

        var live = runtime.Inspect(_local ?? entries[0].Before.Location);

        if (live is not null && (changed || Live?.Location != live.Location || Activity.DataCenterId != activity.DataCenterId))
        {
            for (int i = 0; i < entries.Length; ++i)
            {
                bool matches = entries.Length == 1 || entries[i].Before.Location.MatchesLocation(live.Location, activity.DataCenterId);
                _addresses[i] = _addresses[i] with { MatchesReading = matches };
            }
        }

        Live = live;
        Activity = activity;
    }

    private void Rebuild(ImmutableArray<SceneEnvironmentEdit> entries)
    {
        _addresses.Clear();
        _unlistedWeather = null;
        WeatherChoices = [];
        WeatherState = WeatherLoadState.Loading;
        InteriorCount = 0;
        SceneCreationContext[] display = new SceneCreationContext[entries.Length];
        Dictionary<uint, (string Name, Task<TerritoryWeather> Weather)> territories = [];
        for (int i = 0; i < entries.Length; ++i)
        {
            var location = entries[i].Before.Location;

            if (!territories.TryGetValue(location.TerritoryId, out var territory))
            {
                territory = (locations.GetTerritoryMetadata(location.TerritoryId).TerritoryName, locations.GetTerritoryWeatherAsync(location.TerritoryId));
                territories.Add(location.TerritoryId, territory);
            }

            bool interior = ObjectHousingAddress.HasInteriorLighting(location.Address);

            if (interior)
                ++InteriorCount;

            _addresses.Add(new(territory.Weather, interior));
            display[i] = string.IsNullOrWhiteSpace(territory.Name) ? location : location with { TerritoryName = territory.Name };
        }

        _pending = Task.WhenAll(territories.Values.Select(static value => value.Weather));
        Badges = SceneItemPresentation.BuildLocationBadges(display, locations);
    }

    public WeatherChoice WeatherPreview(byte id)
    {
        for (int i = 0; i < WeatherChoices.Count; ++i)
            if (WeatherChoices[i].Weather.Id == id)
                return WeatherChoices[i];

        if (_unlistedWeather?.Weather.Id != id)
        {
            var weather = locations.GetWeather(id);
            _unlistedWeather = new(weather, false, WeatherChoices.Any(choice => SharesName(weather, choice.Weather)));
        }

        return _unlistedWeather;
    }

    private static bool SharesName(SceneWeatherInfo weather, SceneWeatherInfo other)
        => weather.Id != other.Id && string.Equals(weather.Name, other.Name, StringComparison.Ordinal);

    private WeatherChoice[] BuildWeatherChoices(TerritoryWeather[] territories)
    {
        List<(SceneWeatherInfo Weather, bool Regular)> shared = new(territories[0].Ids.Length);
        Dictionary<string, int> names = new(StringComparer.Ordinal);
        foreach (byte id in territories[0].Ids)
        {
            if (TerritoryWeather.IsRegularInAll(id, territories) is not bool regular)
                continue;

            var weather = locations.GetWeather(id);
            names[weather.Name] = names.GetValueOrDefault(weather.Name) + 1;
            shared.Add((weather, regular));
        }

        return shared.OrderByDescending(static item => item.Regular).ThenBy(static item => item.Weather.Id)
            .Select(item => new WeatherChoice(item.Weather, item.Regular, names[item.Weather.Name] > 1)).ToArray();
    }
}
