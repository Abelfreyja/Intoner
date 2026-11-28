using Lumina.Data.Structs;
using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Assets;

[StructLayout(LayoutKind.Auto)]
internal readonly record struct SqpackDataBlock(uint Offset, uint CompressedSize, uint UncompressedSize);

/// <summary> decodes resource blocks and resumes forward reads </summary>
internal struct SqpackBlockDecoder(SqpackBinaryReader reader, long dataOffset, long dataLength) : IDisposable
{
    internal const int HeaderSize = 16;

    private byte[]? _compressed;
    private DeflateStream? _inflate;
    private SqpackDataBlock _block;
    private int _decoded;

    public void Read(SqpackDataBlock block, int skip, Span<byte> output, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (skip < 0 || (uint)skip > block.UncompressedSize || (ulong)skip + (uint)output.Length > block.UncompressedSize)
        {
            throw new InvalidDataException("Invalid SqPack block range");
        }

        if (_inflate is null || _block != block || skip < _decoded)
        {
            ResetInflater();

            Span<byte> buffer = stackalloc byte[HeaderSize];
            BlockHeader header = ReadHeader(reader, dataOffset, dataLength, block.Offset, block.CompressedSize, buffer);

            if (header.UncompressedSize != block.UncompressedSize)
            {
                throw new InvalidDataException("SqPack block size does not match its table");
            }

            Stream stream = reader.BaseStream;
            uint payloadOffset = header.IsUncompressed ? header.Size + (uint)skip : header.Size;

            if (payloadOffset != HeaderSize)
            {
                stream.Position = dataOffset + block.Offset + payloadOffset;
            }

            if (header.IsUncompressed)
            {
                stream.ReadExactly(output);
                cancellationToken.ThrowIfCancellationRequested();
                return;
            }

            uint inputSize = header.PayloadSize;

            if (inputSize > Array.MaxLength)
            {
                throw new InvalidDataException("SqPack compressed block is too large");
            }

            if (_compressed is null || _compressed.Length < inputSize)
            {
                if (_compressed is not null)
                {
                    ArrayPool<byte>.Shared.Return(_compressed);
                    _compressed = null;
                }

                _compressed = ArrayPool<byte>.Shared.Rent((int)inputSize);
            }

            stream.ReadExactly(_compressed.AsSpan(0, (int)inputSize));
            MemoryStream input = new(_compressed, 0, (int)inputSize, writable: false);
            try
            {
                _inflate = new(input, CompressionMode.Decompress);
            }
            catch
            {
                input.Dispose();
                throw;
            }

            _block = block;
        }

        try
        {
            Span<byte> discarded = stackalloc byte[1024];
            for (int remaining = skip - _decoded; remaining > 0;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int count = Math.Min(remaining, discarded.Length);
                _inflate.ReadExactly(discarded[..count]);
                _decoded += count;
                remaining -= count;
            }

            _inflate.ReadExactly(output);
            _decoded += output.Length;

            if (_decoded == block.UncompressedSize)
            {
                if (_inflate.Read(discarded[..1]) != 0)
                {
                    throw new InvalidDataException("SqPack block expands beyond its declared size");
                }

                ResetInflater();
            }

            cancellationToken.ThrowIfCancellationRequested();
        }
        catch
        {
            ResetInflater();
            throw;
        }
    }

    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct BlockHeader(uint Size, uint PayloadSize, uint UncompressedSize, bool IsUncompressed);

    internal static BlockHeader ReadHeader(SqpackBinaryReader reader, long dataOffset, long dataLength,
        uint offset, uint storedSize, Span<byte> buffer)
    {
        if (storedSize < HeaderSize || offset > dataLength || storedSize > dataLength - offset)
        {
            throw new InvalidDataException("SqPack block exceeds the archive");
        }

        Stream stream = reader.BaseStream;
        stream.Position = dataOffset + offset;
        Span<byte> bytes = buffer[..HeaderSize];
        stream.ReadExactly(bytes);
        uint size = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        uint compressedSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..]);
        uint uncompressedSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes[12..]);

        if (!reader.IsLittleEndian)
        {
            size = BinaryPrimitives.ReverseEndianness(size);
            compressedSize = BinaryPrimitives.ReverseEndianness(compressedSize);
            uncompressedSize = BinaryPrimitives.ReverseEndianness(uncompressedSize);
        }

        bool isUncompressed = compressedSize == (uint)DatBlockType.Uncompressed;
        uint payloadSize = isUncompressed ? uncompressedSize : compressedSize;

        if (size < HeaderSize || size > storedSize || payloadSize > storedSize - size)
        {
            throw new InvalidDataException("Invalid SqPack block sizes");
        }

        return new(size, payloadSize, uncompressedSize, isUncompressed);
    }

    private void ResetInflater()
    {
        DeflateStream? inflate = _inflate;
        _inflate = null;
        _decoded = 0;
        inflate?.Dispose();
    }

    public void Dispose()
    {
        try
        {
            ResetInflater();
        }
        finally
        {
            if (_compressed is { } buffer)
            {
                _compressed = null;
                ArrayPool<byte>.Shared.Return(buffer);
            }
        }
    }
}
