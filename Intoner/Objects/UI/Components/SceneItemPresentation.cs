using Dalamud.Interface;
using Intoner.Displays;
using Intoner.Objects.Api;
using Intoner.Objects.Collections;
using Intoner.Objects.Models;
using Intoner.Objects.Runtime;
using Intoner.Objects.UI.Components;
using Intoner.Objects.Utils;
using Intoner.Scene;
using Intoner.Services.Gpu;
using Intoner.UI.Performance;
using System.Collections.Immutable;
using System.Numerics;

namespace Intoner.Objects.UI;

internal static class SceneItemPresentation
{
    private const string PlaceSeparator = " - ";

    internal sealed record EnvironmentRow(SceneEnvironment Environment, string Id, Vector4 Accent, EditorBadge[] LocationBadges, string Detail);

    internal static IEnumerable<EnvironmentRow> FilterEnvironments(ImmutableArray<SceneEnvironment> entries, string[] tokens,
        ISceneLocationService locations)
    {
        foreach (SceneEnvironment environment in entries)
        {
            var metadata = locations.GetTerritoryMetadata(environment.Location.TerritoryId);
            if (string.IsNullOrWhiteSpace(metadata.TerritoryName))
                metadata = metadata with { TerritoryName = TerritoryLabel(environment.Location) };

            string world = DescribeWorldSelection(environment.Location.Worlds, locations).Worlds;
            string time = environment.MinuteOfDay is int minute ? $" | {minute / 60:00}:{minute % 60:00}" : string.Empty;
            string weather = environment.WeatherId is byte id ? $" | {locations.GetWeather(id).Name}" : string.Empty;
            string detail = world + time + weather;

            if (SearchTermUtility.MatchesFields(tokens, environment.Name, metadata.TerritoryName, detail, environment.FolderPath))
            {
                Vector4 accent = EditorColors.EnvironmentAccent(environment.RowColor);
                yield return new(environment, $"environmentEntry:{environment.Id:N}", accent, BuildTerritoryBadges(metadata, accent), detail);
            }
        }
    }

    internal static IEnumerable<DisplaySnapshot> FilterDisplays(IReadOnlyList<DisplaySnapshot> displays, string[] tokens)
        => tokens.Length == 0 ? displays : displays.Where(display => SearchTermUtility.MatchesFields(tokens,
            display.Name, display.Settings.Target.Name, display.Settings.Target.Kind.ToString()));

    internal static string BuildDisplayStatus(DisplaySnapshot display)
        => $"{(display.Visible ? "visible" : "hidden")} | {BuildDisplaySourceStatus(display, includeKind: false)}";

    internal static string BuildDisplaySourceStatus(DisplaySnapshot display, bool includeKind)
    {
        WindowsCaptureTargetDescriptor target = display.Settings.Target;
        if (!target.IsConfigured)
        {
            return "No capture source";
        }

        if (!includeKind)
        {
            return target.Name;
        }

        return $"{GetDisplaySourceKind(target)} | {target.Name}";
    }

    internal static string GetDisplaySourceKind(WindowsCaptureTargetDescriptor target)
        => target.Kind == WindowsCaptureTargetKind.Monitor
            ? "Monitor"
            : "Window";

    internal static EditorBadge[] BuildTerritoryBadges(ObjectTerritoryMetadata territory, Vector4 accent)
    {
        string name = territory.TerritoryName;
        return
        [
            EditorBadge.IconOnly(FontAwesomeIcon.MapMarkerAlt, "Territory", name, accent),
            EditorBadge.Label(name, color: accent) with { CompactText = CompactPlace(territory) },
        ];
    }

    private static UiText.CompactLabel CompactPlace(ObjectTerritoryMetadata territory)
    {
        if (territory.PlaceName is not { } place)
            return new(territory.TerritoryName);

        int dot = place.IndexOf('・');
        int colon = place.IndexOf('：');

        if (dot > 0 && colon > dot)
            return new(place, place.Remove(dot, colon - dot));

        int quote = place.IndexOf('「');

        if (quote > 0 && place.IndexOf('」', quote) > quote)
            return new(place, place[quote..]);

        int divider = place.IndexOf(PlaceSeparator, StringComparison.Ordinal);

        if (ObjectHousingAddress.TryResolveDistrict(territory.TerritoryId, out _))
            return CompactHousingPlace(place, divider);

        if (divider > 0)
            return new(place, place[(divider + PlaceSeparator.Length)..]);

        int first = place.IndexOf(' ');

        if (first > 0 && place.LastIndexOf(' ') > first && territory.TerritoryName.StartsWith(place[..first] + PlaceSeparator, StringComparison.Ordinal))
            return new(place, place[(first + 1)..], keepEnd: false);

        return new(place);
    }

