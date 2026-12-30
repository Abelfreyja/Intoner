using Intoner.Objects.Utils;
using Lumina.Data.Parsing;
using Penumbra.GameData.Files.Models;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using MdlFile = Penumbra.GameData.Files.Models.MdlFile;

namespace Intoner.Objects.Assets;

internal sealed class ModelPreviewGeometryReader
{
    private const int MaxStreams = 3;
    private const int CancellationCheckMask = 1023;

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct PreviewVertexFormat(
        MdlStructs.VertexElement PositionElement,
        MdlStructs.VertexElement? UvElement);

    internal sealed class PreviewTexture(byte[] rgbaPixels, int width, int height)
    {
        public byte[] RgbaPixels { get; } = rgbaPixels;
        public int Width { get; } = width;
        public int Height { get; } = height;
    }

    internal sealed class PreviewMaterial(
        string name,
        string? diffuseTexturePath,
        PreviewTexture? diffuseTexture,
        bool applyAlphaClip,
        bool enableTransparency,
        float transparency)
    {
        public string Name { get; } = name;
        public string? DiffuseTexturePath { get; } = diffuseTexturePath;
        public PreviewTexture? DiffuseTexture { get; set; } = diffuseTexture;
        public bool ApplyAlphaClip { get; } = applyAlphaClip;
        public bool EnableTransparency { get; } = enableTransparency;
        public float Transparency { get; } = transparency;
    }

    internal sealed class PreviewBounds(Vector3 center, float radius)
    {
        public Vector3 Center { get; } = center;
        public float Radius { get; } = radius;
    }

    internal sealed class PreviewGeometry
    {
        public PreviewGeometry(
            Vector3[] positions,
            Vector2[] texCoords,
            int[] indices,
            int[] triangleMaterialIndices,
            PreviewMaterial[] materials,
            CancellationToken cancellationToken = default)
            : this(positions, texCoords, indices, triangleMaterialIndices, materials,
                BuildPreviewBounds(positions, cancellationToken), EstimatePreviewGeometryByteCount(positions, texCoords, indices, triangleMaterialIndices))
        { }

        private PreviewGeometry(
            Vector3[] positions,
            Vector2[] texCoords,
            int[] indices,
            int[] triangleMaterialIndices,
            PreviewMaterial[] materials,
            PreviewBounds bounds,
            long byteCount)
        {
            Positions = positions;
            TexCoords = texCoords;
            Indices = indices;
            TriangleMaterialIndices = triangleMaterialIndices;
            Materials = materials;
            Bounds = bounds;
            EstimatedByteCount = byteCount;
        }

        public Vector3[] Positions { get; }
        public Vector2[] TexCoords { get; }
        public int[] Indices { get; }
        public int[] TriangleMaterialIndices { get; }
        public PreviewMaterial[] Materials { get; }
        public byte BgChangeMaterialIndex { get; init; } = byte.MaxValue;
        public PreviewBounds Bounds { get; }
        public int TriangleCount => Math.Min(Indices.Length / 3, TriangleMaterialIndices.Length);
        public long EstimatedByteCount { get; }

        public PreviewGeometry CreateRenderSnapshot(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PreviewMaterial[] materials = new PreviewMaterial[Materials.Length];

            for (int index = 0; index < materials.Length; ++index)
            {
                cancellationToken.ThrowIfCancellationRequested();
                PreviewMaterial material = Materials[index];
                materials[index] = new PreviewMaterial(material.Name, material.DiffuseTexturePath, material.DiffuseTexture,
                    material.ApplyAlphaClip, material.EnableTransparency, material.Transparency);
            }

            return new PreviewGeometry(Positions, TexCoords, Indices, TriangleMaterialIndices, materials,
                Bounds, EstimatedByteCount) { BgChangeMaterialIndex = BgChangeMaterialIndex };
        }

        private static PreviewBounds BuildPreviewBounds(Vector3[] positions, CancellationToken cancellationToken)
        {
            var (center, radius) = ObjectShapeMath.ComputeBoundingSphere(positions, cancellationToken);
            return new PreviewBounds(center, MathF.Max(0.001f, radius));
        }

        private static long EstimatePreviewGeometryByteCount(
            IReadOnlyCollection<Vector3> positions,
            IReadOnlyCollection<Vector2> texCoords,
            IReadOnlyCollection<int> indices,
            IReadOnlyCollection<int> triangleMaterialIndices)
            => (positions.Count * 3L * sizeof(float))
             + (texCoords.Count * 2L * sizeof(float))
             + (indices.Count * sizeof(int))
             + (triangleMaterialIndices.Count * sizeof(int));
    }

