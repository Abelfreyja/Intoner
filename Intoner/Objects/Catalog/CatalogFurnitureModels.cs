using Intoner.Objects.Assets;
using Intoner.Objects.Utils;
using System.Collections;
using System.Collections.Immutable;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Catalog;

/// <summary> links each preview model to all furniture variants that use it </summary>
internal sealed class CatalogFurnitureModels
{
    private const int ModelsPerAliasGroup = 128;

    internal readonly record struct Alias(int Entry, string Name, bool MatchesFurnitureModel)
    {
        public ulong Characters { get; } = SearchTermUtility.GetCharacterMask(Name);
    }

    private readonly record struct Association(int EntryId, ObjectCatalogEntry Entry, int VariantIndex, bool MatchesFurnitureModel)
    {
        public ObjectCatalogFurnitureResult Row => new(Entry, Entry.FurnitureInfo!.Variants[VariantIndex]);
    }

    private sealed class ModelRows(Association[] associations) : IReadOnlyList<ObjectCatalogFurnitureResult>
    {
        public Association[] Associations { get; } = associations;
        public int Count => Associations.Length;
        public ObjectCatalogFurnitureResult this[int index] => Associations[index].Row;

        public IEnumerator<ObjectCatalogFurnitureResult> GetEnumerator()
        {
            foreach (Association association in Associations)
            {
                yield return association.Row;
            }
        }

        IEnumerator IEnumerable.GetEnumerator()
            => GetEnumerator();
    }

    private readonly ImmutableDictionary<string, ModelRows> _byPath;

    public CatalogFurnitureModels(ObjectCatalogEntry[] entries)
    {
        Dictionary<string, List<Association>> associations = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> modelPaths = new(StringComparer.OrdinalIgnoreCase);
        for (int id = 0; id < entries.Length; ++id)
        {
            AddAssociations(entries[id], id, associations, modelPaths);
        }

        _byPath = associations.ToImmutableDictionary(
            static pair => pair.Key, static pair => CreateRows(pair.Value), StringComparer.OrdinalIgnoreCase);
    }

    private CatalogFurnitureModels(ImmutableDictionary<string, ModelRows> byPath)
        => _byPath = byPath;

    public CatalogFurnitureModels WithPreviewUpdates(
        ObjectCatalogEntry[] previousEntries,
        ObjectCatalogEntry[] nextEntries,
        int[] updatedIds,
        CancellationToken cancellationToken,
        out HashSet<string> updatedPaths)
    {
        updatedPaths = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, List<Association>> additions = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string> modelPaths = new(StringComparer.OrdinalIgnoreCase);
        foreach (int id in updatedIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            CollectModelPaths(previousEntries[id], modelPaths);
            updatedPaths.UnionWith(modelPaths);
            AddAssociations(nextEntries[id], id, additions, modelPaths);
        }

        updatedPaths.UnionWith(additions.Keys);
        if (updatedPaths.Count == 0)
        {
            return this;
        }

        HashSet<int> updatedEntries = new(updatedIds);
        ImmutableDictionary<string, ModelRows>.Builder next = _byPath.ToBuilder();
        foreach (string path in updatedPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<Association> rows = additions.GetValueOrDefault(path) ?? [];

            if (_byPath.TryGetValue(path, out ModelRows? previous))
            {
                rows.AddRange(previous.Associations.Where(association => !updatedEntries.Contains(association.EntryId)));
            }

            if (rows.Count == 0)
            {
                next.Remove(path);
            }
            else
            {
                next[path] = CreateRows(rows);
            }
        }

        return new(next.ToImmutable());
    }

    private static ModelRows CreateRows(List<Association> rows)
        => new(rows.Count == 1 ? [rows[0]] : rows
            .OrderBy(static association => association.Row.Variant.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static association => association.EntryId)
            .ToArray());

    private static void AddAssociations(
        ObjectCatalogEntry entry,
        int entryId,
        Dictionary<string, List<Association>> associations,
        HashSet<string> modelPaths)
    {
        if (entry.FurnitureInfo is not { } furniture)
        {
            return;
        }

        CollectModelPaths(entry, modelPaths);
        string? matchingModel = modelPaths.Count > 1 ? FindMatchingModel(entry.PlacementPath, modelPaths) : null;
        foreach (string path in modelPaths)
        {
            if (!associations.TryGetValue(path, out List<Association>? rows))
            {
                rows = [];
                associations.Add(path, rows);
            }

            bool matches = string.Equals(matchingModel, path, StringComparison.OrdinalIgnoreCase);
            for (int index = 0; index < furniture.Variants.Count; ++index)
            {
                rows.Add(new(entryId, entry, index, matches));
            }
        }
    }

