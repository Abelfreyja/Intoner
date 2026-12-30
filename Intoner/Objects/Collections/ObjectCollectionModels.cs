using Intoner.Objects.Resources;
using Intoner.Objects.Utils;
using System.Text.Json.Serialization;

namespace Intoner.Objects.Collections;

internal enum ObjectCollectionResolveState
{
    Ready,
    Resolving,
    WaitingForPenumbra,
    Inactive,
    ModMissing,
    ResolveFailed,
}

internal enum ObjectCollectionMaterializationState
{
    Current,
    Pending,
}

internal sealed record ObjectCollectionModSettings
{
    public string ModDirectory { get; init; } = string.Empty;
    public string ModName { get; init; } = string.Empty;
    public bool Enabled { get; init; } = true;
    public int Priority { get; init; }
    public Dictionary<string, List<string>> Settings { get; init; } = new(StringComparer.Ordinal);

    public bool Matches(ObjectCollectionModSettings other)
        => Enabled == other.Enabled && Priority == other.Priority
            && string.Equals(ModDirectory, other.ModDirectory, StringComparison.OrdinalIgnoreCase)
            && string.Equals(ModName, other.ModName, StringComparison.OrdinalIgnoreCase)
            && CollectionModSettingsUtility.AreEqual(Settings, other.Settings);
}

internal enum ObjectCollectionModSettingsGroupKind
{
    Single,
    Multi,
    Combining,
}

internal readonly record struct ObjectCollectionModSettingsOption(
    string Name,
    string Description,
    int Priority,
    bool DefaultSelected,
    bool Selected,
    bool Available,
    bool Visible);

internal sealed record ObjectCollectionModSettingsGroup
{
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;
    public ObjectCollectionModSettingsGroupKind Kind { get; init; }
    public bool HasOverride { get; init; }
    public bool Available { get; init; } = true;
    public IReadOnlyList<ObjectCollectionModSettingsOption> Options { get; init; } = [];
}

internal sealed record ObjectCollectionModSettingsView
{
    public ObjectCollectionResolveState ResolveState { get; init; } = ObjectCollectionResolveState.Inactive;
    public string StatusText { get; init; } = string.Empty;
    public IReadOnlyList<ObjectCollectionModSettingsGroup> Groups { get; init; } = [];
}

internal sealed record ObjectCollection
{
    public string CollectionId { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public List<ObjectCollectionModSettings> Entries { get; init; } = [];

    public static IComparer<ObjectCollection> NameOrder { get; } = Comparer<ObjectCollection>.Create(static (left, right) =>
    {
        int name = StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name);
        return name != 0 ? name : StringComparer.OrdinalIgnoreCase.Compare(left.CollectionId, right.CollectionId);
    });

    public ObjectCollection DeepCopy()
        => this with
        {
            Entries = Entries.ConvertAll(static entry => entry with { Settings = CollectionModSettingsUtility.CloneSettings(entry.Settings) }),
        };

    public bool HasSameEntries(ObjectCollection other)
    {
        if (Entries.Count != other.Entries.Count)
            return false;

        for (int i = 0; i < Entries.Count; ++i)
            if (!Entries[i].Matches(other.Entries[i]))
                return false;

        return true;
    }

    public static bool TryNormalize(ObjectCollection? record, out ObjectCollection normalized)
    {
        normalized = default!;
        if (record?.Entries is null)
            return false;

        string id = ObjectCollectionKeyUtility.NormalizeCollectionId(record.CollectionId);
        string name = TextUtility.TrimOrEmpty(record.Name);
        if (id.Length == 0 || name.Length == 0)
            return false;

        Dictionary<string, ObjectCollectionModSettings> entries = new(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in record.Entries)
        {
            if (entry is null || !CollectionModSettingsUtility.TryNormalize(entry.Settings, out var settings))
                return false;

            string directory = TextUtility.TrimOrEmpty(entry.ModDirectory);
            if (directory.Length != 0)
                entries[ObjectCollectionKeyUtility.NormalizeModDirectory(directory)] = entry with
                {
                    ModDirectory = directory,
                    ModName = TextUtility.TrimOrEmpty(entry.ModName),
                    Settings = settings,
                };
        }

        normalized = record with
        {
            CollectionId = id,
            Name = name,
            Entries = entries.Values.OrderByDescending(static entry => entry.Priority)
                .ThenBy(static entry => entry.ModName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(static entry => entry.ModDirectory, StringComparer.OrdinalIgnoreCase)
                .ToList(),
        };
        return true;
    }
}

internal sealed record ObjectCollectionSnapshot
{
    public ObjectCollection Record { get; init; } = new();
    public ObjectCollectionResolveState ResolveState { get; init; } = ObjectCollectionResolveState.Inactive;
    public string StatusText { get; init; } = string.Empty;
    public IReadOnlyList<string> Warnings { get; init; } = [];
    public bool KeepingLastGoodSnapshot { get; init; }
    public int RedirectCount { get; init; }
}

internal sealed record ObjectCollectionsFile
{
    [JsonRequired]
    public int Version { get; init; } = 1;
    [JsonRequired]
    public List<ObjectCollection> Collections { get; init; } = [];
}

internal readonly record struct ObjectAvailableMod(
    string ModDirectory,
    string ModName);

internal sealed record ObjectModResolveResult
{
    public bool IsComplete { get; init; } = true;
    public ObjectCollectionResolveState ResolveState { get; init; } = ObjectCollectionResolveState.Inactive;
    public string StatusText { get; init; } = string.Empty;
    public bool KeepLastGoodSnapshot { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
    public ObjectModRedirectSnapshot Redirects { get; init; } = ObjectModRedirectSnapshot.Empty;
}

internal sealed class ObjectModRedirectSnapshot
{
    private readonly PenumbraModResolver.PreparedRedirects[] _mods;
    private readonly CancellationToken[] _sourceChanges;

    public static readonly ObjectModRedirectSnapshot Empty = new([]);

    public ObjectModRedirectSnapshot(
        IReadOnlyList<PenumbraModResolver.PreparedRedirects> mods,
        params CancellationToken[] sourceChanges)
    {
        _mods = [.. mods];
        _sourceChanges = [.. sourceChanges];
    }

    public void ThrowIfChanged(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach (CancellationToken changes in _sourceChanges)
        {
            changes.ThrowIfCancellationRequested();
        }
    }

    public bool TryResolvePath(
        string requestedPath,
        out ObjectResolvedPath resolvedPath,
        CancellationToken cancellationToken)
    {
        ThrowIfChanged(cancellationToken);
        resolvedPath = default;

        if (!ObjectResourcePathUtility.TryNormalizeSupportedGamePath(requestedPath, out string normalizedPath))
        {
            return false;
        }

        foreach (PenumbraModResolver.PreparedRedirects mod in _mods)
        {
            if (mod.TryResolveNormalizedPath(normalizedPath, out resolvedPath, cancellationToken))
            {
                ThrowIfChanged(cancellationToken);
                return true;
            }
        }

        ThrowIfChanged(cancellationToken);
        return false;
    }
}
