using Dalamud.Plugin.Services;
using Intoner.Objects.Assets;
using Intoner.Objects.Resources;
using Intoner.Objects.Utils;
using System.Numerics;

namespace Intoner.Objects.Preview.Assets;

internal sealed class PreviewGeometryBuilder(
    IDataManager gameData,
    PreviewMaterialResolver materialResolver)
{
    private const int CancellationCheckMask = 1023;

    internal readonly record struct BuiltGeometry(
        ModelPreviewGeometryReader.PreviewGeometry Geometry,
        IReadOnlyList<PreviewAssetState.MaterialRequest> MissingMaterials,
        int ModelCount,
        IReadOnlySet<int> LoadedModelIndices);

    internal readonly record struct Result(BuiltGeometry? Built, string? Error = null, bool IsInvalid = false);

    public Result BuildMergedGeometry(IReadOnlyList<PreviewModelInfo> previewModels, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        HashSet<int> loadedIndices = [];
        List<Vector3> mergedPositions = [];
        List<Vector2> mergedTexCoords = [];
        List<int> mergedIndices = [];
        List<int> mergedTriangleMaterialIndices = [];
        List<ModelPreviewGeometryReader.PreviewMaterial> mergedMaterials = [];
        List<PreviewAssetState.MaterialRequest> mergedMissingMaterials = [];
        Dictionary<string, ModelPreviewGeometryReader.PreviewGeometry> loadedGeometry = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<(string Path, ushort? Variant), PreviewMaterialResolver.Resolution> resolvedMaterialCache = [];
        string? firstReason = null;

        for (int modelIndex = 0; modelIndex < previewModels.Count; ++modelIndex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PreviewModelInfo previewModel = previewModels[modelIndex];
            string modelPath = ObjectResolvedPath.FromGamePath(previewModel.ModelPath).Path;

            if (!GameAssetPathRules.IsFileKind(modelPath, GameAssetFileKind.Mdl))
            {
                firstReason ??= $"Invalid preview model path: {previewModel.ModelPath}";
                continue;
            }

            if (!TryLoadPreviewGeometry(modelPath, loadedGeometry, cancellationToken,
                    out ModelPreviewGeometryReader.PreviewGeometry modelGeometry, out string? loadReason))
            {
                firstReason ??= loadReason ?? $"Model file could not be loaded: {previewModel.ModelPath}";
                continue;
            }

            if (!resolvedMaterialCache.TryGetValue((modelPath, previewModel.MaterialVariant), out PreviewMaterialResolver.Resolution resolution))
            {
                resolution = materialResolver.Resolve(modelGeometry, previewModel, cancellationToken);
                resolvedMaterialCache[(modelPath, previewModel.MaterialVariant)] = resolution;
            }

            if (resolution.Error is { } materialError)
            {
                return new(null, materialError, IsInvalid: true);
            }

            int baseVertexIndex = mergedPositions.Count;
            int baseMaterialIndex = mergedMaterials.Count;
            AppendPreviewPositions(mergedPositions, modelGeometry.Positions, previewModel.Transform, cancellationToken);
            mergedTexCoords.AddRange(modelGeometry.TexCoords);

            for (int index = 0; index < modelGeometry.Indices.Length; ++index)
            {
                if ((index & CancellationCheckMask) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                mergedIndices.Add(baseVertexIndex + modelGeometry.Indices[index]);
            }

            for (int triangleIndex = 0; triangleIndex < modelGeometry.TriangleMaterialIndices.Length; ++triangleIndex)
            {
                if ((triangleIndex & CancellationCheckMask) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                int materialIndex = modelGeometry.TriangleMaterialIndices[triangleIndex];
                mergedTriangleMaterialIndices.Add(materialIndex >= 0 ? baseMaterialIndex + materialIndex : -1);
            }

            mergedMaterials.AddRange(resolution.Materials);

            foreach (PreviewAssetState.MaterialRequest request in resolution.MissingMaterials)
            {
                cancellationToken.ThrowIfCancellationRequested();
                mergedMissingMaterials.Add(request with { Index = baseMaterialIndex + request.Index });
            }

            loadedIndices.Add(modelIndex);
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (mergedPositions.Count == 0 || mergedIndices.Count < 3)
        {
            return new(null, firstReason ?? "Preview geometry could not be loaded.");
        }

        ModelPreviewGeometryReader.PreviewGeometry geometry = new(
            mergedPositions.ToArray(),
            mergedTexCoords.ToArray(),
            mergedIndices.ToArray(),
            mergedTriangleMaterialIndices.ToArray(),
            mergedMaterials.ToArray(),
            cancellationToken);

        if (!NumericsUtility.IsFinite(geometry.Bounds.Center) || !float.IsFinite(geometry.Bounds.Radius))
        {
            return new(null, "Preview model transforms produce invalid bounds.", IsInvalid: true);
        }

        return new(new BuiltGeometry(geometry, mergedMissingMaterials, previewModels.Count, loadedIndices));
    }

    private bool TryLoadPreviewGeometry(
        string modelPath,
        IDictionary<string, ModelPreviewGeometryReader.PreviewGeometry> loadedGeometry,
        CancellationToken cancellationToken,
        out ModelPreviewGeometryReader.PreviewGeometry geometry,
        out string? reason)
    {
        reason = null;
        if (loadedGeometry.TryGetValue(modelPath, out geometry!))
        {
            return true;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var file = gameData.GetFile(modelPath);
            cancellationToken.ThrowIfCancellationRequested();

            if (file is null)
            {
                geometry = null!;
                reason = $"Model file could not be loaded: {modelPath}";
                return false;
            }

            if (!ModelPreviewGeometryReader.TryLoad(file.Data, out geometry, out reason, cancellationToken))
            {
                return false;
            }
        }
        catch (Exception ex) when (ObjectAssetFileUtility.IsReadFailure(ex))
        {
            cancellationToken.ThrowIfCancellationRequested();
            geometry = null!;
            reason = $"Model file could not be loaded: {modelPath}";
            return false;
        }

        loadedGeometry[modelPath] = geometry;
        return true;
    }

    private static void AppendPreviewPositions(
        List<Vector3> mergedPositions,
        IReadOnlyList<Vector3> positions,
        Matrix4x4 transform,
        CancellationToken cancellationToken)
    {
        if (transform == Matrix4x4.Identity)
        {
            mergedPositions.AddRange(positions);
            return;
        }

        for (int index = 0; index < positions.Count; ++index)
        {
            if ((index & CancellationCheckMask) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            mergedPositions.Add(Vector3.Transform(positions[index], transform));
        }
    }
}