    private static UiText.CompactLabel CompactHousingPlace(string place, int divider)
    {
        if (divider > 0)
        {
            // english has "Private Cottage", french has "Chambre individuelle"...
            int space = place.AsSpan(0, divider).IndexOf(' ');

            if (space <= 0)
                return new(place);

            string kind = place[..space] is "Private" or "Company" ? place[(space + 1)..divider] : place[..space];
            string district = place[(divider + PlaceSeparator.Length)..];

            if (district.StartsWith("The ", StringComparison.Ordinal))
                district = district[4..];

            return new(place, $"{kind}{PlaceSeparator}{district}", keepEnd: false);
        }

        // german housing labels put the district in parentheses
        const string prefix = "Privat";
        int open = place.IndexOf(" (", StringComparison.Ordinal);

        if (open <= prefix.Length || !place.StartsWith(prefix, StringComparison.Ordinal) || !place.EndsWith(')'))
            return new(place);

        string type = place[prefix.Length..open];
        return new(place, $"{char.ToUpperInvariant(type[0])}{type[1..]}{PlaceSeparator}{place[(open + 2)..^1]}", keepEnd: false);
    }

    internal static EditorBadge[] BuildLocationBadges(IReadOnlyList<SceneCreationContext> locations, ISceneLocationService worldNames)
    {
        if (locations.All(static location => !location.HasLocation))
        {
            return [EditorBadge.Label("Location unavailable", FontAwesomeIcon.MapMarkerAlt)];
        }

        List<EditorBadge> badges = [];
        var worlds = locations.Select(static location => location.Worlds).Distinct()
            .Select(selection => DescribeWorldSelection(selection, worldNames)).ToArray();
        Add("Data center", FontAwesomeIcon.NetworkWired, worlds.Select(static selection => selection.DataCenter));

        if (locations.Any(static location => location.Worlds is not { AllDataCenters: true }))
        {
            Add("Worlds", FontAwesomeIcon.Globe, worlds.Select(static selection => selection.Worlds));
        }

        Add("Territory", FontAwesomeIcon.MapMarkerAlt, locations.Select(TerritoryLabel));
        Add("Ward", null, locations.Select(static location => location.WardId == 0 ? string.Empty : $"Ward {location.WardId}"));

        if (locations.Any(static location => location.Address.DivisionId == 2))
        {
            Add("Division", null, locations.Select(static location => location.Address.DivisionId switch
            {
                1 => "Main division",
                2 => "Subdivision",
                _ => string.Empty,
            }));
        }

        Add("Plot", null, locations.Select(static location => location.HouseId switch
        {
            0 => string.Empty,
            ObjectHousingAddress.ApartmentHouseId => "Apartment",
            _ => $"Plot {location.HouseId}",
        }));
        Add("Room", null, locations.Select(static location => location.RoomId == 0 ? string.Empty : $"Room {location.RoomId}"));
        return badges.ToArray();

        void Add(string title, FontAwesomeIcon? icon, IEnumerable<string> values)
        {
            string[] distinct = values.Distinct(StringComparer.Ordinal).ToArray();

            if (distinct is [""])
            {
                return;
            }

            bool mixed = distinct.Length > 1;
            string detail = mixed
                ? string.Join(" / ", distinct.Select(static value => value.Length == 0 ? EditorPropertyTable.MixedValue : value))
                : distinct[0];
            string label = mixed && detail.Length > 36 ? $"{title} · {distinct.Length}" : detail;
            string? textTooltip = mixed ? detail : null;
            badges.Add(icon is { } badgeIcon
                ? new EditorBadge(label, Icon: badgeIcon, Tooltip: title, TooltipDetail: detail)
                : EditorBadge.Label(label, tooltip: textTooltip));
        }
    }

