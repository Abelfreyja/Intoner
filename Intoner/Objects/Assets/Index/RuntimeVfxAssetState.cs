using Intoner.Objects.Resources;

namespace Intoner.Objects.Assets;

internal readonly record struct VfxObservation(RuntimeVfxEvidence Evidence, bool SeenFromRuntime = false, VfxAnalysis? Analysis = null);

internal sealed class RuntimeVfxAssetState(ObjectResolvedPath path)
{
    public ObjectResolvedPath ResolvedPath { get; } = path;
    public string Path
        => ResolvedPath.Path;

    public ResolvedVfxPath? StaticDefinition { get; set; }
    public RuntimeVfxEvidence StaticObservedEvidence { get; set; }
    public RuntimeVfxEvidence RuntimeEvidence { get; set; }
    public bool SeenFromRuntime { get; set; }
    public VfxAnalysis? Analysis { get; set; }
    public VfxStandaloneReport? Report { get; set; }

    public RuntimeVfxEvidence SourceEvidence
        => Report?.SourceEvidence ?? (StaticObservedEvidence | RuntimeEvidence);

    public RuntimeVfxEvidence Evidence
        => Report?.CombinedEvidence ?? SourceEvidence;
}
