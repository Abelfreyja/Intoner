using Intoner.Objects.Resources;
using System.Buffers.Binary;
using System.Numerics;

namespace Intoner.Objects.Assets;

/// <summary> reads the native PAP load table and its packed actor overrides </summary>
internal readonly ref struct PapLoadTableReader
{
    private readonly ReadOnlySpan<byte> _data;
    private readonly int _overrides;
    private readonly int _values;
    private readonly int _directories;
    private readonly int _paths;

    public int EntryCount { get; }
    public int OverrideCount { get; }

    public PapLoadTableReader(ReadOnlySpan<byte> data)
    {
        if (data.Length < 16)
        {
            throw new InvalidDataException("PAP load table header is truncated");
        }

        _data = data;
        EntryCount = BinaryPrimitives.ReadUInt16LittleEndian(data);
        OverrideCount = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
        _directories = BinaryPrimitives.ReadInt32LittleEndian(data[8..]);
        _paths = BinaryPrimitives.ReadInt32LittleEndian(data[12..]);
        _overrides = 16 + EntryCount * 12;
        _values = _overrides + OverrideCount * 168;

        if (EntryCount > 5120 || _values > _directories || _directories > _paths || _paths > data.Length
            || (_directories - _values) % sizeof(ulong) != 0)
        {
            throw new InvalidDataException("PAP load table sections are invalid");
        }

        for (int index = 0; index < EntryCount; ++index)
        {
            _ = GetPrefix(index);
            _ = GetPath(index);
        }

        for (int index = 0; index < OverrideCount; ++index)
        {
            int count = 0;
            for (int word = 0; word < 20; ++word)
            {
                count += BitOperations.PopCount(GetMask(index, word));
            }

            if ((long)(GetGroupOffset(index) + count) * 4 > (_directories - _values) / sizeof(ulong))
            {
                throw new InvalidDataException("PAP load table override values are truncated");
            }
        }
    }

    public uint GetFlags(int entry)
        => BinaryPrimitives.ReadUInt32LittleEndian(_data[(16 + entry * 12)..]);

    public ReadOnlySpan<byte> GetPrefix(int entry)
        => GetPrefixAtOffset(BinaryPrimitives.ReadUInt32LittleEndian(_data[(20 + entry * 12)..]));

    public ReadOnlySpan<byte> GetPath(int entry)
        => ReadString(_data[_paths..], BinaryPrimitives.ReadUInt32LittleEndian(_data[(24 + entry * 12)..]));

    public ReadOnlySpan<byte> GetPrefixAtOffset(uint offset)
        => ReadString(_data[_directories.._paths], offset);

    public uint GetSourceActor(int index)
        => BinaryPrimitives.ReadUInt32LittleEndian(_data[(_overrides + index * 168)..]);

    public ushort GetSourceVariant(int index)
        => BinaryPrimitives.ReadUInt16LittleEndian(_data[(_overrides + index * 168 + 4)..]);

    public int GetGroupOffset(int index)
        => BinaryPrimitives.ReadUInt16LittleEndian(_data[(_overrides + index * 168 + 6)..]);

    public ulong GetMask(int index, int word)
        => BinaryPrimitives.ReadUInt64LittleEndian(_data[(_overrides + index * 168 + 8 + word * 8)..]);

    public ulong GetValue(int index)
        => BinaryPrimitives.ReadUInt64LittleEndian(_data[(_values + index * sizeof(ulong))..]);

    private static ReadOnlySpan<byte> ReadString(ReadOnlySpan<byte> data, uint offset)
    {
        if (offset >= data.Length)
        {
            throw new InvalidDataException("PAP load table string offset is invalid");
        }

        ReadOnlySpan<byte> value = data.Slice((int)offset,
            Math.Min(data.Length - (int)offset, ObjectResourcePathEncoding.MaxGamePathByteCount));
        int length = value.IndexOf((byte)0);

        if (length < 0)
        {
            throw new InvalidDataException("PAP load table string exceeds the game path limit or is unterminated");
        }

        value = value[..length];
        foreach (byte character in value)
        {
            if (!(GameAssetPathRules.IsAsciiPathCharacter((char)character) || character == (byte)'*'))
            {
                throw new InvalidDataException("PAP load table string contains an invalid character");
            }
        }

        return value;
    }
}