    internal static (string DataCenter, string Worlds) DescribeWorldSelection(ObjectWorldSelection? selection, ISceneLocationService locations)
    {
        if (selection is null)
        {
            return ("Unknown", "Unknown");
        }

        if (selection.AllDataCenters)
        {
            return ("All data centers", "All worlds");
        }

        List<string> worlds = [];
        HashSet<string> dataCenters = new(StringComparer.Ordinal);
        foreach (uint id in selection.DataCenterIds)
        {
            string name = locations.TryResolveDataCenter(id, out string? resolved) ? resolved : $"Data center #{id}";
            dataCenters.Add(name);
            worlds.Add($"{name}: All worlds");
        }

        foreach (ushort id in selection.WorldIds)
        {
            if (locations.TryResolveWorld(id, out SceneWorldInfo? world))
            {
                worlds.Add(world.Name);
                dataCenters.Add(world.DataCenterName);
            }
            else
            {
                worlds.Add($"World #{id}");
                dataCenters.Add("Unknown");
            }
        }

        return (string.Join(", ", dataCenters.Order(StringComparer.Ordinal)), string.Join(", ", worlds));
    }

    internal static string TerritoryLabel(SceneCreationContext location)
    {
        if (!string.IsNullOrWhiteSpace(location.TerritoryName))
            return location.TerritoryName;

        return location.TerritoryId != 0 ? $"Territory #{location.TerritoryId}" : "Unknown";
    }

    internal static string MoveToPlayerLabel(IReadOnlyList<SceneItemSnapshot> items)
        => items.Count <= 1 || SceneGroupUtility.ResolveSelectedGroup(items) is not null ? "Move To Player" : "Move Selection To Player";

    internal static EditorBadge KindBadge(ObjectKind? kind, string? quantity = null)
        => kind is { } value
            ? new(value.GetDisplayName(), Icon: ResolveObjectKindIcon(value)) { Quantity = quantity }
            : new("Group", Icon: FontAwesomeIcon.ObjectGroup, Color: EditorColors.GroupAccent) { Quantity = quantity };

    internal static FontAwesomeIcon ResolveObjectKindIcon(ObjectKind kind)
        => kind switch
        {
            ObjectKind.Furniture => FontAwesomeIcon.Home,
            ObjectKind.Light     => FontAwesomeIcon.Sun,
            ObjectKind.Vfx       => FontAwesomeIcon.Magic,
            ObjectKind.BgObject  => FontAwesomeIcon.Cube,
            _                    => FontAwesomeIcon.Cube,
        };

    internal static bool MatchesObjectFilter(
        ObjectSnapshot snapshot,
        bool isActive,
        string filter,
        ObjectKind? kindFilter)
    {
        if (!MatchesObjectKindFilter(snapshot, kindFilter))
        {
            return false;
        }

        return MatchesObjectSearchFilter(snapshot, isActive, filter);
    }

    internal static bool MatchesObjectKindFilter(ObjectSnapshot snapshot, ObjectKind? kindFilter)
        => !kindFilter.HasValue || snapshot.Kind == kindFilter.Value;

    internal static bool MatchesObjectSearchFilter(ObjectSnapshot snapshot, bool isActive, string filter)
        => string.IsNullOrWhiteSpace(filter)
            || snapshot.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || snapshot.Kind.ToString().Contains(filter, StringComparison.OrdinalIgnoreCase)
            || BuildObjectListDetail(snapshot, isActive).Contains(filter, StringComparison.OrdinalIgnoreCase);

    internal static string BuildObjectListDetail(ObjectSnapshot snapshot, bool isActive)
        => string.Join(
            " | ",
            BuildObjectListMetaSegments(snapshot, isActive)
                .Append(ObjectSnapshotUtility.GetAssetName(snapshot)));

    internal static IEnumerable<string> BuildObjectListMetaSegments(ObjectSnapshot snapshot, bool isActive)
    {
        yield return isActive ? "active" : "inactive";
        yield return snapshot.Visible ? "visible" : "hidden";

        if (snapshot.Locked)
        {
            yield return "locked";
        }

        if (!string.IsNullOrWhiteSpace(snapshot.FolderPath))
        {
            yield return $"folder {snapshot.FolderPath}";
        }
    }

    internal static bool TryResolveObjectCollectionById(
        IReadOnlyList<ObjectCollectionSnapshot> collections,
        string collectionId,
        out ObjectCollectionSnapshot resolvedCollection)
    {
        resolvedCollection = collections.FirstOrDefault(collection => string.Equals(
            collection.Record.CollectionId,
            collectionId,
            StringComparison.OrdinalIgnoreCase))!;
        return resolvedCollection is not null;
    }
}
