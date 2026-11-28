using System.Runtime.InteropServices;

namespace Intoner.Objects.Assets;

internal enum VfxStandaloneSupportClass
{
    Unknown,
    SupportedStandalone,
    ContextRequired,
    Unsupported,
}

[StructLayout(LayoutKind.Auto)]
internal readonly record struct VfxStandalonePolicyResult(
    VfxStandaloneSupportClass SupportClass,
    RuntimeVfxEvidence AnalysisEvidence);

internal static class VfxStandalonePolicy
{
    [Flags]
    private enum ContextClue
    {
        None                         = 0,
        Binder                       = 1 << 0,
        TimelineBinder               = 1 << 1,
        CameraBinder                 = 1 << 2,
        EndpointBinder               = 1 << 3,
        TargetBindPoint              = 1 << 4,
        OriginBinder                 = 1 << 5,
        FitGroundBinder              = 1 << 6,
        DamageCircleBinder           = 1 << 7,
        FitGround                    = 1 << 8,
        CameraSpace                  = 1 << 9,
        AllStopOnHide                = 1 << 10,
        AsyncTimelineReference       = 1 << 11,
        ScreenLayer                  = 1 << 12,
        WaterLayer                   = 1 << 13,
        TriggerWithoutScheduledItems = 1 << 14,
        TriggeredTimelineReference   = 1 << 16,
    }

    private const RuntimeVfxEvidence StrongContextEvidence =
        RuntimeVfxEvidence.ActorCreate
      | RuntimeVfxEvidence.TriggerUsed
      | RuntimeVfxEvidence.Status;

    private const ContextClue ContextRequiredClues =
        ContextClue.TargetBindPoint
      | ContextClue.EndpointBinder
      | ContextClue.DamageCircleBinder
      | ContextClue.AsyncTimelineReference
      | ContextClue.TriggeredTimelineReference
      | ContextClue.TriggerWithoutScheduledItems;

    private const ContextClue BlockingUnknownClues =
        ContextClue.Binder
      | ContextClue.TimelineBinder
      | ContextClue.CameraBinder
      | ContextClue.OriginBinder
      | ContextClue.FitGroundBinder
      | ContextClue.CameraSpace
      | ContextClue.ScreenLayer
      | ContextClue.WaterLayer;

    public static VfxStandalonePolicyResult Evaluate(
        VfxAnalysis analysis,
        KnownVfxFamily familyHint,
        RuntimeVfxEvidence sourceEvidence,
        AssetPathContract pathContracts)
    {
        bool canRewriteForStandaloneSpawn = AvfxRewritePolicy.CanRewriteForStandaloneSpawn(analysis);
        RuntimeVfxEvidence analysisEvidence = GetAnalysisEvidence(analysis, canRewriteForStandaloneSpawn);
        VfxStandaloneSupportClass supportClass = DetermineSupportClass(
            analysis,
            familyHint,
            sourceEvidence,
            pathContracts,
            canRewriteForStandaloneSpawn);

        return new VfxStandalonePolicyResult(
            supportClass,
            analysisEvidence);
    }

    private static RuntimeVfxEvidence GetAnalysisEvidence(VfxAnalysis analysis, bool canRewriteForStandaloneSpawn)
    {
        RuntimeVfxEvidence analysisEvidence = RuntimeVfxEvidence.None;
        if (analysis.HasRenderableContent)
        {
            analysisEvidence |= RuntimeVfxEvidence.Renderable;
        }

        if (analysis.HasBinder)
        {
            analysisEvidence |= RuntimeVfxEvidence.Binder;
        }

        if (analysis.HasTimelineBinder)
        {
            analysisEvidence |= RuntimeVfxEvidence.TimelineBinder;
        }

        if (analysis.SchedulerTriggerCount > 0)
        {
            analysisEvidence |= RuntimeVfxEvidence.SchedulerTrigger;
        }

        if (canRewriteForStandaloneSpawn)
        {
            analysisEvidence |= RuntimeVfxEvidence.StandaloneRewriteCandidate;
        }

        return analysisEvidence;
    }

    private static VfxStandaloneSupportClass DetermineSupportClass(
        VfxAnalysis analysis,
        KnownVfxFamily familyHint,
        RuntimeVfxEvidence sourceEvidence,
        AssetPathContract pathContracts,
        bool canRewriteForStandaloneSpawn)
    {
        bool isUnsupported = IsUnsupported(analysis, canRewriteForStandaloneSpawn);
        ContextClue contextClues = GetContextClues(analysis, sourceEvidence);

        if (canRewriteForStandaloneSpawn)
        {
            contextClues &= ~(ContextClue.Binder | ContextClue.TimelineBinder | ContextClue.OriginBinder
                            | ContextClue.TargetBindPoint | ContextClue.CameraBinder | ContextClue.FitGroundBinder);
        }

        bool hasUnknownSource = !sourceEvidence.HasAny(RuntimeVfxEvidence.StaticCreate)
                             && IsSheetConventionOnly(pathContracts);

        bool hasDetachedRuntimeSignal = sourceEvidence.HasAny(RuntimeVfxEvidence.StaticCreate);
        bool hasContextRequiredClues = HasAny(contextClues, ContextRequiredClues);
        bool hasStrongContextEvidence = !hasDetachedRuntimeSignal
                                     && !canRewriteForStandaloneSpawn
                                     && sourceEvidence.HasAny(StrongContextEvidence);
        bool hasBlockingUnknownClues = HasAny(contextClues, BlockingUnknownClues);
        bool isKnownGroupPoseScreenEffect = IsKnownGroupPoseScreenEffect(
            analysis,
            familyHint,
            sourceEvidence,
            pathContracts,
            contextClues);
        bool isValidatedOmenFitGround =
            !hasDetachedRuntimeSignal
         && !hasUnknownSource
         && IsValidatedOmenFitGround(
                analysis,
                sourceEvidence,
                pathContracts);

        if (isKnownGroupPoseScreenEffect)
        {
            return VfxStandaloneSupportClass.SupportedStandalone;
        }

        if (isUnsupported)
        {
            return VfxStandaloneSupportClass.Unsupported;
        }

        if (hasContextRequiredClues
         || hasStrongContextEvidence)
        {
            return VfxStandaloneSupportClass.ContextRequired;
        }

        if (isValidatedOmenFitGround)
        {
            return VfxStandaloneSupportClass.SupportedStandalone;
        }

        if (!hasDetachedRuntimeSignal && (hasUnknownSource || hasBlockingUnknownClues))
        {
            return VfxStandaloneSupportClass.Unknown;
        }

        return VfxStandaloneSupportClass.SupportedStandalone;
    }

