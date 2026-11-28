using Dalamud.Interface;
using Intoner.Objects.Catalog;
using Intoner.Objects.Library;
using Intoner.Objects.Models;
using Intoner.Objects.UI.Components;
using Intoner.Objects.Utils;
using System.Numerics;

namespace Intoner.Objects.UI;

internal sealed class ObjectEditorCatalog
{
    private readonly IObjectCatalogService _objectCatalog;
    internal static readonly IReadOnlyList<LightCatalogEntry> LightCatalogEntries =
    [
        new(LightType.WorldLight, "World Light", "Light that affects the entire zone globally.", FontAwesomeIcon.Globe),
        new(LightType.AreaLight, "Area Light", "Light that emits spherically from a single point.", FontAwesomeIcon.Sun),
        new(LightType.SpotLight, "Spot Light", "Light that emits in the shape of a cone with a spherical base.", FontAwesomeIcon.Bullseye),
        new(LightType.FlatLight, "Flat Light", "Light that emits in a flat box-like shape.", FontAwesomeIcon.GripLines),
    ];

    public ObjectEditorCatalog(IObjectCatalogService objectCatalog)
    {
        _objectCatalog = objectCatalog;
    }

    internal ObjectCatalogData? ReadyCatalog
        => _objectCatalog.TryGetCatalog(out ObjectCatalogData? catalog) ? catalog : null;

    internal static string ResolveLightTypeName(LightType type)
        => FindLightCatalogEntry(type)?.Name ?? type.ToString();

    internal static EditorBadge ResolveLightTypeBadge(LightCatalogEntry entry)
        => EditorBadge.IconOnly(
            entry.Icon,
            entry.Name,
            entry.Description,
            ThemeColors.AccentPrimary);

    internal static LightCatalogEntry? FindLightCatalogEntry(LightType type)
    {
        foreach (LightCatalogEntry entry in LightCatalogEntries)
        {
            if (entry.Type == type)
            {
                return entry;
            }
        }

        return null;
    }

    internal static ObjectLibraryPreset CreateCatalogLibraryPreset(ObjectCatalogEntry entry)
        => entry.Kind switch
        {
            ObjectCatalogKind.BgObject => CreateLibraryPreset(
                new BgObjectModel { ModelPath = entry.PlacementPath, ColliderDefinition = entry.BgObjectInfo?.DefaultColliderDefinition }),
            ObjectCatalogKind.Vfx => CreateLibraryPreset(
                new VfxModel { VfxPath = entry.PlacementPath }),
            _ => throw new ArgumentOutOfRangeException(nameof(entry), entry.Kind, null),
        };

    internal static ObjectLibraryPreset CreateCatalogLibraryPreset(ObjectCatalogFurnitureResult result)
        => CreateLibraryPreset(
            new FurnitureModel
            {
                SharedGroupPath = result.Entry.PlacementPath,
                HousingRowId = result.Variant.HousingRowId,
                ItemRowId = result.Variant.ItemRowId,
            });

    internal static ObjectLibraryPreset CreateCatalogLibraryPreset(LightCatalogEntry entry)
        => CreateLibraryPreset(
            new LightModel { LightType = entry.Type });

    internal static ObjectLibraryPreset CreateLibraryPreset(
        ObjectData model,
        bool visible = true,
        Vector3? scale = null)
        => new()
        {
            Kind = model.Kind,
            Visible = visible,
            Scale = scale ?? Vector3.One,
            Model = model,
        };

    internal static string BuildLibraryEntrySearchText(ObjectLibraryEntry entry)
        => SearchTermUtility.BuildSearchText(
        [
            entry.Name,
            entry.Preset.Kind.GetDisplayName(),
            BuildLibraryEntryDetail(entry),
        ]);

    internal static string BuildLibraryEntryDetail(ObjectLibraryEntry entry)
        => entry.Preset.Model switch
        {
            BgObjectModel bgObject => bgObject.ModelPath,
            FurnitureModel furniture => furniture.SharedGroupPath,
            VfxModel vfx => vfx.VfxPath,
            LightModel light => FindLightCatalogEntry(light.LightType)?.Description ?? ResolveLightTypeName(light.LightType),
            _ => entry.Preset.Kind.GetDisplayName(),
        };

    internal static string BuildSavedObjectCountLabel(int count)
        => count == 1 ? "1 saved object" : $"{count} saved objects";

    private static string BuildFolderCountLabel(int count)
        => count == 1 ? "1 folder" : $"{count} folders";

    internal static string BuildLibraryGroupCountLabel(int folderCount, int prefabCount)
    {
        string prefabLabel = prefabCount == 1 ? "1 prefab" : $"{prefabCount} prefabs";
        if (folderCount == 0)
        {
            return prefabLabel;
        }

        if (prefabCount == 0)
        {
            return BuildFolderCountLabel(folderCount);
        }

        return $"{BuildFolderCountLabel(folderCount)} and {prefabLabel}";
    }

