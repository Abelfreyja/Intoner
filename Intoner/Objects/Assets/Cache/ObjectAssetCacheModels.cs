using Dalamud.Game;
using System.Text.Json.Serialization;

namespace Intoner.Objects.Assets.Cache;

[Flags]
internal enum ObjectAssetCacheSectionSet
{
    None                   = 0,
    StaticCollisionPaths   = 1 << 0,
    StaticBgObjects        = 1 << 1,
    StaticResolvedVfx      = 1 << 2,
    BgModels               = 1 << 3,
    RuntimeVfx             = 1 << 4,
    TimelineReferencedVfx  = 1 << 5,
    AllStatic              = StaticCollisionPaths | StaticBgObjects | StaticResolvedVfx,
    RuntimeOverlay         = BgModels | RuntimeVfx | TimelineReferencedVfx,
    All                    = AllStatic | RuntimeOverlay,
}

internal static class ObjectAssetCacheSectionSetExtensions
{
    private static readonly ObjectAssetCacheSectionDescriptor[] SectionDescriptors =
    [
        new(ObjectAssetCacheSectionKind.StaticCollisionPaths,  "staticCollisionPaths",  ObjectAssetCacheSectionSet.StaticCollisionPaths),
        new(ObjectAssetCacheSectionKind.StaticBgObjects,       "staticBgObjects",       ObjectAssetCacheSectionSet.StaticBgObjects),
        new(ObjectAssetCacheSectionKind.StaticResolvedVfx,     "staticResolvedVfx",     ObjectAssetCacheSectionSet.StaticResolvedVfx),
        new(ObjectAssetCacheSectionKind.BgModels,              "bgModels",              ObjectAssetCacheSectionSet.BgModels),
        new(ObjectAssetCacheSectionKind.RuntimeVfx,            "runtimeVfx",            ObjectAssetCacheSectionSet.RuntimeVfx),
        new(ObjectAssetCacheSectionKind.TimelineReferencedVfx, "timelineReferencedVfx", ObjectAssetCacheSectionSet.TimelineReferencedVfx),
    ];

    private static readonly IReadOnlyDictionary<ObjectAssetCacheSectionKind, ObjectAssetCacheSectionDescriptor> DescriptorByKind =
        SectionDescriptors.ToDictionary(static descriptor => descriptor.Kind);

    private static readonly IReadOnlyDictionary<string, ObjectAssetCacheSectionDescriptor> DescriptorByManifestName =
        SectionDescriptors.ToDictionary(static descriptor => descriptor.ManifestName, StringComparer.Ordinal);

    public static bool Contains(this ObjectAssetCacheSectionSet sections, ObjectAssetCacheSectionKind kind)
        => sections.HasAny(kind.ToSectionSet());

    public static bool HasAny(this ObjectAssetCacheSectionSet sections, ObjectAssetCacheSectionSet flags)
        => (sections & flags) != ObjectAssetCacheSectionSet.None;

    public static ObjectAssetCacheSectionSet ToSectionSet(this ObjectAssetCacheSectionKind kind)
        => DescriptorByKind.TryGetValue(kind, out ObjectAssetCacheSectionDescriptor descriptor)
            ? descriptor.SectionSet
            : ObjectAssetCacheSectionSet.None;

    public static IEnumerable<ObjectAssetCacheSectionDescriptor> EnumerateDescriptors(this ObjectAssetCacheSectionSet sections)
    {
        foreach (ObjectAssetCacheSectionDescriptor descriptor in SectionDescriptors)
        {
            if (sections.HasAny(descriptor.SectionSet))
            {
                yield return descriptor;
            }
        }
    }

    public static IEnumerable<ObjectAssetCacheSectionDescriptor> EnumerateDescriptors()
        => SectionDescriptors;

    public static bool TryParseSectionKind(string value, out ObjectAssetCacheSectionKind kind)
    {
        if (DescriptorByManifestName.TryGetValue(value, out ObjectAssetCacheSectionDescriptor descriptor))
        {
            kind = descriptor.Kind;
            return true;
        }

        kind = ObjectAssetCacheSectionKind.Unknown;
        return false;
    }

    public static string ToManifestName(this ObjectAssetCacheSectionKind kind)
        => DescriptorByKind.TryGetValue(kind, out ObjectAssetCacheSectionDescriptor descriptor)
            ? descriptor.ManifestName
            : throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
}

