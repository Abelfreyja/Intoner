using Intoner.Objects.Utils;

namespace Intoner.Objects.Assets;

[Flags]
internal enum RuntimeVfxEvidence : uint
{
    None                       = 0,
    Omen                       = 1u << 0,
    LayoutAutoplay             = 1u << 1,
    ResourceLoad               = 1u << 2,
    StaticCreate               = 1u << 3,
    ActorCreate                = 1u << 4,
    TriggerReferenced          = 1u << 5,
    TriggerUsed                = 1u << 6,
    Binder                     = 1u << 7,
    TimelineBinder             = 1u << 8,
    SchedulerTrigger           = 1u << 9,
    Renderable                 = 1u << 10,
    Common                     = 1u << 11,
    Channeling                 = 1u << 12,
    Lockon                     = 1u << 13,
    Event                      = 1u << 14,
    Equipment                  = 1u << 15,
    Weapon                     = 1u << 16,
    Monster                    = 1u << 17,
    DemiHuman                  = 1u << 18,
    Accessory                  = 1u << 19,
    AsyncTimelineReferenced    = 1u << 20,
    LoVM                       = 1u << 21,
    Status                     = 1u << 22,
    Action                     = 1u << 23,
    ActionTimeline             = 1u << 24,
    EmoteTimeline              = 1u << 25,
    GimmickTimeline            = 1u << 26,
    LayoutTimeline             = 1u << 27,
    Glasses                    = 1u << 28,
    LayoutInstance             = 1u << 29,
    TimelineReferenced         = 1u << 30,
    StandaloneRewriteCandidate = 1u << 31,
}

internal sealed record ResolvedVfxPath(
    string Path,
    KnownVfxFamily Family,
    RuntimeVfxEvidence Evidence,
    AssetPathSource Sources,
    AssetPathContract Contracts,
    IReadOnlyList<string> SearchTerms,
    VfxAnalysis? Analysis = null,
    VfxTimelineContext TimelineContext = VfxTimelineContext.None)
{
    public IReadOnlyList<string> ActionNames { get; init; } = [];

    public ResolvedVfxPath WithSearchName(string? name)
        => string.IsNullOrWhiteSpace(name) || SearchTerms.Contains(name, StringComparer.OrdinalIgnoreCase)
            ? this : this with { SearchTerms = SearchTermUtility.MergeTerms(SearchTerms, [name]) };
}

internal sealed class ResolvedVfxPathAccumulator(string path, int capacity)
{
    private readonly HashSet<string> _searchTerms = new(capacity, StringComparer.OrdinalIgnoreCase);
    private DistinctStringSet _actionNames = new();
    private KnownVfxFamily _family;
    private RuntimeVfxEvidence _evidence;
    private AssetPathSource _sources;
    private AssetPathContract _contracts;
    private VfxTimelineContext _timelineContext;
    private bool _hasClassifiedPath;

    public string Path { get; } = path;
    public AssetPathSource Sources => _sources;
    public VfxAnalysis? Analysis { get; set; }

    public void AddFamilyFromPath()
    {
        if (!_hasClassifiedPath)
        {
            _family |= VfxPathClassifier.GetFamily(Path);
            _hasClassifiedPath = true;
        }
    }

    public void AddSearchTerm(string term)
        => _ = SearchTermUtility.AddTerm(_searchTerms, term);

    public void AddSearchTerms(IEnumerable<string> searchTerms)
        => _ = SearchTermUtility.AddTerms(_searchTerms, searchTerms);

    public void AddSharedGroupAutoplay()
    {
        _evidence |= RuntimeVfxEvidence.LayoutAutoplay;
        _ = SearchTermUtility.AddTerm(_searchTerms, "shared group autoplay");
    }

    public void AddTimelineMetadata(VfxTimelineContext context, string? actionName)
    {
        _timelineContext |= context;
        AddActionName(actionName);
    }

    public void AddActionName(string? name)
        => _actionNames.Add(name?.Trim());

    public ResolvedVfxPath ToResolvedVfxPath()
    {
        string[] actionNames = _actionNames.ToSortedArray();
        return new(Path, _family, _evidence, _sources, _contracts,
            DistinctStringSet.ToSortedArray(_searchTerms, actionNames), Analysis, _timelineContext)
        { ActionNames = actionNames };
    }

    public void Merge(KnownVfxFamily family, RuntimeVfxEvidence evidence, AssetPathSource sources, AssetPathContract contracts,
        IEnumerable<string> searchTerms)
    {
        _family |= family;
        _evidence |= evidence;
        _sources |= sources;
        _contracts |= contracts;
        AddSearchTerms(searchTerms);
    }

    public void Merge(ResolvedVfxPath path, IReadOnlyList<string>? extraSearchTerms)
    {
        Merge(path.Family, path.Evidence, path.Sources, path.Contracts, path.SearchTerms);
        Analysis ??= path.Analysis;
        _timelineContext |= path.TimelineContext;
        for (int index = 0; index < path.ActionNames.Count; ++index)
        {
            AddActionName(path.ActionNames[index]);
        }

        if (extraSearchTerms is not null)
        {
            AddSearchTerms(extraSearchTerms);
        }
    }
}

internal static class RuntimeVfxEvidenceExtensions
{
    public static RuntimeVfxEvidence WithoutAnalysisFlags(this RuntimeVfxEvidence evidence)
        => evidence & ~(
            RuntimeVfxEvidence.Binder
          | RuntimeVfxEvidence.TimelineBinder
          | RuntimeVfxEvidence.SchedulerTrigger
          | RuntimeVfxEvidence.Renderable
          | RuntimeVfxEvidence.StandaloneRewriteCandidate);

    public static bool HasAny(this RuntimeVfxEvidence value, RuntimeVfxEvidence flags)
        => (value & flags) != RuntimeVfxEvidence.None;

    public static bool HasAll(this RuntimeVfxEvidence value, RuntimeVfxEvidence flags)
        => (value & flags) == flags;
}
