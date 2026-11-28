using Intoner.Objects.Catalog;
using Intoner.Services.Configuration;

namespace Intoner.Objects.Runtime;

internal static class HousingFurnitureAreaPolicy
{
    public static bool AllowsArea(HousingFurnitureMetadata metadata, ObjectHousingArea area)
        => area is ObjectHousingArea.Indoor or ObjectHousingArea.Outdoor && metadata.Area == area;

    public static string FormatArea(ObjectHousingArea? area)
        => area switch
        {
            ObjectHousingArea.Indoor  => "indoor",
            ObjectHousingArea.Outdoor => "outdoor",
            _                         => "unknown",
        };

    public static string FormatSize(ObjectHousingSize? size)
        => size switch
        {
            ObjectHousingSize.Apartment => "apartment",
            ObjectHousingSize.Small     => "small",
            ObjectHousingSize.Medium    => "medium",
            ObjectHousingSize.Large     => "large",
            _                           => "unknown",
        };
}

