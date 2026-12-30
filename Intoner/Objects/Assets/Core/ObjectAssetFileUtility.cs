using Intoner.Objects.Resources;
using Intoner.Objects.Utils;
using Lumina.Data;
using System.Buffers;

namespace Intoner.Objects.Assets;

internal static class ObjectAssetFileUtility
{
    public static readonly TimeSpan AssetReadRetryDelay = TimeSpan.FromSeconds(45);
    public static readonly ArrayPool<byte> ReadBuffers = ArrayPool<byte>.Create(4 * 1024 * 1024, 2);

    public static bool IsParseFailure(Exception exception)
        => exception is IOException or InvalidDataException or ArgumentException or IndexOutOfRangeException or OverflowException;

    public static bool IsReadFailure(Exception exception)
        => exception is IOException or InvalidDataException or UnauthorizedAccessException or SqPackInflateException;

    public static FileStream OpenSharedRead(string path)
        => new(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            4096,
            FileOptions.SequentialScan);

    public static void ReadExactly(Stream stream, Span<byte> destination, CancellationToken cancellationToken)
    {
        while (!destination.IsEmpty)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int count = Math.Min(64 * 1024, destination.Length);
            stream.ReadExactly(destination[..count]);
            destination = destination[count..];
        }

        cancellationToken.ThrowIfCancellationRequested();
    }
}

internal sealed class ResolvedAssetReader(
    Func<IObjectAssetFiles, string, CancellationToken, ObjectAssetFileData> readGame,
    Func<Stream, CancellationToken, ObjectAssetFileData> readLocal)
{
    public static readonly ResolvedAssetReader Full = new(
        static (files, path, token) => files.ReadFile(path, token), ReadLocalFile);

    public ObjectAssetFileData Read(IObjectAssetFiles gameData, ObjectResolvedPath path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrEmpty(path.Path))
            return default;

        try
        {
            if (path.IsMemory)
                return gameData.ReadMemoryFile(path.Path);

            if (path.Kind == ObjectResolvedPathKind.GamePath)
                return readGame(gameData, path.Path, cancellationToken);

            if (!path.IsLocalFile)
                return default;

            using FileStream stream = ObjectAssetFileUtility.OpenSharedRead(ObjectLocalFilePathUtility.ToFileSystemPath(path.Path));
            return readLocal(stream, cancellationToken);
        }
        catch (Exception ex) when (ObjectAssetFileUtility.IsReadFailure(ex))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return default;
        }
    }

    private static ObjectAssetFileData ReadLocalFile(Stream stream, CancellationToken cancellationToken)
    {
        long length = stream.Length;
        if (length > Array.MaxLength)
            return default;

        byte[] data = GC.AllocateUninitializedArray<byte>((int)length);
        ObjectAssetFileUtility.ReadExactly(stream, data, cancellationToken);
        return stream.Length == length ? new(data, true) : default;
    }
}
