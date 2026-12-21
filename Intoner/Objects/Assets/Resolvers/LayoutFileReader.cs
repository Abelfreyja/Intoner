using CommunityToolkit.HighPerformance.Buffers;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using Intoner.Objects.Resources;
using Intoner.Objects.Utils;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace Intoner.Objects.Assets;

internal delegate void LayoutLayerVisitor(LayoutFileReader reader, int offset, FileLayerGroupLayer layer);
internal delegate void LayoutInstanceVisitor(LayoutFileReader reader, int offset, FileLayerGroupInstance instance);

internal readonly ref struct LayoutFileReader(ReadOnlySpan<byte> data, string filePath)
{
    public const uint SharedGroupMagic = 0x31424753; // SGB1
    public const uint SceneSection = 0x314E4353; // SCN1
    public const uint LayerGroupSection = 0x3150474C; // LGP1

    private static readonly UTF8Encoding StringEncoding = new(false, true);
    private static readonly StringPool Strings = new();
    private readonly ReadOnlySpan<byte> _data = data;

    public string FilePath { get; } = filePath;
    public int Length => _data.Length;

    public ref struct SectionReader
    {
        private readonly LayoutFileReader _contents;
        private readonly CancellationToken _cancellationToken;
        private uint _remaining;
        private int _offset;

        public bool IsSharedGroup { get; }

        public SectionReader(LayoutFileReader file, CancellationToken cancellationToken = default)
        {
            _cancellationToken = cancellationToken;
            FileHeader header = file.Read<FileHeader>(0);
            IsSharedGroup = header.Magic == SharedGroupMagic;
            _offset = Unsafe.SizeOf<FileHeader>();

            if (header.TotalSize < _offset)
            {
                throw file.Invalid("invalid container length");
            }

            _contents = file.View(0, header.TotalSize);
            _remaining = header.NumSections;

            if (_remaining > (_contents.Length - _offset) / Unsafe.SizeOf<FileSectionHeader>())
            {
                throw file.Invalid("section count exceeds the container");
            }
        }

        public bool TryRead(uint sectionMagic, out LayoutFileReader section)
        {
            while (TryRead(out section, out uint magic))
            {
                if (magic == sectionMagic)
                {
                    return true;
                }
            }

            return false;
        }

        public bool TryRead(out LayoutFileReader section, out uint magic)
        {
            if (_remaining == 0)
            {
                section = default;
                magic = 0;
                return false;
            }

            _cancellationToken.ThrowIfCancellationRequested();
            FileSectionHeader header = _contents.Read<FileSectionHeader>(_offset);
            int headerSize = Unsafe.SizeOf<FileSectionHeader>();

            if (header.TotalSize < headerSize || header.TotalSize > _contents.Length - _offset)
            {
                throw _contents.Invalid("invalid section length");
            }

            magic = header.Magic;
            int minimum = magic switch
            {
                SceneSection => Unsafe.SizeOf<FileSceneHeader>(),
                LayerGroupSection => Unsafe.SizeOf<FileLayerGroupHeader>(),
                _ => 0,
            };

            if (header.TotalSize - headerSize < minimum)
            {
                throw _contents.Invalid("truncated section header");
            }

            int start = _offset + headerSize;
            section = _contents.View(start, _contents.Length - start);
            _offset += (int)header.TotalSize;
            --_remaining;
            return true;
        }
    }

    public ReadOnlySpan<FileSceneEnvSpace> ReadEnvironmentSpaces(scoped in FileSceneHeader scene, out int origin)
    {
        origin = 0;
        if (scene.OffsetGeneral == 0)
            return [];

        var general = Read<FileSceneGeneral>(scene.OffsetGeneral);
        return ReadArray<FileSceneEnvSpace>(scene.OffsetGeneral, general.OffsetEnvSpaces, general.NumEnvSpaces, out origin);
    }

    public string ReadEnvironmentPath(int start, int index, scoped in FileSceneEnvSpace space)
        => ReadEnvironmentPath(start + index * Unsafe.SizeOf<FileSceneEnvSpace>(), space.OffsetPathEnvb);

    public string ReadEnvironmentPath(int origin, int relativeOffset)
    {
        string path = ReadGamePath(origin, relativeOffset);
        if (path.Length != 0 && !path.EndsWith(".envb", StringComparison.OrdinalIgnoreCase))
            throw Invalid("invalid environment path");

        return path;
    }

    public byte[] ReadWeatherSlots(in FileSceneHeader scene)
    {
        int offset = scene.OffsetGeneral == 0 ? 0 : Read<int>(scene.OffsetGeneral + 0x40L);
        if (offset == 0)
            return [];

        var entries = ReadArray<ushort>(scene.OffsetGeneral, offset, 32, out _);
        byte[] ids = new byte[entries.Length];
        for (int i = 0; i < entries.Length; ++i)
            ids[i] = (byte)entries[i];
        return ids;
    }

    public void VisitSceneInstances(LayoutInstanceVisitor visitor, CancellationToken cancellationToken)
        => VisitSceneLayers((reader, offset, layer) => reader.VisitLayerInstances(offset, layer, visitor, cancellationToken), cancellationToken);

    public void VisitSceneLayers(LayoutLayerVisitor visitor, CancellationToken cancellationToken)
    {
        FileSceneHeader scene = Read<FileSceneHeader>(0);
        int groups = ArrayOffset<FileLayerGroupHeader>(0, scene.OffsetEmbeddedLayerGroups, scene.NumEmbeddedLayerGroups);
        for (int index = 0; index < scene.NumEmbeddedLayerGroups; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            VisitLayerGroupLayers(groups + index * Unsafe.SizeOf<FileLayerGroupHeader>(), visitor, cancellationToken);
        }
    }

    public void VisitLayerGroup(LayoutInstanceVisitor visitor, CancellationToken cancellationToken)
        => VisitLayerGroupLayers(0, (reader, layerOffset, layer) => reader.VisitLayerInstances(layerOffset, layer, visitor, cancellationToken), cancellationToken);

    private void VisitLayerGroupLayers(int offset, LayoutLayerVisitor visitor, CancellationToken cancellationToken)
    {
        FileLayerGroupHeader group = Read<FileLayerGroupHeader>(offset);
        int layers = ArrayOffset<int>(offset, group.OffsetLayers, group.NumLayers);
        for (int index = 0; index < group.NumLayers; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int layerOffset = RelativeOffset(layers, Read<int>(layers + (long)index * sizeof(int)), Unsafe.SizeOf<FileLayerGroupLayer>());
            visitor(this, layerOffset, Read<FileLayerGroupLayer>(layerOffset));
        }
    }

    private void VisitLayerInstances(int offset, FileLayerGroupLayer layer, LayoutInstanceVisitor visitor, CancellationToken cancellationToken)
    {
        int instances = ArrayOffset<int>(offset, layer.OffsetInstances, layer.NumInstances);
        for (int index = 0; index < layer.NumInstances; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int instanceOffset = RelativeOffset(instances, Read<int>(instances + (long)index * sizeof(int)), Unsafe.SizeOf<FileLayerGroupInstance>());
            visitor(this, instanceOffset, Read<FileLayerGroupInstance>(instanceOffset));
        }
    }

    public T Read<T>(long offset) where T : unmanaged
        => MemoryMarshal.Read<T>(Slice(offset, Unsafe.SizeOf<T>()));

    public LayoutFileReader View(long offset, long length)
        => new(Slice(offset, length), FilePath);

    public ReadOnlySpan<T> ReadArray<T>(int origin, int relativeOffset, int count, out int start) where T : unmanaged
    {
        start = ArrayOffset<T>(origin, relativeOffset, count);
        return MemoryMarshal.Cast<byte, T>(_data.Slice(start, count * Unsafe.SizeOf<T>()));
    }

    public int ArrayOffset<T>(int origin, int relativeOffset, int count) where T : unmanaged
    {
        if (count < 0)
        {
            throw Invalid("negative array count");
        }

        return RelativeOffset(origin, relativeOffset, (long)count * Unsafe.SizeOf<T>());
    }

    public int RelativeOffset(int origin, int relativeOffset, long length)
    {
        long offset = (long)origin + relativeOffset;
        _ = Slice(offset, length);
        return (int)offset;
    }

    public string ReadGamePath(int origin, int relativeOffset)
        => ObjectResolvedPath.FromGamePath(ReadOptionalString(origin, relativeOffset)).Path;

    public string ReadOptionalString(int origin, int relativeOffset)
        => relativeOffset == 0 ? string.Empty : ReadString(RelativeOffset(origin, relativeOffset, 1));

    public string ReadString(int offset)
    {
        ReadOnlySpan<byte> bytes = Slice(offset, _data.Length - (long)offset);
        int terminator = bytes.IndexOf((byte)0);

        if (terminator < 0)
        {
            throw Invalid("unterminated UTF8 string");
        }

        try
        {
            return TextUtility.TrimOrEmpty(terminator < ObjectResourcePathEncoding.MaxGamePathByteCount
                ? Strings.GetOrAdd(bytes[..terminator], StringEncoding)
                : StringEncoding.GetString(bytes[..terminator]));
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException($"invalid layout file '{FilePath}': invalid UTF8 string", ex);
        }
    }

    public ReadOnlySpan<byte> ReadEmbeddedTimeline(int origin, int relativeOffset)
    {
        int headerSize = Unsafe.SizeOf<FileSceneTimelineDescription>() - Unsafe.SizeOf<FileSceneTimelineNode>();
        int offset = RelativeOffset(origin, relativeOffset, headerSize);
        int length = Read<int>(offset + sizeof(int));
        return Slice(offset, length);
    }

    public InvalidDataException Invalid(string detail)
        => new($"invalid layout file '{FilePath}': {detail}");

    private ReadOnlySpan<byte> Slice(long offset, long length)
    {
        if (offset < 0 || length < 0 || offset > _data.Length || length > _data.Length - offset)
        {
            throw Invalid("byte range exceeds the declared data");
        }

        return _data.Slice((int)offset, (int)length);
    }
}

[StructLayout(LayoutKind.Explicit, Size = 0x58)]
internal struct FileLayerGroupInstanceVfx
{
    [FieldOffset(0x00)] public FileLayerGroupInstance Base;
    [FieldOffset(0x30)] public int OffsetPath;
    [FieldOffset(0x40)] public byte IsAutoPlay;
}

[StructLayout(LayoutKind.Explicit, Size = 0x38)]
internal struct FileLayerGroupInstanceSound
{
    [FieldOffset(0x34)] public int OffsetPath;
}

[StructLayout(LayoutKind.Explicit, Size = 0x4C)]
internal struct FileLayerGroupInstanceLight
{
    [FieldOffset(0x48)] public int OffsetTexturePath;
}

[StructLayout(LayoutKind.Explicit, Size = 0x18)]
internal struct FileSceneEnvSpace
{
    [FieldOffset(0x00)] public int OffsetPathEnvb;
    [FieldOffset(0x04)] public uint Slot;
}

[StructLayout(LayoutKind.Explicit, Size = 0x34)]
internal struct FileLayerGroupInstanceEnvSpace
{
    [FieldOffset(0x30)] public int OffsetPathEnvb;
}
