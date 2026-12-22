using Intoner.Objects.Assets;
using System.Numerics;

namespace Intoner.Objects.Catalog;

internal sealed class ObjectCatalogEntry(ObjectCatalogKind kind, string source, uint rowId, string name, string placementPath)
{
    private string? _sourceFileLabel;

    public ObjectCatalogKind Kind { get; } = kind;
    public string Source { get; } = source;
    public uint RowId { get; } = rowId;
    public string Name { get; } = name;
    public string PlacementPath { get; } = placementPath;
    public string SourceFileLabel => _sourceFileLabel ??= GetSourceFileLabel();
    public string Category => VfxInfo?.Category ?? string.Empty;
    internal string FilterLabel => Kind == ObjectCatalogKind.Vfx ? Category : Source;
    public ObjectCatalogFurnitureInfo? FurnitureInfo { get; init; }
    public ObjectCatalogBgObjectInfo? BgObjectInfo { get; init; }
    public ObjectCatalogVfxInfo? VfxInfo { get; init; }
    public bool PreviewModelDiscoveryComplete { get; init; } = true;
    public IReadOnlyList<string> AdditionalSearchTerms { get; init; } = [];

    internal IReadOnlyList<PreviewModelInfo>? CachedPreviewModels { get; private set; }
    public IReadOnlyList<PreviewModelInfo> PreviewModels
    {
        get => CachedPreviewModels ??= Kind == ObjectCatalogKind.BgObject && !string.IsNullOrWhiteSpace(PlacementPath)
            ? CreateBgObjectPreviewModels(PlacementPath) : [];
        init => CachedPreviewModels = value is { Count: > 0 } ? value : null;
    }

    internal static IReadOnlyList<PreviewModelInfo> CreateBgObjectPreviewModels(string path)
        => [new PreviewModelInfo(path, Matrix4x4.Identity)];

    internal ObjectCatalogEntry WithCompletedFurniturePreview(SharedGroupAssetInfo assets)
        => new(Kind, Source, RowId, Name, PlacementPath)
        {
            FurnitureInfo = FurnitureInfo,
            PreviewModels = assets.PreviewModels,
        };

    internal bool MatchesFilter(string label) => string.Equals(FilterLabel, label, StringComparison.OrdinalIgnoreCase);

    private string GetSourceFileLabel()
    {
        ReadOnlySpan<char> fileName = Path.GetFileName((BgObjectInfo?.SourcePath).AsSpan());
        return fileName.IsEmpty || Path.GetFileNameWithoutExtension(fileName).Equals(Name, StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : fileName.ToString();
    }
}
