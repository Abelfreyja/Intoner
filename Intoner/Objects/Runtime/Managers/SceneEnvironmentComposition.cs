using Intoner.Objects.Api;
using Intoner.Objects.Models;
using Intoner.Objects.Runtime;
using System.Collections.Immutable;
using System.Runtime.InteropServices;

namespace Intoner.Scene;

/// <summary> previews inspector edits without changing the saved environments </summary>
internal sealed class SceneEnvironmentPreview(ImmutableArray<SceneEnvironmentEdit> edits)
{
    public ImmutableArray<SceneEnvironmentEdit> Edits => edits;
    private readonly Dictionary<(Guid?, Guid), SceneEnvironmentEdit>? _lookup = edits.Length > 1
        ? edits.ToDictionary(static edit => edit.Key) : null;

    internal bool Matches(ImmutableArray<SceneEnvironmentEdit> selection)
    {
        if (edits.Length != selection.Length)
            return false;

        for (int i = 0; i < edits.Length; ++i)
            if (edits[i].LayoutId != selection[i].LayoutId || edits[i].Before != selection[i].Before)
                return false;

        return true;
    }

    internal SceneEnvironment Resolve(Guid? layoutId, SceneEnvironment saved)
    {
        var edit = _lookup is null ? edits[0] : _lookup.GetValueOrDefault((layoutId, saved.Id));
        return edit.LayoutId == layoutId && edit.Before == saved ? edit.After : saved;
    }
}

/// <summary> keeps local environments in the order used to break priority ties </summary>
internal sealed class SceneEnvironmentSources(
    ImmutableArray<SceneEnvironment> standalone,
    IReadOnlyList<ObjectLayoutSnapshot> layouts)
{
    internal readonly record struct Layout(Guid Id, string Name, ImmutableArray<SceneEnvironment> Environments);

    public long LayoutRevision { get; init; }
    public ImmutableArray<SceneEnvironment> Standalone { get; } = standalone;
    public ImmutableArray<Layout> Layouts { get; } = InSavedOrder(layouts.Where(static layout => !layout.Environments.IsDefaultOrEmpty))
        .Select(static layout => new Layout(layout.Id, layout.Name, layout.Environments)).ToImmutableArray();

    internal bool ChangedSince(SceneEnvironmentSources? previous, IReadOnlyList<SceneEnvironmentComposition.Conflict>? conflicts)
    {
        if (ReferenceEquals(this, previous))
            return false;

        if (previous is null || Standalone != previous.Standalone || Layouts.Length != previous.Layouts.Length)
            return true;

        for (int i = 0; i < Layouts.Length; ++i)
        {
            var layout = Layouts[i];
            var prior = previous.Layouts[i];
            if (layout.Id != prior.Id || layout.Environments != prior.Environments)
                return true;

            if (conflicts is null || string.Equals(layout.Name, prior.Name, StringComparison.Ordinal))
                continue;

            foreach (var conflict in conflicts)
                if (conflict.Winner.LayoutId == layout.Id)
                    return true;
        }

        return false;
    }

    internal bool HasEnabledPresets(ImmutableArray<ImmutableArray<SceneEnvironment>> temporary)
        => HasEnabledPreset(Standalone) || Layouts.Any(static layout => HasEnabledPreset(layout.Environments))
            || !temporary.IsDefaultOrEmpty && temporary.Any(HasEnabledPreset);

    private static bool HasEnabledPreset(ImmutableArray<SceneEnvironment> entries)
        => !entries.IsDefaultOrEmpty && entries.Any(static entry => entry.Enabled && entry.HasApplicableOverrides);

    internal static IOrderedEnumerable<ObjectLayoutSnapshot> InSavedOrder(IEnumerable<ObjectLayoutSnapshot> layouts)
        => layouts.OrderBy(static layout => layout.CreatedAtUtc).ThenBy(static layout => layout.Id);
}

/// <summary> resolves each setting by priority for one location, using local environments first </summary>
internal sealed class SceneEnvironmentComposition
{
    internal readonly record struct Contribution(EnvironmentOutput Outputs, bool Partial, EnvironmentOutput Unavailable);

    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct Setting(EnvironmentOutput Output, EnvironmentProperty? Property = null)
    {
        public static readonly Setting Time = new(EnvironmentOutput.Time);
        public static readonly Setting Weather = new(EnvironmentOutput.Weather);

        public static Setting For(EnvironmentField field) => new(field.Output, field.Id);
    }

    internal readonly record struct Source(Guid? LayoutId, string LayoutName, SceneEnvironment Entry);
    internal readonly record struct Conflict(Setting Setting, Source Winner, Source Other)
    {
        public bool Tied => Winner.Entry.Priority == Other.Entry.Priority;
    }

    private readonly record struct Candidate(Source Source, byte? Weather, EnvironmentAppearance? Appearance, int Order);
    private List<Conflict>? _conflicts;
    private Dictionary<(Guid? Layout, Guid Id), Contribution>? _local;

    public IReadOnlyList<Conflict> Conflicts => _conflicts is null ? [] : _conflicts;

