using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace Intoner.Objects.Assets;

/// <summary> attaches unambiguous action and journal names to already discovered effects </summary>
internal sealed class VfxSourceNames
{
    private readonly Dictionary<uint, string> _omenActions = [];
    private readonly Dictionary<string, string> _omenNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _journalTitles = new(StringComparer.OrdinalIgnoreCase);

    public bool HasOmenActions => _omenActions.Count != 0;

    public void RecordAction(uint omen, string name)
    {
        if (omen != 0 && !string.IsNullOrWhiteSpace(name))
        {
            Record(_omenActions, omen, name);
        }
    }

    public void RecordOmen(uint id, string path)
    {
        if (_omenActions.TryGetValue(id, out string? action))
        {
            Record(_omenNames, path, action);
        }
    }

    public void RecordJournal(CompleteJournal row)
    {
        string title = row.Name.ExtractText();
        if (string.IsNullOrWhiteSpace(title))
        {
            return;
        }

        foreach (RowRef<Cutscene> reference in row.Cutscene)
        {
            if (reference.RowId != 0 && reference.ValueNullable is { } cutscene
                && GameDataAssetPathUtility.BuildCutscenePath(cutscene.Path.ExtractText()) is { Length: > 0 } path)
            {
                Record(_journalTitles, path, title);
            }
        }
    }

    public string? Find(ResolvedVfxPath asset)
    {
        string? name = _omenNames.GetValueOrDefault(asset.Path);
        if (_journalTitles.Count != 0 && asset.Path.StartsWith("vfx/cut/", StringComparison.OrdinalIgnoreCase)
            && VfxPathClassifier.GetCategory(asset.Path).Equals(VfxPathClassifier.CutsceneCategory, StringComparison.Ordinal))
        {
            foreach (string term in asset.SearchTerms)
            {
                if (_journalTitles.TryGetValue(term, out string? title))
                {
                    name = Combine(name, title);
                    if (name.Length == 0)
                    {
                        break;
                    }
                }
            }
        }

        return name;
    }

    private static void Record<TKey>(Dictionary<TKey, string> names, TKey key, string name) where TKey : notnull
        => names[key] = Combine(names.GetValueOrDefault(key), name);

    // null is unseen, an empty name stays ambiguous across every subsequent reference
    private static string Combine(string? previous, string name)
    {
        if (previous is null)
        {
            return name;
        }

        return previous.Equals(name, StringComparison.OrdinalIgnoreCase) ? previous : string.Empty;
    }
}
