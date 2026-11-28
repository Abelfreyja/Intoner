using CommunityToolkit.HighPerformance.Buffers;
using Lumina.Data.Structs;
using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Assets;

internal readonly ref struct SqpackModelMetadataLayout : IDisposable
{
    public const int HeaderSize = 0x44;
    private static readonly int SectionOffsets = (int)Marshal.OffsetOf<ModelBlock>(nameof(ModelBlock.StackOffset));
    private static readonly int BlockIndices = (int)Marshal.OffsetOf<ModelBlock>(nameof(ModelBlock.StackBlockIndex));
    private static readonly int BlockCounts = (int)Marshal.OffsetOf<ModelBlock>(nameof(ModelBlock.StackBlockNum));
    private static readonly int ByteFields = (int)Marshal.OffsetOf<ModelBlock>(nameof(ModelBlock.NumLods));
    private readonly MemoryOwner<SqpackDataBlock> _blocks;

    private SqpackModelMetadataLayout(long dataOffset, int length, MemoryOwner<SqpackDataBlock> blocks)
    {
        DataOffset = dataOffset;
        Length = length;
        _blocks = blocks;
    }

    public long DataOffset { get; }
    public int Length { get; }
    public ReadOnlySpan<SqpackDataBlock> Blocks => _blocks.Span;

    public void Dispose() => _blocks.Dispose();

    public static SqpackModelMetadataLayout Read(SqpackBinaryReader reader, long offset, Span<byte> header,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (header.Length < HeaderSize)
        {
            throw new ArgumentException("MDL header buffer is too short", nameof(header));
        }

        Stream stream = reader.BaseStream;
        Span<byte> data = stackalloc byte[Unsafe.SizeOf<ModelBlock>()];

        if (offset < 0 || offset > stream.Length - data.Length)
        {
            throw new InvalidDataException("SqPack model header exceeds the archive");
        }

        stream.Position = offset;
        stream.ReadExactly(data);
        cancellationToken.ThrowIfCancellationRequested();

        if (!reader.IsLittleEndian)
        {
            Span<uint> words = MemoryMarshal.Cast<byte, uint>(data[..BlockIndices]);
            BinaryPrimitives.ReverseEndianness(words, words);
            Span<ushort> shorts = MemoryMarshal.Cast<byte, ushort>(data[BlockIndices..ByteFields]);
            BinaryPrimitives.ReverseEndianness(shorts, shorts);
        }

        ModelBlock model = MemoryMarshal.Read<ModelBlock>(data);
        ReadOnlySpan<uint> sectionOffsets = MemoryMarshal.Cast<byte, uint>(data.Slice(SectionOffsets, 11 * sizeof(uint)));
        ReadOnlySpan<ushort> indices = MemoryMarshal.Cast<byte, ushort>(data.Slice(BlockIndices, 11 * sizeof(ushort)));
        ReadOnlySpan<ushort> counts = MemoryMarshal.Cast<byte, ushort>(data.Slice(BlockCounts, 11 * sizeof(ushort)));
        int blockCount = 0;
        foreach (ushort count in counts)
        {
            blockCount += count;
        }

        if (model.Type != FileType.Model || model.Size < data.Length + blockCount * sizeof(ushort)
            || model.Size > stream.Length - offset || model.RawFileSize < HeaderSize || model.RawFileSize > Array.MaxLength
            || model.NumLods > 3)
        {
            throw new InvalidDataException("Invalid SqPack model header");
        }

        long dataOffset = offset + model.Size;
        long dataLength = stream.Length - dataOffset;
        using MemoryOwner<ushort> storedSizes = MemoryOwner<ushort>.Allocate(blockCount);
        foreach (ref ushort size in storedSizes.Span)
        {
            cancellationToken.ThrowIfCancellationRequested();
            size = reader.ReadUInt16();
        }

        cancellationToken.ThrowIfCancellationRequested();
        MemoryOwner<SqpackDataBlock>? blocks = MemoryOwner<SqpackDataBlock>.Allocate(counts[0] + counts[1]);
        try
        {
            Span<uint> sizes = stackalloc uint[11];
            sizes.Clear();
            Span<byte> blockHeader = stackalloc byte[SqpackBlockDecoder.HeaderSize];
            int metadataBlock = 0;
            for (int section = 0; section < counts.Length; ++section)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (counts[section] == 0)
                {
                    continue;
                }

                if (indices[section] > blockCount || counts[section] > blockCount - indices[section])
                {
                    throw new InvalidDataException("SqPack model block range exceeds its table");
                }

                uint relativeOffset = sectionOffsets[section];
                foreach (ushort storedSize in storedSizes.Span.Slice(indices[section], counts[section]))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    uint decodedSize = SqpackBlockDecoder.ReadHeader(reader, dataOffset, dataLength,
                        relativeOffset, storedSize, blockHeader).UncompressedSize;

                    if (decodedSize > model.RawFileSize - sizes[section])
                    {
                        throw new InvalidDataException("SqPack model block exceeds the file size");
                    }

                    sizes[section] += decodedSize;

                    if (section < 2)
                    {
                        blocks.Span[metadataBlock++] = new(relativeOffset, storedSize, decodedSize);
                    }

                    relativeOffset = checked(relativeOffset + storedSize);
                }
            }

            ulong cursor = HeaderSize + (ulong)sizes[0] + sizes[1];
            header[..HeaderSize].Clear();
            BinaryPrimitives.WriteUInt32LittleEndian(header, model.Version);
            BinaryPrimitives.WriteUInt32LittleEndian(header[4..], sizes[0]);
            BinaryPrimitives.WriteUInt32LittleEndian(header[8..], sizes[1]);
            BinaryPrimitives.WriteUInt16LittleEndian(header[12..], model.VertexDeclarationNum);
            BinaryPrimitives.WriteUInt16LittleEndian(header[14..], model.MaterialNum);
            uint previousVertex = 0;
            uint previousIndex = 0;
            for (int lod = 0; lod < 3; ++lod)
            {
                uint vertexOffset = counts[2 + lod] == 0 ? 0 : (uint)cursor;
                vertexOffset = lod > 0 && vertexOffset == previousVertex ? 0 : vertexOffset;
                BinaryPrimitives.WriteUInt32LittleEndian(header[(16 + lod * 4)..], vertexOffset);
                previousVertex = vertexOffset;
                cursor += sizes[2 + lod] + (ulong)sizes[5 + lod];
                uint indexOffset = counts[8 + lod] == 0 ? 0 : (uint)cursor;
                indexOffset = lod > 0 && indexOffset == previousIndex ? 0 : indexOffset;
                BinaryPrimitives.WriteUInt32LittleEndian(header[(28 + lod * 4)..], indexOffset);
                previousIndex = indexOffset;
                cursor += sizes[8 + lod];
                BinaryPrimitives.WriteUInt32LittleEndian(header[(40 + lod * 4)..], sizes[2 + lod]);
                BinaryPrimitives.WriteUInt32LittleEndian(header[(52 + lod * 4)..], sizes[8 + lod]);
            }

            if (cursor > model.RawFileSize)
            {
                throw new InvalidDataException("SqPack model sections exceed the file size");
            }

            header[64] = model.NumLods;
            header[65] = model.IndexBufferStreamingEnabled ? (byte)1 : (byte)0;
            header[66] = model.EdgeGeometryEnabled ? (byte)1 : (byte)0;
            cancellationToken.ThrowIfCancellationRequested();
            SqpackModelMetadataLayout result = new(dataOffset, checked(HeaderSize + (int)sizes[0] + (int)sizes[1]), blocks);
            blocks = null;
            return result;
        }
        finally
        {
            blocks?.Dispose();
        }
    }
}
