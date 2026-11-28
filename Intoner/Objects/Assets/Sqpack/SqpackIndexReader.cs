using Lumina.Data;
using Lumina.Data.Structs;
using System.Runtime.CompilerServices;
using System.Text;

namespace Intoner.Objects.Assets;

internal enum SqpackByteOrder
{
    LittleEndian,
    BigEndian,
}

internal sealed class SqpackBinaryReader : LuminaBinaryReader
{
    public SqpackBinaryReader(Stream input, SqpackByteOrder byteOrder = SqpackByteOrder.LittleEndian, bool leaveOpen = false)
        : base(input, Encoding.ASCII, leaveOpen, byteOrder == SqpackByteOrder.BigEndian ? PlatformId.PS3 : PlatformId.Win32)
    { }

    public SqpackBinaryReader(SqPackStream archive, PlatformId platform)
        : base(archive.BaseStream, Encoding.ASCII, leaveOpen: true, platform)
    { }

    public SqPackIndexHeader ReadIndexHeader()
    {
        SqPackHeader file = SqPackHeader.Read(this);
        if (!file.magic.AsSpan(0, 6).SequenceEqual("SqPack"u8))
        {
            throw new InvalidDataException($"invalid sqpack signature {Convert.ToHexString(file.magic)} (file length {BaseStream.Length})");
        }

        if (file.type != 2)
        {
            throw new InvalidDataException($"unsupported sqpack file type {file.type}");
        }

        int headerSize = Unsafe.SizeOf<SqPackIndexHeader>();
        if (file.size < 0x400 || file.size > BaseStream.Length - headerSize)
        {
            throw new InvalidDataException("sqpack version or index header is outside the file bounds");
        }

        Position = file.size;
        SqPackIndexHeader index = ReadStructure<SqPackIndexHeader>();
        long metadataEnd = (long)file.size + index.size;
        if (index.size < headerSize || metadataEnd > BaseStream.Length)
        {
            throw new InvalidDataException("sqpack index header is outside the file bounds");
        }

        Position = metadataEnd;
        return index;
    }
}

internal sealed class SqpackIndexFile
{
    private const int Index1EntrySize = 16;
    private const int Index2EntrySize = 8;
    private const int NamedPathRecordSize = 256;
    private const int NamedPathLength = 240;

    private SqpackIndexFile(int indexId, ulong[] index1Hashes, uint[] index2Hashes, IReadOnlyList<string> namedPaths)
    {
        IndexId = indexId;
        Index1Hashes = index1Hashes;
        Index2Hashes = index2Hashes;
        NamedPaths = namedPaths;
    }

    public int IndexId { get; }
    public ReadOnlyMemory<ulong> Index1Hashes { get; }
    public ReadOnlyMemory<uint> Index2Hashes { get; }
    public IReadOnlyList<string> NamedPaths { get; }

