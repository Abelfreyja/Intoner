using Intoner.Objects.Resources;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;

namespace Intoner.Objects.Assets;

internal static class EnvironmentVfxReferenceReader
{
    public static IReadOnlyList<string> Collect(ReadOnlySpan<byte> data, string sourcePath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnvironmentFileReader environment = new(data, sourcePath);
        var contents = environment.Contents;
        HashSet<string> paths = new(StringComparer.OrdinalIgnoreCase);
        for (int weatherIndex = 0; weatherIndex < environment.Count; ++weatherIndex)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entries = environment.ReadEntries(weatherIndex, out _, out int origin);
            for (int entryIndex = 0; entryIndex < entries.Length; ++entryIndex)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = entries[entryIndex];
                if (entry.Type != 11)
                {
                    continue;
                }

                var offsets = environment.ReadKeyframes(origin, entryIndex, entry, out int keyframes);
                foreach (int offset in offsets)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    int keyOffset = contents.RelativeOffset(keyframes, offset, Unsafe.SizeOf<VfxKeyframe>());
                    VfxKeyframe keyframe = contents.Read<VfxKeyframe>(keyOffset);

                    if (keyframe.NumPaths is < 0 or > 2)
                    {
                        throw contents.Invalid("invalid environment VFX slot count");
                    }

                    var pathOffsets = contents.ReadArray<int>(keyOffset, keyframe.OffsetPaths, keyframe.NumPaths, out int pathTable);
                    foreach (int pathOffset in pathOffsets)
                    {
                        string path = ObjectResolvedPath.FromGamePath(contents.ReadString(contents.RelativeOffset(
                            pathTable, pathOffset, 1))).Path;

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

    [StructLayout(LayoutKind.Explicit, Size = 48)]
    private struct VfxKeyframe
    {
        [FieldOffset(4)] public int OffsetPaths;
        [FieldOffset(8)] public int NumPaths;
    }
}
