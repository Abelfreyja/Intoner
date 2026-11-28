using System.Text;

namespace Intoner.Services.Storage;

/// <summary> provides shared plugin file operations </summary>
internal interface IPluginFileSystem
{
    /// <summary> gets whether a file exists </summary>
    /// <param name="path">the file path to check</param>
    /// <returns>true when the file exists</returns>
    bool FileExists(string path);

    /// <summary> gets whether a directory exists </summary>
    /// <param name="path">the directory path to check</param>
    /// <returns>true when the directory exists</returns>
    bool DirectoryExists(string path);

    /// <summary> creates a directory when it does not exist </summary>
    /// <param name="path">the directory path to create</param>
    void EnsureDirectory(string path);

    /// <summary> enumerates files in one directory </summary>
    /// <param name="path">the directory path to scan</param>
    /// <param name="pattern">the file name pattern to match </param>
    /// <returns>matched file paths</returns>
    IReadOnlyList<string> EnumerateFiles(string path, string pattern);

    /// <summary> reads all bytes from a file </summary>
    /// <param name="path">the file path to read</param>
    /// <returns>the file contents</returns>
    byte[] ReadAllBytes(string path);

    /// <summary> reads a byte range from a file </summary>
    /// <param name="path">the file path to read</param>
    /// <param name="offset">the byte offset to start reading from</param>
    /// <param name="length">the number of bytes to read</param>
    /// <returns>the requested bytes</returns>
    byte[] ReadBytes(string path, long offset, int length);

    /// <summary> reads all text from a file </summary>
    /// <param name="path">the file path to read</param>
    /// <returns>the file contents</returns>
    string ReadAllText(string path);

    /// <summary> reads text after checking the opened file size, preventing writes until reading completes </summary>
    /// <param name="path">the file path to read</param>
    /// <param name="maximumBytes">the largest accepted file size in bytes</param>
    /// <returns>the file contents</returns>
    /// <exception cref="InvalidDataException">the opened file exceeds the size limit</exception>
    string ReadAllText(string path, long maximumBytes);

    /// <summary> gets the current file length </summary>
    /// <param name="path">the file path to inspect</param>
    /// <returns>the file length in bytes</returns>
    long GetFileLength(string path);

    /// <summary> writes bytes to a file with an atomic replace step </summary>
    /// <param name="path">the final file path</param>
    /// <param name="chunks">the byte ranges in file order</param>
    void WriteAllBytesAtomic(string path, IReadOnlyList<ReadOnlyMemory<byte>> chunks);

    /// <summary> writes text to a file with an atomic replace step </summary>
    /// <param name="path">the final file path</param>
    /// <param name="contents">the text to write</param>
    void WriteAllTextAtomic(string path, string contents);

    /// <summary> removes one file when it exists </summary>
    /// <param name="path"> the file path to remove </param>
    void DeleteFile(string path);

    /// <summary> removes one directory and all nested files when it exists </summary>
    /// <param name="path">the directory path to remove</param>
    void DeleteDirectoryRecursive(string path);
}

internal sealed class PluginFileSystem : IPluginFileSystem
{
    public bool FileExists(string path)
        => File.Exists(path);

    public bool DirectoryExists(string path)
        => Directory.Exists(path);

    public void EnsureDirectory(string path)
        => Directory.CreateDirectory(path);

    public IReadOnlyList<string> EnumerateFiles(string path, string pattern)
    {
        try
        {
            return Directory.EnumerateFiles(path, pattern, SearchOption.TopDirectoryOnly).ToList();
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
    }

    public byte[] ReadAllBytes(string path)
        => File.ReadAllBytes(path);

    public byte[] ReadBytes(string path, long offset, int length)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        stream.Position = offset;
        byte[] buffer = GC.AllocateUninitializedArray<byte>(length);
        stream.ReadExactly(buffer);
        return buffer;
    }

    public string ReadAllText(string path)
        => ReadAllText(path, long.MaxValue);

    public string ReadAllText(string path, long maximumBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maximumBytes);
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

        if (stream.Length > maximumBytes)
        {
            throw new InvalidDataException($"The file exceeds the {maximumBytes} byte limit.");
        }

        using StreamReader reader = new(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    public long GetFileLength(string path)
        => new FileInfo(path).Length;

    public void WriteAllBytesAtomic(string path, IReadOnlyList<ReadOnlyMemory<byte>> chunks)
    {
        WriteAtomic(path, chunks, static (stream, data) =>
        {
            foreach (ReadOnlyMemory<byte> chunk in data)
            {
                stream.Write(chunk.Span);
            }

            stream.Flush(flushToDisk: true);
        });
    }

    public void WriteAllTextAtomic(string path, string contents)
    {
        WriteAtomic(path, contents, static (stream, text) =>
        {
            using StreamWriter writer = new(stream, leaveOpen: true);
            writer.Write(text);
        });
    }

    public void DeleteFile(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    public void DeleteDirectoryRecursive(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }

    private static void WriteAtomic<T>(string path, T contents, Action<FileStream, T> write)
    {
        string fullPath = Path.GetFullPath(path);
        string directoryPath = Path.GetDirectoryName(fullPath) ?? fullPath;
        Directory.CreateDirectory(directoryPath);
        string tempPath = Path.Combine(directoryPath, $"{Guid.NewGuid():N}.tmp");
        FileStream stream = new(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.SequentialScan);

        try
        {
            write(stream, contents);
            stream.Dispose();
            File.Move(tempPath, fullPath, overwrite: true);
        }
        catch
        {
            try
            {
                try
                {
                    stream.Dispose();
                }
                finally
                {
                    File.Delete(tempPath);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // preserve the write or replacement failure if cleanup also fails
            }

            throw;
        }
    }
}
