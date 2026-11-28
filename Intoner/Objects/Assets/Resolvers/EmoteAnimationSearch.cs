using Lumina.Misc;

namespace Intoner.Objects.Assets;

internal sealed class EmoteAnimationSearch
{
    private readonly Dictionary<string, Dictionary<uint, List<EmoteSearchName>>> _timelineFolders = new(StringComparer.Ordinal);
    private readonly Dictionary<uint, Dictionary<uint, List<EmoteSearchName>>> _archiveFolders = [];

    public void Add(string timelineKey, EmoteSearchName emote)
    {
        int separator = timelineKey.LastIndexOf('/');
        if (separator < 0)
        {
            return;
        }

        string parent = timelineKey[..separator];
        if (!_timelineFolders.TryGetValue(parent, out var files))
        {
            files = [];
            _timelineFolders.Add(parent, files);
        }

        uint hash = Crc32.Get(timelineKey[(separator + 1)..] + ".pap");
        if (!files.TryGetValue(hash, out List<EmoteSearchName>? terms))
        {
            terms = [];
            files.Add(hash, terms);
        }

        if (!terms.Contains(emote))
        {
            terms.Add(emote);
        }
    }

    public void BindFolders(IReadOnlyCollection<string> folders)
    {
        foreach (string folder in folders)
        {
            const string common = "/bt_common/";
            int separator = folder.IndexOf(common, StringComparison.Ordinal);
            if (separator >= 0 && folder.StartsWith("chara/human/", StringComparison.Ordinal)
                && _timelineFolders.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(folder.AsSpan(separator + common.Length), out var files))
            {
                _archiveFolders[Crc32.Get(folder)] = files;
            }
        }
    }

    public IReadOnlyList<EmoteSearchName>? Find(ReadOnlySpan<SqpackIndex1EntryKey> aliases)
    {
        List<EmoteSearchName>? result = null;
        foreach (SqpackIndex1EntryKey alias in aliases)
        {
            if (_archiveFolders.TryGetValue(alias.FolderHash, out var files)
                && files.TryGetValue(alias.FileHash, out List<EmoteSearchName>? terms) && terms != result)
            {
                result = result is null ? terms : result.Union(terms).ToList();
            }
        }

        return result;
    }
}

internal readonly record struct EmoteSearchName(uint Id, string Name);
