using Intoner.Objects.Assets;
using Intoner.Objects.Catalog;
using Intoner.Objects.Library;
using Intoner.Objects.Models;
using Intoner.Objects.UI.Components;
using Intoner.Objects.Utils;
using System.Numerics;

namespace Intoner.Objects.UI;

internal sealed class ObjectCreationDraft
{
    private readonly ObjectEditorCatalog    _catalogInfo;
    private readonly CreateBrowserSelection _browserSelection;

    public BgObjectCreateState BgObject { get; } = new();

    public FurnitureCreateState Furniture { get; } = new();

    public VfxCreateState Vfx { get; } = new();

    public LightCreateState Light { get; } = new();

    private string _createPlacementFolderPath = string.Empty;
    private Guid? _createPlacementLayoutId;

    public ObjectCreationDraft(ObjectEditorCatalog catalogInfo, CreateBrowserSelection browserSelection)
    {
        _catalogInfo      = catalogInfo;
        _browserSelection = browserSelection;
    }

    internal bool CanSelectKind(ObjectKind kind)
        => (kind is ObjectKind.BgObject or ObjectKind.Vfx or ObjectKind.Furniture)
            && _browserSelection.IsKindAvailable(kind);

    internal bool SelectAssetPath(ObjectKind kind, string path)
    {
        if (!CanSelectKind(kind))
        {
            return false;
        }

        switch (kind)
        {
            case ObjectKind.BgObject when path.Length == 0 || ObjectAssetPathRules.IsCatalogModelPath(path):
                _browserSelection.SetDraftKind(kind);
                BgObject.Model = _catalogInfo.ReplaceBgObjectPath(BgObject.Model, path);
                return true;
            case ObjectKind.Vfx when path.Length == 0 || GameAssetPathRules.IsFileKind(path, GameAssetFileKind.Avfx):
                _browserSelection.SetDraftKind(kind);
                Vfx.Model = Vfx.Model with { VfxPath = path };
                return true;
            default:
                return false;
        }
    }

