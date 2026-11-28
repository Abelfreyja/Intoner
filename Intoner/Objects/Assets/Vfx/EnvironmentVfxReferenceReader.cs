using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using Intoner.Objects.Resources;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;

namespace Intoner.Objects.Assets;

internal static class EnvironmentVfxReferenceReader
{
    public static IReadOnlyList<string> Collect(ReadOnlySpan<byte> data, string sourcePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        LayoutFileReader file = new(data, sourcePath);
        FileHeader header = file.Read<FileHeader>(0);

        if (header.Magic != 0x42564E45 || header.TotalSize < 36 || header.NumSections != 1)
        {
            throw file.Invalid("unsupported ENVB header");
        }

        file = file.View(0, header.TotalSize);

        if (file.Read<uint>(12) != 0x53564E45 || file.Read<int>(20) != 6)
        {
            throw file.Invalid("unsupported ENVS version");
        }

        LayoutFileReader contents = file.View(20, file.Length - 20);
        int weatherCount = contents.Read<int>(8);
        int weatherTable = contents.ArrayOffset<Weather>(0, contents.Read<int>(4), weatherCount);
        HashSet<string> paths = new(StringComparer.OrdinalIgnoreCase);
        for (int weatherIndex = 0; weatherIndex < weatherCount; ++weatherIndex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int weatherOffset = weatherTable + weatherIndex * Unsafe.SizeOf<Weather>();
            Weather weather = contents.Read<Weather>(weatherOffset);
            int entries = contents.ArrayOffset<Entry>(weatherOffset, weather.OffsetEntries, weather.NumEntries);
            for (int entryIndex = 0; entryIndex < weather.NumEntries; ++entryIndex)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int entryOffset = entries + entryIndex * Unsafe.SizeOf<Entry>();
                Entry entry = contents.Read<Entry>(entryOffset);

                if (entry.Type != 11)
                {
                    continue;
                }

                int keyframes = contents.ArrayOffset<int>(entryOffset, entry.OffsetKeyframes, entry.NumKeyframes);
                for (int keyIndex = 0; keyIndex < entry.NumKeyframes; ++keyIndex)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int keyOffset = contents.RelativeOffset(keyframes, contents.Read<int>(keyframes + (long)keyIndex * sizeof(int)), Unsafe.SizeOf<VfxKeyframe>());
                    VfxKeyframe keyframe = contents.Read<VfxKeyframe>(keyOffset);

                    if (keyframe.NumPaths is < 0 or > 2)
                    {
                        throw contents.Invalid("invalid environment VFX slot count");
                    }

                    int pathTable = contents.ArrayOffset<int>(keyOffset, keyframe.OffsetPaths, keyframe.NumPaths);
                    for (int pathIndex = 0; pathIndex < keyframe.NumPaths; ++pathIndex)
                    {
                        string path = ObjectResolvedPath.FromGamePath(contents.ReadString(contents.RelativeOffset(
                            pathTable, contents.Read<int>(pathTable + (long)pathIndex * sizeof(int)), 1))).Path;

                        if (GameAssetPathRules.IsFileKind(path, GameAssetFileKind.Avfx))
                        {
                            paths.Add(path);
                        }
                        else if (path.Length > 0)
                        {
                            throw contents.Invalid("invalid environment VFX path");
                        }
                    }
                }
            }
        }

        return paths.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct Weather
    {
        [FieldOffset(0)] public int OffsetEntries;
        [FieldOffset(4)] public int NumEntries;
    }

    [StructLayout(LayoutKind.Explicit, Size = 12)]
    private struct Entry
    {
        [FieldOffset(0)] public int OffsetKeyframes;
        [FieldOffset(4)] public int NumKeyframes;
        [FieldOffset(8)] public int Type;
    }

    [StructLayout(LayoutKind.Explicit, Size = 48)]
    private struct VfxKeyframe
    {
        [FieldOffset(4)] public int OffsetPaths;
        [FieldOffset(8)] public int NumPaths;
    }
}
