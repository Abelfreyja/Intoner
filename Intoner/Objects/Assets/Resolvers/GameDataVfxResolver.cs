using Intoner.Services.Loading;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Penumbra.GameData.Files;
using LuminaAction = Lumina.Excel.Sheets.Action;

namespace Intoner.Objects.Assets;

internal sealed class GameDataVfxResolver(
    IObjectAssetGameData gameData,
    ResolvedVfxPaths paths,
    TmbVfxReferenceReader timelineReader,
    LoadProgress progress)
{
    private const string StatusEffectSource = "status effect";
    private const string ActionSource = "action effect";
    private const string ActionTimelineSource = "action timeline";
    private const string EmoteTimelineSource = "emote timeline";
    private const string GimmickTimelineSource = "gimmick timeline";
    private static readonly VfxTimelineSource IndexedTimeline = new(RuntimeVfxEvidence.None, [ActionTimelineSource]);
    private static readonly VfxTimelineSource AnimationTimeline = new(RuntimeVfxEvidence.None, ["animation timeline"]);
    private readonly EmoteAnimationSearch _emoteAnimations = new();

    private readonly CancellationToken _cancellationToken = progress.CancellationToken;
    private readonly VfxTimelineReferenceCache _timelineReferenceCache = new();
    private readonly HashSet<string> _timelineFolders = new(StringComparer.Ordinal);

    public bool Collect()
    {
        _cancellationToken.ThrowIfCancellationRequested();
        AssetSheetReader sheets = new(_cancellationToken);
        sheets.Visit(gameData.GetExcelSheet<LeveVfx>(), row => paths.TryMerge(row.Effect.ExtractText(),
            AssetPathSource.GameData, AssetPathContract.ParsedFileReference, ["leve effect", "LeveVfx", row.RowId.ToString()]));
        sheets.Visit(gameData.GetCurrentLanguageExcelSheet<Status>(), CollectStatus);
        progress.Report(0.05d);
        bool isComplete = true;
        sheets.Visit(gameData.GetCurrentLanguageExcelSheet<LuminaAction>(), row => isComplete &= CollectAction(row), progress.Slice(0.05d, 0.24d));
        progress.Report(0.24d);
        sheets.Visit(gameData.GetCurrentLanguageExcelSheet<Emote>(), row => isComplete &= CollectEmote(row));
        sheets.Visit(gameData.GetCurrentLanguageExcelSheet<ActionTimeline>(), row => isComplete &= CollectActionTimeline(row));
        progress.Report(0.30d);
        isComplete &= CollectIndexedTimelines();
        progress.Report(0.39d);
        isComplete &= CollectAnimationTimelines(progress.Slice(0.39d, 0.95d));
        _cancellationToken.ThrowIfCancellationRequested();
        return isComplete && sheets.IsComplete;
    }

    private void CollectStatus(Status row)
    {
        string rowName = row.Name.ExtractText();
        IReadOnlyList<string> rowSearchTerms = [StatusEffectSource, row.RowId.ToString(), rowName];

        CollectCommonEffect(
            row.HitEffect.ValueNullable?.Location.ValueNullable?.Location.ExtractText() ?? string.Empty,
            RuntimeVfxEvidence.Status, rowSearchTerms);

        var loopVfxs = row.VFX.ValueNullable?.VFX;
        if (loopVfxs is null)
        {
            return;
        }

        foreach (var loopVfx in loopVfxs)
        {
            CollectCommonEffect(
                loopVfx.ValueNullable?.Location.ExtractText() ?? string.Empty,
                RuntimeVfxEvidence.Status, rowSearchTerms);
        }
    }

    private bool CollectAction(LuminaAction row)
    {
        string rowName = row.Name.ExtractText();
        paths.SourceNames.RecordAction(row.Omen.RowId, rowName);
        paths.SourceNames.RecordAction(row.OmenAlt.RowId, rowName);
        IReadOnlyList<string> rowSearchTerms = [ActionSource, row.RowId.ToString()];

        CollectCommonEffect(
            row.VFX.ValueNullable?.VFX.ValueNullable?.Location.ExtractText() ?? string.Empty,
            RuntimeVfxEvidence.Action, rowSearchTerms, rowName);

        CollectCommonEffect(
            row.AnimationStart.ValueNullable?.VFX.ValueNullable?.Location.ExtractText() ?? string.Empty,
            RuntimeVfxEvidence.Action, rowSearchTerms, rowName);

        VfxTimelineSource source = new(RuntimeVfxEvidence.ActionTimeline, [.. rowSearchTerms, ActionTimelineSource], rowName);
        bool isComplete = true;
        foreach (string timelineKey in EnumerateActionTimelineKeys(row))
        {
            isComplete &= CollectTimelineReferences(timelineKey, source);
        }

        return isComplete;
    }

    private static IEnumerable<string> EnumerateActionTimelineKeys(LuminaAction row)
    {
        yield return row.AnimationStart.ValueNullable?.Name.ValueNullable?.Key.ToString() ?? string.Empty;
        yield return row.AnimationEnd.ValueNullable?.Key.ToString() ?? string.Empty;
        yield return row.ActionTimelineHit.ValueNullable?.Key.ToString() ?? string.Empty;
        yield return row.AnimationEnd.ValueNullable?.WeaponTimeline.ValueNullable?.File.ToString() ?? string.Empty;
    }

    private bool CollectEmote(Emote row)
    {
        EmoteSearchName emote = new(row.RowId, row.Name.ExtractText());
        VfxTimelineSource source = new(RuntimeVfxEvidence.EmoteTimeline, [EmoteTimelineSource, row.RowId.ToString()], Emotes: [emote]);

        bool isComplete = true;
        foreach (var timeline in row.ActionTimeline)
        {
            string key = timeline.ValueNullable?.Key.ToString() ?? string.Empty;
            _emoteAnimations.Add(key, emote);
            isComplete &= CollectTimelineReferences(key, source);
        }

        return isComplete;
    }

    private bool CollectActionTimeline(ActionTimeline row)
    {
        string key = row.Key.ToString();

        if (string.IsNullOrWhiteSpace(key))
        {
            return true;
        }

        bool isGimmick = key.Contains("gimmick", StringComparison.OrdinalIgnoreCase);
        return CollectTimelineReferences(key, new(
            isGimmick ? RuntimeVfxEvidence.GimmickTimeline : RuntimeVfxEvidence.ActionTimeline,
            [isGimmick ? GimmickTimelineSource : ActionTimelineSource, row.RowId.ToString(), key]));
    }

    private bool CollectIndexedTimelines()
    {
        ExcelSheet<ModelChara>? models = gameData.GetExcelSheet<ModelChara>();

        if (models is not null)
        {
            foreach (string folder in GameDataAssetPathUtility.EnumerateActorTimelineFolders(models, _cancellationToken))
            {
                _cancellationToken.ThrowIfCancellationRequested();
                _timelineFolders.Add(folder);
            }
        }

        bool complete = gameData.VisitFilesInFolders(_timelineFolders, _timelineReferenceCache.LoadedPaths,
            TmbFile.TmbEntry.MagicTMLB, CollectIndexedTimeline, _cancellationToken, MergeExcludedTimeline);
        return complete && models is not null;
    }

    private bool CollectAnimationTimelines(LoadProgress progress)
    {
        AssetDependencyPaths folders = AnimationAssetPathResolver.ResolveFolders(
            gameData, paths.Index, _timelineFolders, _cancellationToken);
        _emoteAnimations.BindFolders(folders.Paths);
        progress.Report(0.35d);
        PapTimelineReader.TimelineVisitor unnamed = (data, _) => CollectTimeline(data, AnimationTimeline);
        bool complete = gameData.VisitFileStreamsInFolders(folders.Paths, PapTimelineReader.Magic,
            PapTimelineReader.HeaderSize, VisitAnimation, progress.Slice(0.35d, 1d));
        return complete && folders.IsComplete;

        bool VisitAnimation(ReadOnlySpan<SqpackIndex1EntryKey> aliases, Stream file)
        {
            try
            {
                PapTimelineReader.TimelineVisitor visitor = unnamed;
                if (_emoteAnimations.Find(aliases) is { } emotes)
                {
                    VfxTimelineSource named = AnimationTimeline with { Emotes = emotes };
                    visitor = (data, clipCount) => CollectTimeline(data, clipCount == 1 ? named : AnimationTimeline);
                }

                return PapTimelineReader.Read(file, visitor, _cancellationToken);
            }
            catch (Exception ex) when (ObjectAssetFileUtility.IsReadFailure(ex) || ex is ArgumentOutOfRangeException)
            {
                return false;
            }
        }
    }

    private bool CollectIndexedTimeline(ReadOnlySpan<SqpackIndex1EntryKey> _, ReadOnlySpan<byte> data)
        => CollectTimeline(data, IndexedTimeline);

    private void MergeExcludedTimeline(string path)
        => paths.MergeTimelinePaths(_timelineReferenceCache.GetLoadedReferences(path),
            IndexedTimeline, _cancellationToken);

    private bool CollectTimeline(ReadOnlySpan<byte> data, VfxTimelineSource source)
        => timelineReader.TryCollectReferences(data, out TmbVfxReferenceCollection collection, _cancellationToken)
        && paths.MergeTimelinePaths(collection, source, _cancellationToken);

    private void CollectCommonEffect(string effectName, RuntimeVfxEvidence evidence, IReadOnlyList<string> searchTerms, string? actionName = null)
    {
        if (GameDataAssetPathUtility.TryBuildCommonEffectVfxPath(effectName, out string path))
        {
            paths.TryMerge(path, AssetPathSource.GameData, AssetPathContract.SheetConvention, searchTerms,
                evidence: evidence)?.AddActionName(actionName);
        }
    }

    private bool CollectTimelineReferences(string timelineKey, VfxTimelineSource source)
    {
        _cancellationToken.ThrowIfCancellationRequested();

        if (!GameDataAssetPathUtility.TryBuildActionTimelinePath(timelineKey, out string timelinePath))
        {
            return true;
        }

        _timelineFolders.Add(timelinePath[..timelinePath.LastIndexOf('/')]);
        TmbVfxReferenceCollection collection = _timelineReferenceCache.Get(timelineReader, timelinePath, _cancellationToken);
        return paths.MergeTimelinePaths(collection, source with { SearchTerms = [.. source.SearchTerms, timelinePath] }, _cancellationToken);
    }
}
