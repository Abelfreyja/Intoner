using Dalamud.Interface.Utility.Raii;
using Intoner.Objects.Catalog;
using Intoner.Objects.Models;
using Intoner.Objects.Resources;
using Intoner.Objects.UI.Services;
using Intoner.Objects.Utils;
using Intoner.Scene;

namespace Intoner.Objects.UI.Components;

/// <summary> edits appearance for the objects shown in one inspector section </summary>
internal sealed class InspectorModelEditor(
    FurnitureModelEditor furnitureEditor,
    ObjectEditorCatalog catalogInfo,
    EditorAssetSoundQuery assetSound,
    EditorSceneState sceneState,
    IHistoryCoordinator history)
{
    private readonly Dictionary<(string Path, string CollectionId), bool> _soundByAsset = [];
    private readonly SelectionPropertyRows<ObjectSnapshot> _rows = new();

    public EditorColorField Colors => _rows.Colors;

    public void Reset()
    {
        _rows.Reset();
        _soundByAsset.Clear();
    }

    public void DrawSingle(ObjectSnapshot snapshot)
    {
        switch (snapshot.Model)
        {
            case FurnitureModel furniture:
            {
                ModelPropertyEditor<FurnitureModel> rows = EditModel(snapshot, ref furniture);
                rows.Path(catalogInfo.FurniturePath);
                furnitureEditor.Draw(rows, snapshot, ApplyWallpaper);
                break;
            }
            case BgObjectModel bgObject:
            {
                ModelPropertyEditor<BgObjectModel> rows = EditModel(snapshot, ref bgObject);
                rows.Path(catalogInfo.BgObjectPath);
                ObjectModelEditor.DrawBgObjectRows(rows, catalogInfo.ResolveBgObjectCatalogInfo(bgObject.ModelPath));
                break;
            }
            case VfxModel vfx:
            {
                ModelPropertyEditor<VfxModel> rows = EditModel(snapshot, ref vfx);
                rows.Path(catalogInfo.VfxPath);
                ObjectModelEditor.DrawVfxRows(rows, catalogInfo.CanLoopVfx(vfx.VfxPath), assetSound.HasSound(vfx.VfxPath, snapshot.CollectionId));
                break;
            }
            case LightModel light:
                ObjectModelEditor.DrawLightRows(EditModel(snapshot, ref light));
                break;
        }
    }

    /// <summary> draws shared appearance fields for multiple objects of the same kind </summary>
    public void DrawSelection(InspectorSelection<ObjectSnapshot> selection)
    {
        switch (selection.Items[0].Model)
        {
            case FurnitureModel:
                SelectionModelRows<FurnitureModel> rows = new(selection, _rows);
                rows.AssetPath(catalogInfo.FurniturePath, ObjectRootPathKind.FurnitureSharedGroup);
                furnitureEditor.DrawSelection(rows, WithSound(rows));
                break;
            case BgObjectModel:
                DrawBgObject(new(selection, _rows));
                break;
            case VfxModel:
                DrawVfx(new(selection, _rows));
                break;
            case LightModel:
                ObjectModelEditor.DrawLightSelection(new(selection, _rows));
                break;
        }
    }

    private ModelPropertyEditor<TModel> EditModel<TModel>(ObjectSnapshot snapshot, ref TModel model) where TModel : ObjectData
        => new(ref model, Colors, (id, title, next, immediate) =>
            history.ApplyInspectorSnapshotEdit(id, SceneHistoryKind.Appearance, title, snapshot, snapshot with { Model = next }, immediate));

    private void ApplyWallpaper(FurnitureMaterialItemModel? material)
    {
        var property = FurnitureModelEditor.WallpaperProperty;
        ObjectSnapshot[] targets = sceneState.ResolveExplicitlySelectedObjects().Where(furnitureEditor.IsWallpaperTarget).ToArray();
        history.TryApplySceneItemUpdate(SceneHistoryKind.Appearance, property.HistoryTitle, targets,
            item => property.WithValue(item, material));
    }

    private void DrawBgObject(SelectionModelRows<BgObjectModel> models)
    {
        models.AssetPath(catalogInfo.BgObjectPath, ObjectRootPathKind.BgModel);
        ObjectModelEditor.DrawBgSurface(models);

        bool sharedPath = models.TryGet(static model => model.ModelPath, out string path, StringComparer.OrdinalIgnoreCase);
        ObjectCatalogBgObjectInfo? sharedInfo = sharedPath ? catalogInfo.ResolveBgObjectCatalogInfo(path) : null;
        var collision = models.MatchingModels(model => AvailableCollider(model) is not null);
        using (ImRaii.Disabled(collision is null))
            (collision ?? models).Toggle(ObjectModelEditor.CameraCollisionProperty(AvailableCollider));

        if (sharedInfo?.ColliderDefinitions is { Count: > 1 } definitions)
        {
            ModelProperty<BgObjectModel, BgColliderDefinition?> property = ObjectModelEditor.BgColliderProperty;
            bool shared = models.TryGet(property.Read, out BgColliderDefinition? collider);

            if (ObjectModelEditor.DrawBgColliderRow(definitions, ref collider, mixed: !shared))
            {
                models.Apply(property, collider);
            }
        }

        BgColliderDefinition? AvailableCollider(BgObjectModel model)
            => ObjectModelEditor.ResolveBgCameraCollider(model, sharedInfo)
               ?? (sharedPath ? null : catalogInfo.ResolveBgObjectCatalogInfo(model.ModelPath)?.SingleColliderDefinition);
    }

    private void DrawVfx(SelectionModelRows<VfxModel> models)
    {
        var path = catalogInfo.VfxPath;
        models.AssetPath(path, ObjectRootPathKind.Vfx);
        var audible = WithSound(models);
        SelectionModelRows<VfxModel>? loopable;
        if (models.TryGet(path.Read, out string vfxPath, StringComparer.OrdinalIgnoreCase))
            loopable = catalogInfo.CanLoopVfx(vfxPath) ? models : null;
        else
            loopable = models.MatchingModels(model => catalogInfo.CanLoopVfx(path.Read(model)));

        ObjectModelEditor.DrawVfxRows(models, audible, loopable);
    }

    private SelectionModelRows<TModel>? WithSound<TModel>(SelectionModelRows<TModel> models)
        where TModel : ObjectData
    {
        assetSound.PublishCompletedLookup();
        _soundByAsset.Clear();
        return models.Matching(item =>
        {
            (string Path, string CollectionId) key = (ObjectSnapshotUtility.GetDeclaredRootResourcePath(item.Model), item.CollectionId);

            if (!_soundByAsset.TryGetValue(key, out bool hasSound))
            {
                hasSound = assetSound.HasSoundFromCurrentResults(key.Path, key.CollectionId);
                _soundByAsset.Add(key, hasSound);
            }

            return hasSound;
        });
    }
}
