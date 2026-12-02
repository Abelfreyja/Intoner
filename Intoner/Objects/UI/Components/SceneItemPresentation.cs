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

namespace Intoner.Objects.UI;

internal static class SceneItemPresentation
{

    internal static List<DisplaySnapshot> FilterDisplays(
        IReadOnlyList<DisplaySnapshot> displays,
        string filter)
    {
        string[] searchTokens = SearchTermUtility.BuildSearchTokens(filter);
        if (searchTokens.Length == 0)
        {
            return [.. displays];
        }

        return displays
            .Where(display => SearchTermUtility.MatchesSearchText(
                SearchTermUtility.BuildSearchText(
                [
                    display.Name,
                    display.Settings.Target.Name,
                    display.Settings.Target.Kind.ToString(),
                ]),
                searchTokens))
            .ToList();
    }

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

    private static string TerritoryLabel(SceneCreationContext location)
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