    internal static string ResolveCreateObjectTitle(ObjectKind kind)
        => Enum.IsDefined(kind) ? $"Create {kind.GetDisplayName()}" : "Create Object";

    internal static string ResolvePlacementActionLabel(ObjectKind kind)
        => kind switch
        {
            ObjectKind.BgObject  => "Place Object",
            ObjectKind.Furniture => "Place Furniture",
            ObjectKind.Vfx       => "Place VFX",
            ObjectKind.Light     => "Place Light",
            _                    => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };

    internal ObjectData ResolvePlacementModel(ObjectData model)
        => model switch
        {
            BgObjectModel bgObject => ApplyBgObjectDefaults(bgObject),
            FurnitureModel furniture => ResolveFurnitureCatalogVariant(furniture),
            VfxModel vfx when ResolveVfxCatalogInfo(vfx.VfxPath)?.CanUseReplayLoop == false => vfx with { Loop = false },
            _ => model,
        };

    internal FurnitureModel ResolveFurnitureCatalogVariant(FurnitureModel model)
    {
        if (FindFurnitureCatalogVariant(model) is not { } variant)
        {
            return model with
            {
                HousingRowId = 0,
                ItemRowId = 0,
            };
        }

        return model with
        {
            HousingRowId = variant.HousingRowId,
            ItemRowId = variant.ItemRowId,
        };
    }

    internal ObjectCatalogFurnitureVariant? FindFurnitureCatalogVariant(FurnitureModel model)
        => _objectCatalog.TryResolveFurnitureVariant(model, out ObjectCatalogFurnitureResult result) ? result.Variant : null;

    internal ObjectCatalogVfxInfo? ResolveVfxCatalogInfo(string vfxPath)
        => _objectCatalog.TryResolveEntry(ObjectCatalogKind.Vfx, vfxPath, out ObjectCatalogEntry? entry)
        && entry.VfxInfo is { } vfxInfo
            ? vfxInfo
            : null;

    internal ObjectCatalogBgObjectInfo? ResolveBgObjectCatalogInfo(string modelPath)
        => _objectCatalog.TryResolveEntry(ObjectCatalogKind.BgObject, modelPath, out ObjectCatalogEntry? entry)
            ? entry.BgObjectInfo : null;

    internal BgObjectModel ReplaceBgObjectPath(BgObjectModel model, string modelPath)
        => ApplyBgObjectDefaults(model with { ModelPath = modelPath, ColliderDefinition = null });

    internal BgObjectModel ApplyBgObjectDefaults(BgObjectModel model)
        => model.ColliderDefinition is null
            ? ApplyBgObjectDefaults(model, ResolveBgObjectCatalogInfo(model.ModelPath))
            : model;

    internal static BgObjectModel ApplyBgObjectDefaults(BgObjectModel model, ObjectCatalogBgObjectInfo? info)
    {
        if (model.ColliderDefinition is null && info?.DefaultColliderDefinition is { } definition)
        {
            return model with { ColliderDefinition = definition };
        }

        return model;
    }

    internal string ResolveObjectName(ObjectData model)
        => model switch
        {
            BgObjectModel bgObject => ResolveCatalogName(ObjectCatalogKind.BgObject, bgObject.ModelPath, "Background Object"),
            FurnitureModel furniture => ResolveFurnitureCatalogName(furniture),
            VfxModel vfx => ResolveCatalogName(ObjectCatalogKind.Vfx, vfx.VfxPath, "VFX"),
            LightModel light => ResolveLightTypeName(light.LightType),
            _ => throw new ArgumentOutOfRangeException(nameof(model)),
        };

    internal string ResolveCatalogName(ObjectCatalogKind kind, string path, string fallback)
    {
        if (_objectCatalog.TryGetCatalog(out ObjectCatalogData? catalog)
         && catalog.TryResolveEntry(kind, path, out ObjectCatalogEntry? entry)
         && !string.IsNullOrWhiteSpace(entry.Name))
        {
            return entry.Name;
        }

        string fileName = Path.GetFileNameWithoutExtension(path);
        return string.IsNullOrWhiteSpace(fileName) ? fallback : fileName;
    }

    internal string ResolveFurnitureCatalogName(FurnitureModel model)
    {
        if (FindFurnitureCatalogVariant(model) is { } variant && !string.IsNullOrWhiteSpace(variant.Name))
        {
            return variant.Name;
        }

        return ResolveCatalogName(ObjectCatalogKind.Furniture, model.SharedGroupPath, "Furniture");
    }
}
