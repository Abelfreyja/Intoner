using Intoner.Objects.Resources;
using Microsoft.Extensions.Logging;
using System.Buffers.Binary;
using System.Reflection.PortableExecutable;
using System.Text;

namespace Intoner.Objects.Assets;

internal static class NativeAssetPathReader
{
    public static AssetDependencyPaths TryRead(IObjectAssetGameData gameData, ILogger logger, CancellationToken cancellationToken)
    {
        try
        {
            AssetDependencyPaths references = gameData.ReadNativeAssetPaths(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return references;
        }
        catch (Exception ex) when (ObjectAssetFileUtility.IsReadFailure(ex))
        {
            cancellationToken.ThrowIfCancellationRequested();
            logger.LogWarning(ex, "failed to read native asset references");
            return AssetDependencyPaths.Incomplete;
        }
    }

    public static IReadOnlyList<string> Read(string executablePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using FileStream stream = ObjectAssetFileUtility.OpenSharedRead(executablePath);
        try
        {
            using PEReader image = new(stream);

            if (image.PEHeaders.CoffHeader.Machine != Machine.Amd64 || image.PEHeaders.PEHeader?.Magic != PEMagic.PE32Plus)
            {
                throw new InvalidDataException("unsupported game executable image");
            }

            PEMemoryBlock section = image.GetSectionData(".rdata");

            if (section.Length == 0)
            {
                throw new InvalidDataException("game executable has no constant data section");
            }

            return Collect(section.GetContent().AsSpan(), cancellationToken);
        }
        catch (BadImageFormatException ex)
        {
            throw new InvalidDataException("invalid game executable image", ex);
        }
    }

    internal static IReadOnlyList<string> Collect(ReadOnlySpan<byte> data, CancellationToken cancellationToken)
    {
        HashSet<string> paths = new(StringComparer.OrdinalIgnoreCase);
        CollectStrings(data, 1, paths, cancellationToken);
        CollectStrings(data, 2, paths, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return paths.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static void CollectStrings(ReadOnlySpan<byte> data, int width, HashSet<string> paths, CancellationToken cancellationToken)
    {
        int start = 0;
        for (int offset = 0; offset <= data.Length - width; offset += width)
        {
            if ((offset & 4095) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            int value = width == 1 ? data[offset] : BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);

            if (value is >= 32 and <= 126)
            {
                continue;
            }

            int length = (offset - start) / width;

            if (value == 0 && length is > 5 and < ObjectResourcePathEncoding.MaxGamePathByteCount
                && (data[start] | 0x20) is 'b' or 'c' or 'v' or 'e' or 'f')
            {
                ReadOnlySpan<byte> literal = data[start..offset];
                string text = width == 1 ? Encoding.ASCII.GetString(literal) : Encoding.Unicode.GetString(literal);
                string path = NormalizePath(text);

                if (path.Length > 0)
                {
                    paths.Add(path);
                }
            }

            start = offset + width;
        }
    }

    private static string NormalizePath(string text)
    {
        foreach (char character in text.AsSpan())
        {
            if (character == '\\' || !GameAssetPathRules.IsAsciiPathCharacter(character))
            {
                return string.Empty;
            }
        }

        string path = ObjectResolvedPath.FromGamePath(text).Path;
        bool catalogAsset = ObjectAssetPathRules.ClassifyKnownAssetPathNormalized(path) switch
        {
            AssetPathKind.Model or AssetPathKind.SharedGroup => true,
            AssetPathKind.Vfx => GameAssetPathRules.IsBackgroundPath(path)
                || path.StartsWith("vfx/", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("chara/", StringComparison.OrdinalIgnoreCase),
            _ => ObjectAssetPathRules.IsCatalogLayoutPath(path),
        };

        if (catalogAsset)
        {
            return path;
        }

        ReadOnlySpan<char> token = path.AsSpan();
        int level = token.LastIndexOf("/level/", StringComparison.OrdinalIgnoreCase);

        if (level >= 4 && (token.StartsWith("ex", StringComparison.OrdinalIgnoreCase) || token.StartsWith("ffxiv/", StringComparison.OrdinalIgnoreCase)
            || token.StartsWith("bg/", StringComparison.OrdinalIgnoreCase)))
        {
            ReadOnlySpan<char> name = token[(level + 7)..];

            ReadOnlySpan<char> parent = token[..level];
            parent = parent[(parent.LastIndexOf('/') + 1)..];

            if (name.Length == 4 && parent.Equals(name, StringComparison.OrdinalIgnoreCase)
                && char.IsAsciiLetter(name[0]) && char.IsAsciiDigit(name[1])
                && char.IsAsciiLetter(name[2]) && char.IsAsciiLetterOrDigit(name[3]))
            {
                return GameDataAssetPathUtility.BuildTerritoryLayoutPath(path);
            }
        }

        return string.Empty;
    }
}