    private static void CollectModelPaths(ObjectCatalogEntry entry, HashSet<string> paths)
    {
        paths.Clear();
        foreach (PreviewModelInfo model in entry.PreviewModels)
        {
            if (GameAssetPathRules.TryNormalizeGamePath(model.ModelPath, out string path))
            {
                paths.Add(path);
            }
        }
    }

    private static string? FindMatchingModel(string furniturePath, HashSet<string> modelPaths)
    {
        ReadOnlySpan<char> stem = Path.GetFileNameWithoutExtension(furniturePath.AsSpan());
        string? match = null;
        foreach (string path in modelPaths)
        {
            if (stem.Equals(Path.GetFileNameWithoutExtension(path.AsSpan()), StringComparison.OrdinalIgnoreCase))
            {
                if (match is not null)
                {
                    return null;
                }

                match = path;
            }
        }

        return match;
    }

    public IReadOnlyList<ObjectCatalogFurnitureResult> Find(string modelPath)
        => _byPath.TryGetValue(GameAssetPathRules.NormalizeGamePath(modelPath), out ModelRows? rows) ? rows : [];

    public Alias[][] GetAliases(Dictionary<string, int> modelEntries, int modelCount, CancellationToken cancellationToken)
    {
        if (modelEntries.Count == 0 || _byPath.Count == 0)
        {
            return [];
        }

        List<Alias>?[] buffers = new List<Alias>?[GetAliasGroupCount(modelCount)];
        Dictionary<string, bool> names = new(StringComparer.Ordinal);
        foreach ((string path, ModelRows rows) in _byPath)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (modelEntries.TryGetValue(path, out int entry))
            {
                AppendAliases(rows, entry, names, buffers[entry / ModelsPerAliasGroup] ??= []);
            }
        }

        return Array.Exists(buffers, static buffer => buffer is { Count: > 0 })
            ? Array.ConvertAll<List<Alias>?, Alias[]>(buffers, static buffer => buffer is { Count: > 0 } ? buffer.ToArray() : [])
            : [];
    }

    public Alias[][] WithUpdatedAliases(
        Alias[][] previous,
        Dictionary<string, int> modelEntries,
        int modelCount,
        HashSet<string> updatedPaths,
        CancellationToken cancellationToken)
    {
        if (modelEntries.Count == 0)
        {
            return previous;
        }

        Dictionary<int, List<Alias>> updatedGroups = [];
        Dictionary<string, bool> names = new(StringComparer.Ordinal);
        List<Alias> replacement = [];
        foreach (string path in updatedPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!modelEntries.TryGetValue(path, out int entry))
            {
                continue;
            }

            replacement.Clear();
            if (_byPath.TryGetValue(path, out ModelRows? rows))
            {
                AppendAliases(rows, entry, names, replacement);
            }

            int group = entry / ModelsPerAliasGroup;
            Alias[] existing = previous.Length == 0 ? [] : previous[group];
            if (GetEntryAliases(existing, entry).SequenceEqual(CollectionsMarshal.AsSpan(replacement)))
            {
                continue;
            }

            if (!updatedGroups.TryGetValue(group, out List<Alias>? draft))
            {
                draft = new(existing);
                updatedGroups.Add(group, draft);
            }

            draft.RemoveAll(alias => alias.Entry == entry);
            draft.AddRange(replacement);
        }

        if (updatedGroups.Count == 0)
        {
            return previous;
        }

        Alias[][] groups;
        if (previous.Length == 0)
        {
            groups = new Alias[GetAliasGroupCount(modelCount)][];
            Array.Fill(groups, []);
        }
        else
        {
            groups = (Alias[][])previous.Clone();
        }

        foreach ((int group, List<Alias> aliases) in updatedGroups)
        {
            groups[group] = aliases.ToArray();
        }

        return groups;
    }

    private static int GetAliasGroupCount(int modelCount)
        => (modelCount + ModelsPerAliasGroup - 1) / ModelsPerAliasGroup;

    private static ReadOnlySpan<Alias> GetEntryAliases(ReadOnlySpan<Alias> aliases, int entry)
    {
        int start = 0;
        while (start < aliases.Length && aliases[start].Entry != entry)
        {
            ++start;
        }

        int end = start;
        while (end < aliases.Length && aliases[end].Entry == entry)
        {
            ++end;
        }

        return aliases[start..end];
    }

    private static void AppendAliases(ModelRows rows, int entry, Dictionary<string, bool> names, List<Alias> aliases)
    {
        names.Clear();
        foreach (Association association in rows.Associations)
        {
            string name = association.Entry.FurnitureInfo!.GetVariantSearchName(association.VariantIndex);
            if (name.Length != 0 && (association.MatchesFurnitureModel || !names.ContainsKey(name)))
            {
                names[name] = association.MatchesFurnitureModel;
            }
        }

        foreach ((string name, bool matches) in names)
        {
            aliases.Add(new(entry, name, matches));
        }
    }
}
