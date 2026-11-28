using System.Buffers.Binary;

namespace Intoner.Objects.Assets;

internal static class PapTimelineReader
{
    public const uint Magic = 0x20706170;
    public const int HeaderSize = 26;

    internal delegate bool TimelineVisitor(ReadOnlySpan<byte> timeline, int clipCount);

    public static bool TryReadHeader(ReadOnlySpan<byte> data, out int count, out int footer)
    {
        count = 0;
        footer = 0;

        if (data.Length < HeaderSize || BinaryPrimitives.ReadUInt32LittleEndian(data) != Magic
            || BinaryPrimitives.ReadUInt32LittleEndian(data[4..]) != 0x00020001)
        {
            return false;
        }

        count = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]);
        int info = BinaryPrimitives.ReadInt32LittleEndian(data[14..]);
        int havok = BinaryPrimitives.ReadInt32LittleEndian(data[18..]);
        footer = BinaryPrimitives.ReadInt32LittleEndian(data[22..]);
        return info >= HeaderSize && havok >= info && footer >= havok && count <= (havok - info) / 40;
    }

    public static bool Read(Stream data, TimelineVisitor visitor, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (data.Length < HeaderSize)
        {
            return false;
        }

        data.Position = 0;
        Span<byte> header = stackalloc byte[HeaderSize];
        data.ReadExactly(header);
        cancellationToken.ThrowIfCancellationRequested();

        if (BinaryPrimitives.ReadUInt32LittleEndian(header) == Magic
            && BinaryPrimitives.ReadUInt32LittleEndian(header[4..]) == 0x00010001)
        {
            return true;
        }

        if (!TryReadHeader(header, out int count, out int footer) || footer > data.Length || count > (data.Length - footer) / 12)
        {
            return false;
        }

        byte[]? storage = null;
        long offset = 0;
        bool complete = true;
        try
        {
            for (int index = 0; index < count; ++index)
            {
                cancellationToken.ThrowIfCancellationRequested();
                long remaining = data.Length - footer - offset;

                if (remaining < 12)
                {
                    return false;
                }

                data.Position = footer + offset;
                data.ReadExactly(header[..12]);

                if (!TryReadTimelineLength(header, remaining, out int length))
                {
                    return false;
                }

                if (storage is null || storage.Length < length)
                {
                    if (storage is not null)
                    {
                        ObjectAssetFileUtility.ReadBuffers.Return(storage);
                        storage = null;
                    }

                    storage = ObjectAssetFileUtility.ReadBuffers.Rent(length);
                }

                header[..12].CopyTo(storage);
                data.ReadExactly(storage.AsSpan(12, length - 12));
                cancellationToken.ThrowIfCancellationRequested();
                complete &= visitor(storage.AsSpan(0, length), count);
                offset += length;

                if (index < count - 1)
                {
                    offset = (offset + 3) & ~3L;
                }
            }

            return complete;
        }
        finally
        {
            if (storage is not null)
            {
                ObjectAssetFileUtility.ReadBuffers.Return(storage);
            }
        }
    }

    private static bool TryReadTimelineLength(ReadOnlySpan<byte> data, long remaining, out int length)
    {
        length = 0;

        if (data.Length < 12 || BinaryPrimitives.ReadUInt32LittleEndian(data) != Penumbra.GameData.Files.TmbFile.TmbEntry.MagicTMLB)
        {
            return false;
        }

        length = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
        return length >= 12 && length <= remaining;
    }
}
