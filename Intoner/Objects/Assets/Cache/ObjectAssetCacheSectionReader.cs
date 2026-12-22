using CommunityToolkit.HighPerformance;
using Intoner.Objects.Models;
using Intoner.Objects.Resources;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

namespace Intoner.Objects.Assets.Cache;

internal sealed class ObjectAssetCacheSectionReader
{
    private static readonly Encoding CacheEncoding = new UTF8Encoding(false, true);

    private readonly BinaryReader _reader;
    private readonly bool _capture;
    private readonly int _expectedCount;
    private readonly string[] _stringTable;
    private HashSet<string>? _assetPaths;

    private ObjectAssetCacheSectionReader(BinaryReader reader, ObjectAssetCacheSectionPayload section, bool capture)
    {
        _reader = reader;
        _capture = capture;
        _expectedCount = section.Count;
        _stringTable = ReadStringTable(section.Payload.Span);
    }

    public static ObjectAssetCacheSnapshot ReadSnapshot(
        ObjectAssetCacheManifest manifest,
        IReadOnlyDictionary<ObjectAssetCacheSectionKind, ObjectAssetCacheSectionPayload> sections)
    {
        ObjectAssetCacheSnapshot snapshot = new(manifest.GameVersion, manifest.SqpackIndexFingerprint, manifest.Language);
        ObjectAssetCacheSectionSet loaded = ObjectAssetCacheSectionSet.None;
        ObjectAssetCacheSectionSet awaitingNativePaths = ObjectAssetCacheSectionSet.None;
        foreach (var (kind, section) in sections)
        {
            if (TryRead(kind, section, snapshot) is not { } updated)
                continue;

            snapshot = updated;
            ObjectAssetCacheSectionSet flag = kind.ToSectionSet();
            loaded |= flag;
            if (section.AwaitingNativePaths)
                awaitingNativePaths |= flag;
        }

        return snapshot with { Sections = loaded, AwaitingNativePaths = awaitingNativePaths };
    }

    public static bool IsValid(ObjectAssetCacheSectionKind kind, ObjectAssetCacheSectionPayload section)
        => TryRead(kind, section, null) is not null;

    private static ObjectAssetCacheSnapshot? TryRead(
        ObjectAssetCacheSectionKind kind, ObjectAssetCacheSectionPayload section, ObjectAssetCacheSnapshot? snapshot)
    {
        try
        {
            using Stream stream = MemoryMarshal.TryGetArray(section.Payload, out ArraySegment<byte> buffer)
                ? new MemoryStream(buffer.Array!, buffer.Offset, buffer.Count, writable: false)
                : section.Payload.AsStream();
            using BinaryReader reader = new(stream, CacheEncoding, leaveOpen: true);
            ObjectAssetCacheSectionReader sectionReader = new(reader, section, snapshot is not null);
            ObjectAssetCacheSnapshot result = sectionReader.ReadSection(snapshot ?? ObjectAssetCacheSnapshot.Empty, kind);
            if (stream.Position != stream.Length)
            {
                throw new InvalidDataException("unexpected data after the cache section");
            }

            return result;
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or FormatException or DecoderFallbackException)
        {
            return null;
        }
    }

    private ObjectAssetCacheSnapshot ReadSection(ObjectAssetCacheSnapshot snapshot, ObjectAssetCacheSectionKind kind)
        => kind switch
        {
            ObjectAssetCacheSectionKind.StaticCollisionPaths =>
                snapshot with { StaticCollisionPaths = ReadRows(1, static r => r.ReadTableString()) },
            ObjectAssetCacheSectionKind.StaticBgObjects =>
                snapshot with { StaticGameDataBgObjects = ReadRows(10, static r => r.ReadBgObject()) },
            ObjectAssetCacheSectionKind.StaticResolvedVfx =>
                snapshot with { StaticResolvedVfxEntries = ReadRows(14, static r => r.ReadResolvedVfx()) },
            ObjectAssetCacheSectionKind.BgModels =>
                snapshot with { BgModels = ReadRows(5, static r => r.ReadObservedModel()) },
            ObjectAssetCacheSectionKind.RuntimeVfx =>
                snapshot with { RuntimeVfxAssets = ReadRows(6, static r => r.ReadRuntimeVfx()) },
            ObjectAssetCacheSectionKind.TimelineReferencedVfx =>
                snapshot with { TimelineReferencedVfxEntries = ReadRows(6, static r => r.ReadTimelineReference()) },
            _ => throw new InvalidDataException($"unsupported cache section kind {kind}"),
        };

