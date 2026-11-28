namespace Intoner.Objects.Assets;

internal static class AvfxRewritePolicy
{
    public static bool CanRewriteForStandaloneSpawn(VfxAnalysis analysis)
    {
        if ((!analysis.HasBoundTimelineItems && !analysis.HasTimelineBinder)
         || !analysis.HasContent
         || analysis.HasModelSkinParticle
         || analysis.HasEndpointBinder
         || analysis.IsCameraSpace
         || analysis.UsesScreenLayer
         || analysis.UsesWaterLayer)
        {
            return false;
        }

        return !analysis.HasDamageCircleBinder;
    }
}
