using Intoner.Objects.Resources;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using MdlFile = Penumbra.GameData.Files.Models.MdlFile;

namespace Intoner.Objects.Assets
{
    internal static class ModelFileReader
    {
        internal static readonly ResolvedAssetReader Metadata = new(
            static (files, path, token) => files.ReadModelMetadata(path, token), ReadLocalMetadata);

        public static MdlFile? Read(ReadOnlyMemory<byte> data)
            => TryGetMetadataLength(data.Span, data.Length, out _) ? Parse(data) : null;

        private static MdlFile? Parse(ReadOnlyMemory<byte> data)
        {
            try
            {
                MdlFile file = new(MemoryMarshal.TryGetArray(data, out ArraySegment<byte> buffer)
                    && buffer.Offset == 0 && buffer.Count == buffer.Array!.Length
                        ? buffer.Array
                        : data.ToArray());
                return file.Valid ? file : null;
            }
            catch (Exception exception) when (ObjectAssetFileUtility.IsParseFailure(exception))
            {
                return null;
            }
        }

        public static bool IsSupportedVersion(uint version)
            => version is MdlFile.V5 or MdlFile.V6;

        public static (MdlFile? Model, bool Complete) ReadResolvedMetadata(
            IObjectAssetFiles gameData, ObjectResolvedPath source, CancellationToken cancellationToken)
        {
            using ObjectAssetFileData file = Metadata.Read(gameData, source, cancellationToken);
            return file.Parse<MdlFile>(ReadMetadata, cancellationToken);
        }

        /// <summary> reads metadata without retaining vertex and index buffers </summary>
        public static MdlFile? ReadMetadata(ReadOnlyMemory<byte> data)
            => TryGetMetadataLength(data.Span, data.Length, out int length) ? Parse(data[..length]) : null;

        /// <summary> reads model metadata and marks malformed supported data as incomplete </summary>
        public static MdlFile? ReadMetadata(ReadOnlyMemory<byte> data, out bool isComplete)
        {
            MdlFile? model = ReadMetadata(data);
            isComplete = model is not null || IsUnsupportedModel(data.Span);
            return model;
        }

        /// <summary> reads borrowed model metadata and copies only the declared metadata extent </summary>
        public static MdlFile? ReadBorrowedMetadata(ReadOnlySpan<byte> data, out bool isComplete)
        {
            MdlFile? model = TryGetMetadataLength(data, data.Length, out int length) ? Parse(data[..length].ToArray()) : null;
            isComplete = model is not null || IsUnsupportedModel(data);
            return model;
        }

        private static bool IsUnsupportedModel(ReadOnlySpan<byte> data)
            => data.Length >= sizeof(uint) && !IsSupportedVersion(BinaryPrimitives.ReadUInt32LittleEndian(data));

        /// <summary> reads local model metadata without reading geometry buffers </summary>
        private static ObjectAssetFileData ReadLocalMetadata(Stream stream, CancellationToken cancellationToken)
        {
            Span<byte> header = stackalloc byte[(int)MdlFile.FileHeaderSize];
            stream.ReadExactly(header);
            cancellationToken.ThrowIfCancellationRequested();

            if (!TryGetMetadataLength(header, stream.Length, out int length))
                return default;

            byte[] data = GC.AllocateUninitializedArray<byte>(length);
            header.CopyTo(data);
            ObjectAssetFileUtility.ReadExactly(stream, data.AsSpan(header.Length), cancellationToken);
            return new(data, true);
        }

        /// <summary> checks supported MDL versions and the declared metadata extent </summary>
        public static bool TryGetMetadataLength(ReadOnlySpan<byte> data, long fileLength, out int length)
        {
            length = 0;

            if (data.Length < MdlFile.FileHeaderSize || fileLength < MdlFile.FileHeaderSize)
            {
                return false;
            }

            uint version = BinaryPrimitives.ReadUInt32LittleEndian(data);

            if (!IsSupportedVersion(version))
            {
                return false;
            }

            ulong metadataEnd = MdlFile.FileHeaderSize
                + (ulong)BinaryPrimitives.ReadUInt32LittleEndian(data[4..])
                + BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);

            if (metadataEnd > (ulong)fileLength || metadataEnd > (ulong)Array.MaxLength)
            {
                return false;
            }

            length = (int)metadataEnd;
            return true;
        }
    }
}
