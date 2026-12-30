using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility.Raii;
using Intoner.Objects.Assets;
using Intoner.Objects.Catalog;
using Intoner.Objects.Interop;
using Intoner.Objects.Models;
using Intoner.UI;

namespace Intoner.Objects.UI.Components;

internal sealed class FurnitureModelEditor(
    IFurnitureStainService stains,
    FurnitureMaterialService materials,
    EditorAssetFeatureQuery assets,
    ObjectLayoutService layouts,
    UiSharedService ui)
{
    private static readonly ModelScalarProperty<FurnitureModel> TransparencyProperty =
        MaterialPropertyRows<FurnitureModel>.Transparency(ObjectKind.Furniture);

    private static readonly ModelProperty<FurnitureModel, ObjectOutlineColor> OutlineProperty = new(
        "Outline Color", "FurnitureOutlineColor", "Change Furniture Outline Color", static model => model.OutlineColor,
        static (model, value) => model with { OutlineColor = value });

    private static readonly ModelProperty<FurnitureModel, bool> UseCustomColorProperty = new(
        "Custom Color", "FurnitureCustomColor", "Toggle Furniture Custom Color", static model => model.Color.UseCustomColor,
        static (model, value) => model with { Color = model.Color with { UseCustomColor = value } });

    private static readonly ModelColorProperty<FurnitureModel> ColorProperty = new(
        new("Color", "FurnitureColor", "Change Furniture Color", static model => model.Color.CustomColor,
            static (model, value) => model with { Color = model.Color with { CustomColor = value } }), SubsetLabel: "RGB");

    private static readonly ModelProperty<FurnitureModel, byte> StainProperty = new(
        "Color", "FurnitureStain", "Change Furniture Stain", static model => model.Color.StainId,
        static (model, value) => model with { Color = model.Color with { StainId = value } });

    internal static readonly ModelProperty<FurnitureModel, FurnitureMaterialItemModel?> WallpaperProperty = new(
        "Wallpaper", "FurnitureMaterial", "Change Wallpaper", static model => model.MaterialItem,
        static (model, value) => model with { MaterialItem = value });

    private static readonly ModelProperty<FurnitureModel, bool> SoundProperty = new(
        "Sound", "FurnitureSound", "Change Furniture Sound", static model => model.SoundEnabled,
        static (model, value) => model with { SoundEnabled = value });

    private static readonly ModelProperty<FurnitureModel, bool> CameraCollisionProperty = new(
        "Camera Collision", "FurnitureCameraCollision", "Change Camera Collision", static model => model.CameraCollision,
        static (model, value) => model with { CameraCollision = value });

    private readonly FurnitureStainSelector _stainSelector = new();
    private readonly EditorChoiceCombo<FurnitureMaterialOption> _wallpaperChoices = new(static option => option.Name,
        image: option => new EditorImage(option.IconId > 0 && ui.TryGetIcon(option.IconId, out IDalamudTextureWrap? texture) ? texture : null),
        rowId: static option => $"wallpaper:{option.ItemId}", search: new("wallpaperSearch", "Search wallpapers"));

    public bool IsWallpaperTarget(ObjectSnapshot item)
        => !item.Locked && item.Model is FurnitureModel model && materials.IsWallpaperFurniture(model);

    private static void DrawSurface<TRows>(TRows rows) where TRows : IModelPropertyRows<FurnitureModel>, allows ref struct
    {
        rows.Scalar(TransparencyProperty);
        rows.Choice(OutlineProperty);
        rows.Toggle(UseCustomColorProperty);
    }

    public void Draw(ModelPropertyEditor<FurnitureModel> rows, ObjectSnapshot? source = null, Action<FurnitureMaterialItemModel?>? applyWallpaper = null)
    {
        DrawSurface(rows);
        if (UseCustomColorProperty.Read(rows.Model))
        {
            rows.Color(ColorProperty);
        }
        else
        {
            byte stain = StainProperty.Read(rows.Model);

            if (DrawStainRow(StainProperty.Label, ref stain))
            {
                rows.Apply(StainProperty, stain, immediate: true);
            }
        }

        if (materials.IsWallpaperFurniture(rows.Model))
        {
            using var locked = ImRaii.Disabled(source is { Locked: true });
            FurnitureMaterialItemModel? material = WallpaperProperty.Read(rows.Model);
            if (DrawWallpaperRow(WallpaperProperty.Label, ref material))
            {
                if (applyWallpaper is null)
                    rows.Apply(WallpaperProperty, material, immediate: true);
                else
                    applyWallpaper(material);
            }
        }

        AssetFeatures features = assets.Get(rows.Model.SharedGroupPath, source?.CollectionId ?? string.Empty);
        MaterialPropertyRows<FurnitureModel>.Draw(rows, features);
        if (features.Sound == true)
            rows.Toggle(SoundProperty);
        rows.Toggle(CameraCollisionProperty);
    }

    public void DrawSelection(SelectionModelRows<FurnitureModel> models)
    {
        DrawSurface(models);

        models.MatchingModels(UseCustomColorProperty.Read)?.Color(ColorProperty);

        if (models.MatchingModels(static model => !UseCustomColorProperty.Read(model)) is { } dyed)
        {
            bool shared = dyed.TryGet(StainProperty.Read, out byte stain);
            using ImRaii.IdDisposable targets = dyed.PushSubsetId();

            if (DrawStainRow(dyed.Label(StainProperty.Label, "Dye"), ref stain, mixed: !shared))
            {
                dyed.Apply(StainProperty, stain);
            }
        }

        if (models.Matching(IsWallpaperTarget) is { } wallpaper)
        {
            bool shared = wallpaper.TryGet(static model => WallpaperProperty.Read(model)?.ItemId, out _);
            FurnitureMaterialItemModel? material = WallpaperProperty.Read(wallpaper.First);
            using ImRaii.IdDisposable targets = wallpaper.PushSubsetId();

            if (DrawWallpaperRow(wallpaper.Label(WallpaperProperty.Label), ref material, mixed: !shared))
            {
                wallpaper.Apply(WallpaperProperty, material);
            }
        }

        var features = assets.ForSelection();
        MaterialPropertyRows<FurnitureModel>.DrawSelection(models, features);
        models.Matching(features, static (item, read) => read(item).Sound == true)?.Toggle(SoundProperty);
        models.Toggle(CameraCollisionProperty);
    }

    private bool DrawStainRow(EditorPropertyLabel label, ref byte stain, bool mixed = false)
        => _stainSelector.Draw(label, stains.GetStains(), ref stain, mixed);

    private bool DrawWallpaperRow(EditorPropertyLabel label, ref FurnitureMaterialItemModel? material, bool mixed = false)
    {
        FurnitureMaterialOption? currentOption = null;

        if (!mixed && material is { } current)
        {
            materials.TryResolve(current.ItemId, out currentOption);
        }

        EditorPropertyTable.NextRow(label);
        using var disabled = ImRaii.Disabled(!layouts.CanSetMaterial);
        bool changed;
        using (var combo = _wallpaperChoices.Begin("##wallpaper", currentOption, mixed ? null : string.Empty))
            changed = combo.Success && DrawWallpaperChoices(ref currentOption, mixed ? null : material?.ItemId ?? 0);

        if (changed)
            material = currentOption?.ToModel();

        if (!mixed)
            _wallpaperChoices.DrawPreview(currentOption, currentOption is null && material is not null ? $"Unknown item {material.ItemId}" : "None");

        if (!layouts.CanSetMaterial)
            IntonerTooltip.Attach("Wallpaper material changes are unavailable.");

        return changed;
    }

    private bool DrawWallpaperChoices(ref FurnitureMaterialOption? selected, uint? selectedId)
    {
        using var list = _wallpaperChoices.BeginResults(materials.Wallpapers, out var wallpapers, pinnedRows: 1);

        if (!list)
        {
            return false;
        }

        bool clear = EditorContextMenu.DrawChoice("defaultWallpaper", "None", selectedId == 0, ThemeColors.AccentPrimary, height: EditorContextMenu.ItemHeight);
        FurnitureMaterialOption? picked = _wallpaperChoices.DrawChoices(wallpapers);
        if ((!clear && picked is null) || selectedId == (picked?.ItemId ?? 0))
            return false;

        selected = picked;
        return true;
    }
}
