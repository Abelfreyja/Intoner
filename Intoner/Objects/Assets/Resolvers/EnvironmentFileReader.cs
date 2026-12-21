using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Assets;

/// <summary> this bad boy reads ENVB files. </summary>
internal readonly ref struct EnvironmentFileReader
{
    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct Weather
    {
        [FieldOffset(0)] public int OffsetEntries;
        [FieldOffset(4)] public int NumEntries;
        [FieldOffset(8)] public int Id;
    }

    [StructLayout(LayoutKind.Explicit, Size = 12)]
    internal struct Entry
    {
        [FieldOffset(0)] public int OffsetKeyframes;
        [FieldOffset(4)] public int NumKeyframes;
        [FieldOffset(8)] public int Type;
    }

    private readonly int _table;
    public LayoutFileReader Contents { get; }
    public int Count { get; }

    public EnvironmentFileReader(ReadOnlySpan<byte> data, string path)
    {
        LayoutFileReader file = new(data, path);
        FileHeader header = file.Read<FileHeader>(0);
        if (header.Magic != 0x42564E45 || header.TotalSize < 36 || header.NumSections != 1)
            throw file.Invalid("unsupported ENVB header");

        file = file.View(0, header.TotalSize);
        if (file.Read<uint>(12) != 0x53564E45 || file.Read<int>(20) != 6)
            throw file.Invalid("unsupported ENVS version");

        Contents = file.View(20, file.Length - 20);
        Count = Contents.Read<int>(8);
        _table = Contents.ArrayOffset<Weather>(0, Contents.Read<int>(4), Count);
    }

    public ImmutableArray<byte> GetWeatherIds(ReadOnlySpan<byte> slots)
    {
        var ids = ImmutableArray.CreateBuilder<byte>(slots.Length);
        for (int i = 0; i < Count; ++i)
        {
            var entries = ReadEntries(i, out int id, out int origin);
            if (id is <= 0 or > byte.MaxValue || !slots.Contains((byte)id) || ids.Contains((byte)id))
                continue;

            for (int j = 0; j < entries.Length; ++j)
            {
                var entry = entries[j];
                if (entry.NumKeyframes == 0)
                    continue;

                var offsets = ReadKeyframes(origin, j, entry, out int table);
                Contents.RelativeOffset(table, offsets[0], sizeof(float));
                ids.Add((byte)id);
                break;
            }
        }

        return ids.DrainToImmutable();
    }

    public ReadOnlySpan<int> ReadKeyframes(int origin, int index, scoped in Entry entry, out int table)
        => Contents.ReadArray<int>(origin + index * Unsafe.SizeOf<Entry>(), entry.OffsetKeyframes, entry.NumKeyframes, out table);

    public ReadOnlySpan<Entry> ReadEntries(int index, out int id, out int origin)
    {
        int offset = _table + index * Unsafe.SizeOf<Weather>();
        Weather weather = Contents.Read<Weather>(offset);
        id = weather.Id;
        return Contents.ReadArray<Entry>(offset, weather.OffsetEntries, weather.NumEntries, out origin);
    }
}
