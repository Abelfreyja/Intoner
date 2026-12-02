using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures.TextureWraps;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Intoner.Objects.Catalog;
using Intoner.Objects.Interop;
using Intoner.Objects.Models;
using Intoner.UI;
using Intoner.UI.Performance;
using System.Numerics;

namespace Intoner.Objects.UI.Components;

internal sealed class FurnitureModelEditor(
    IFurnitureStainService stains,
    FurnitureMaterialService materials,
    EditorAssetSoundQuery sound,
    ObjectLayoutService layouts,
    UiSharedService ui)
{
    private static readonly ModelScalarProperty<FurnitureModel> TransparencyProperty = new(
        new("Transparency", "FurnitureTransparency", "Change Furniture Transparency", static model => model.Transparency,
            static (model, value) => model with { Transparency = value }), 0f, 1f);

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
    private readonly List<FurnitureMaterialOption> _filteredWallpapers = [];
    private string _filter = string.Empty;
    private string? _appliedFilter;

    private ImTextureID GetItemIcon(uint iconId)
        => iconId > 0 && ui.TryGetIcon(iconId, out IDalamudTextureWrap? texture) && texture is not null
            ? texture.Handle : ImTextureID.Null;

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

        if (sound.HasSound(rows.Model.SharedGroupPath, source?.CollectionId ?? string.Empty))
            rows.Toggle(SoundProperty);
        rows.Toggle(CameraCollisionProperty);
    }

    public void DrawSelection(SelectionModelRows<FurnitureModel> models, SelectionModelRows<FurnitureModel>? audible)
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

        audible?.Toggle(SoundProperty);
        models.Toggle(CameraCollisionProperty);
    }

    private bool DrawStainRow(EditorPropertyLabel label, ref byte stain, bool mixed = false)
        => _stainSelector.Draw(label, stains.GetStains(), ref stain, mixed);

    private bool DrawWallpaperRow(EditorPropertyLabel label, ref FurnitureMaterialItemModel? material, bool mixed = false)
    {
        string preview = "None";
        FurnitureMaterialOption? currentOption = null;

        if (!mixed && material is { } current)
        {
            preview = materials.TryResolve(current.ItemId, out currentOption)
                ? currentOption.Name : $"Unknown item {current.ItemId}";
        }

        EditorPropertyTable.NextRow(label);
        using var disabled = ImRaii.Disabled(!layouts.CanSetMaterial);
        ImGui.SetNextWindowSizeConstraints(new Vector2(260f, 0f) * ImGuiHelpers.GlobalScale,
            new Vector2(480f, 380f) * ImGuiHelpers.GlobalScale);
        ImTextureID? previewIcon = currentOption is not null ? GetItemIcon(currentOption.IconId) : null;
        bool changed;
        using (var combo = EditorFieldFrame.Combo("##wallpaper", mixed ? null : string.Empty))
            changed = combo.Success && DrawWallpaperChoices(ref material, mixed ? null : material?.ItemId ?? 0, previewIcon);

        if (!mixed && ImGui.IsItemVisible())
        {
            EditorIconText.DrawComboPreview(preview, previewIcon);
        }

        if (!layouts.CanSetMaterial)
            IntonerTooltip.Attach("Wallpaper material changes are unavailable.");

        return changed;
    }

    private bool DrawWallpaperChoices(ref FurnitureMaterialItemModel? material, uint? selectedId, ImTextureID? selectedIcon)
    {
        bool appearing = ImGui.IsWindowAppearing();
        if (appearing)
        {
            ImGui.SetKeyboardFocusHere();
        }

        _ = EditorSearchField.Draw("wallpaperSearch", ref _filter,
            new EditorSearchFieldOptions("Search wallpapers", ThemeColors.AccentPrimary));
        bool filterChanged = !string.Equals(_appliedFilter, _filter, StringComparison.Ordinal);
        if (filterChanged)
        {
            _appliedFilter = _filter;
            _filteredWallpapers.Clear();
            string filter = _filter.Trim();
            _filteredWallpapers.AddRange(materials.Wallpapers.Where(option => option.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)));
        }

        float rowHeight = EditorContextMenu.ItemHeight;
        float listHeight = MathF.Min(240f * ImGuiHelpers.GlobalScale,
            (_filteredWallpapers.Count + 1) * (rowHeight + ImGui.GetStyle().ItemSpacing.Y));
        using var list = EditorScrollList.Begin("wallpapers", new Vector2(0f, listHeight),
            EditorScrollListOptions.Panel(ThemeColors.WindowBg, 4f * ImGuiHelpers.GlobalScale, ThemeColors.AccentPrimary));
        if (!list)
        {
            return false;
        }

        if (appearing || filterChanged)
        {
            ImGui.SetScrollY(0f);
        }

        bool changed = EditorContextMenu.DrawChoice("defaultWallpaper", "None", selectedId == 0, ThemeColors.AccentPrimary, height: rowHeight);
        FurnitureMaterialItemModel? selection = null;
        using UiVirtualList.Scope rows = UiVirtualList.Begin(_filteredWallpapers.Count,
            UiVirtualListOptions.Rows(rowHeight, ImGui.GetStyle().ItemSpacing.Y));
        while (rows.Step())
        {
            for (int index = rows.DisplayStart; index < rows.DisplayEnd; ++index)
            {
                FurnitureMaterialOption option = _filteredWallpapers[index];
                ImTextureID? icon = option.ItemId == selectedId ? selectedIcon : GetItemIcon(option.IconId);

                if (EditorContextMenu.DrawChoice($"wallpaper:{option.ItemId}", option.Name, selectedId == option.ItemId, ThemeColors.AccentPrimary,
                        height: rowHeight, itemIcon: icon))
                {
                    selection = option.ToModel();
                    changed = true;
                }

                rows.FinishItem(index);
            }
        }

        if (!changed || selectedId == (selection?.ItemId ?? 0))
        {
            return false;
        }

        material = selection;
        return true;
    }
}