    private readonly CancellationToken _cancellationToken;
    private readonly List<Vector3> _positions = [];
    private readonly List<int> _indices = [];
    private readonly List<Vector2>? _texCoords;
    private readonly List<int>? _triangleMaterials;

    private ModelPreviewGeometryReader(CancellationToken cancellationToken, bool preview)
    {
        _cancellationToken = cancellationToken;
        if (preview)
        {
            _texCoords = [];
            _triangleMaterials = [];
        }
    }

    public static bool TryLoad(
        byte[] data,
        out PreviewGeometry geometry,
        out string? reason,
        CancellationToken cancellationToken = default)
    {
        geometry = null!;
        ModelPreviewGeometryReader reader = new(cancellationToken, preview: true);
        if (reader.Read(data, out reason) is not { } mdl)
            return false;

        var materials = Array.ConvertAll(mdl.Materials, static name => new PreviewMaterial(name, null, null, false, false, 1f));
        PreviewGeometry preview = new(reader._positions.ToArray(), reader._texCoords!.ToArray(),
            reader._indices.ToArray(), reader._triangleMaterials!.ToArray(), materials, cancellationToken)
        {
            BgChangeMaterialIndex = mdl.BgChangeMaterialIndex,
        };

        if (!NumericsUtility.IsFinite(preview.Bounds.Center) || !float.IsFinite(preview.Bounds.Radius))
        {
            reason = "Model bounds contain a non-finite value.";
            return false;
        }

        geometry = preview;
        return true;
    }

    public static bool TryLoadTriangles(ReadOnlyMemory<byte> data, out (Vector3[] Positions, int[] Indices) triangles,
        out string? reason, CancellationToken cancellationToken)
    {
        ModelPreviewGeometryReader reader = new(cancellationToken, preview: false);
        bool loaded = reader.Read(data, out reason) is not null;
        triangles = loaded ? (reader._positions.ToArray(), reader._indices.ToArray()) : default;
        return loaded;
    }

    private MdlFile? Read(ReadOnlyMemory<byte> data, out string? reason)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        reason = null;

        MdlFile? mdl = ModelFileReader.Read(data);
        _cancellationToken.ThrowIfCancellationRequested();

        if (mdl is null)
        {
            reason = "Invalid model file.";
            return null;
        }

        if (HasShapeData(mdl))
        {
            reason = "Preview does not support shape data models.";
            return null;
        }

        MeshStruct[] meshes = mdl.Meshes;
        if (mdl.LodCount <= 0 || meshes.Length == 0)
        {
            reason = "Model does not contain previewable meshes.";
            return null;
        }

        var lod = mdl.Lods[0];
        if (lod.MeshCount == 0)
        {
            reason = "Model LOD does not contain previewable meshes.";
            return null;
        }

        var lodMeshStart = (int)lod.MeshIndex;
        var lodMeshEnd = lodMeshStart + lod.MeshCount;
        if (lodMeshStart < 0 || lodMeshEnd > meshes.Length || lodMeshEnd > mdl.VertexDeclarations.Length)
        {
            reason = "Model LOD mesh range is invalid.";
            return null;
        }

        string? firstReason = null;

        for (int meshIndex = lodMeshStart; meshIndex < lodMeshEnd; ++meshIndex)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            MeshStruct mesh = meshes[meshIndex];
            if (mesh.VertexCount == 0 || mesh.IndexCount == 0)
            {
                firstReason ??= "Mesh does not contain indexed geometry.";
                continue;
            }

            if (!TryBuildPreviewVertexFormat(mdl.VertexDeclarations[meshIndex], out var format, out var formatReason))
            {
                reason = $"Mesh {meshIndex}: {formatReason}";
                return null;
            }

            if (mesh.SubMeshIndex + mesh.SubMeshCount > mdl.SubMeshes.Length)
            {
                reason = $"Mesh {meshIndex}: Submesh range is invalid.";
                return null;
            }

