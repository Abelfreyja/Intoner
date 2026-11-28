using Intoner.Objects.Resources;
using Intoner.Objects.Utils;
using Lumina.Data;
using System.Buffers;

namespace Intoner.Objects.Assets;

internal static class ObjectAssetFileUtility
{
    public static readonly TimeSpan AssetReadRetryDelay = TimeSpan.FromSeconds(45);
    public static readonly ArrayPool<byte> ReadBuffers = ArrayPool<byte>.Create(4 * 1024 * 1024, 2);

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

    public static ObjectAssetFileData ReadResolvedFile(
        IObjectAssetFiles gameData, ObjectResolvedPath path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (path.Kind == ObjectResolvedPathKind.GamePath)
        {
            return gameData.ReadFile(path.Path, cancellationToken);
        }

        return path.IsLocalFile && TryReadLocalFileBytes(path.Path, cancellationToken) is { } data
            ? new(data, true)
            : default;
    }

    public static byte[]? TryReadLocalFileBytes(string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            string normalizedPath = ObjectLocalFilePathUtility.NormalizeLocalFilePath(path);

            if (normalizedPath.Length == 0)
            {
                return null;
            }

            using FileStream stream = OpenSharedRead(ObjectLocalFilePathUtility.ToFileSystemPath(normalizedPath));
            long length = stream.Length;
            if (length > Array.MaxLength)
            {
                return null;
            }

            byte[] data = GC.AllocateUninitializedArray<byte>((int)length);
            ReadExactly(stream, data, cancellationToken);
            return stream.Length == length ? data : null;
        }
        catch (Exception ex) when (IsReadFailure(ex))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }
}
