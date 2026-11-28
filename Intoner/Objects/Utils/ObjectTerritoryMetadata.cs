using Dalamud.Plugin.Services;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using System.Globalization;

namespace Intoner.Objects.Utils;

internal readonly record struct ObjectTerritoryMetadata(
    uint TerritoryId,
    string TerritoryName,
    IReadOnlyList<string> SearchTerms)
{
    public static ObjectTerritoryMetadata Empty { get; } = new(0, string.Empty, []);

    public bool HasValue
        => TerritoryId != 0 || !string.IsNullOrWhiteSpace(TerritoryName);

    public static ObjectTerritoryMetadata FromTerritory(TerritoryType territory, ExcelSheet<PlaceName>? placeNames)
    {
        string regionName = GetPlaceName(placeNames, territory.PlaceNameRegion.RowId);
        string placeName = GetPlaceName(placeNames, territory.PlaceName.RowId);
        string territoryName = BuildDisplayName(regionName, placeName);
        return new ObjectTerritoryMetadata(
            territory.RowId,
            territoryName,
            SearchTermUtility.BuildStableTerms(territory.RowId.ToString(CultureInfo.InvariantCulture), regionName, placeName, territoryName));
    }

    public static ObjectTerritoryMetadata FromId(uint id)
        => id == 0 ? Empty : new(id, string.Empty, [id.ToString(CultureInfo.InvariantCulture)]);

    public static ObjectTerritoryMetadata FromId(uint territoryId, IDataManager gameData)
    {
        if (territoryId == 0)
        {
            return Empty;
        }

        ExcelSheet<TerritoryType>? territories = gameData.GetExcelSheet<TerritoryType>(gameData.Language);
        ExcelSheet<PlaceName>? placeNames = gameData.GetExcelSheet<PlaceName>(gameData.Language);
        if (territories is not null && territories.TryGetRow(territoryId, out TerritoryType territory))
        {
            return FromTerritory(territory, placeNames);
        }

        return FromId(territoryId);
    }

    private static string GetPlaceName(ExcelSheet<PlaceName>? placeNames, uint rowId)
    {
        if (placeNames is null || rowId == 0)
        {
            return string.Empty;
        }

        return placeNames.GetRow(rowId).Name.ToString();
    }

    private static string BuildDisplayName(string regionName, string placeName)
    {
        if (string.IsNullOrWhiteSpace(regionName))
        {
            return placeName;
        }

        if (string.IsNullOrWhiteSpace(placeName))
        {
            return regionName;
        }

        return $"{regionName} - {placeName}";
    }
}
