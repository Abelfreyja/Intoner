using System.Buffers;
using System.Collections.Frozen;

namespace Intoner.Objects.Assets;

internal static class GameAssetPathRules
{
    public const string IndoorHousingPrefix = "bgcommon/hou/indoor/";
    public const string OutdoorHousingPrefix = "bgcommon/hou/outdoor/";

    public static readonly SearchValues<byte> AsciiPathCharacters
        = SearchValues.Create("abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_-/\\:."u8);

    private static readonly FrozenDictionary<string, GameAssetFileKind>.AlternateLookup<ReadOnlySpan<char>> FileKinds
        = Enum.GetValues<GameAssetFileKind>().Where(static kind => kind != GameAssetFileKind.Unknown)
            .ToFrozenDictionary(static kind => GetExtension(kind)!, StringComparer.OrdinalIgnoreCase)
            .GetAlternateLookup<ReadOnlySpan<char>>();

    public static bool IsBackgroundPath(ReadOnlySpan<char> path, StringComparison comparison = StringComparison.OrdinalIgnoreCase)
        => path.StartsWith("bg/", comparison) || path.StartsWith("bgcommon/", comparison);

    public static bool IsAsciiPathCharacter(char value)
        => char.IsAscii(value) && AsciiPathCharacters.Contains((byte)value);

    public static GameAssetFileKind ClassifyNormalizedFilePath(ReadOnlySpan<char> path)
    {
        int extension = path.LastIndexOf('.');
        return extension >= 0 && FileKinds.TryGetValue(path[extension..], out GameAssetFileKind kind)
            ? kind : GameAssetFileKind.Unknown;
    }

    public static bool IsFileKind(string path, GameAssetFileKind kind)
        => GetExtension(kind) is { } extension && path.AsSpan().TrimEnd().EndsWith(extension, StringComparison.OrdinalIgnoreCase);

    private static string? GetExtension(GameAssetFileKind kind)
        => kind switch
        {
            GameAssetFileKind.Mdl => ".mdl",
            GameAssetFileKind.Pcb => ".pcb",
            GameAssetFileKind.Sgb => ".sgb",
            GameAssetFileKind.Tmb => ".tmb",
            GameAssetFileKind.Sklb => ".sklb",
            GameAssetFileKind.Pap => ".pap",
            GameAssetFileKind.Mtrl => ".mtrl",
            GameAssetFileKind.Tex => ".tex",
            GameAssetFileKind.Shpk => ".shpk",
            GameAssetFileKind.Avfx => ".avfx",
            GameAssetFileKind.Atex => ".atex",
            GameAssetFileKind.Scd => ".scd",
            GameAssetFileKind.Eid => ".eid",
            _ => null,
        };

    public static string NormalizeGamePath(string path)
        => string.IsNullOrWhiteSpace(path)
            ? string.Empty
            : path.Trim().Replace('\\', '/').TrimStart('/');

    public static bool TryNormalizeGamePath(string path, out string normalizedPath)
    {
        normalizedPath = NormalizeGamePath(path);
        return normalizedPath.Length > 0;
    }
}
