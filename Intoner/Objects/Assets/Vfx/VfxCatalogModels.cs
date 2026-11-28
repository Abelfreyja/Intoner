using Intoner.Objects.Utils;

namespace Intoner.Objects.Assets;

internal readonly record struct RuntimeVfxAsset(
    string Path,
    IReadOnlyList<string> SearchTerms,
    VfxLoopFacts LoopFacts)
{
    public IReadOnlyList<string> ActionNames { get; init; } = [];
}

internal static class VfxCatalogSearchTerms
{
    private readonly record struct LabelRule(KnownVfxFamily Family, string Label);

    private static readonly LabelRule[] LabelRules =
    [
        new(KnownVfxFamily.Omen, "omen"),
        new(KnownVfxFamily.Channeling, "channeling"),
        new(KnownVfxFamily.Lockon, "lockon"),
        new(KnownVfxFamily.GroupPose, "grouppose vfx"),
        new(KnownVfxFamily.Event, "event vfx"),
        new(KnownVfxFamily.LoVM, "lovm effect"),
    ];

    private static readonly KnownVfxFamily LabeledFamilies = LabelRules.Aggregate(KnownVfxFamily.None, (mask, rule) => mask | rule.Family);

    public static IReadOnlyList<string> Build(
        KnownVfxFamily familyHint,
        VfxLoopFacts loopFacts,
        IReadOnlyList<string> knownSearchTerms)
    {
        if (!familyHint.HasAny(LabeledFamilies) && !loopFacts.IsPermanent)
        {
            return knownSearchTerms;
        }

        using var lease = SearchTermUtility.RentSet(out HashSet<string> searchTerms);
        _ = SearchTermUtility.AddTerms(searchTerms, knownSearchTerms);
        foreach (LabelRule rule in LabelRules.AsSpan())
        {
            if (familyHint.HasAny(rule.Family))
            {
                searchTerms.Add(rule.Label);
            }
        }

        if (loopFacts.IsPermanent)
        {
            searchTerms.Add("permanent loop");
        }

        return searchTerms.Count == knownSearchTerms.Count ? knownSearchTerms : DistinctStringSet.ToSortedArray(searchTerms);
    }
}

/// <summary> describes classification for one vfx path </summary>
internal sealed record VfxStandaloneReport(
    string Path,
    KnownVfxFamily FamilyHint,
    AssetPathContract PathContracts,
    RuntimeVfxEvidence SourceEvidence,
    RuntimeVfxEvidence CombinedEvidence,
    VfxTimelineReferenceInfo TimelineReference,
    VfxAnalysis Analysis,
    IReadOnlyList<string> SearchTerms,
    VfxStandaloneSupportClass SupportClass,
    bool SeenFromRuntime)
{
    public IReadOnlyList<string> ActionNames { get; init; } = [];

    public bool IsSupportedStandalone
        => SupportClass == VfxStandaloneSupportClass.SupportedStandalone;

    public static bool HasSameClassification(VfxStandaloneReport? left, VfxStandaloneReport? right)
        => ReferenceEquals(left, right)
        || (left is not null && right is not null
            && left.PathContracts == right.PathContracts
            && left.FamilyHint == right.FamilyHint
            && left.SupportClass == right.SupportClass
            && HasSameCatalogData(left, right));

    public static bool HasSameProjection(VfxStandaloneReport? left, VfxStandaloneReport? right)
    {
        if (left is not { IsSupportedStandalone: true })
        {
            return right?.IsSupportedStandalone != true
                && (left is null || right is null || HasSamePath(left, right));
        }

        return right is { IsSupportedStandalone: true }
            && HasSameCatalogData(left, right)
            && left.Analysis.LoopFacts == right.Analysis.LoopFacts;
    }

    private static bool HasSameCatalogData(VfxStandaloneReport left, VfxStandaloneReport right)
        => HasSamePath(left, right)
        && (ReferenceEquals(left.ActionNames, right.ActionNames) || left.ActionNames.SequenceEqual(right.ActionNames, StringComparer.OrdinalIgnoreCase))
        && left.SearchTerms.SequenceEqual(right.SearchTerms, StringComparer.OrdinalIgnoreCase);

    private static bool HasSamePath(VfxStandaloneReport left, VfxStandaloneReport right)
        => string.Equals(left.Path, right.Path, StringComparison.OrdinalIgnoreCase);
}
