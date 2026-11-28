using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using Intoner.Objects.Resources;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Text;
using GenderRace = Penumbra.GameData.Enums.GenderRace;

namespace Intoner.Objects.Assets;

internal static class AnimationAssetPathResolver
{
    private static readonly (string Name, char IdPrefix)[] ActorFamilies =
    [
        ("human", 'c'),
        ("monster", 'm'),
        ("demihuman", 'd'),
        ("weapon", 'w'),
    ];

    public static AssetDependencyPaths ResolveFolders(IObjectAssetGameData gameData, SqpackIndexSnapshot index,
        IReadOnlyCollection<string> timelineFolders, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ExcelSheet<ModelChara>? models = gameData.GetExcelSheet<ModelChara>();

        if (models is null)
        {
            return AssetDependencyPaths.Incomplete;
        }

        FolderCollector collector = new(index, cancellationToken);
        foreach (ModelChara model in models)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int kind = (CharacterBase.ModelType)model.Type switch
            {
                CharacterBase.ModelType.Human => 0,
                CharacterBase.ModelType.Monster => 1,
                CharacterBase.ModelType.DemiHuman => 2,
                CharacterBase.ModelType.Weapon => 3,
                _ => -1,
            };

            if (kind >= 0)
            {
                collector.AddActor(((uint)kind << 16) | model.Model, model.AnimationVariant == 0 ? (ushort)1 : model.AnimationVariant);
            }
        }

        foreach (GenderRace race in Enum.GetValues<GenderRace>())
        {
            if ((ushort)race != 0)
            {
                collector.AddActor((ushort)race, 1);
            }
        }

