using Intoner.Objects.Models;

namespace Intoner.Objects.Assets;

internal sealed record BgObjectAsset(
    string ModelPath,
    string Source,
    uint RowId,
    string SourcePath,
    IReadOnlyList<uint> TerritoryIds,
    IReadOnlyList<string> TerritoryNames,
    IReadOnlyList<string> SearchTerms)
{
    public IReadOnlyList<BgColliderDefinition> ColliderDefinitions { get; init; } = [];
    public bool ColliderDefinitionsComplete { get; init; }

    public static void SortByModelPath(Span<BgObjectAsset> assets, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        for (int i = 1; i < assets.Length; ++i)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Compare(assets[i - 1], assets[i]) > 0)
            {
                assets.Sort(Compare);
                return;
            }
        }

        static int Compare(BgObjectAsset left, BgObjectAsset right)
            => StringComparer.OrdinalIgnoreCase.Compare(left.ModelPath, right.ModelPath);
    }
}