internal readonly record struct ObjectAssetCacheSectionDescriptor(
    ObjectAssetCacheSectionKind Kind,
    string ManifestName,
    ObjectAssetCacheSectionSet SectionSet);

internal readonly record struct ObjectAssetCacheLoadRequest(
    string? GameVersion,
    string? SqpackIndexFingerprint,
    ClientLanguage Language,
    ObjectAssetCacheSectionSet Sections)
{
    public ObjectAssetCacheSectionSet GetReusableSections(ObjectAssetCacheDirectory? directory)
        => directory is not null && directory.Manifest.MatchesBuildIdentity(this)
            ? directory.GetReusableSections(Sections)
            : ObjectAssetCacheSectionSet.None;
}

internal sealed record ObjectAssetCacheBgModel(
    string Path,
    IReadOnlyList<string> Sources,
    IReadOnlyList<uint> TerritoryIds,
    IReadOnlyList<string> TerritoryNames,
    IReadOnlyList<string> SearchTerms);

internal sealed record ObjectAssetCacheRuntimeVfx(
    string Path,
    RuntimeVfxEvidence Evidence,
    VfxAnalysis? Analysis);

internal sealed record ObjectAssetCacheTimelineReferencedVfxEntry(
    string Path,
    RuntimeVfxEvidence Evidence,
    VfxTimelineContext Context);