    private T[] ReadRows<T>(int minimumItemBytes, Func<ObjectAssetCacheSectionReader, T?> readItem) where T : notnull
    {
        int count = ReadCount(minimumItemBytes);
        if (count != _expectedCount)
        {
            throw new InvalidDataException("cache item count does not match its manifest");
        }

        return ReadList(count, readItem);
    }

    private T[] ReadList<T>(int count, Func<ObjectAssetCacheSectionReader, T?> readItem) where T : notnull
    {
        T[] items = _capture && count > 0 ? new T[count] : [];
        for (int i = 0; i < count; ++i)
        {
            T? item = readItem(this);
            if (_capture)
            {
                items[i] = item!; // row readers omit the result only during validation
            }
        }

        return items;
    }

    private BgObjectAsset? ReadBgObject()
    {
        string modelPath = ReadUniquePath();
        string source = ReadTableString();
        uint rowId = _reader.ReadUInt32();
        string sourcePath = ReadTableString();
        uint[] territoryIds = ReadTerritoryIds();
        string[] territoryNames = ReadStringList();
        string[] searchTerms = ReadStringList();
        bool definitionsComplete = ReadFlag();
        BgColliderDefinition[] definitions = ReadColliderDefinitions(modelPath);
        return _capture ? new BgObjectAsset(modelPath, source, rowId, sourcePath, territoryIds, territoryNames, searchTerms)
        {
            ColliderDefinitions = definitions,
            ColliderDefinitionsComplete = definitionsComplete,
        } : null;
    }

    private BgColliderDefinition[] ReadColliderDefinitions(string modelPath)
    {
        int definitionCount = ReadCount(minimumItemBytes: 20);
        BgColliderDefinition[] definitions = _capture && definitionCount > 0 ? new BgColliderDefinition[definitionCount] : [];
        for (int index = 0; index < definitionCount; index++)
        {
            string definitionSource = ReadTableString();
            BgCollisionKind kind = (BgCollisionKind)_reader.ReadByte();
            string pcbPath = ReadTableString();
            ulong materialId = _reader.ReadUInt64();
            ulong materialMask = _reader.ReadUInt64();
            BgAnalyticShape? shape = ReadFlag() ? new(
                ReadVector3(), ReadVector3(), ReadVector3(),
                ReadVector3(), ReadVector3(), _reader.ReadUInt32(), _reader.ReadUInt32()) : null;
            BgColliderDefinition definition = new(modelPath, definitionSource, kind, pcbPath, materialId, materialMask, shape);

            if (!BgColliderDefinitionUtility.IsValid(definition, modelPath))
            {
                throw new InvalidDataException("invalid cached BG collider");
            }

            if (_capture)
            {
                definitions[index] = definition;
            }
        }

        return definitions;
    }

    private ResolvedVfxPath? ReadResolvedVfx()
    {
        string path = ReadUniquePath();
        KnownVfxFamily family = (KnownVfxFamily)_reader.ReadUInt16();
        RuntimeVfxEvidence evidence = (RuntimeVfxEvidence)_reader.ReadUInt32();
        AssetPathSource sources = (AssetPathSource)_reader.ReadUInt16();
        AssetPathContract contracts = (AssetPathContract)_reader.ReadByte();
        string[] searchTerms = ReadStringList();
        string[] actionNames = ReadStringList();
        VfxAnalysis? analysis = ReadVfxAnalysis();
        VfxTimelineContext context = (VfxTimelineContext)_reader.ReadByte();
        return _capture ? new ResolvedVfxPath(path, family, evidence, sources, contracts, searchTerms, analysis, context) { ActionNames = actionNames } : null;
    }

    private ObjectAssetCacheBgModel? ReadObservedModel()
    {
        string path = ReadTableString();
        string[] sources = ReadStringList();
        uint[] territoryIds = ReadTerritoryIds();
        string[] territoryNames = ReadStringList();
        string[] searchTerms = ReadStringList();
        return _capture ? new ObjectAssetCacheBgModel(path, sources, territoryIds, territoryNames, searchTerms) : null;
    }

    private ObjectAssetCacheRuntimeVfx? ReadRuntimeVfx()
    {
        string path = ReadTableString();
        RuntimeVfxEvidence evidence = (RuntimeVfxEvidence)_reader.ReadUInt32();
        VfxAnalysis? analysis = ReadVfxAnalysis();
        return _capture ? new ObjectAssetCacheRuntimeVfx(path, evidence, analysis) : null;
    }

