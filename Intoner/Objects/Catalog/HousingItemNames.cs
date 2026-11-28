using Intoner.Objects.Assets;
using Intoner.Objects.Utils;
using Lumina.Excel.Sheets;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Catalog;

/// <summary> looks up localized item names through the shared groups that reference a model </summary>
internal sealed class HousingItemNames
{
    private readonly Dictionary<string, string[]> _byLayout;

    public bool IsComplete { get; }

    public HousingItemNames(IObjectAssetSheets data, CancellationToken cancellationToken)
    {
        if (data.GetCurrentLanguageExcelSheet<Item>() is not { } items)
        {
            _byLayout = new(StringComparer.OrdinalIgnoreCase);
            return;
        }

        AssetSheetReader reader = new(cancellationToken);
        Dictionary<string, DistinctStringSet> names = new(StringComparer.OrdinalIgnoreCase);
        HousingItemLayouts layouts = new(data, reader, layout =>
        {
            if (layout.ItemId == 0 || !items.TryGetRow(layout.ItemId, out Item item))
            {
                return;
            }

            string name = ObjectCatalogLabelUtility.NormalizeLabel(item.Name.ExtractText());
            if (name.Length == 0)
            {
                return;
            }

            foreach (string path in layout.Paths)
            {
                CollectionsMarshal.GetValueRefOrAddDefault(names, path, out _).Add(name);
            }
        });
        layouts.VisitNamed(items);
        _byLayout = DistinctStringSet.ToSortedLookup(names);
        IsComplete = reader.IsComplete;
    }

    public IReadOnlyList<string> Resolve(BgObjectAsset asset)
    {
        IReadOnlyList<string> names = Find(asset.SourcePath);
        for (int i = 0; i < asset.SearchTerms.Count; ++i)
        {
            string[] other = Find(asset.SearchTerms[i]);
            if (other.Length != 0 && !ReferenceEquals(other, names))
            {
                names = names.Count == 0 ? other : SearchTermUtility.MergeTerms(names, other);
            }
        }

        return names;
    }

    private string[] Find(string path)
        => path.EndsWith(".sgb", StringComparison.OrdinalIgnoreCase) && _byLayout.TryGetValue(path, out string[]? names) ? names : [];
}
