using Intoner.Services.Loading;

namespace Intoner.Objects.Assets;

internal sealed class StaticVfxDiscovery(IObjectAssetGameData gameData, RootExlVfxFamilyResolver rootExl)
{
    private const double GameDataVfxMilliseconds = 5000d;
    private const double VfxFamiliesMilliseconds = 1000d;
    private const double IndexedVfxMilliseconds = 1000d;
    private const double VfxAnalysisMilliseconds = 5500d;
    internal const double EstimatedMilliseconds = GameDataVfxMilliseconds + VfxFamiliesMilliseconds + IndexedVfxMilliseconds + VfxAnalysisMilliseconds;

    public ResolvedVfxDiscoverySnapshot Resolve(ResolvedVfxPaths paths, bool layoutVfxComplete,
        TmbVfxReferenceReader timelineReader, LoadProgress progress)
    {
        LoadProgressPlan plan = progress.CreatePlan(EstimatedMilliseconds);
        (ResolvedVfxPath[] assets, bool complete) = CollectSources(paths, layoutVfxComplete, timelineReader, plan);
        Analyze(assets, plan.Next(VfxAnalysisMilliseconds));
        return new(assets, complete);
    }

    private (ResolvedVfxPath[], bool) CollectSources(ResolvedVfxPaths paths, bool layoutVfxComplete,
        TmbVfxReferenceReader timelineReader, LoadProgressPlan plan)
    {
        LoadProgress gameDataProgress = plan.Next(GameDataVfxMilliseconds);
        CancellationToken cancellationToken = gameDataProgress.CancellationToken;
        bool gameDataComplete = new GameDataVfxResolver(gameData, paths, timelineReader, gameDataProgress).Collect();
        bool complete = gameDataComplete && layoutVfxComplete;
        gameDataProgress.Report(1d);

        complete &= rootExl.Collect(paths, cancellationToken);
        complete &= new NativeVfxFamilyResolver(gameData, paths, cancellationToken).Collect();
        plan.Next(VfxFamiliesMilliseconds).Report(1d);

        complete &= IndexedVfxPathResolver.Collect(paths, gameData, cancellationToken);
        plan.Next(IndexedVfxMilliseconds).Report(1d);
        ResolvedVfxPath[] assets = paths.BuildSnapshot(includeRelatedEmotes: gameDataComplete, cancellationToken);
        return (assets, complete && paths.Index.IsAvailable);
    }

    private void Analyze(ResolvedVfxPath[] resolvedVfxPaths, LoadProgress progress)
    {
        CancellationToken cancellationToken = progress.CancellationToken;
        cancellationToken.ThrowIfCancellationRequested();

        int analysisCount = resolvedVfxPaths.Count(static asset => asset.Analysis is null);
        progress.ReportItems(0, analysisCount);

        if (analysisCount == 0)
        {
            return;
        }

        int reportInterval = LoadProgress.GetReportInterval(analysisCount);
        Lock? reportLock = progress.IsReported ? new() : null;
        int completed = 0;
        int lastReported = 0;
        Parallel.For(0, resolvedVfxPaths.Length, new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Min(2, Environment.ProcessorCount),
            CancellationToken = cancellationToken,
            TaskScheduler = TaskScheduler.Default,
        }, i =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            ResolvedVfxPath resolvedVfxPath = resolvedVfxPaths[i];

            if (resolvedVfxPath.Analysis is not null)
            {
                return;
            }

            if (VfxAssetAnalyzer.TryAnalyzeAvfx(gameData, resolvedVfxPath.Path, out VfxAnalysis analysis, cancellationToken))
            {
                resolvedVfxPaths[i] = resolvedVfxPath with { Analysis = analysis };
            }

            if (reportLock is null)
            {
                return;
            }

            int count = Interlocked.Increment(ref completed);

            if (count < analysisCount && count % reportInterval == 0)
            {
                lock (reportLock)
                {
                    if (count > lastReported)
                    {
                        lastReported = count;
                        progress.Report(count / (double)analysisCount);
                    }
                }
            }
        });

        cancellationToken.ThrowIfCancellationRequested();
        progress.Report(1d);
    }
}