            if (!TryReadMesh(mdl, mesh, format, out string? decodeReason))
            {
                reason = $"Mesh {meshIndex}: {decodeReason}";
                return null;
            }
        }

        _cancellationToken.ThrowIfCancellationRequested();
        if (_positions.Count == 0 || _indices.Count < 3)
        {
            reason = firstReason ?? "Model did not expose previewable geometry.";
            return null;
        }

        return mdl;
    }

    private bool TryReadMesh(MdlFile mdl, MeshStruct mesh, PreviewVertexFormat format, out string? reason)
    {
        reason = null;
        ReadOnlySpan<byte> data = mdl.RemainingData;
        long vertexBufferEnd = (long)mdl.VertexOffset[0] + mdl.VertexBufferSize[0];

        if (vertexBufferEnd > data.Length
         || !TryGetElementRange(mdl, mesh, format.PositionElement, vertexBufferEnd, out int positionStart, out int positionStride))
        {
            reason = "Position buffer range is invalid.";
            return false;
        }

        int uvStart = 0;
        int uvStride = 0;

        if (format.UvElement is MdlStructs.VertexElement uv
         && !TryGetElementRange(mdl, mesh, uv, vertexBufferEnd, out uvStart, out uvStride))
        {
            reason = "UV buffer range is invalid.";
            return false;
        }

        long indexStart = (long)mdl.IndexOffset[0] + (long)mesh.StartIndex * sizeof(ushort);
        long indexEnd = indexStart + (long)mesh.IndexCount * sizeof(ushort);
        long indexBufferEnd = (long)mdl.IndexOffset[0] + mdl.IndexBufferSize[0];

        if (indexStart > data.Length || indexEnd > data.Length || indexEnd > indexBufferEnd || mesh.IndexCount > int.MaxValue)
        {
            reason = "Index buffer range is invalid.";
            return false;
        }

        ReadOnlySpan<ushort> indices = MemoryMarshal.Cast<byte, ushort>(data[(int)indexStart..(int)indexEnd]);
        if (indices.ContainsAnyInRange(mesh.VertexCount, ushort.MaxValue))
        {
            reason = "Mesh index refers to a missing vertex.";
            return false;
        }

        int material = format.UvElement.HasValue && mesh.MaterialIndex < mdl.Materials.Length ? mesh.MaterialIndex : -1;
        if (mesh.SubMeshCount == 0)
            AddTriangles(indices, material);

        foreach (var subMesh in mdl.SubMeshes.AsSpan(mesh.SubMeshIndex, mesh.SubMeshCount))
        {
            long offset = (long)subMesh.IndexOffset - mesh.StartIndex;
            if (offset < 0 || offset + subMesh.IndexCount > indices.Length)
            {
                reason = "Submesh index range is invalid.";
                return false;
            }

            AddTriangles(indices.Slice((int)offset, (int)subMesh.IndexCount), material);
        }

        int vertexCount = checked(_positions.Count + mesh.VertexCount);
        _positions.EnsureCapacity(vertexCount);
        _texCoords?.EnsureCapacity(vertexCount);
        for (int vertexIndex = 0; vertexIndex < mesh.VertexCount; ++vertexIndex)
        {
            if ((vertexIndex & CancellationCheckMask) == 0)
            {
                _cancellationToken.ThrowIfCancellationRequested();
            }

            Vector4 position = ReadPreviewVertex((MdlFile.VertexType)format.PositionElement.Type,
                data.Slice(positionStart + vertexIndex * positionStride));

            if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z))
            {
                reason = "Position contains a non-finite value.";
                return false;
            }

            _positions.Add(new(position.X, position.Y, position.Z));

            if (_texCoords is null)
                continue;

            Vector2 texCoord = default;
            if (format.UvElement is MdlStructs.VertexElement uvElement)
            {
                Vector4 uvValue = ReadPreviewVertex((MdlFile.VertexType)uvElement.Type,
                    data.Slice(uvStart + vertexIndex * uvStride));
                texCoord = new(uvValue.X, uvValue.Y);
            }
            _texCoords.Add(texCoord);
        }

        return true;
    }

    private void AddTriangles(ReadOnlySpan<ushort> indices, int material)
    {
        int baseVertex = _positions.Count;
        _indices.EnsureCapacity(checked(_indices.Count + indices.Length));
        for (int i = 0; i + 2 < indices.Length; i += 3)
        {
            if ((i & CancellationCheckMask) == 0)
                _cancellationToken.ThrowIfCancellationRequested();

            _indices.Add(baseVertex + indices[i]);
            _indices.Add(baseVertex + indices[i + 1]);
            _indices.Add(baseVertex + indices[i + 2]);
            _triangleMaterials?.Add(material);
        }
    }

    private static bool TryBuildPreviewVertexFormat(
        MdlStructs.VertexDeclarationStruct declaration,
        out PreviewVertexFormat format,
        out string? reason)
    {
        format = default;
        reason = null;
        MdlStructs.VertexElement? position = null;
        MdlStructs.VertexElement? uv = null;

        foreach (MdlStructs.VertexElement element in declaration.VertexElements)
        {
            if ((MdlFile.VertexUsage)element.Usage == MdlFile.VertexUsage.Position)
            {
                if (position.HasValue || GetVertexSize((MdlFile.VertexType)element.Type) == 0)
                {
                    reason = "Expected one supported position element.";
                    return false;
                }

                position = element;
            }
            else if ((MdlFile.VertexUsage)element.Usage == MdlFile.VertexUsage.UV
                  && (!uv.HasValue || element.UsageIndex < uv.Value.UsageIndex))
            {
                uv = element;
            }
        }

        if (!position.HasValue)
        {
            reason = "Expected one supported position element.";
            return false;
        }

        if (uv.HasValue && GetVertexSize((MdlFile.VertexType)uv.Value.Type) == 0)
        {
            reason = "Expected a supported UV element.";
            return false;
        }

        format = new PreviewVertexFormat(position.Value, uv);
        return true;
    }

    private static bool TryGetElementRange(
        MdlFile mdl,
        MeshStruct mesh,
        MdlStructs.VertexElement element,
        long bufferEnd,
        out int start,
        out int stride)
    {
        start = 0;
        stride = 0;

        if (element.Stream >= MaxStreams)
        {
            return false;
        }

        int size = GetVertexSize((MdlFile.VertexType)element.Type);
        stride = mesh.VertexBufferStride(element.Stream);
        long offset = (long)mdl.VertexOffset[0] + mesh.VertexBufferOffset(element.Stream) + element.Offset;
        long end = offset + (long)(mesh.VertexCount - 1) * stride + size;

        if (size == 0 || element.Offset + size > stride || offset > int.MaxValue || end > bufferEnd)
        {
            return false;
        }

        start = (int)offset;
        return true;
    }

    private static bool HasShapeData(MdlFile mdl)
        => mdl.Shapes.Length > 0
            || mdl.ShapeMeshes.Length > 0
            || mdl.ShapeValues.Length > 0
            || mdl.NeckMorphs.Length > 0;

    private static int GetVertexSize(MdlFile.VertexType type)
        => type switch
        {
            MdlFile.VertexType.Single1 => 4,
            MdlFile.VertexType.Single2 => 8,
            MdlFile.VertexType.Single3 => 12,
            MdlFile.VertexType.Single4 => 16,
            MdlFile.VertexType.Half2 or MdlFile.VertexType.Short2 or MdlFile.VertexType.NShort2
                or MdlFile.VertexType.UShort2 or MdlFile.VertexType.UByte4 or MdlFile.VertexType.NByte4 => 4,
            MdlFile.VertexType.Half4 or MdlFile.VertexType.Short4 or MdlFile.VertexType.NShort4
                or MdlFile.VertexType.UShort4 => 8,
            _ => 0,
        };

    private static Vector4 ReadPreviewVertex(MdlFile.VertexType type, ReadOnlySpan<byte> data)
    {
        switch (type)
        {
            case MdlFile.VertexType.Single1:
                return new Vector4(BinaryPrimitives.ReadSingleLittleEndian(data), 0, 0, 0);
            case MdlFile.VertexType.Single2:
                return new Vector4(MemoryMarshal.Read<Vector2>(data), 0, 0);
            case MdlFile.VertexType.Single3:
                return new Vector4(MemoryMarshal.Read<Vector3>(data), 0);
            case MdlFile.VertexType.Single4:
                return MemoryMarshal.Read<Vector4>(data);
        }

        int components = type switch
        {
            MdlFile.VertexType.Half4 or MdlFile.VertexType.Short4
                or MdlFile.VertexType.NShort4 or MdlFile.VertexType.UShort4
                or MdlFile.VertexType.UByte4 or MdlFile.VertexType.NByte4 => 4,
            _ => 2,
        };
        int componentSize = GetVertexSize(type) / components;
        Vector4 value = default;

        for (int component = 0; component < components; ++component)
        {
            ReadOnlySpan<byte> bytes = data[(component * componentSize)..];
            value[component] = type switch
            {
                MdlFile.VertexType.Half2 or MdlFile.VertexType.Half4 => (float)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(bytes)),
                MdlFile.VertexType.Short2 or MdlFile.VertexType.Short4 => BinaryPrimitives.ReadInt16LittleEndian(bytes),
                MdlFile.VertexType.NShort2 or MdlFile.VertexType.NShort4 => Math.Max(BinaryPrimitives.ReadInt16LittleEndian(bytes) / (float)short.MaxValue, -1f),
                MdlFile.VertexType.UShort2 or MdlFile.VertexType.UShort4 => BinaryPrimitives.ReadUInt16LittleEndian(bytes),
                MdlFile.VertexType.UByte4 => bytes[0],
                MdlFile.VertexType.NByte4 => bytes[0] / 255f,
                _ => throw new InvalidOperationException($"Unsupported preview vertex type {type}"),
            };
        }

        return value;
    }
}
