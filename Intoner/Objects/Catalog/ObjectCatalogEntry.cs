using Intoner.Objects.Assets;
using Intoner.Objects.Utils;
using System.Numerics;

namespace Intoner.Objects.Catalog;

internal sealed class ObjectCatalogEntry(ObjectCatalogKind kind, string source, uint rowId, string name, string placementPath)
{
    private IReadOnlyList<PreviewModelInfo>? _previewModels;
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

    public IReadOnlyList<PreviewModelInfo> PreviewModels
    {
        get => _previewModels ??= Kind == ObjectCatalogKind.BgObject && !string.IsNullOrWhiteSpace(PlacementPath)
            ? CreateBgObjectPreviewModels(PlacementPath) : [];
        init => _previewModels = value is { Count: > 0 } ? value : null;
    }

    internal static IReadOnlyList<PreviewModelInfo> CreateBgObjectPreviewModels(string path)
        => [new PreviewModelInfo(path, Matrix4x4.Identity)];

    internal ObjectCatalogEntry WithCompletedFurniturePreview(SharedGroupAssetInfo assets)
        => new(Kind, Source, RowId, Name, PlacementPath)
        {
            FurnitureInfo = FurnitureInfo,
            PreviewModels = assets.PreviewModels,
        };

    internal void AddSearchTerms(HashSet<string> terms)
    {
        if (Kind == ObjectCatalogKind.Furniture)
        {
            FurnitureInfo?.AddSearchTerms(terms);
            return;
        }

        ObjectCatalogSearchFields.AddFileName(terms, PlacementPath);

        if (_previewModels is { } models)
        {
            for (int i = 0; i < models.Count; ++i)
            {
                ObjectCatalogSearchFields.AddFileName(terms, models[i].ModelPath);
            }
        }

        ObjectCatalogSearchFields.AddContext(terms, this);
        _ = SearchTermUtility.AddTerm(terms, Name);
        _ = SearchTermUtility.AddTerm(terms, Category);

        if (Kind == ObjectCatalogKind.BgObject && RowId != 0)
        {
            _ = SearchTermUtility.AddTerm(terms, RowId);
        }

        BgObjectInfo?.AddSearchTerms(terms);
    }

    internal void AddReferencedPaths(HashSet<string> paths)
    {
        Add(BgObjectInfo?.SourcePath);
        if (_previewModels is { } models)
        {
            for (int i = 0; i < models.Count; ++i)
            {
                Add(models[i].ModelPath);
            }
        }

        for (int i = 0; i < AdditionalSearchTerms.Count; ++i)
        {
            Add(AdditionalSearchTerms[i]);
        }

        paths.Remove(PlacementPath);

        void Add(string? path)
        {
            if (path is not null && ObjectCatalogSearchQuery.IsPath(path))
            {
                paths.Add(path);
            }
        }
    }

    internal bool MatchesFilter(string label) => string.Equals(FilterLabel, label, StringComparison.OrdinalIgnoreCase);

    private string GetSourceFileLabel()
    {
        ReadOnlySpan<char> fileName = Path.GetFileName((BgObjectInfo?.SourcePath).AsSpan());
        return fileName.IsEmpty || Path.GetFileNameWithoutExtension(fileName).Equals(Name, StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : fileName.ToString();
    }
}
