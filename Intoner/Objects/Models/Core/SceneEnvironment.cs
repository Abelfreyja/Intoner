using Intoner.Objects.Api;
using Intoner.Objects.Runtime;
using Intoner.Objects.Utils;
using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Intoner.Scene;

internal sealed record DisabledEnvironmentOverrides
{
    internal static readonly DisabledEnvironmentOverrides Empty = new();

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MinuteOfDay { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public byte? WeatherId { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EnvironmentAppearance? Appearance { get; init; }

    internal bool IsEmpty => MinuteOfDay is null && WeatherId is null && Appearance is null or { IsEmpty: true };
}

internal sealed record SceneEnvironment(
    Guid Id,
    SceneCreationContext Location,
    bool Enabled = true,
    int? MinuteOfDay = null,
    byte? WeatherId = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EnvironmentAppearance? Appearance { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DisabledEnvironmentOverrides? DisabledOverrides { get; init; }

    public const string DefaultName = "Environment";
    public const int MaximumNameLength = 128;
    public string Name { get; init; } = DefaultName;

    public int Priority { get; init; }
    public bool Locked { get; init; }
    public string FolderPath { get; init; } = string.Empty;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RowColor
    {
        get;
        init => field = ColorUtility.NormalizeHexColor(value);
    }

    public const int MinutesPerDay = 24 * 60;

    internal bool HasApplicableOverrides => MinuteOfDay.HasValue || WeatherId.HasValue || Appearance is { IsEmpty: false } appearance
        && (appearance.HasOutdoorProperties || ObjectHousingAddress.HasInteriorLighting(Location.Address));

    internal SceneEnvironment WithDisabledOverrides(DisabledEnvironmentOverrides? overrides)
    {
        if (overrides is { IsEmpty: true })
            overrides = null;
        else if (overrides?.Appearance is { IsEmpty: true })
            overrides = overrides with { Appearance = null };

        return ReferenceEquals(overrides, DisabledOverrides) ? this : this with { DisabledOverrides = overrides };
    }

    private static bool ValidOverrides(int? minute, byte? weather, EnvironmentAppearance? appearance)
        => minute is not (< 0 or >= MinutesPerDay) && weather is not 0 && appearance?.IsValid() != false;

    public bool TryNormalize(out SceneEnvironment normalized)
    {
        normalized = this;

        string name = TextUtility.TrimOrEmpty(Name);

        if (name.Length is 0 or > MaximumNameLength || Id == Guid.Empty || Location is not { IsAssigned: true }
            || !ValidOverrides(MinuteOfDay, WeatherId, Appearance))
        {
            return false;
        }

        EnvironmentAppearance? appearance = Appearance is { IsEmpty: true } ? null : Appearance;

        if (DisabledOverrides is { } disabled && (!ValidOverrides(disabled.MinuteOfDay, disabled.WeatherId, disabled.Appearance)
            || MinuteOfDay.HasValue && disabled.MinuteOfDay.HasValue || WeatherId.HasValue && disabled.WeatherId.HasValue
            || appearance is not null && disabled.Appearance is { } disabledAppearance && appearance.Overlaps(disabledAppearance)))
        {
            return false;
        }

        string folderPath = ObjectFolderUtility.SanitizeFolderPath(FolderPath);
        SceneLocationAddress address = Location.Address;
        SceneCreationContext location = Location;

        if (address.DivisionId != Location.DivisionId || Location.TerritoryName is null)
        {
            location = Location with { DivisionId = address.DivisionId, TerritoryName = Location.TerritoryName ?? string.Empty };
        }

        normalized = WithDisabledOverrides(DisabledOverrides);

        if (!string.Equals(name, Name, StringComparison.Ordinal) || !string.Equals(folderPath, FolderPath, StringComparison.Ordinal)
            || location != Location || !ReferenceEquals(appearance, Appearance))
        {
            normalized = normalized with { Name = name, FolderPath = folderPath, Location = location, Appearance = appearance };
        }

        return true;
    }

    public SceneEnvironment CopyTo(SceneCreationContext location, string folderPath)
        => this with { Id = Guid.NewGuid(), Location = location, FolderPath = folderPath };

    public Guid ReserveId(HashSet<Guid> identities)
    {
        Guid id = Id;
        while (!identities.Add(id))
            id = Guid.NewGuid();

        return id;
    }

    public SceneEnvironment PrepareForInsertion(IReadOnlyList<SceneEnvironment> entries)
    {
        TextUtility.NameReservations names = new();
        for (int i = 0; i < entries.Count; ++i)
            if (Location.HasSameLocation(entries[i].Location))
                names.Register(entries[i].Name);

        return PrepareForInsertion(names);
    }

    public static ImmutableArray<SceneEnvironment> Append(ImmutableArray<SceneEnvironment> existing, IReadOnlyList<SceneEnvironment> imported)
    {
        if (imported.Count == 1)
            return existing.Add(imported[0].PrepareForInsertion(existing));

        Dictionary<(ObjectWorldSelection? Worlds, SceneLocationAddress Address), TextUtility.NameReservations> scopes = [];
        foreach (SceneEnvironment entry in imported)
        {
            var key = entry.Location.LocationKey;

            if (!scopes.ContainsKey(key))
                scopes.Add(key, new());
        }

        foreach (SceneEnvironment entry in existing)
        {
            if (scopes.TryGetValue(entry.Location.LocationKey, out var names))
                names.Register(entry.Name);
        }

        ImmutableArray<SceneEnvironment>.Builder entries = ImmutableArray.CreateBuilder<SceneEnvironment>(existing.Length + imported.Count);
        entries.AddRange(existing);
        foreach (SceneEnvironment entry in imported)
            entries.Add(entry.PrepareForInsertion(scopes[entry.Location.LocationKey]));

        return entries.MoveToImmutable();
    }

    private SceneEnvironment PrepareForInsertion(TextUtility.NameReservations names)
    {
        string name = names.Reserve(Name, MaximumNameLength);
        return string.Equals(name, Name, StringComparison.Ordinal) ? this : this with { Name = name };
    }

    public static bool EntriesMatch(ImmutableArray<SceneEnvironment> left, ImmutableArray<SceneEnvironment> right)
        => left == right || left.AsSpan().SequenceEqual(right.AsSpan());

    public static bool TryNormalizeEntries(ImmutableArray<SceneEnvironment> entries, out ImmutableArray<SceneEnvironment> normalized)
    {
        normalized = [];

        if (entries.IsDefaultOrEmpty)
            return !entries.IsDefault;

        HashSet<Guid> identities = new(entries.Length);
        ImmutableArray<SceneEnvironment>.Builder? changed = null;
        for (int i = 0; i < entries.Length; ++i)
        {
            SceneEnvironment entry = entries[i];

            if (entry is null || !entry.TryNormalize(out SceneEnvironment normalizedEntry)
                || !identities.Add(normalizedEntry.Id))
            {
                return false;
            }

            if (!ReferenceEquals(entry, normalizedEntry))
            {
                changed ??= entries.ToBuilder();
                changed[i] = normalizedEntry;
            }
        }

        normalized = changed?.DrainToImmutable() ?? entries;
        return true;
    }
}
