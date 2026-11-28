using CommunityToolkit.HighPerformance.Buffers;
using Intoner.Objects.Resources;
using System.Buffers.Binary;
using System.Text;

namespace Intoner.Objects.Assets;

internal sealed class CutsceneAssetReferenceReader
{
    private readonly HashSet<string> _strings = new(StringComparer.Ordinal);
    private readonly HashSet<string> _paths = new(StringComparer.OrdinalIgnoreCase);

    // discover resource strings only
    public IReadOnlyList<string> Read(Stream data, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (data.Length < 12)
        {
            throw new InvalidDataException("invalid cutscene container");
        }

        data.Position = 0;
        Span<byte> header = stackalloc byte[12];
        data.ReadExactly(header);
        ValidateHeader(header, data.Length);
        List<(long Start, long End)> numeric = ReadNumericRanges(data, BinaryPrimitives.ReadUInt32LittleEndian(header[8..]), cancellationToken);
        data.Position = 12;
        try
        {
            using MemoryOwner<byte> storage = MemoryOwner<byte>.Allocate(65536);
            Span<byte> buffer = storage.Span;
            int retained = 0;
            bool startsAtBoundary = true;
            int region = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (region < numeric.Count && data.Position == numeric[region].Start)
                {
                    data.Position = numeric[region++].End;
                    retained = 0;
                    startsAtBoundary = false;

                    if (data.Position < data.Length)
                    {
                        data.Position--;
                    }
                }

                long end = region < numeric.Count ? numeric[region].Start : data.Length;
                int lengthToRead = (int)Math.Min(buffer.Length - retained, end - data.Position);
                int read = data.Read(buffer.Slice(retained, lengthToRead));

                if (read == 0)
                {
                    break;
                }

                int length = retained + read;
                CollectPaths(buffer[..length], startsAtBoundary, cancellationToken);
                retained = Math.Min(length, ObjectResourcePathEncoding.MaxGamePathByteCount);

                if (length > retained)
                {
                    startsAtBoundary = false;
                }

                buffer.Slice(length - retained, retained).CopyTo(buffer);
            }

            return _paths.ToArray();
        }
        finally
        {
            _paths.Clear();
        }
    }

    private static List<(long Start, long End)> ReadNumericRanges(Stream data, uint count, CancellationToken cancellationToken)
    {
        if (count > (data.Length - 12) / 16)
        {
            throw new InvalidDataException("invalid cutscene node table");
        }

        using BinaryReader reader = new(data, Encoding.ASCII, leaveOpen: true);
        List<(uint Magic, long Start, long End)> nodes = [];
        for (int index = 0; index < count; ++index)
        {
            cancellationToken.ThrowIfCancellationRequested();
            long entry = 12L + index * 16L;
            data.Position = entry;
            uint magic = reader.ReadUInt32();
            data.Position = entry + 8;
            long start = data.Position + reader.ReadUInt32();
            long size = reader.ReadUInt32();

            if (start < 12L + count * 16L || start > data.Length)
            {
                throw new InvalidDataException("invalid cutscene node offset");
            }

            if (magic == 0x42435443) // CTCB counts records and its first word holds its byte size
            {
                size = ReadWord(start);
            }

            if (size > data.Length - start)
            {
                throw new InvalidDataException("invalid cutscene node size");
            }

            nodes.Add((magic, start, start + size));
        }

        List<(long Start, long End)> ranges = [];
        for (int index = 0; index < nodes.Count; ++index)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (uint magic, long start, long end) = nodes[index];
            long first = end;
            long last = end;

            if (magic == 0x53445443 && end - start >= 0x54) // CTDS scene instance id pairs
            {
                first = start + 0x54;
                last = first + ReadWord(start + 0x40) * 8L;
                long level = start + ReadWord(start);

                if (last > end || (level >= first && level < last))
                {
                    continue;
                }
            }
            else if (magic == 0x58455443 && end - start >= 0x28) // CTEX scalar tracks
            {
                uint tracks = ReadWord(start + 0x14);
                long table = start + 0x28;

                if (tracks == 0 || tracks > (end - table) / 24)
                {
                    continue;
                }

                long previous = 0;
                bool valid = true;
                for (int track = 0; track < tracks; ++track)
                {
                    long offset = ReadWord(table + track * 24L + 4);

                    if ((offset & 3) != 0 || offset >= end - table
                        || (track == 0 ? offset != tracks * 24L : offset <= previous))
                    {
                        valid = false;
                        break;
                    }

                    previous = offset;
                }

                if (!valid)
                {
                    continue;
                }

                first = table + tracks * 24L;
                last = end - (end - first) % sizeof(float);
            }

            if (first >= last)
            {
                continue;
            }

            bool shared = false;
            for (int other = 0; other < nodes.Count; ++other)
            {
                if (other != index && nodes[other].Start < last && nodes[other].End > first)
                {
                    shared = true;
                    break;
                }
            }

            if (!shared)
            {
                ranges.Add((first, last));
            }
        }

        ranges.Sort(static (left, right) => left.Start.CompareTo(right.Start));
        return ranges;

        uint ReadWord(long offset)
        {
            data.Position = offset;
            return reader.ReadUInt32();
        }
    }

    private static void ValidateHeader(ReadOnlySpan<byte> data, long length)
    {
        if (data.Length < 12 || !data.StartsWith("CUTB"u8)
            || BinaryPrimitives.ReadUInt32LittleEndian(data[4..]) < 12
            || BinaryPrimitives.ReadUInt32LittleEndian(data[4..]) > length)
        {
            throw new InvalidDataException("invalid cutscene container");
        }
    }

    private void CollectPaths(ReadOnlySpan<byte> data, bool startsAtBoundary, CancellationToken cancellationToken)
    {
        HashSet<string>.AlternateLookup<ReadOnlySpan<char>> knownPaths = _paths.GetAlternateLookup<ReadOnlySpan<char>>();
        HashSet<string>.AlternateLookup<ReadOnlySpan<char>> strings = _strings.GetAlternateLookup<ReadOnlySpan<char>>();
        Span<char> pathBuffer = stackalloc char[ObjectResourcePathEncoding.MaxGamePathByteCount];
        int position = 0;
        while (position < data.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ReadOnlySpan<byte> block = data.Slice(position, Math.Min(65536, data.Length - position));
            int dot = block.IndexOf((byte)'.');
            if (dot < 0)
            {
                position += block.Length;
                continue;
            }

            dot += position;
            ReadOnlySpan<byte> suffix = data[dot..];
            int extensionLength;
            if (suffix.StartsWith(".avfx\0"u8))
            {
                extensionLength = 5;
            }
            else if (suffix.StartsWith(".mdl\0"u8) || suffix.StartsWith(".sgb\0"u8)
                  || suffix.StartsWith(".lvb\0"u8) || suffix.StartsWith(".lgb\0"u8))
            {
                extensionLength = 4;
            }
            else
            {
                position = dot + 1;
                continue;
            }
            int start = dot;
            while (start > 0 && GameAssetPathRules.IsAsciiPathCharacter((char)data[start - 1]))
            {
                if ((start & 4095) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                --start;
            }

            position = dot + extensionLength + 1;
            ReadOnlySpan<byte> candidate = data[start..(position - 1)];

            if ((start == 0 && !startsAtBoundary) || candidate.Length > ObjectResourcePathEncoding.MaxGamePathByteCount
             || candidate.ContainsAny((byte)':', (byte)'\\'))
            {
                continue;
            }

            Span<char> path = pathBuffer[..candidate.Length];
            Encoding.ASCII.GetChars(candidate, path);

            if (Path.IsPathFullyQualified(path))
            {
                continue;
            }

            path = path.TrimStart('/');

            if (path.Length >= ObjectResourcePathEncoding.MaxGamePathByteCount)
            {
                continue;
            }

            bool background = GameAssetPathRules.IsBackgroundPath(path, StringComparison.Ordinal);
            bool effect = extensionLength == 5 && (path.StartsWith("vfx/", StringComparison.Ordinal) || path.StartsWith("chara/", StringComparison.Ordinal));

            if ((background || effect) && !knownPaths.Contains(path))
            {
                if (!strings.TryGetValue(path, out string? value))
                {
                    value = path.ToString();
                    _strings.Add(value);
                }

                _paths.Add(value);
            }
        }

    }
}
