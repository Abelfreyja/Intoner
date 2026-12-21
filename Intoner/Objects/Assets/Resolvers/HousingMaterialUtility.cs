using Intoner.Objects.Resources;

namespace Intoner.Objects.Assets;

internal static class HousingMaterialUtility
{
    public const ushort MaxWallpaperVariant = 9999;

    public static bool TryGetWallpaperMaterialPath(string path, ushort variant, out string materialPath)
    {
        materialPath = string.Empty;
        path = ObjectResolvedPath.FromGamePath(path).Path;
        int separator = path.IndexOf("/material/", StringComparison.Ordinal);
        if (variant > MaxWallpaperVariant || separator < 4 || path.Length - ".mtrl".Length < separator + 22
            || !GameAssetPathRules.IsFileKind(path, GameAssetFileKind.Mtrl)
            || path.AsSpan(separator - 4, 4).Contains('/') || path.AsSpan(separator + 18, 4).Contains('/'))
        {
            return false;
        }

        materialPath = string.Create(path.Length, (Path: path, Separator: separator, Variant: variant), static (buffer, state) =>
        {
            state.Path.AsSpan().CopyTo(buffer);
            state.Variant.TryFormat(buffer.Slice(state.Separator - 4, 4), out _, "D4", System.Globalization.CultureInfo.InvariantCulture);
            buffer.Slice(state.Separator - 4, 4).CopyTo(buffer.Slice(state.Separator + 18, 4));
        });
        return true;
    }

    public static byte GetWallpaperInstanceId(ReadOnlySpan<byte> data)
    {
        try
        {
            LayoutFileReader.SectionReader sections = new(new(data, "furniture material"));
            if (!sections.IsSharedGroup)
            {
                return 0;
            }

            byte? target = null;
            while (sections.TryRead(LayoutFileReader.SceneSection, out LayoutFileReader scene))
            {
                target ??= ReadWallpaperSlot(scene);
            }

            return target ?? 0;
        }
        catch (InvalidDataException)
        {
            return 0;
        }
    }

    public static byte ReadWallpaperSlot(LayoutFileReader scene)
    {
        try
        {
            int housingOffset = scene.Read<int>(0x2C);

            if (housingOffset == 0)
            {
                return 0;
            }

            int housing = scene.RelativeOffset(0, housingOffset, 0x30);
            int slotsOffset = scene.Read<int>(housing + 0x2C);

            if (slotsOffset == 0)
            {
                return 0;
            }

            int slots = scene.RelativeOffset(housing, slotsOffset, 36);
            return (scene.Read<uint>(slots) & 0xF) == 7 ? scene.Read<byte>(slots + 4) : (byte)0;
        }
        catch (InvalidDataException)
        {
            return 0;
        }
    }
}
