namespace Intoner.Objects.Assets;

internal enum ObservationApplyResult
{
    None = 0,
    MetadataChanged = 1,
    ProjectionChanged = 2,
}

internal static class ObservationApplyResultExtensions
{
    public static ObservationApplyResult Combine(this ObservationApplyResult current, ObservationApplyResult next)
        => current >= next ? current : next;
}
