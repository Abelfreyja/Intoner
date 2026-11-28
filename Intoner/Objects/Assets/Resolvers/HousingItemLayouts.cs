using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace Intoner.Objects.Assets;

internal readonly record struct HousingItemLayout(uint RowId, string Source, uint ItemId, IEnumerable<string> Paths);

/// <summary> relates housing item rows to their authored shared groups </summary>
internal sealed class HousingItemLayouts(IObjectAssetSheets data, AssetSheetReader sheets, Action<HousingItemLayout> visit)
{
    public void VisitFish()
        => sheets.Visit(data.GetExcelSheet<AquariumFish>(), row => visit(new(row.RowId, "aquarium fish", row.Item.RowId,
            GameDataAssetPathUtility.EnumerateAquariumSharedGroupPaths(row.Unknown0, AquariumAssetKind.Fish))));

    public void VisitTrimmingsAndCrops()
    {
        sheets.Visit(data.GetExcelSheet<Item>(), VisitTrimming);
        sheets.Visit(data.GetExcelSheet<GardeningSeed>(), row => VisitCrop(row, row.Item.RowId));
    }

    public void VisitNamed(ExcelSheet<Item> items)
    {
        VisitFish();
        var crops = data.GetExcelSheet<GardeningSeed>();
        sheets.Visit(items, item =>
        {
            VisitTrimming(item);
            // a flower seed packet identifies every color and growth stage of its plant
            if (item.FilterGroup == 20 && crops is not null && crops.TryGetRow(item.AdditionalData.RowId, out GardeningSeed crop)
                && crop.IsPlantPotFlowerSeed)
            {
                VisitCrop(crop, item.RowId);
            }
        });
        sheets.Visit(crops, crop =>
        {
            if (!crop.IsPlantPotFlowerSeed)
            {
                VisitCrop(crop, crop.Item.RowId);
            }
        });
        VisitFlowers();
    }

    private void VisitTrimming(Item item)
    {
        // AgentAquarium identifies trimmings by this filter group
        if (item.FilterGroup == 33)
        {
            visit(new(item.RowId, "aquarium trimmings", item.RowId,
                GameDataAssetPathUtility.EnumerateAquariumSharedGroupPaths(item.AdditionalData.RowId, AquariumAssetKind.Trimmings)));
        }
    }

    private void VisitCrop(GardeningSeed crop, uint itemId)
        => visit(new(crop.RowId, "gardening", itemId,
            GameDataAssetPathUtility.EnumerateGardeningSharedGroupPaths(crop.ModelID, crop.IsPlantPotFlowerSeed)));

    public void VisitFlowers()
        => sheets.Visit(data.GetExcelSheet<Vase>(), vase =>
        {
            // other vase families replace materials on frames and partitions
            if (vase.RowId != 1)
            {
                return;
            }

            sheets.Visit(data.GetExcelSheet<VaseFlower>(), row =>
            {
                if (row.RowId > vase.VaseFlowerStart && row.RowId < vase.VaseFlowerEnd
                    && GameDataAssetPathUtility.BuildVaseFlowerSharedGroupPath(row) is { Length: > 0 } path)
                {
                    visit(new(row.RowId, "vase flower", row.Item.RowId, [path]));
                }
            });
        });
}