    internal static string ToggleCatalogSelectionPath(string currentPath, string nextPath)
        => string.Equals(currentPath, nextPath, StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : nextPath;

    internal bool IsFurnitureCatalogSelection(ObjectCatalogFurnitureResult entry)
        => string.Equals(Furniture.Model.SharedGroupPath, entry.Entry.PlacementPath, StringComparison.OrdinalIgnoreCase)
        && Furniture.Model.HousingRowId == entry.Variant.HousingRowId
        && Furniture.Model.ItemRowId == entry.Variant.ItemRowId;

    internal void ToggleFurnitureCatalogSelection(ObjectCatalogFurnitureResult entry)
    {
        if (IsFurnitureCatalogSelection(entry))
        {
            ClearFurnitureCatalogSelection();
            return;
        }

        SelectFurnitureCatalogEntry(entry);
    }

    internal void SelectFurnitureCatalogEntry(ObjectCatalogFurnitureResult entry)
    {
        _browserSelection.SetDraftKind(ObjectKind.Furniture);
        Furniture.Model = Furniture.Model with
        {
            SharedGroupPath = entry.Entry.PlacementPath,
            HousingRowId = entry.Variant.HousingRowId,
            ItemRowId = entry.Variant.ItemRowId,
            MaterialItem = null,
        };
    }

    internal void ClearFurnitureCatalogSelection()
    {
        Furniture.Model = Furniture.Model with
        {
            SharedGroupPath = string.Empty,
            HousingRowId = 0,
            ItemRowId = 0,
            MaterialItem = null,
        };
    }

    internal string ResolveCreatePlacementFolderPath(Guid? layoutId, IReadOnlyList<string> placedFolders)
    {
        if (_createPlacementLayoutId != layoutId)
        {
            _createPlacementLayoutId = layoutId;
            _createPlacementFolderPath = string.Empty;
        }
        var sanitizedFolderPath = ObjectFolderUtility.SanitizeFolderPath(_createPlacementFolderPath);
        if (string.IsNullOrEmpty(sanitizedFolderPath))
        {
            _createPlacementFolderPath = string.Empty;
            return string.Empty;
        }

        if (placedFolders.Any(folder => string.Equals(folder, sanitizedFolderPath, StringComparison.OrdinalIgnoreCase)))
        {
            _createPlacementFolderPath = sanitizedFolderPath;
            return sanitizedFolderPath;
        }

        _createPlacementFolderPath = string.Empty;
        return string.Empty;
    }

    internal void SetCreatePlacementFolderPath(Guid? layoutId, string folderPath)
    {
        _createPlacementLayoutId = layoutId;
        _createPlacementFolderPath = ObjectFolderUtility.SanitizeFolderPath(folderPath);
    }

    internal bool TryCaptureCurrentLibraryPreset(out string name, out ObjectLibraryPreset? preset)
    {
        if (!HasCurrentCreateAsset())
        {
            name = string.Empty;
            preset = null;
            return false;
        }

        preset = CaptureCreatePreset();
        name = _catalogInfo.ResolveObjectName(preset.Model);
        return true;
    }

    internal void SelectLibraryEntry(ObjectLibrarySnapshot library, ObjectLibraryEntry entry)
    {
        if (entry.Preset is { } preset)
            ApplyLibraryPreset(preset);

        _browserSelection.Library.Reveal(library, entry);
        _browserSelection.Source = CreateBrowserSelection.CreateBrowserSource.Library;
    }

    internal void ApplyLibraryPreset(ObjectLibraryPreset preset)
    {
        switch (preset.Model)
        {
            case BgObjectModel bgObject:
                _browserSelection.ApplyPresetKind(ObjectKind.BgObject);
                BgObject.Model = _catalogInfo.ApplyBgObjectDefaults(bgObject);
                BgObject.Visible = preset.Visible;
                BgObject.Scale = preset.Scale;
                break;
            case FurnitureModel furniture:
                _browserSelection.ApplyPresetKind(ObjectKind.Furniture);
                Furniture.Model = furniture with { AttachmentParentId = null };
                Furniture.Visible = preset.Visible;
                Furniture.Scale = preset.Scale;
                break;
            case VfxModel vfx:
                _browserSelection.ApplyPresetKind(ObjectKind.Vfx);
                Vfx.Visible = preset.Visible;
                Vfx.Scale = preset.Scale;
                Vfx.Model = vfx;
                break;
            case LightModel light:
                _browserSelection.ApplyPresetKind(ObjectKind.Light);
                Light.Visible = preset.Visible;
                Light.Model = light;
                break;
        }
    }

    internal sealed class BgObjectCreateState
    {
        public BgObjectModel Model = new();
        public ObjectPreviewRenderer.PreviewState Preview = new();
        public Vector3 Scale = Vector3.One;
        public bool Visible = true;
    }

    internal sealed class FurnitureCreateState
    {
        public FurnitureModel Model = new();
        public ObjectPreviewRenderer.PreviewState Preview = new();
        public Vector3 Scale = Vector3.One;
        public bool Visible = true;
    }

    internal sealed class VfxCreateState
    {
        public Vector3 Scale = Vector3.One;
        public bool Visible = true;
        public VfxModel Model = new();
    }

    internal sealed class LightCreateState
    {
        public bool Visible = true;
        public LightModel Model = new();
    }

    internal bool HasCurrentCreateAsset()
        => _browserSelection.Kind switch
        {
            ObjectKind.BgObject => !string.IsNullOrWhiteSpace(BgObject.Model.ModelPath),
            ObjectKind.Furniture => !string.IsNullOrWhiteSpace(Furniture.Model.SharedGroupPath),
            ObjectKind.Vfx => !string.IsNullOrWhiteSpace(Vfx.Model.VfxPath),
            ObjectKind.Light => true,
            _ => false,
        };

    internal ObjectLibraryPreset CaptureCreatePreset()
        => _browserSelection.Kind switch
        {
            ObjectKind.BgObject => ObjectEditorCatalog.CreateLibraryPreset(
                BgObject.Model,
                BgObject.Visible,
                BgObject.Scale),
            ObjectKind.Furniture => ObjectEditorCatalog.CreateLibraryPreset(
                _catalogInfo.ResolvePlacementModel(Furniture.Model),
                Furniture.Visible,
                Furniture.Scale),
            ObjectKind.Vfx => ObjectEditorCatalog.CreateLibraryPreset(
                _catalogInfo.ResolvePlacementModel(Vfx.Model),
                Vfx.Visible,
                Vfx.Scale),
            ObjectKind.Light => ObjectEditorCatalog.CreateLibraryPreset(Light.Model, Light.Visible),
            _ => throw new InvalidOperationException($"unsupported draft kind {_browserSelection.Kind}"),
        };
}