    private ObjectAssetCacheTimelineReferencedVfxEntry? ReadTimelineReference()
    {
        string path = ReadTableString();
        RuntimeVfxEvidence evidence = (RuntimeVfxEvidence)_reader.ReadUInt32();
        VfxTimelineContext context = (VfxTimelineContext)_reader.ReadByte();
        return _capture ? new ObjectAssetCacheTimelineReferencedVfxEntry(path, evidence, context) : null;
    }

    private string[] ReadStringList() => ReadList(ReadCount(1), static r => r.ReadTableString());
    private uint[] ReadTerritoryIds() => ReadList(ReadCount(sizeof(uint)), static r => r._reader.ReadUInt32());

    private string ReadTableString()
    {
        int id = _reader.Read7BitEncodedInt();

        if ((uint)id >= (uint)_stringTable.Length)
        {
            throw new InvalidDataException("invalid cache string table id");
        }

        return _stringTable[id];
    }

    private string ReadUniquePath()
    {
        string path = ObjectResolvedPath.FromGamePath(ReadTableString()).Path;

        if (path.Length == 0)
        {
            throw new InvalidDataException("invalid cache asset path");
        }

        if (!(_assetPaths ??= new(_expectedCount, StringComparer.OrdinalIgnoreCase)).Add(path))
        {
            throw new InvalidDataException("duplicate cache asset path");
        }

        return path;
    }

    private int ReadCount(int minimumItemBytes)
    {
        int count = ReadNonNegativeInt();

        if (count > (_reader.BaseStream.Length - _reader.BaseStream.Position) / minimumItemBytes)
        {
            throw new InvalidDataException("cache count exceeds the remaining section data");
        }

        return count;
    }

    private int ReadNonNegativeInt()
    {
        int value = _reader.Read7BitEncodedInt();

        if (value < 0)
        {
            throw new InvalidDataException("negative cache count");
        }

        return value;
    }

    private Vector3 ReadVector3()
        => new(_reader.ReadSingle(), _reader.ReadSingle(), _reader.ReadSingle());

    private bool ReadFlag()
        => _reader.ReadByte() switch
        {
            0 => false,
            1 => true,
            _ => throw new InvalidDataException("invalid cache boolean"),
        };

    private VfxAnalysis? ReadVfxAnalysis()
    {
        if (!ReadFlag())
        {
            return null;
        }

        int schedulerCount = ReadNonNegativeInt();
        int schedulerItemCount = ReadNonNegativeInt();
        int schedulerTriggerCount = ReadNonNegativeInt();
        int timelineCount = ReadNonNegativeInt();
        int emitterCount = ReadNonNegativeInt();
        int particleCount = ReadNonNegativeInt();
        int modelCount = ReadNonNegativeInt();
        VfxDrawLayer drawLayer = (VfxDrawLayer)_reader.ReadSByte();
        int binderCount = ReadNonNegativeInt();
        int timelineBinderCount = ReadNonNegativeInt();
        VfxBinderTypes binderTypes = (VfxBinderTypes)_reader.ReadByte();
        VfxBinderProperties binderPropertyFlags = (VfxBinderProperties)_reader.ReadUInt16();
        VfxParticleTypes particleTypes = (VfxParticleTypes)_reader.ReadUInt16();
        VfxAnalysisFeatures featureFlags = (VfxAnalysisFeatures)_reader.ReadUInt16();
        VfxLoopBehavior loopBehavior = (VfxLoopBehavior)_reader.ReadByte();
        VfxLoopSource loopSources = (VfxLoopSource)_reader.ReadByte();

        return _capture ? new VfxAnalysis(
            schedulerCount,
            schedulerItemCount,
            schedulerTriggerCount,
            timelineCount,
            emitterCount,
            particleCount,
            modelCount,
            drawLayer,
            new VfxBinderFacts(
                binderCount,
                timelineBinderCount,
                binderTypes,
                binderPropertyFlags),
            particleTypes,
            featureFlags,
            new VfxLoopFacts(loopBehavior, loopSources)) : null;
    }

    private string[] ReadStringTable(ReadOnlySpan<byte> payload)
    {
        int count = ReadCount(minimumItemBytes: 1);
        string[] strings = new string[count];
        for (int i = 0; i < count; i++)
        {
            int length = ReadCount(minimumItemBytes: 1);
            int offset = (int)_reader.BaseStream.Position;
            strings[i] = CacheEncoding.GetString(payload.Slice(offset, length));
            _reader.BaseStream.Position = offset + length;
        }

        return strings;
    }
}