    public int? MinuteOfDay { get; private set; }
    public byte? WeatherId { get; private set; }
    public EnvironmentAppearance? Appearance { get; private set; }

    public bool TryGetContribution(Guid? layout, Guid id, out Contribution contribution)
    {
        contribution = default;
        return _local is not null && _local.TryGetValue((layout, id), out contribution);
    }

    private void Include(Candidate candidate, Dictionary<Setting, Source>? owners)
    {
        Source source = candidate.Source;
        SceneEnvironment entry = source.Entry;
        EnvironmentOutput outputs = EnvironmentOutput.None;
        bool partial = false;

        if (entry.MinuteOfDay is int minute && Claim(Setting.Time))
            MinuteOfDay ??= minute;

        if (candidate.Weather is byte weather && Claim(Setting.Weather))
            WeatherId ??= weather;

        if (candidate.Appearance is { } values)
        {
            var current = Appearance ?? EnvironmentAppearance.Empty;
            var numbers = Merge(current.Numbers, values.Numbers);
            var colors = Merge(current.Colors, values.Colors);
            var textures = Merge(current.Textures, values.Textures);

            if (Appearance is null)
                Appearance = values;
            else if (numbers != current.Numbers || colors != current.Colors || textures != current.Textures)
                Appearance = new() { Numbers = numbers, Colors = colors, Textures = textures };
        }

        if (owners is null)
            return;

        EnvironmentOutput unavailable = entry.WeatherId != candidate.Weather ? EnvironmentOutput.Weather : EnvironmentOutput.None;

        if (outputs != EnvironmentOutput.None || unavailable != EnvironmentOutput.None)
            (_local ??= []).Add((source.LayoutId, entry.Id), new(outputs, partial, unavailable));

        bool Claim(Setting setting)
        {
            if (owners is null)
                return true;

            if (owners.TryAdd(setting, source))
            {
                outputs |= setting.Output;
                return true;
            }

            partial = true;
            (_conflicts ??= []).Add(new(setting, owners[setting], source));
            return false;
        }

        ImmutableSortedDictionary<EnvironmentProperty, T> Merge<T>(
            ImmutableSortedDictionary<EnvironmentProperty, T> current, ImmutableSortedDictionary<EnvironmentProperty, T> incoming)
        {
            if (incoming.IsEmpty)
                return current;
            if (current.IsEmpty && owners is null)
                return incoming;

            bool empty = current.IsEmpty;

            foreach (var (id, value) in incoming)
            {
                bool accepted = owners is null ? !current.ContainsKey(id) : Claim(Setting.For(EnvironmentField.ById[id]));

                if (!empty && accepted)
                    current = current.Add(id, value);
            }

            return empty ? incoming : current;
        }
    }

    public static SceneEnvironmentComposition? Resolve(
        SceneLocationScope location, uint dataCenterId, TerritoryWeather weather,
        SceneEnvironmentSources sources,
        ImmutableArray<ImmutableArray<SceneEnvironment>> temporarySources, SceneEnvironmentPreview? preview = null)
    {
        if (!location.IsValid || dataCenterId == 0)
            return null;

        bool indoors = ObjectHousingAddress.HasInteriorLighting(location.Address);
        SceneEnvironmentComposition? result = null;
        List<Candidate>? candidates = null;
        Collect(sources.Standalone, null, "Unassigned", preview);
        foreach (var layout in sources.Layouts)
            Collect(layout.Environments, layout.Id, layout.Name, preview);
        Apply(local: true);

        foreach (var presets in temporarySources.AsSpan())
        {
            Collect(presets, null, string.Empty, null);
            Apply(local: false);
        }

        return result;

        void Collect(ImmutableArray<SceneEnvironment> entries, Guid? layoutId, string name, SceneEnvironmentPreview? draft)
        {
            foreach (var saved in entries.AsSpan())
            {
                SceneEnvironment entry = draft?.Resolve(layoutId, saved) ?? saved;
                if (!entry.Enabled || !entry.Location.MatchesLocation(location, dataCenterId))
                    continue;

                var appearance = entry.Appearance?.ForLocation(indoors);
                byte? supported = entry.WeatherId is byte id && weather.Supports(id) ? id : null;
                if (entry.MinuteOfDay.HasValue || entry.WeatherId.HasValue || appearance is not null)
                {
                    candidates ??= [];
                    candidates.Add(new(new(layoutId, name, entry), supported, appearance, candidates.Count));
                }
            }
        }

        void Apply(bool local)
        {
            if (candidates is not { Count: > 0 })
                return;

            result ??= new();
            candidates.Sort(static (left, right) =>
            {
                int priority = right.Source.Entry.Priority.CompareTo(left.Source.Entry.Priority);
                return priority != 0 ? priority : right.Order.CompareTo(left.Order);
            });
            Dictionary<Setting, Source>? owners = local ? [] : null;
            foreach (var candidate in candidates)
                result.Include(candidate, owners);
            candidates.Clear();
        }
    }
}
