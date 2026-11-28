using System.Runtime.InteropServices;

namespace Intoner.Objects.Assets;

[StructLayout(LayoutKind.Auto)]
internal readonly record struct TmbVfxReference(
    string Path,
    RuntimeVfxEvidence Evidence,
    VfxTimelineContext ContextFlags);

[StructLayout(LayoutKind.Auto)]
internal readonly record struct TmbVfxReferenceCollection(
    IReadOnlyList<TmbVfxReference> References,
    bool IsComplete);

[StructLayout(LayoutKind.Auto)]
internal readonly record struct VfxTimelineSource(
    RuntimeVfxEvidence Evidence,
    IReadOnlyList<string> SearchTerms,
    string? ActionName = null,
    IReadOnlyList<EmoteSearchName>? Emotes = null);

[Flags]
internal enum VfxTimelineContext : byte
{
    None                 = 0,
    NestedTimeline       = 1 << 0,
    AnimationReferenced  = 1 << 1,
    SoundReferenced      = 1 << 2,
    NonDefaultBindPoints = 1 << 3,
}

internal readonly record struct VfxTimelineReferenceInfo(
    RuntimeVfxEvidence Evidence,
    VfxTimelineContext Context)
{
    public static VfxTimelineReferenceInfo None { get; } = new(RuntimeVfxEvidence.None, VfxTimelineContext.None);

    public RuntimeVfxEvidence NormalizedEvidence
        => Evidence & (
            RuntimeVfxEvidence.TimelineReferenced
          | RuntimeVfxEvidence.TriggerReferenced
          | RuntimeVfxEvidence.AsyncTimelineReferenced);

    public bool HasEvidence
        => NormalizedEvidence != RuntimeVfxEvidence.None;

    public VfxTimelineReferenceInfo Merge(VfxTimelineReferenceInfo other)
        => new(NormalizedEvidence | other.NormalizedEvidence, Context | other.Context);
}

internal static class VfxTimelineContextExtensions
{
    public static bool HasAny(this VfxTimelineContext value, VfxTimelineContext flags)
        => (value & flags) != VfxTimelineContext.None;
}
