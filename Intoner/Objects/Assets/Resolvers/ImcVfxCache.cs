using Lumina.Data.Files;
using System.Numerics;

namespace Intoner.Objects.Assets;

/// <summary> caches the effect ids for each IMC part and variant during discovery </summary>
internal sealed class ImcVfxCache(IObjectAssetFiles files, CancellationToken cancellationToken)
{
    private readonly Dictionary<string, ReadOnlyMemory<byte>[]> _partsByPath = new(StringComparer.OrdinalIgnoreCase);
    public bool IsComplete { get; private set; } = true;

    public ReadOnlySpan<byte> GetEffectIds(string path, int part)
    {
        cancellationToken.ThrowIfCancellationRequested();
        path = GameAssetPathRules.NormalizeGamePath(path);
        if (path.Length == 0)
        {
            return [];
        }

        if (!_partsByPath.TryGetValue(path, out ReadOnlyMemory<byte>[]? parts))
        {
            parts = ReadParts(path);
            cancellationToken.ThrowIfCancellationRequested();
            _partsByPath.Add(path, parts);
        }

        return (uint)part < parts.Length ? parts[part].Span : [];
    }

    private ReadOnlyMemory<byte>[] ReadParts(string path)
    {
        bool exists = files.FileExists(path);
        cancellationToken.ThrowIfCancellationRequested();
        if (!exists)
        {
            return [];
        }

        ImcFile? file;
        try
        {
            file = files.GetFile<ImcFile>(path);
        }
        catch (Exception ex) when (ObjectAssetFileUtility.IsReadFailure(ex))
        {
            file = null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (file is null)
        {
            IsComplete = false;
            return [];
        }

        uint mask = file.PartMask;
        ReadOnlyMemory<byte>[] parts = mask == 0 ? [] : new ReadOnlyMemory<byte>[BitOperations.Log2(mask) + 1];
        foreach (ImcFile.ImageChangeParts part in file.GetParts())
        {
            if (mask == 0)
            {
                break;
            }

            byte[] effects = new byte[part.Variants.Length + 1];
            effects[0] = part.DefaultVariant.VfxId;
            for (int i = 0; i < part.Variants.Length; ++i)
            {
                cancellationToken.ThrowIfCancellationRequested();
                effects[i + 1] = part.Variants[i].VfxId;
            }

            parts[BitOperations.TrailingZeroCount(mask)] = effects;
            mask &= mask - 1;
        }

        return parts;
    }
}
