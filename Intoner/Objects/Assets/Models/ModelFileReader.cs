using Intoner.Objects.Utils;
using System.Buffers.Binary;
using System.Runtime.InteropServices;
using MdlFile = Penumbra.GameData.Files.Models.MdlFile;

namespace Intoner.Objects.Assets
{
    internal static class ModelFileReader
    {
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
            catch (Exception exception) when (exception is IOException or ArgumentException or IndexOutOfRangeException or OverflowException)
            {
                return null;
            }
        }

        public static bool IsSupportedVersion(uint version)
            => version is MdlFile.V5 or MdlFile.V6;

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
        public static ObjectAssetFileData ReadLocalMetadata(string path, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string normalizedPath = ObjectLocalFilePathUtility.NormalizeLocalFilePath(path);

            if (normalizedPath.Length == 0)
            {
                return default;
            }

            try
            {
                using FileStream stream = ObjectAssetFileUtility.OpenSharedRead(ObjectLocalFilePathUtility.ToFileSystemPath(normalizedPath));
                Span<byte> header = stackalloc byte[(int)MdlFile.FileHeaderSize];
                stream.ReadExactly(header);
                cancellationToken.ThrowIfCancellationRequested();

                if (!TryGetMetadataLength(header, stream.Length, out int length))
                {
                    return default;
                }

                byte[] data = GC.AllocateUninitializedArray<byte>(length);
                header.CopyTo(data);
                ObjectAssetFileUtility.ReadExactly(stream, data.AsSpan(header.Length), cancellationToken);
                return new(data, true);
            }
            catch (Exception exception) when (ObjectAssetFileUtility.IsReadFailure(exception))
            {
                cancellationToken.ThrowIfCancellationRequested();
                return default;
            }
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
