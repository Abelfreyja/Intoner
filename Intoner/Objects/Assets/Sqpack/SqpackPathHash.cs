using Lumina;
using Lumina.Data;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Assets;

[StructLayout(LayoutKind.Auto)]
internal readonly record struct SqpackIndex1EntryKey(int IndexId, uint FolderHash, uint FileHash)
{
    public SqpackIndex1EntryKey(int indexId, ulong packedHash)
        : this(indexId, ReadFolderHash(packedHash), ReadFileHash(packedHash))
    { }

    public ulong PackedHash => ((ulong)FolderHash << 32) | FileHash;

    public static uint ReadFolderHash(ulong packedHash) => (uint)(packedHash >> 32);

    public static uint ReadFileHash(ulong packedHash) => (uint)packedHash;
}

[StructLayout(LayoutKind.Auto)]
internal readonly record struct SqpackIndex2EntryKey(int IndexId, uint FullHash);

[StructLayout(LayoutKind.Auto)]
internal readonly record struct SqpackPathHash(int IndexId, uint FolderHash, uint FileHash, uint FullHash)
{
    public SqpackIndex1EntryKey Index1 => new(IndexId, FolderHash, FileHash);
    public SqpackIndex2EntryKey Index2 => new(IndexId, FullHash);

    public static bool TryCompute(string path, out SqpackPathHash sqpackPathHash)
    {
        string normalizedPath = GameAssetPathRules.NormalizeGamePath(path);
        ParsedFilePath? parsedPath;
        try
        {
            parsedPath = GameData.ParseFilePath(normalizedPath);
        }
        catch
        {
            sqpackPathHash = default;
            return false;
        }

        if (parsedPath is null || !TryResolveIndexId(normalizedPath, parsedPath, out int indexId))
        {
            sqpackPathHash = default;
            return false;
        }

        sqpackPathHash = new SqpackPathHash(
            indexId,
            parsedPath.FolderHash,
            parsedPath.FileHash,
            parsedPath.Index2Hash);
        return true;
    }

    private static bool TryResolveIndexId(string normalizedPath, ParsedFilePath parsedPath, out int indexId)
    {
        indexId = -1;
        if (!Repository.CategoryNameToIdMap.TryGetValue(parsedPath.Category, out byte categoryId)
            || !TryResolveRepositoryId(parsedPath.Repository, out int repositoryId))
        {
            return false;
        }

        int chunk = 0;
        if (categoryId == 0x02 && !TryResolveBgChunk(normalizedPath, repositoryId, out chunk))
        {
            return false;
        }

        int expansion = categoryId is 0x02 or 0x03 or 0x0C ? repositoryId : 0;
        indexId = (categoryId << 16) | (expansion << 8) | chunk;
        return true;
    }

    private static bool TryResolveRepositoryId(string repository, out int repositoryId)
    {
        if (string.Equals(repository, "ffxiv", StringComparison.Ordinal))
        {
            repositoryId = 0;
            return true;
        }

        if (repository.Length >= 3
         && repository.StartsWith("ex", StringComparison.Ordinal)
         && int.TryParse(repository.AsSpan(2), out int expansionId)
         && expansionId is >= 0 and <= 0xff)
        {
            repositoryId = expansionId;
            return true;
        }

        repositoryId = -1;
        return false;
    }

    internal static bool TryResolveBgChunk(string normalizedPath, int repositoryId, out int chunk)
    {
        if (repositoryId == 0)
        {
            chunk = 0;
            return true;
        }

        const int bgPrefixLength = 3;
        int repositoryEnd = normalizedPath.IndexOf('/', bgPrefixLength);
        if (repositoryEnd < 0)
        {
            chunk = -1;
            return false;
        }

        ReadOnlySpan<char> region = normalizedPath.AsSpan(repositoryEnd + 1);
        if (region.Length < 2 || !char.IsAsciiDigit(region[0]) || !char.IsAsciiDigit(region[1]))
        {
            chunk = -1;
            return false;
        }

        chunk = (region[0] - '0') * 10 + (region[1] - '0');
        return true;
    }
}

internal readonly struct SqpackFolderCrc(uint folderHash)
{
    private readonly uint _filenameSeed = ~Lumina.Misc.Crc32.Get("/", ~folderHash);

    public uint GetFullHash(ReadOnlySpan<char> filename)
        => Lumina.Misc.Crc32.Get(filename, _filenameSeed);
}

internal abstract class SqpackFolder(string path, int indexId, uint folderHash)
{
    private readonly SqpackFolderCrc _crc = new(folderHash);

    public string Path { get; } = path;
    public int IndexId { get; } = indexId;
    public uint FolderHash { get; } = folderHash;

    public SqpackIndex1EntryKey GetFileKey(uint fileHash)
        => new(IndexId, FolderHash, fileHash);

    public uint GetFullHash(ReadOnlySpan<char> filename)
        => _crc.GetFullHash(filename);

    public SqpackPathHash GetPathHash(ReadOnlySpan<char> filename)
        => new(IndexId, FolderHash, Lumina.Misc.Crc32.Get(filename), GetFullHash(filename));
}
