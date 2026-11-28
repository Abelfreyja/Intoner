using Intoner.Objects.Models;
using System.Numerics;
using System.Text;

namespace Intoner.Objects.Assets.Cache;

internal static class ObjectAssetCacheSerializer
{
    internal const int FormatVersion = 2;
    private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;

    public static Dictionary<ObjectAssetCacheSectionKind, ObjectAssetCacheSectionPayload> SerializeSections(
        ObjectAssetCacheSnapshot snapshot, Dictionary<ObjectAssetCacheSectionKind, ObjectAssetCacheSectionPayload>? sections = null)
    {
        using MemoryStream buffer = new();
        sections ??= [];
        foreach (ObjectAssetCacheSectionDescriptor descriptor in snapshot.Sections.EnumerateDescriptors())
        {
            ObjectAssetCacheSectionPayload payload = descriptor.Kind switch
            {
                ObjectAssetCacheSectionKind.StaticCollisionPaths => BuildStringListSection(buffer, snapshot.StaticCollisionPaths),
                ObjectAssetCacheSectionKind.StaticBgObjects => BuildStaticBgObjectSection(buffer, snapshot.StaticGameDataBgObjects),
                ObjectAssetCacheSectionKind.StaticResolvedVfx => BuildStaticResolvedVfxSection(buffer, snapshot.StaticResolvedVfxEntries),
                ObjectAssetCacheSectionKind.BgModels => BuildBgModelSection(buffer, snapshot.BgModels),
                ObjectAssetCacheSectionKind.RuntimeVfx => BuildRuntimeVfxSection(buffer, snapshot.RuntimeVfxAssets),
                ObjectAssetCacheSectionKind.TimelineReferencedVfx => BuildTimelineReferencedVfxSection(buffer, snapshot.TimelineReferencedVfxEntries),
                _ => throw new InvalidOperationException($"unsupported cache section kind {descriptor.Kind}"),
            };
            sections[descriptor.Kind] = snapshot.AwaitingNativePaths.Contains(descriptor.Kind)
                ? payload with { AwaitingNativePaths = true }
                : payload;
        }

        return sections;
    }

    public static ObjectAssetCacheSerializedData BuildSerializedData(
        IReadOnlyDictionary<ObjectAssetCacheSectionKind, ObjectAssetCacheSectionPayload> sections)
    {
        ReadOnlyMemory<byte>[] chunks = new ReadOnlyMemory<byte>[sections.Count];
        long payloadOffset = 0;
        List<ObjectAssetCacheManifestSection> serializedSections = new(sections.Count);
        foreach (ObjectAssetCacheSectionDescriptor descriptor in ObjectAssetCacheSectionSetExtensions.EnumerateDescriptors())
        {
            if (!sections.TryGetValue(descriptor.Kind, out ObjectAssetCacheSectionPayload? section))
            {
                continue;
            }

            chunks[serializedSections.Count] = section.Payload;

            serializedSections.Add(new ObjectAssetCacheManifestSection(
                descriptor.ManifestName,
                section.Count,
                payloadOffset,
                section.Payload.Length,
                ObjectAssetHashUtility.ComputeSha256Hex(section.Payload.Span)) { AwaitingNativePaths = section.AwaitingNativePaths });
            payloadOffset += section.Payload.Length;
        }

        return new ObjectAssetCacheSerializedData(chunks, serializedSections, payloadOffset);
    }

    private static ObjectAssetCacheSectionPayload BuildStringListSection(MemoryStream buffer, IReadOnlyList<string> values)
    {
        IReadOnlyList<string> orderedValues = NormalizeStringList(values);
        return WriteSection(buffer, orderedValues, static (table, value) => table.Add(value), static (writer, table, value) =>
        {
            writer.Write7BitEncodedInt(table.GetId(value));
        });
    }

    private static ObjectAssetCacheSectionPayload BuildStaticBgObjectSection(MemoryStream buffer, IReadOnlyList<BgObjectAsset> bgObjects)
    {
        IReadOnlyList<BgObjectAsset> orderedObjects = OrderByPath(bgObjects, static asset => asset.ModelPath);
        return WriteSection(buffer, orderedObjects, static (table, asset) =>
        {
            table.Add(asset.ModelPath);
            table.Add(asset.Source);
            table.Add(asset.SourcePath);
            table.AddRange(asset.TerritoryNames);
            table.AddRange(asset.SearchTerms);
            for (int i = 0; i < asset.ColliderDefinitions.Count; ++i)
            {
                BgColliderDefinition definition = asset.ColliderDefinitions[i];
                table.Add(definition.SourcePath);
                table.Add(definition.PcbPath);
            }
        }, static (writer, table, bgObject) =>
        {
            writer.Write7BitEncodedInt(table.GetId(bgObject.ModelPath));
            writer.Write7BitEncodedInt(table.GetId(bgObject.Source));
            writer.Write(bgObject.RowId);
            writer.Write7BitEncodedInt(table.GetId(bgObject.SourcePath));
            WriteUInt32List(writer, bgObject.TerritoryIds);
            WriteStringList(writer, table, bgObject.TerritoryNames);
            WriteStringList(writer, table, bgObject.SearchTerms);
            writer.Write(bgObject.ColliderDefinitionsComplete);
            writer.Write7BitEncodedInt(bgObject.ColliderDefinitions.Count);
            for (int i = 0; i < bgObject.ColliderDefinitions.Count; ++i)
            {
                BgColliderDefinition definition = bgObject.ColliderDefinitions[i];
                writer.Write7BitEncodedInt(table.GetId(definition.SourcePath));
                writer.Write((byte)definition.Kind);
                writer.Write7BitEncodedInt(table.GetId(definition.PcbPath));
                writer.Write(definition.MaterialId);
                writer.Write(definition.MaterialMask);
                writer.Write(definition.Shape is not null);
                if (definition.Shape is { } shape)
                {
                    WriteVector3(writer, shape.Translation);
                    WriteVector3(writer, shape.Rotation);
                    WriteVector3(writer, shape.Scale);
                    WriteVector3(writer, shape.BoundsMin);
                    WriteVector3(writer, shape.BoundsMax);
                    writer.Write(shape.MaterialId);
                    writer.Write(shape.MaterialMask);
                }
            }
        });
    }