        bool complete = true;
        foreach ((string family, _) in ActorFamilies)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using ObjectAssetFileData file = gameData.ReadFile($"chara/xls/animation/animation_work_table-{family}.awt", cancellationToken);
                complete &= file.Data is { } data && collector.ReadWorkTable(data.Span) && file.IsComplete;
            }
            catch (Exception ex) when (ObjectAssetFileUtility.IsReadFailure(ex))
            {
                complete = false;
            }
        }

        try
        {
            using ObjectAssetFileData file = gameData.ReadFile("chara/xls/animation/papLoadTable.plt", cancellationToken);

            if (file.Data is null)
            {
                return new(collector.Folders.ToArray(), false);
            }

            collector.ReadLoadTable(new PapLoadTableReader(file.Data.Value.Span), timelineFolders);
            complete &= file.IsComplete;
        }
        catch (Exception ex) when (ObjectAssetFileUtility.IsReadFailure(ex))
        {
            complete = false;
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new(collector.Folders.ToArray(), complete);
    }

    private sealed class FolderCollector(SqpackIndexSnapshot index, CancellationToken cancellationToken)
    {
        private readonly SqpackIndexSnapshot.Index1Archive _characterArchive = index.GetIndex1Archive(0x040000);
        private readonly Dictionary<(uint Actor, ushort Variant), AnimationRoot> _actors = [];
        private readonly char[] _path = new char[ObjectResourcePathEncoding.MaxGamePathByteCount];
        public HashSet<string> Folders { get; } = new(StringComparer.Ordinal);

        public AnimationRoot? AddActor(uint actor, ushort variant)
        {
            cancellationToken.ThrowIfCancellationRequested();
            (uint Actor, ushort Variant) key = (actor, variant);

            if (_actors.TryGetValue(key, out AnimationRoot existing))
            {
                return existing;
            }

            uint kind = actor >> 16;

            if (kind >= ActorFamilies.Length)
            {
                return null;
            }

            (string family, char prefix) = ActorFamilies[kind];
            string path = string.Create(CultureInfo.InvariantCulture, $"chara/{family}/{prefix}{(ushort)actor:D4}/animation/a{variant:D4}/");
            AnimationRoot root = new(path, ~Lumina.Misc.Crc32.Get(path));
            _actors.Add(key, root);
            return root;
        }

        public bool ReadWorkTable(ReadOnlySpan<byte> data)
        {
            if (data.Length < 24 || BinaryPrimitives.ReadUInt32LittleEndian(data) != 0x00617774)
            {
                return false;
            }

            uint count = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);

            if (count > (data.Length - 24) / 8)
            {
                return false;
            }

            for (int entry = 0; entry < count; ++entry)
            {
                AddActor(BinaryPrimitives.ReadUInt32LittleEndian(data[(24 + entry * 8)..]), 1);
            }

            return true;
        }

        public void ReadLoadTable(PapLoadTableReader table, IReadOnlyCollection<string> timelineFolders)
        {
            Dictionary<string, byte> templates = new(StringComparer.Ordinal);
            string[] parents = new string[table.EntryCount];
            for (int entry = 0; entry < table.EntryCount; ++entry)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string path = Encoding.ASCII.GetString(table.GetPath(entry));
                int separator = path.LastIndexOf('/');
                string parent = separator < 0 ? string.Empty : path[..separator];
                parents[entry] = parent;

                if (parent.Contains('*') || parent.Length >= _path.Length)
                {
                    continue;
                }

                string prefix = Encoding.ASCII.GetString(table.GetPrefix(entry));
                string template = parent.Length == 0 ? prefix : prefix + "/" + parent;

                if (template.Length >= _path.Length)
                {
                    continue;
                }

                uint flags = table.GetFlags(entry);
                byte kinds = (byte)(((flags & 4) != 0 ? 1 : 0) | ((flags & 16) != 0 ? 2 : 0) | ((flags & 8) != 0 ? 4 : 0));
                templates[template] = (byte)(templates.GetValueOrDefault(template) | (kinds == 0 ? 15 : kinds));
            }

            templates["wp_common/resident"] = 8;
            const string actionPrefix = GameDataAssetPathUtility.ActionTimelinePrefix;
            foreach (string folder in timelineFolders.Where(static folder => folder.StartsWith(actionPrefix, StringComparison.Ordinal)))
            {
                string template = "bt_common/" + folder[actionPrefix.Length..];

                if (template.Length < _path.Length)
                {
                    templates[template] = 15;
                }
            }

            Dictionary<(ushort Prefix, string Parent), string> overrideTemplates = [];
            for (int entry = 0; entry < table.OverrideCount; ++entry)
            {
                cancellationToken.ThrowIfCancellationRequested();
                AddActor(table.GetSourceActor(entry), table.GetSourceVariant(entry));
                int group = table.GetGroupOffset(entry);
                for (int word = 0; word < 20; ++word)
                {
                    ulong mask = table.GetMask(entry, word);
                    while (mask != 0)
                    {
                        int first = word * 256 + BitOperations.TrailingZeroCount(mask) * 4;
                        for (int lane = 0; lane < 4 && first + lane < table.EntryCount; ++lane)
                        {
                            ulong value = table.GetValue(group * 4 + lane);
                            string parent = parents[first + lane];
                            AnimationRoot? root = AddActor((uint)value, (ushort)(value >> 32));

                            if (root is not { } target || parent.Contains('*'))
                            {
                                continue;
                            }

                            ushort prefix = (ushort)(value >> 48);
                            (ushort Prefix, string Parent) key = (prefix, parent);

                            if (!overrideTemplates.TryGetValue(key, out string? template))
                            {
                                template = Encoding.ASCII.GetString(table.GetPrefixAtOffset(prefix));
                                template = parent.Length == 0 ? template : template + "/" + parent;
                                overrideTemplates.Add(key, template);
                            }

                            AddFolder(target, template);
                        }

                        group++;
                        mask &= mask - 1;
                    }
                }
            }

            Dictionary<int, List<FolderTemplate>> templateGroups = [];
            foreach ((string path, byte kinds) in templates)
            {
                int byteLength = Encoding.UTF8.GetByteCount(path);

                if (byteLength >= _path.Length)
                {
                    continue;
                }

                if (!templateGroups.TryGetValue(byteLength, out List<FolderTemplate>? group))
                {
                    group = [];
                    templateGroups.Add(byteLength, group);
                }

                group.Add(new(path, kinds, Lumina.Misc.Crc32.Get(path)));
            }

            Span<byte> zeros = stackalloc byte[ObjectResourcePathEncoding.MaxGamePathByteCount];
            zeros.Clear();
            foreach (((uint actor, ushort _), AnimationRoot root) in _actors)
            {
                byte kind = (byte)(1 << (int)(actor >> 16));
                foreach ((int length, List<FolderTemplate> group) in templateGroups)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (root.Path.Length + length >= _path.Length)
                    {
                        continue;
                    }

                    uint delta = Lumina.Misc.Crc32.Get(zeros[..length], ~root.CrcSeed);
                    foreach (FolderTemplate template in group)
                    {
                        if ((kind & template.Kinds) != 0)
                        {
                            AddFolder(root.Path, template.Path, template.Hash ^ delta);
                        }
                    }
                }
            }
        }

        private void AddFolder(AnimationRoot root, string suffix)
            => AddFolder(root.Path, suffix, Lumina.Misc.Crc32.Get(suffix, root.CrcSeed));

        private void AddFolder(string root, string suffix, uint hash)
        {
            int length = root.Length + suffix.Length;

            if (length >= _path.Length || !_characterArchive.ContainsFolder(hash))
            {
                return;
            }

            root.CopyTo(_path.AsSpan());
            suffix.CopyTo(_path.AsSpan(root.Length));
            Folders.GetAlternateLookup<ReadOnlySpan<char>>().Add(_path.AsSpan(0, length));
        }

        private readonly record struct FolderTemplate(string Path, byte Kinds, uint Hash);
        public readonly record struct AnimationRoot(string Path, uint CrcSeed);
    }
}
