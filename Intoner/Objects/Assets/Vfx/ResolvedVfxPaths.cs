using Intoner.Objects.Resources;
using System.Runtime.InteropServices;

namespace Intoner.Objects.Assets;

internal sealed class ResolvedVfxPaths(IObjectAssetFiles files, SqpackIndexSnapshot? index = null)
{
    private readonly Dictionary<string, Entry> _paths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, EmoteSearchName?> _emoteFamilies = new(StringComparer.OrdinalIgnoreCase);
    private VfxSourceNames? _sourceNames;

    public VfxSourceNames SourceNames => _sourceNames ??= new();
    public SqpackIndexSnapshot Index { get; } = index ?? SqpackIndexSnapshot.Unavailable;
    public IReadOnlyCollection<string> Paths => _paths.Keys;
    public int Count => _paths.Count;

    private struct Entry
    {
        public ResolvedVfxPath? Known;
        public ResolvedVfxPathAccumulator? Builder;

        public readonly AssetPathSource Sources => Builder?.Sources ?? Known?.Sources ?? AssetPathSource.None;

        public ResolvedVfxPathAccumulator Accumulate(string path, int capacity)
        {
            if (Builder is null)
            {
                Builder = new(Known?.Path ?? path, Math.Max(Known?.SearchTerms.Count ?? 0, capacity));
                if (Known is { } known)
                {
                    Builder.Merge(known, null);
                    Known = null;
                }
            }

            return Builder;
        }

        public readonly ResolvedVfxPath ToResolvedPath() => Known ?? Builder!.ToResolvedVfxPath();
    }

    public bool ContainsSource(string path, AssetPathSource source)
        => _paths.TryGetValue(path, out Entry entry) && (entry.Sources & source) != AssetPathSource.None;

    public ResolvedVfxPath[] BuildSnapshot(bool includeRelatedEmotes = false, CancellationToken cancellationToken = default)
    {
        ResolvedVfxPath[] paths = new ResolvedVfxPath[_paths.Count];
        int position = 0;
        var families = _emoteFamilies.GetAlternateLookup<ReadOnlySpan<char>>();
        foreach (Entry entry in _paths.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ResolvedVfxPath path = entry.ToResolvedPath();
            if (includeRelatedEmotes && families.TryGetValue(VfxPathClassifier.GetEmoteFamily(path.Path), out EmoteSearchName? owner)
                && owner is { } emote)
            {
                path = path.WithSearchName(emote.Name);
            }

            paths[position++] = path.WithSearchName(_sourceNames?.Find(path));
        }

        Array.Sort(paths, static (left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Path, right.Path));
        return paths;
    }

    private void RecordEmotes(ResolvedVfxPathAccumulator state, IReadOnlyList<EmoteSearchName> emotes)
    {
        ReadOnlySpan<char> family = VfxPathClassifier.GetEmoteFamily(state.Path);
        var families = _emoteFamilies.GetAlternateLookup<ReadOnlySpan<char>>();
        foreach (EmoteSearchName emote in emotes)
        {
            state.AddSearchTerm(emote.Name);
            if (!family.IsEmpty && !families.TryAdd(family, emote)
                && families[family] is { } owner && owner.Id != emote.Id)
            {
                families[family] = null;
            }
        }
    }

    public void MergeSharedGroupPaths(SharedGroupAssetInfo sharedGroupAssets, IReadOnlyList<string> searchTerms)
    {
        if (sharedGroupAssets.ReferencedVfxPaths.Count == 0)
        {
            return;
        }

        string[] pathTerms = ["shared group vfx", "shared group", ..searchTerms];
        foreach (string path in sharedGroupAssets.ReferencedVfxPaths)
        {
            ResolvedVfxPathAccumulator state = GetOrAdd(path, pathTerms.Length);
            state.AddFamilyFromPath();
            state.Merge(KnownVfxFamily.None, RuntimeVfxEvidence.LayoutInstance,
                AssetPathSource.SharedGroup, AssetPathContract.ParsedFileReference, pathTerms);
            state.AddSearchTerms(sharedGroupAssets.Sources[path]);
        }

        foreach (string path in sharedGroupAssets.AutoplayVfxPaths)
        {
            GetOrAdd(path, 0).AddSharedGroupAutoplay();
        }
    }

    public bool MergeTimelinePaths(
        TmbVfxReferenceCollection collection,
        VfxTimelineSource source,
        CancellationToken cancellationToken = default)
    {
        foreach (TmbVfxReference reference in collection.References)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ResolvedVfxPathAccumulator? state = TryMerge(reference.Path, AssetPathSource.GameData, AssetPathContract.ParsedFileReference,
                source.SearchTerms, evidence: source.Evidence | reference.Evidence);
            if (state is null)
            {
                continue;
            }

            state.AddTimelineMetadata(reference.ContextFlags, source.ActionName);
            if (source.Emotes is { } emotes)
            {
                RecordEmotes(state, emotes);
            }
        }

        return collection.IsComplete;
    }

    public ResolvedVfxPathAccumulator? TryMerge(string path, AssetPathSource source, AssetPathContract contract,
        IEnumerable<string> searchTerms, KnownVfxFamily family = KnownVfxFamily.None, RuntimeVfxEvidence evidence = RuntimeVfxEvidence.None,
        bool allowIndexedPath = true)
    {
        path = ObjectResolvedPath.FromGamePath(path).Path;
        if (!GameAssetPathRules.IsFileKind(path, GameAssetFileKind.Avfx))
        {
            return null;
        }

        bool known = source is AssetPathSource.NativeFamilyResolver or AssetPathSource.RootExl
            ? ContainsSource(path, source) : _paths.ContainsKey(path);

        if (!known && !(allowIndexedPath && Index.ContainsPath(path)) && !files.FileExists(path))
        {
            return null;
        }

        ResolvedVfxPathAccumulator state = GetOrAdd(path, searchTerms.TryGetNonEnumeratedCount(out int count) ? count : 0);
        if (family == KnownVfxFamily.None)
        {
            state.AddFamilyFromPath();
        }

        state.Merge(family, evidence, source, contract, searchTerms);
        return state;
    }

    public void MergeKnown(ResolvedVfxPath path, IReadOnlyList<string>? extraSearchTerms = null)
    {
        ref Entry entry = ref CollectionsMarshal.GetValueRefOrAddDefault(_paths, path.Path, out bool exists);
        if (!exists && extraSearchTerms is null or { Count: 0 })
        {
            entry.Known = path;
            return;
        }

        entry.Accumulate(path.Path, path.SearchTerms.Count).Merge(path, extraSearchTerms);
    }

    private ResolvedVfxPathAccumulator GetOrAdd(string path, int capacity)
        => CollectionsMarshal.GetValueRefOrAddDefault(_paths, path, out _).Accumulate(path, capacity);
}