    private static ObjectAssetCacheSectionPayload BuildStaticResolvedVfxSection(MemoryStream buffer, IReadOnlyList<ResolvedVfxPath> entries)
    {
        IReadOnlyList<ResolvedVfxPath> orderedEntries = OrderByPath(entries, static asset => asset.Path);
        return WriteSection(buffer, orderedEntries, static (table, asset) =>
        {
            table.Add(asset.Path);
            table.AddRange(asset.SearchTerms);
            table.AddRange(asset.ActionNames);
        }, static (writer, table, entry) =>
        {
            writer.Write7BitEncodedInt(table.GetId(entry.Path));
            writer.Write((ushort)entry.Family);
            writer.Write((uint)entry.Evidence);
            writer.Write((ushort)entry.Sources);
            writer.Write((byte)entry.Contracts);
            WriteStringList(writer, table, entry.SearchTerms);
            WriteStringList(writer, table, entry.ActionNames);
            WriteVfxAnalysis(writer, entry.Analysis);
            writer.Write((byte)entry.TimelineContext);
        });
    }

    private static ObjectAssetCacheSectionPayload BuildBgModelSection(MemoryStream buffer, IReadOnlyList<ObjectAssetCacheBgModel> bgModels)
    {
        IReadOnlyList<ObjectAssetCacheBgModel> orderedModels = OrderByPath(bgModels, static model => model.Path);
        return WriteSection(buffer, orderedModels, static (table, model) =>
        {
            table.Add(model.Path);
            table.AddRange(model.Sources);
            table.AddRange(model.TerritoryNames);
            table.AddRange(model.SearchTerms);
        }, static (writer, table, bgModel) =>
        {
            writer.Write7BitEncodedInt(table.GetId(bgModel.Path));
            WriteStringList(writer, table, bgModel.Sources);
            WriteUInt32List(writer, bgModel.TerritoryIds);
            WriteStringList(writer, table, bgModel.TerritoryNames);
            WriteStringList(writer, table, bgModel.SearchTerms);
        });
    }

    private static ObjectAssetCacheSectionPayload BuildRuntimeVfxSection(MemoryStream buffer, IReadOnlyList<ObjectAssetCacheRuntimeVfx> assets)
    {
        IReadOnlyList<ObjectAssetCacheRuntimeVfx> orderedAssets = OrderByPath(assets, static asset => asset.Path);
        return WriteSection(buffer, orderedAssets, static (table, asset) => table.Add(asset.Path), static (writer, table, vfxAsset) =>
        {
            writer.Write7BitEncodedInt(table.GetId(vfxAsset.Path));
            writer.Write((uint)vfxAsset.Evidence);
            WriteVfxAnalysis(writer, vfxAsset.Analysis);
        });
    }

    private static ObjectAssetCacheSectionPayload BuildTimelineReferencedVfxSection(MemoryStream buffer, IReadOnlyList<ObjectAssetCacheTimelineReferencedVfxEntry> entries)
    {
        IReadOnlyList<ObjectAssetCacheTimelineReferencedVfxEntry> orderedEntries = OrderByPath(entries, static asset => asset.Path);
        return WriteSection(buffer, orderedEntries, static (table, entry) => table.Add(entry.Path), static (writer, table, entry) =>
        {
            writer.Write7BitEncodedInt(table.GetId(entry.Path));
            writer.Write((uint)entry.Evidence);
            writer.Write((byte)entry.Context);
        });
    }

    private static IReadOnlyList<T> OrderByPath<T>(IReadOnlyList<T> items, Func<T, string> getPath)
    {
        if (items.Count < 2)
        {
            return items;
        }

        string previous = getPath(items[0]);
        for (int i = 1; i < items.Count; ++i)
        {
            string path = getPath(items[i]);

            if (PathComparer.Compare(previous, path) > 0)
            {
                return items.OrderBy(getPath, PathComparer).ToArray();
            }

            previous = path;
        }

        return items;
    }