    private static bool IsUnsupported(VfxAnalysis analysis, bool canRewriteForStandaloneSpawn)
    {
        bool endpointContextRequired = analysis.HasEndpointBinder;
        return !analysis.HasRenderableContent
            || analysis.HasModelSkinParticle
            || (!canRewriteForStandaloneSpawn
             && !endpointContextRequired
             && (analysis.HasByNameBinder
              || analysis.HasExplicitBindPointId
              || analysis.HasTargetOriginBinder));
    }

    private static ContextClue GetContextClues(
        VfxAnalysis analysis,
        RuntimeVfxEvidence sourceEvidence)
        => FlagIf(analysis.HasBinder, ContextClue.Binder)
         | FlagIf(analysis.HasTimelineBinder, ContextClue.TimelineBinder)
         | FlagIf(analysis.HasCameraBinder, ContextClue.CameraBinder)
         | FlagIf(analysis.HasEndpointBinder, ContextClue.EndpointBinder)
         | FlagIf(analysis.HasTargetBindPoint, ContextClue.TargetBindPoint)
         | FlagIf(analysis.HasCasterOriginBinder, ContextClue.OriginBinder)
         | FlagIf(analysis.HasFitGroundBinder, ContextClue.FitGroundBinder)
         | FlagIf(analysis.HasDamageCircleBinder, ContextClue.DamageCircleBinder)
         | FlagIf(analysis.IsFitGround, ContextClue.FitGround)
         | FlagIf(analysis.IsCameraSpace, ContextClue.CameraSpace)
         | FlagIf(analysis.IsAllStopOnHide, ContextClue.AllStopOnHide)
         | FlagIf(analysis.UsesScreenLayer, ContextClue.ScreenLayer)
         | FlagIf(analysis.UsesWaterLayer, ContextClue.WaterLayer)
         | FlagIf(analysis.HasTriggerWithoutScheduledItems, ContextClue.TriggerWithoutScheduledItems)
         | FlagIf(sourceEvidence.HasAny(RuntimeVfxEvidence.TriggerReferenced), ContextClue.TriggeredTimelineReference)
         | FlagIf(sourceEvidence.HasAny(RuntimeVfxEvidence.AsyncTimelineReferenced), ContextClue.AsyncTimelineReference);

    private static bool IsSheetConventionOnly(AssetPathContract pathContracts)
        => pathContracts.HasAny(AssetPathContract.SheetConvention)
         && (pathContracts & ~AssetPathContract.SheetConvention) == AssetPathContract.None;

    private static bool IsKnownGroupPoseScreenEffect(
        VfxAnalysis analysis,
        KnownVfxFamily familyHint,
        RuntimeVfxEvidence sourceEvidence,
        AssetPathContract pathContracts,
        ContextClue contextClues)
        => familyHint.HasAll(KnownVfxFamily.GroupPose)
        && sourceEvidence.HasAll(RuntimeVfxEvidence.Event)
        && pathContracts.HasAll(AssetPathContract.DeterministicBuilder)
        && analysis.HasRenderableContent
        && analysis.UsesScreenLayer
        && !analysis.HasModelSkinParticle
        && analysis.BinderCount == 1
        && analysis.BinderFacts.TimelineCount == 0
        && analysis.BinderFacts.Types == VfxBinderTypes.Camera
        && analysis.BinderFacts.PropertyFlags == VfxBinderProperties.CasterOrigin
        && !sourceEvidence.HasAny(StrongContextEvidence)
        && (contextClues & ~(ContextClue.Binder
                          | ContextClue.CameraBinder
                          | ContextClue.OriginBinder
                          | ContextClue.ScreenLayer)) == ContextClue.None;

    private static bool IsValidatedOmenFitGround(
        VfxAnalysis analysis,
        RuntimeVfxEvidence sourceEvidence,
        AssetPathContract pathContracts)
        => sourceEvidence.HasAll(RuntimeVfxEvidence.Omen)
        && pathContracts.HasAll(AssetPathContract.DeterministicBuilder)
        && analysis.BinderCount == 1
        && analysis.BinderFacts.TimelineCount == 0
        && !analysis.BinderFacts.Types.HasAny(VfxBinderTypes.Camera)
        && analysis.BinderFacts.PropertyFlags.HasAll(VfxBinderProperties.CasterFitGround)
        && !analysis.HasTargetBindPoint
        && !analysis.HasDamageCircleBinder
        && !analysis.HasByNameBinder
        && !analysis.HasExplicitBindPointId;

    private static ContextClue FlagIf(bool condition, ContextClue flag)
        => condition ? flag : ContextClue.None;

    private static bool HasAny(ContextClue value, ContextClue flags)
        => (value & flags) != ContextClue.None;
}