internal sealed record ObjectAssetCacheManifest(
    int SchemaVersion,
    int FormatVersion,
    string? GameVersion,
    string? SqpackIndexFingerprint,
    [property: JsonRequired] ClientLanguage Language,
    DateTime CreatedUtc,
    IReadOnlyList<ObjectAssetCacheFile> Files)
{
    public static ObjectAssetCacheManifest Create(ObjectAssetCacheSnapshot snapshot, IReadOnlyList<ObjectAssetCacheFile> files)
        => new(ObjectAssetCacheService.SchemaVersion, ObjectAssetCacheSerializer.FormatVersion,
            snapshot.GameVersion, snapshot.SqpackIndexFingerprint, snapshot.Language, DateTime.UtcNow, files);

    public bool MatchesBuildIdentity(ObjectAssetCacheLoadRequest request)
        => !string.IsNullOrWhiteSpace(request.GameVersion)
        && !string.IsNullOrWhiteSpace(request.SqpackIndexFingerprint)
        && MatchesIdentity(request.GameVersion, request.SqpackIndexFingerprint, request.Language);

    public bool MatchesSaveIdentity(ObjectAssetCacheSnapshot snapshot)
        => MatchesIdentity(snapshot.GameVersion, snapshot.SqpackIndexFingerprint, snapshot.Language);

    private bool MatchesIdentity(string? gameVersion, string? fingerprint, ClientLanguage language)
        => Enum.IsDefined(language) && Language == language
        && string.Equals(NormalizeIdentityValue(GameVersion), NormalizeIdentityValue(gameVersion), StringComparison.OrdinalIgnoreCase)
        && string.Equals(NormalizeIdentityValue(SqpackIndexFingerprint), NormalizeIdentityValue(fingerprint), StringComparison.Ordinal);

    private static string? NormalizeIdentityValue(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value;
}

internal sealed record ObjectAssetCacheFile(string CacheFileName, long PayloadLength, IReadOnlyList<ObjectAssetCacheManifestSection> Sections)
{
    [JsonIgnore]
    public ObjectAssetCacheSectionSet SectionSet => Sections.Aggregate(ObjectAssetCacheSectionSet.None,
        static (set, section) => set | section.SectionKind.ToSectionSet());
}

internal sealed class ObjectAssetCacheDirectory
{
    public ObjectAssetCacheManifest Manifest { get; }
    public IReadOnlyDictionary<ObjectAssetCacheSectionKind, ObjectAssetCacheManifestSection> Sections { get; }
    private readonly ObjectAssetCacheSectionSet _reusableSections;
    public ObjectAssetCacheSectionSet CompleteSections { get; }

    public ObjectAssetCacheDirectory(ObjectAssetCacheManifest manifest)
    {
        if (!Enum.IsDefined(manifest.Language))
        {
            throw new InvalidDataException("invalid cache client language");
        }

        if (manifest.Files is null || manifest.Files.Count > 2)
            throw new InvalidDataException("invalid cache payload list");

        Dictionary<ObjectAssetCacheSectionKind, ObjectAssetCacheManifestSection> map = [];
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        ObjectAssetCacheSectionSet available = ObjectAssetCacheSectionSet.None;
        foreach (ObjectAssetCacheFile file in manifest.Files)
        {
            if (file is null || !IsPayloadFileName(file.CacheFileName) || !names.Add(file.CacheFileName)
                || file.PayloadLength < 0 || file.Sections is null)
                throw new InvalidDataException("invalid cache payload metadata");

            long offset = 0;
            foreach (ObjectAssetCacheManifestSection section in file.Sections.OrderBy(static section => section?.Offset))
            {
                ObjectAssetCacheSectionKind kind = section?.SectionKind ?? ObjectAssetCacheSectionKind.Unknown;
                if (section is null || kind == ObjectAssetCacheSectionKind.Unknown
                    || section.AwaitingNativePaths && kind is not (ObjectAssetCacheSectionKind.StaticBgObjects or ObjectAssetCacheSectionKind.StaticResolvedVfx)
                    || section.Count < 0 || section.Offset != offset || section.Length <= 0
                    || section.Length > file.PayloadLength - offset || !IsSha256Hash(section.Hash)
                    || !map.TryAdd(kind, section))
                    throw new InvalidDataException("invalid cache section metadata");

                offset += section.Length;
                ObjectAssetCacheSectionSet flag = kind.ToSectionSet();
                available |= flag;

                if (!section.AwaitingNativePaths)
                    CompleteSections |= flag;
            }

            if (offset != file.PayloadLength)
                throw new InvalidDataException("cache sections do not cover the payload");
        }

        Manifest = manifest;
        Sections = map;
        _reusableSections = available;
    }

    public ObjectAssetCacheSectionSet GetReusableSections(ObjectAssetCacheSectionSet requested)
        => requested & _reusableSections;

    public ObjectAssetCacheSectionSet GetConflictingObservations(ObjectAssetCacheSnapshot snapshot)
    {
        ObjectAssetCacheSectionSet changed = ObjectAssetCacheSectionSet.None;
        var mergeable = (ObjectAssetCacheSectionSet.RuntimeOverlay | ObjectAssetCacheSectionSet.StaticResolvedVfx)
            & ~(snapshot.AwaitingNativePaths & CompleteSections);
        foreach (var descriptor in GetReusableSections(snapshot.Sections & mergeable).EnumerateDescriptors())
        {
            var section = Sections[descriptor.Kind];
            string? baseline = snapshot.SectionHashes.GetValueOrDefault(descriptor.Kind);
            if (string.Equals(baseline, section.Hash, StringComparison.OrdinalIgnoreCase))
                continue;

            if (descriptor.Kind == ObjectAssetCacheSectionKind.StaticResolvedVfx
                && (baseline is null || !snapshot.StaticResolvedVfxEntries.Any(static row => row.Analysis is null)))
                continue;

            changed |= descriptor.SectionSet;
        }
        return changed;
    }

    public static bool IsPayloadFileName(string? name)
        => name is { Length: 45 } && name.StartsWith("assets.", StringComparison.Ordinal)
        && name.EndsWith(".cache", StringComparison.Ordinal) && Guid.TryParseExact(name.AsSpan(7, 32), "N", out _);

    private static bool IsSha256Hash(string? hash)
        => hash is { Length: 64 } && hash.All(Uri.IsHexDigit);
}

internal sealed record ObjectAssetCacheManifestSection(
    string Kind,
    int Count,
    long Offset,
    int Length,
    string Hash)
{
    [JsonIgnore]
    public ObjectAssetCacheSectionKind SectionKind
        => !string.IsNullOrEmpty(Kind) && ObjectAssetCacheSectionSetExtensions.TryParseSectionKind(Kind, out var kind)
            ? kind : ObjectAssetCacheSectionKind.Unknown;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AwaitingNativePaths { get; init; }
}

internal enum ObjectAssetCacheSectionKind : byte
{
    Unknown                = 0,
    StaticCollisionPaths   = 1,
    StaticBgObjects        = 2,
    StaticResolvedVfx      = 3,
    BgModels               = 4,
    RuntimeVfx             = 5,
    TimelineReferencedVfx  = 6,
}

internal sealed record ObjectAssetCacheSerializedData(
    IReadOnlyList<ReadOnlyMemory<byte>> Chunks,
    IReadOnlyList<ObjectAssetCacheManifestSection> Sections,
    long PayloadLength);

internal sealed record ObjectAssetCacheSectionPayload(
    int Count,
    ReadOnlyMemory<byte> Payload)
{
    public bool AwaitingNativePaths { get; init; }
}