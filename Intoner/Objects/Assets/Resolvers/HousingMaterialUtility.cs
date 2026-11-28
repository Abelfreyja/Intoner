using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using Intoner.Objects.Resources;

namespace Intoner.Objects.Assets;

internal static class HousingMaterialUtility
{
    public static bool TryGetWallpaperMaterialPath(string path, ushort variant, out string materialPath)
    {
        materialPath = string.Empty;
        path = ObjectResolvedPath.FromGamePath(path).Path;
        int separator = path.IndexOf("/material/", StringComparison.Ordinal);
        if (variant > 9999 || separator < 4 || path.Length - ".mtrl".Length < separator + 22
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
            LayoutFileReader reader = new(data, "furniture material");
            if (reader.Read<FileHeader>(0).Magic != LayoutFileReader.SharedGroupMagic)
            {
                return 0;
            }

            return GetWallpaperInstanceId(reader, CancellationToken.None);
        }
        catch (InvalidDataException)
        {
            return 0;
        }
    }

    public static byte GetWallpaperInstanceId(LayoutFileReader reader, CancellationToken cancellationToken)
    {
        WallpaperSlots slots = default;
        reader.VisitSections((section, _) => slots.VisitScene(section), cancellationToken, LayoutFileReader.SceneSection);
        return slots.InstanceId;
    }

    internal struct WallpaperSlots
    {
        private bool _invalid;
        private byte _instanceId;

        public readonly byte InstanceId => _invalid ? (byte)0 : _instanceId;

        public void VisitScene(LayoutFileReader scene)
        {
            if (_invalid)
            {
                return;
            }

            try
            {
                int housingOffset = scene.Read<int>(0x2C);

                if (housingOffset == 0)
                {
                    return;
                }

                int housing = scene.RelativeOffset(0, housingOffset, 0x30);
                int slotsOffset = scene.Read<int>(housing + 0x2C);

                if (slotsOffset == 0)
                {
                    return;
                }

                int slots = scene.RelativeOffset(housing, slotsOffset, 36);

                if ((scene.Read<uint>(slots) & 0xF) == 7)
                {
                    _instanceId = scene.Read<byte>(slots + 4);
                }
            }
            catch (InvalidDataException)
            {
                _invalid = true;
            }
        }
    }
}