    private static ObjectAssetCacheSectionPayload WriteSection<T>(
        MemoryStream buffer,
        IReadOnlyList<T> items,
        Action<StringTable, T> collectStrings,
        Action<BinaryWriter, StringTable, T> writeItem)
    {
        StringTable stringTable = new(items.Count);
        for (int i = 0; i < items.Count; ++i)
        {
            collectStrings(stringTable, items[i]);
        }

        buffer.SetLength(0);
        using BinaryWriter writer = new(buffer, Encoding.UTF8, leaveOpen: true);
        stringTable.Write(writer);
        writer.Write7BitEncodedInt(items.Count);
        for (int i = 0; i < items.Count; ++i)
        {
            writeItem(writer, stringTable, items[i]);
        }

        writer.Flush();
        return new ObjectAssetCacheSectionPayload(items.Count, buffer.ToArray());
    }

    private static void WriteVector3(BinaryWriter writer, Vector3 value)
    {
        writer.Write(value.X);
        writer.Write(value.Y);
        writer.Write(value.Z);
    }

    private static void WriteStringList(BinaryWriter writer, StringTable stringTable, IReadOnlyList<string> values)
    {
        IReadOnlyList<string> orderedValues = NormalizeStringList(values);
        writer.Write7BitEncodedInt(orderedValues.Count);
        for (int i = 0; i < orderedValues.Count; ++i)
        {
            writer.Write7BitEncodedInt(stringTable.GetId(orderedValues[i]));
        }
    }

    private static void WriteUInt32List(BinaryWriter writer, IReadOnlyList<uint> values)
    {
        IReadOnlyList<uint> orderedValues = NormalizeUInt32List(values);
        writer.Write7BitEncodedInt(orderedValues.Count);
        for (int i = 0; i < orderedValues.Count; ++i)
        {
            writer.Write(orderedValues[i]);
        }
    }

    private static void WriteVfxAnalysis(BinaryWriter writer, VfxAnalysis? analysis)
    {
        writer.Write(analysis is not null);
        if (analysis is null)
        {
            return;
        }

        writer.Write7BitEncodedInt(analysis.SchedulerCount);
        writer.Write7BitEncodedInt(analysis.SchedulerItemCount);
        writer.Write7BitEncodedInt(analysis.SchedulerTriggerCount);
        writer.Write7BitEncodedInt(analysis.TimelineCount);
        writer.Write7BitEncodedInt(analysis.EmitterCount);
        writer.Write7BitEncodedInt(analysis.ParticleCount);
        writer.Write7BitEncodedInt(analysis.ModelCount);
        writer.Write((sbyte)analysis.DrawLayer);
        writer.Write7BitEncodedInt(analysis.BinderCount);
        writer.Write7BitEncodedInt(analysis.BinderFacts.TimelineCount);
        writer.Write((byte)analysis.BinderFacts.Types);
        writer.Write((ushort)analysis.BinderFacts.PropertyFlags);
        writer.Write((ushort)analysis.ParticleTypes);
        writer.Write((ushort)analysis.FeatureFlags);
        writer.Write((byte)analysis.LoopFacts.Behavior);
        writer.Write((byte)analysis.LoopFacts.Sources);
    }

    private static IReadOnlyList<string> NormalizeStringList(IReadOnlyList<string> values)
    {
        for (int i = 0; i < values.Count; ++i)
        {
            if (string.IsNullOrWhiteSpace(values[i])
             || (i > 0 && PathComparer.Compare(values[i - 1], values[i]) >= 0))
            {
                return values
                    .Where(static value => !string.IsNullOrWhiteSpace(value))
                    .Distinct(PathComparer)
                    .OrderBy(static value => value, PathComparer)
                    .ToArray();
            }
        }

        return values;
    }

    private static IReadOnlyList<uint> NormalizeUInt32List(IReadOnlyList<uint> values)
    {
        for (int i = 0; i < values.Count; ++i)
        {
            if (values[i] == 0 || (i > 0 && values[i - 1] >= values[i]))
            {
                return values.Where(static value => value != 0).Distinct().Order().ToArray();
            }
        }

        return values;
    }

    private sealed class StringTable(int entryCount)
    {
        private readonly Dictionary<string, int> _ids = new(entryCount, StringComparer.Ordinal);

        public void Add(string value)
            => _ids.TryAdd(value, 0);

        public void AddRange(IReadOnlyList<string> values)
        {
            for (int i = 0; i < values.Count; ++i)
            {
                Add(values[i]);
            }
        }

        public int GetId(string value)
            => _ids[value];

        public void Write(BinaryWriter writer)
        {
            string[] strings = [.. _ids.Keys];
            Array.Sort(strings, static (left, right) =>
            {
                int comparison = StringComparer.OrdinalIgnoreCase.Compare(left, right);
                return comparison != 0 ? comparison : StringComparer.Ordinal.Compare(left, right);
            });
            writer.Write7BitEncodedInt(strings.Length);
            for (int i = 0; i < strings.Length; ++i)
            {
                string value = strings[i];
                _ids[value] = i;
                writer.Write(value);
            }
        }
    }
}
