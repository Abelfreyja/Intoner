using Intoner.Services.Loading;
using Microsoft.Extensions.Logging;

namespace Intoner.Objects.Assets;

internal sealed class CutsceneAssetDiscovery(IObjectAssetFiles files, ILogger logger)
{
    public bool Visit(IEnumerable<(uint RowId, string Path)>? rows, LoadProgress progress,
        Action<LayoutAssetSource, IReadOnlyList<string>> visit)
    {
        CancellationToken token = progress.CancellationToken;
        token.ThrowIfCancellationRequested();
        if (rows is null)
        {
            progress.Report(1d);
            return false;
        }

        OrderedDictionary<string, uint> sources = new(StringComparer.OrdinalIgnoreCase);
        foreach ((uint rowId, string path) in rows)
        {
            token.ThrowIfCancellationRequested();
            if (path.Length > 0)
            {
                sources.TryAdd(path, rowId);
            }
        }

        CutsceneAssetReferenceReader reader = new();
        int interval = LoadProgress.GetReportInterval(sources.Count);
        int visited = 0;
        bool complete = true;
        foreach ((string path, uint rowId) in sources)
        {
            token.ThrowIfCancellationRequested();
            IReadOnlyList<string>? references = null;
            try
            {
                complete &= files.VisitFile(path, file => references = reader.Read(file, token), token);
            }
            catch (Exception ex) when (ObjectAssetFileUtility.IsReadFailure(ex))
            {
                token.ThrowIfCancellationRequested();
                references = null;
                complete = false;
                logger.LogWarning(ex, "failed to read cutscene {Path}", path);
            }

            token.ThrowIfCancellationRequested();
            if (references is { Count: > 0 })
            {
                visit(new LayoutAssetSource(rowId, ObjectAssetCaptureSources.Cutscene, path), references);
            }

            progress.ReportItems(++visited, sources.Count, interval);
        }

        if (sources.Count == 0)
        {
            progress.Report(1d);
        }

        return complete;
    }
}
