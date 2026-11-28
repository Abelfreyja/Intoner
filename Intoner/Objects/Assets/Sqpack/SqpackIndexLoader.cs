using Intoner.Logging;
using Intoner.Objects.Assets.Cache;
using Microsoft.Extensions.Logging;

namespace Intoner.Objects.Assets;

/// <summary> loads the archive index for a discovery pass </summary>
internal interface ISqpackIndexLoader
{
    /// <summary> reads a fresh snapshot of the installed catalog archive indexes </summary>
    SqpackIndexSnapshot Load(CancellationToken cancellationToken = default);
}

internal sealed class SqpackIndexLoader(
    ILogger<SqpackIndexLoader> logger,
    IObjectAssetGameVersionService gameVersionService) : ISqpackIndexLoader
{
    public SqpackIndexSnapshot Load(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return SqpackIndexFileSystem.TryResolveSqpackRoot(out string sqpackRoot)
            ? LoadFromRoot(sqpackRoot, cancellationToken)
            : SqpackIndexSnapshot.Unavailable;
    }

    internal SqpackIndexSnapshot LoadFromRoot(string sqpackRoot, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string gameVersion = gameVersionService.GetCurrentGameVersion();
        ValueStopwatch stopwatch = ValueStopwatch.StartNew();
        IEnumerable<SqpackIndexFile> files = SqpackIndexFileSystem.EnumerateIndexFiles(sqpackRoot)
            .Select(path => ReadIndexFile(path, cancellationToken));
        SqpackIndexSnapshot snapshot = SqpackIndexSnapshot.FromFiles(gameVersion, files, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();

        if (snapshot.IsAvailable)
        {
            logger.LogInformation(
                "loaded sqpack index with {Index1Count} index1 entries, {Index2Count} index2 entries, and {NamedPathCount} named sqpack paths in {ElapsedMs}ms",
                snapshot.Index1Count,
                snapshot.Index2Count,
                snapshot.NamedPaths.Count,
                stopwatch.ElapsedMilliseconds);
        }

        return snapshot;
    }

    private static SqpackIndexFile ReadIndexFile(string indexFilePath, CancellationToken cancellationToken)
    {
        try
        {
            return SqpackIndexFile.Read(indexFilePath, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new IOException($"could not read sqpack index file {indexFilePath}", ex);
        }
    }
}