    public static SqpackIndexFile Read(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int indexId = SqpackIndexFileSystem.ParseIndexId(path);
        using FileStream stream = File.OpenRead(path);
        using SqpackBinaryReader reader = new(stream);
        SqPackIndexHeader fileInfo = reader.ReadIndexHeader();
        ValidateSections(fileInfo, stream.Length, stream.Position);

        ulong[] index1Hashes = indexId >= 0 && fileInfo.index_type == 0
            ? ReadHashes(reader, fileInfo, ulong.MaxValue, static r => r.ReadUInt64(), cancellationToken)
            : [];
        uint[] index2Hashes = indexId >= 0 && fileInfo.index_type == 2
            ? ReadHashes(reader, fileInfo, uint.MaxValue, static r => r.ReadUInt32(), cancellationToken)
            : [];
        IReadOnlyList<string> namedPaths = ReadNamedPaths(reader, fileInfo, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        return new SqpackIndexFile(indexId, index1Hashes, index2Hashes, namedPaths);
    }

    private static T[] ReadHashes<T>(SqpackBinaryReader reader, in SqPackIndexHeader header, T sentinel,
        Func<SqpackBinaryReader, T> readWord, CancellationToken cancellationToken) where T : unmanaged, IEquatable<T>
    {
        int records = checked((int)(header.index_data_size / (2 * Unsafe.SizeOf<T>())));
        T[] hashes = new T[records];
        reader.Position = header.index_data_offset;
        int count = 0;
        for (int i = 0; i < records; ++i)
        {
            cancellationToken.ThrowIfCancellationRequested();
            T hash = readWord(reader);
            _ = readWord(reader);
            if (!hash.Equals(sentinel))
                hashes[count++] = hash;
        }

        if (count != records)
            Array.Resize(ref hashes, count);
        return hashes;
    }

    private static IReadOnlyList<string> ReadNamedPaths(
        SqpackBinaryReader reader,
        in SqPackIndexHeader fileInfo,
        CancellationToken cancellationToken)
    {
        int namedPathCount = checked((int)(fileInfo.synonym_data_size / NamedPathRecordSize));
        List<string> namedPaths = new(namedPathCount);
        bool index2 = fileInfo.index_type == 2;
        ulong sentinel = index2 ? uint.MaxValue : ulong.MaxValue;
        Span<byte> pathBytes = stackalloc byte[NamedPathLength];
        reader.BaseStream.Seek(fileInfo.synonym_data_offset, SeekOrigin.Begin);
        for (int i = 0; i < namedPathCount; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ulong hash = index2 ? reader.ReadUInt32() : reader.ReadUInt64();

            if (index2)
            {
                _ = reader.ReadUInt32(); // unknown
            }

            _ = reader.ReadUInt32(); // data
            _ = reader.ReadUInt32(); // index
            reader.BaseStream.ReadExactly(pathBytes);
            if (hash == sentinel)
            {
                continue;
            }

            int terminator = pathBytes.IndexOf((byte)0);
            string path = Encoding.ASCII.GetString(terminator < 0 ? pathBytes : pathBytes[..terminator]);
            if (!string.IsNullOrWhiteSpace(path))
            {
                namedPaths.Add(path);
            }
        }

        return namedPaths;
    }

    private static void ValidateSections(in SqPackIndexHeader fileInfo, long streamLength, long metadataEnd)
    {
        if (fileInfo.index_type is not 0 and not 2)
        {
            throw new InvalidDataException($"unsupported sqpack index type {fileInfo.index_type}");
        }

        (uint Offset, uint Size, string Name)[] sections =
        [
            (fileInfo.index_data_offset, fileInfo.index_data_size, "index data"),
            (fileInfo.synonym_data_offset, fileInfo.synonym_data_size, "named path data"),
            (fileInfo.empty_block_data_offset, fileInfo.empty_block_data_size, "empty block data"),
            (fileInfo.dir_index_data_offset, fileInfo.dir_index_data_size, "directory data"),
        ];
        for (int i = 0; i < sections.Length; i++)
        {
            (uint offset, uint size, string name) = sections[i];
            ValidateSection(streamLength, metadataEnd, offset, size, name);

            if (size == 0)
            {
                continue;
            }

            for (int j = 0; j < i; j++)
            {
                (uint previousOffset, uint previousSize, string previousName) = sections[j];

                if (previousSize != 0
                 && (ulong)offset < (ulong)previousOffset + previousSize
                 && (ulong)previousOffset < (ulong)offset + size)
                {
                    throw new InvalidDataException($"sqpack {name} section overlaps {previousName}");
                }
            }
        }

        if (fileInfo.index_data_size % (fileInfo.index_type == 0 ? Index1EntrySize : Index2EntrySize) != 0)
        {
            throw new InvalidDataException("sqpack index data size is not aligned to the record size");
        }

        if (fileInfo.synonym_data_size % NamedPathRecordSize != 0)
        {
            throw new InvalidDataException("sqpack named path section size is not aligned to the record size");
        }
    }

    private static void ValidateSection(long streamLength, long metadataEnd, uint offset, uint size, string sectionName)
    {
        if (offset == 0 && size == 0)
        {
            return;
        }

        ulong sectionEnd = (ulong)offset + size;

        if (offset < metadataEnd || sectionEnd > (ulong)streamLength)
        {
            throw new InvalidDataException($"sqpack {sectionName} section is outside the file bounds");
        }
    }
}
