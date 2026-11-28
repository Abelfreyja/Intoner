using Intoner.Services.Configuration;
using System.Collections.Frozen;

namespace Intoner.Objects.Assets;

internal static class ObjectAssetCaptureSources
{
    public const string Cutscene = "cutscene";
    public const string TerritoryLayout = "territory layout";
    public const string ExportedSharedGroup = "exported shared group";
    public const string SharedGroup = "shared group";
    public const string NativeScene = "native scene";
    public const string NativeAsset = "native asset";
    public const string IndexedModel = "indexed model";
    public const string ObservedResource = "observed resource";
    public const string ObservedSharedGroup = "observed shared group";
    public const string SqpackCollision = "sqpack collision";
    public const string SqpackSharedGroup = "sqpack collision shared group";

    private static readonly FrozenSet<string> DiscoveryLabels = new[]
    {
        Cutscene, TerritoryLayout, ExportedSharedGroup, SharedGroup, NativeScene, NativeAsset,
        IndexedModel, ObservedResource, ObservedSharedGroup, SqpackCollision, SqpackSharedGroup,
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    public static string ForFurniture(ObjectHousingArea area)
        => area == ObjectHousingArea.Indoor ? "housing furniture" : "housing yard object";

    public static string? GetBgObjectSearchTerm(string term)
        => DiscoveryLabels.Contains(term) ? null : term;
}
