using CommunityToolkit.HighPerformance.Buffers;
using Intoner.Services.Loading;
using Lumina;
using Lumina.Data;
using Lumina.Data.Structs;
using Microsoft.Extensions.ObjectPool;
using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Assets;

/// <summary> reads SqPack resources with pooled buffers and model metadata support </summary>
internal sealed class SqpackAssetReader(GameData gameData) : IDisposable
{
    private static readonly DefaultObjectPoolProvider PoolProvider = new();
    private readonly Dictionary<SqPack, ObjectPool<SqPackStream>> _streams = [];
    private bool _disposed;

    public ObjectAssetFileData ReadFile(string path, CancellationToken cancellationToken)
    {
        if (!TryResolveFileLocation(path, cancellationToken, out SqPack? dat, out long offset))
        {
            return new(null, true);
        }

        using RentedArchive archive = Rent(dat);
        return ReadFile(archive.Stream, offset, dat.SqPackHeader.platformId, cancellationToken);
    }

    public ObjectAssetFileData ReadIndexedFile(SqpackIndex1EntryKey key, uint magic, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed), this);
        cancellationToken.ThrowIfCancellationRequested();
        ulong hash = key.PackedHash;
        foreach (Repository repository in gameData.Repositories.Values)
        {
            if (!repository.Categories.TryGetValue((byte)(key.IndexId >> 16), out List<Category>? categories))
            {
                continue;
            }

            foreach (Category category in categories)
            {
                if (category.Expansion != ((key.IndexId >> 8) & 0xFF) || category.Chunk != (key.IndexId & 0xFF) || category.Index.IsIndex2
                    || category.IndexHashTableEntries is not { } entries || !entries.TryGetValue(hash, out IndexHashTableEntry entry))
                {
                    continue;
                }

                if (entry.IsSynonym || !category.DatFiles.TryGetValue(entry.DataFileId, out SqPack? dat))
                {
                    return new(null, false);
                }

                using RentedArchive archive = Rent(dat);
                using SqpackBinaryReader reader = new(archive.Stream, dat.SqPackHeader.platformId);
                return ReadMatchingFile(reader, ReadHeader(reader, entry.Offset), new(FileType.Standard, magic), cancellationToken);
            }
        }
        return new(null, false);
    }

    public bool VisitFile(string path, Action<Stream> visitor, CancellationToken cancellationToken)
    {
        if (!TryResolveFileLocation(path, cancellationToken, out SqPack? dat, out long offset))
        {
            return true;
        }

        using RentedArchive archive = Rent(dat);
        VisitFile(archive.Stream, offset, dat.SqPackHeader.platformId, visitor, cancellationToken);
        return true;
    }

    internal static void VisitFile(SqPackStream archive, long offset, PlatformId platform,
        Action<Stream> visitor, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using SqpackBinaryReader reader = new(archive, platform);
        FileHeader header = ReadNonEmptyHeader(reader, offset);

        if (header.Type != FileType.Standard)
        {
            throw new InvalidDataException("SqPack streaming requires a standard file");
        }

        using SqpackStandardFileStream file = new(reader, header, cancellationToken);
        visitor(file);
        cancellationToken.ThrowIfCancellationRequested();
    }

    public ObjectAssetFileData ReadModelMetadata(string path, CancellationToken cancellationToken)
    {
        if (!TryResolveFileLocation(path, cancellationToken, out SqPack? dat, out long offset))
        {
            return new(null, true);
        }

        using RentedArchive archive = Rent(dat);
        return ReadModelMetadata(archive.Stream, offset, dat.SqPackHeader.platformId, cancellationToken);
    }

    private bool TryResolveFileLocation(string path, CancellationToken cancellationToken,
        [NotNullWhen(true)] out SqPack? dat, out long offset)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed), this);
        cancellationToken.ThrowIfCancellationRequested();

        dat = null;
        offset = 0;
        ParsedFilePath? parsed = GameData.ParseFilePath(path);

        if (parsed is null
         || !gameData.Repositories.TryGetValue(parsed.Repository, out Repository? repository)
         || !Repository.CategoryNameToIdMap.TryGetValue(parsed.Category, out byte categoryId)
         || !repository.Categories.TryGetValue(categoryId, out List<Category>? categories))
        {
            return false;
        }

        foreach (Category category in categories)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!category.TryGetFileDatOffset(parsed, out byte datId, out offset))
            {
                continue;
            }

            if (!category.DatFiles.TryGetValue(datId, out dat))
            {
                throw new FileNotFoundException($"SqPack data file {datId} is missing for {path}");
            }

            return true;
        }

        return false;
    }

    public bool VisitFilesInFolders(IReadOnlyCollection<string> folders, IReadOnlyCollection<string> excludedPaths,
        uint magic, SqpackFileVisitor visitor, CancellationToken cancellationToken, Action<string>? onExcluded = null)
        => VisitFilesInFolders(folders, excludedPaths, new FileQuery(FileType.Standard, magic), visitor, cancellationToken, onExcluded);

    public bool VisitFileStreamsInFolders(IReadOnlyCollection<string> folders, uint magic, int prefixLength,
        SqpackFileStreamVisitor visitor, LoadProgress progress)
    {
        CancellationToken cancellationToken = progress.CancellationToken;
        ArgumentOutOfRangeException.ThrowIfLessThan(prefixLength, sizeof(uint));
        using MemoryOwner<byte> prefix = MemoryOwner<byte>.Allocate(prefixLength, ObjectAssetFileUtility.ReadBuffers);
        return VisitIndexedFiles(folders, [], (reader, header, aliases) =>
        {
            if (header.Type != FileType.Standard)
            {
                return true;
            }

            SqpackStandardFileStream? file = null;
            try
            {
                try
                {
                    file = new(reader, header, cancellationToken);
                    int length = file.ReadPrefix(prefix.Span);

                    if (length < sizeof(uint) || BinaryPrimitives.ReadUInt32LittleEndian(prefix.Span) != magic)
                    {
                        return true;
                    }

                    file.Position = 0;
                }
                catch (Exception ex) when (ObjectAssetFileUtility.IsReadFailure(ex))
                {
                    return false;
                }

                return visitor(aliases, file);
            }
            finally
            {
                file?.Dispose();
            }
        }, progress);
    }

    public bool VisitModelMetadataInFolders(IReadOnlyCollection<string> folders, IReadOnlyCollection<string> excludedPaths,
        SqpackFileVisitor visitor, CancellationToken cancellationToken)
        => VisitFilesInFolders(folders, excludedPaths, new FileQuery(FileType.Model, 0), visitor, cancellationToken);

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct FileQuery(FileType Type, uint Magic);

    private delegate bool IndexedFileVisitor(SqpackBinaryReader reader, FileHeader header, ReadOnlySpan<SqpackIndex1EntryKey> aliases);

    private bool VisitFilesInFolders(IReadOnlyCollection<string> folders, IReadOnlyCollection<string> excludedPaths,
        FileQuery query, SqpackFileVisitor visitor, CancellationToken cancellationToken, Action<string>? onExcluded = null)
        => VisitIndexedFiles(folders, excludedPaths, (reader, header, aliases) =>
        {
            ObjectAssetFileData file;
            try
            {
                file = ReadMatchingFile(reader, header, query, cancellationToken);
            }
            catch (Exception ex) when (ObjectAssetFileUtility.IsReadFailure(ex))
            {
                return false;
            }

            using (file)
            {
                return file.IsComplete && (file.Data is not { } data || visitor(aliases, data.Span));
            }
        }, LoadProgress.Unreported(cancellationToken), onExcluded);

    private static ObjectAssetFileData ReadMatchingFile(SqpackBinaryReader reader, FileHeader header, FileQuery query, CancellationToken cancellationToken)
    {
        if (query.Type == FileType.Model)
        {
            return header.Type is FileType.Model or FileType.Standard
                ? ReadModelMetadata(reader, header, requireVersion: false, cancellationToken)
                : new(null, true);
        }

        if (header.Type != FileType.Standard)
        {
            return new(null, true);
        }

        using StandardResource file = new(reader, header, cancellationToken);
        Span<byte> prefix = stackalloc byte[sizeof(uint)];

        if (file.CopyPrefix(prefix) < prefix.Length || BinaryPrimitives.ReadUInt32LittleEndian(prefix) != query.Magic)
        {
            return new(null, true);
        }

        return file.Read(0, file.Length, prefix);
    }

    private bool VisitIndexedFiles(IReadOnlyCollection<string> folders, IReadOnlyCollection<string> excludedPaths,
        IndexedFileVisitor visitor, LoadProgress progress, Action<string>? onExcluded = null)
    {
        CancellationToken cancellationToken = progress.CancellationToken;
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed), this);
        cancellationToken.ThrowIfCancellationRequested();
        var (files, complete) = CollectFileLocations(folders, excludedPaths, cancellationToken, onExcluded);
        int total = progress.IsReported ? files.Values.Sum(static locations => locations.Count) : 0;
        int reportInterval = LoadProgress.GetReportInterval(total);
        int completed = 0;
        foreach ((SqPack dat, List<(long Offset, ulong Hash)> locations) in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            locations.Sort(static (left, right) => left.Offset.CompareTo(right.Offset));
            LoadProgress archiveProgress = total > 0
                ? progress.Slice(completed / (double)total, (completed + locations.Count) / (double)total)
                : progress;
            complete &= VisitArchive(dat, locations, visitor, archiveProgress, reportInterval);
            completed += locations.Count;
            cancellationToken.ThrowIfCancellationRequested();
            archiveProgress.Report(1d);
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (total == 0)
        {
            progress.Report(1d);
        }

        return complete;
    }

    private (Dictionary<SqPack, List<(long Offset, ulong Hash)>> Files, bool Complete) CollectFileLocations(
        IReadOnlyCollection<string> folders, IReadOnlyCollection<string> excludedPaths,
        CancellationToken cancellationToken, Action<string>? onExcluded)
    {
        Dictionary<(SqPack Archive, long Offset), string?> excluded = new(excludedPaths.Count);
        bool complete = true;
        foreach (string path in excludedPaths)
        {
            try
            {
                if (TryResolveFileLocation(path, cancellationToken, out SqPack? dat, out long offset))
                {
                    excluded.TryAdd((dat, offset), onExcluded is null ? null : path);
                }
            }
            catch (FileNotFoundException)
            {
                // the selected entries report missing data files during the scan
            }
        }

        Dictionary<Category, HashSet<uint>> folderHashes = [];
        foreach (string folder in folders)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string probePath = GameAssetPathRules.NormalizeGamePath(folder).TrimEnd('/') + "/_";
            ParsedFilePath? parsed = GameData.ParseFilePath(probePath);

            if (parsed is null || !Repository.CategoryNameToIdMap.TryGetValue(parsed.Category, out byte categoryId))
            {
                complete = false;
                continue;
            }

            if (!gameData.Repositories.TryGetValue(parsed.Repository, out Repository? repository)
                || !repository.Categories.TryGetValue(categoryId, out List<Category>? categories))
            {
                continue;
            }

            int? bgChunk = categoryId == 0x02 && SqpackPathHash.TryResolveBgChunk(probePath, repository.ExpansionId, out int chunk)
                ? chunk : null;
            foreach (Category category in categories)
            {
                if (bgChunk is { } selectedChunk && category.Chunk != selectedChunk)
                {
                    continue;
                }

                if (!folderHashes.TryGetValue(category, out HashSet<uint>? hashes))
                {
                    hashes = [];
                    folderHashes.Add(category, hashes);
                }

                hashes.Add(parsed.FolderHash);
            }
        }

        Dictionary<SqPack, List<(long Offset, ulong Hash)>> files = [];
        foreach ((Category category, HashSet<uint> hashes) in folderHashes)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (category.Index.IsIndex2 || category.IndexHashTableEntries is not { } entries)
            {
                // index2 has only whole path hashes, so it cannot enumerate a folder!
                complete = false;
                continue;
            }

            foreach ((ulong hash, IndexHashTableEntry entry) in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!hashes.Contains(SqpackIndex1EntryKey.ReadFolderHash(hash)))
                {
                    continue;
                }

                if (entry.IsSynonym || !category.DatFiles.TryGetValue(entry.DataFileId, out SqPack? dat))
                {
                    complete = false;
                    continue;
                }

                (SqPack Archive, long Offset) location = (dat, entry.Offset);

                if (excluded.TryGetValue(location, out string? path))
                {
                    if (path is not null)
                    {
                        excluded[location] = null;
                        onExcluded!(path);
                    }

                    continue;
                }

                if (!files.TryGetValue(dat, out List<(long Offset, ulong Hash)>? locations))
                {
                    locations = [];
                    files.Add(dat, locations);
                }

                locations.Add((entry.Offset, hash));
            }
        }

        return (files, complete);
    }

    private bool VisitArchive(SqPack dat, List<(long Offset, ulong Hash)> locations,
        IndexedFileVisitor visitor, LoadProgress progress, int reportInterval)
    {
        CancellationToken cancellationToken = progress.CancellationToken;
        RentedArchive archive;
        try
        {
            archive = Rent(dat);
        }
        catch (Exception ex) when (ObjectAssetFileUtility.IsReadFailure(ex))
        {
            return false;
        }

        using (archive)
        {
            bool complete = true;
            int indexId = SqpackIndexFileSystem.ParseIndexId(dat.File.Name);
            List<SqpackIndex1EntryKey> aliases = [];
            using SqpackBinaryReader reader = new(archive.Stream, dat.SqPackHeader.platformId);
            int nextProgress = progress.IsReported ? reportInterval : int.MaxValue;
            for (int index = 0; index < locations.Count;)
            {
                cancellationToken.ThrowIfCancellationRequested();
                long offset = locations[index].Offset;
                aliases.Clear();
                do
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ulong hash = locations[index].Hash;
                    aliases.Add(new(indexId, hash));
                    index++;
                } while (index < locations.Count && locations[index].Offset == offset);

                FileHeader? header;
                try
                {
                    header = ReadHeader(reader, offset);
                }
                catch (Exception ex) when (ObjectAssetFileUtility.IsReadFailure(ex))
                {
                    header = null;
                }

                complete &= header is { } readable && visitor(reader, readable, CollectionsMarshal.AsSpan(aliases));

                if (index >= nextProgress && index < locations.Count)
                {
                    progress.Report(index / (double)locations.Count);
                    nextProgress = index + reportInterval;
                }
            }

            return complete;
        }
    }

    private RentedArchive Rent(SqPack dat)
    {
        lock (_streams)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (!_streams.TryGetValue(dat, out ObjectPool<SqPackStream>? pool))
            {
                pool = PoolProvider.Create(new ArchiveStreamPolicy(dat));
                _streams.Add(dat, pool);
            }

            return new RentedArchive(this, pool);
        }
    }

    private readonly ref struct RentedArchive(SqpackAssetReader owner, ObjectPool<SqPackStream> pool) : IDisposable
    {
        public SqPackStream Stream { get; } = pool.Get();

        public void Dispose()
        {
            lock (owner._streams)
            {
                pool.Return(Stream);
            }
        }
    }

    public void Dispose()
    {
        lock (_streams)
        {
            if (_disposed)
            {
                return;
            }

            Volatile.Write(ref _disposed, true);
            foreach (ObjectPool<SqPackStream> pool in _streams.Values)
            {
                if (pool is IDisposable disposable)
                {
                    disposable.Dispose();
                }
            }

            _streams.Clear();
        }
    }

    internal static ObjectAssetFileData ReadFile(Stream stream, long offset, PlatformId platform, CancellationToken cancellationToken)
    {
        using SqPackStream archive = new(stream, platform);
        return ReadFile(archive, offset, platform, cancellationToken);
    }

    internal static ObjectAssetFileData ReadFile(SqPackStream archive, long offset, PlatformId platform, CancellationToken cancellationToken)
        => ReadFile(archive, offset, platform, Range.All, cancellationToken);

    internal static ObjectAssetFileData ReadFile(SqPackStream archive, long offset, PlatformId platform, Range range, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using SqpackBinaryReader reader = new(archive, platform);
        FileHeader header = ReadNonEmptyHeader(reader, offset);

        if (header.Type is FileType.Model or FileType.Texture)
        {
            if (!range.Equals(Range.All))
            {
                throw new InvalidDataException("SqPack range reads require a standard file");
            }

            byte[] data = archive.ReadFile<FileResource>(offset).Data;
            cancellationToken.ThrowIfCancellationRequested();
            return new(data, true);
        }

        (int start, int length) = range.GetOffsetAndLength((int)header.Size);
        using StandardResource file = new(reader, header, cancellationToken);
        return file.Read(start, length);
    }

    internal static ObjectAssetFileData ReadModelMetadata(SqPackStream archive, long offset, PlatformId platform,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using SqpackBinaryReader reader = new(archive, platform);
        FileHeader source = ReadNonEmptyHeader(reader, offset);
        return ReadModelMetadata(reader, source, requireVersion: true, cancellationToken);
    }

    private static ObjectAssetFileData ReadModelMetadata(SqpackBinaryReader reader, FileHeader source, bool requireVersion,
        CancellationToken cancellationToken)
    {
        if (source.Type == FileType.Standard)
        {
            using StandardResource file = new(reader, source, cancellationToken);
            return file.ReadMetadata(requireVersion);
        }

        Span<byte> header = stackalloc byte[SqpackModelMetadataLayout.HeaderSize];
        using SqpackModelMetadataLayout layout = SqpackModelMetadataLayout.Read(reader, source.BlockTableOffset - 24, header, cancellationToken);
        IMemoryOwner<byte>? output = null;
        SqpackBlockDecoder decoder = new(reader, layout.DataOffset, reader.BaseStream.Length - layout.DataOffset);
        try
        {
            output = MemoryOwner<byte>.Allocate(layout.Length, ObjectAssetFileUtility.ReadBuffers);
            header.CopyTo(output.Memory.Span);
            int written = header.Length;
            foreach (SqpackDataBlock block in layout.Blocks)
            {
                decoder.Read(block, 0, output.Memory.Span.Slice(written, checked((int)block.UncompressedSize)), cancellationToken);
                written += (int)block.UncompressedSize;
            }

            cancellationToken.ThrowIfCancellationRequested();
            ObjectAssetFileData result = new(output, layout.Length);
            output = null;
            return result;
        }
        finally
        {
            output?.Dispose();
            decoder.Dispose();
        }
    }

    internal static int ReadPrefix(SqPackStream archive, long offset, PlatformId platform, Span<byte> destination, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using SqpackBinaryReader reader = new(archive, platform);
        FileHeader header = ReadNonEmptyHeader(reader, offset);

        if (header.Type != FileType.Standard)
        {
            throw new InvalidDataException("SqPack prefix reads require a standard file");
        }

        using StandardResource file = new(reader, header, cancellationToken);
        return file.CopyPrefix(destination);
    }

    private static FileHeader ReadNonEmptyHeader(SqpackBinaryReader reader, long offset)
    {
        FileHeader header = ReadHeader(reader, offset);

        if (header.Type == FileType.Empty)
        {
            throw new FileNotFoundException("SqPack file entry is empty");
        }

        return header;
    }

    private static FileHeader ReadHeader(SqpackBinaryReader reader, long offset)
    {
        Stream stream = reader.BaseStream;
        long archiveLength = stream.Length;

        if (offset < 0 || offset > archiveLength - 24)
        {
            throw new InvalidDataException("SqPack file header exceeds the archive");
        }

        stream.Position = offset;
        Span<byte> bytes = stackalloc byte[24];
        stream.ReadExactly(bytes);
        uint headerSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        FileType type = (FileType)BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]);
        uint rawSize = BinaryPrimitives.ReadUInt32LittleEndian(bytes[8..]);
        uint blockCount = BinaryPrimitives.ReadUInt32LittleEndian(bytes[20..]);

        if (!reader.IsLittleEndian)
        {
            headerSize = BinaryPrimitives.ReverseEndianness(headerSize);
            type = (FileType)BinaryPrimitives.ReverseEndianness((uint)type);
            rawSize = BinaryPrimitives.ReverseEndianness(rawSize);
            blockCount = BinaryPrimitives.ReverseEndianness(blockCount);
        }

        if (type is FileType.Model or FileType.Texture)
        {
            return new(type, rawSize, blockCount, offset + 24, offset + headerSize, archiveLength - offset - headerSize);
        }

        if (type == FileType.Empty)
        {
            return new(type, 0, 0, offset + 24, offset + 24, archiveLength - offset - 24);
        }

        if (type != FileType.Standard || headerSize < 24 || headerSize > archiveLength - offset
         || rawSize > Array.MaxLength || blockCount > (headerSize - 24) / 8 || blockCount > Array.MaxLength / Unsafe.SizeOf<DatStdFileBlockInfos>())
        {
            throw new InvalidDataException("Invalid SqPack standard file header");
        }

        return new(type, rawSize, blockCount, offset + 24, offset + headerSize, archiveLength - offset - headerSize);
    }

    internal struct StandardResource : IDisposable
    {
        private readonly CancellationToken _cancellationToken;
        private readonly int _blockCount;
        private readonly DatStdFileBlockInfos[] _blocks;
        private readonly int[]? _starts;
        private SqpackBlockDecoder _decoder;

        public StandardResource(SqpackBinaryReader reader, FileHeader header, CancellationToken cancellationToken, bool seekable = false)
        {
            Length = (int)header.Size;
            _cancellationToken = cancellationToken;
            _blockCount = (int)header.BlockCount;
            _decoder = new(reader, header.DataOffset, header.DataLength);
            _starts = null;
            _blocks = ArrayPool<DatStdFileBlockInfos>.Shared.Rent(_blockCount);
            try
            {
                if (seekable)
                {
                    _starts = ArrayPool<int>.Shared.Rent(_blockCount + 1);
                }

                ReadBlockTable(reader, header.BlockTableOffset);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public int Length { get; }
        public readonly ReadOnlySpan<int> BlockStarts => _starts.AsSpan(0, _blockCount + 1);

        private readonly void ReadBlockTable(SqpackBinaryReader reader, long offset)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            reader.BaseStream.Position = offset;
            Span<DatStdFileBlockInfos> blocks = _blocks.AsSpan(0, _blockCount);
            reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(blocks));
            _cancellationToken.ThrowIfCancellationRequested();
            bool reverseEndianness = !reader.IsLittleEndian;
            long declaredSize = 0;

            if (_starts is not null)
            {
                _starts[0] = 0;
            }

            for (int index = 0; index < blocks.Length; index++)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                ref DatStdFileBlockInfos block = ref blocks[index];

                if (reverseEndianness)
                {
                    block.Offset = BinaryPrimitives.ReverseEndianness(block.Offset);
                    block.CompressedSize = BinaryPrimitives.ReverseEndianness(block.CompressedSize);
                    block.UncompressedSize = BinaryPrimitives.ReverseEndianness(block.UncompressedSize);
                }

                declaredSize += block.UncompressedSize;

                if (_starts is not null)
                {
                    _starts[index + 1] = unchecked((int)declaredSize);
                }
            }

            if (declaredSize != Length)
            {
                throw new InvalidDataException("SqPack block sizes do not match the file size");
            }

            _cancellationToken.ThrowIfCancellationRequested();
        }

        public void ReadBlock(int index, int skip, scoped Span<byte> output)
        {
            DatStdFileBlockInfos block = _blocks[index];
            _decoder.Read(new(block.Offset, block.CompressedSize, block.UncompressedSize), skip, output, _cancellationToken);
        }

        public ObjectAssetFileData Read(int start, int length, scoped ReadOnlySpan<byte> prefix = default)
        {
            IMemoryOwner<byte> output = MemoryOwner<byte>.Allocate(length, ObjectAssetFileUtility.ReadBuffers);
            try
            {
                CopyTo(start, output.Memory.Span[..length], prefix);
                return new(output, length);
            }
            catch
            {
                output.Dispose();
                throw;
            }
        }

        public int CopyPrefix(scoped Span<byte> destination, scoped ReadOnlySpan<byte> prefix = default)
        {
            int length = Math.Min(Length, destination.Length);
            CopyTo(0, destination[..length], prefix);
            return length;
        }

        public ObjectAssetFileData ReadMetadata(bool requireVersion)
        {
            Span<byte> modelHeader = stackalloc byte[SqpackModelMetadataLayout.HeaderSize];
            Span<byte> prefix = modelHeader[..sizeof(uint)];

            if (CopyPrefix(prefix) < prefix.Length)
            {
                if (requireVersion)
                {
                    throw new InvalidDataException("MDL version is truncated");
                }

                return new(null, true);
            }

            if (!ModelFileReader.IsSupportedVersion(BinaryPrimitives.ReadUInt32LittleEndian(prefix)))
            {
                return new(null, !requireVersion);
            }

            if (CopyPrefix(modelHeader, prefix) != modelHeader.Length)
            {
                throw new InvalidDataException("MDL header is truncated");
            }

            if (!ModelFileReader.TryGetMetadataLength(modelHeader, (uint)Length, out int length))
            {
                throw new InvalidDataException("MDL metadata exceeds the file size");
            }

            return Read(0, length, modelHeader);
        }

        private void CopyTo(int start, scoped Span<byte> output, scoped ReadOnlySpan<byte> prefix)
        {
            bool full = start == 0 && output.Length == Length;
            prefix.CopyTo(output);
            start += prefix.Length;
            int written = prefix.Length;
            int decoded = 0;
            for (int index = 0; index < _blockCount && (written < output.Length || full); index++)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                int blockSize = _blocks[index].UncompressedSize;
                int skip = blockSize == 0 ? 0 : Math.Max(0, start - decoded);
                decoded += blockSize;

                if (decoded <= start && !(full && blockSize == 0))
                {
                    continue;
                }

                Span<byte> destination = output.Slice(written, Math.Min(blockSize - skip, output.Length - written));
                ReadBlock(index, skip, destination);
                written += destination.Length;
            }

            _cancellationToken.ThrowIfCancellationRequested();
        }

        public void Dispose()
        {
            try
            {
                _decoder.Dispose();
            }
            finally
            {
                ArrayPool<DatStdFileBlockInfos>.Shared.Return(_blocks);

                if (_starts is not null)
                {
                    ArrayPool<int>.Shared.Return(_starts);
                }
            }
        }
    }

    [StructLayout(LayoutKind.Auto)]
    internal readonly record struct FileHeader(FileType Type, uint Size, uint BlockCount, long BlockTableOffset, long DataOffset, long DataLength);

    private sealed class ArchiveStreamPolicy(SqPack archive) : PooledObjectPolicy<SqPackStream>
    {
        public override SqPackStream Create()
            => new(new FileStream(archive.File.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 16384),
                archive.SqPackHeader.platformId);

        public override bool Return(SqPackStream stream)
            => stream.BaseStream.CanRead;
    }
}
