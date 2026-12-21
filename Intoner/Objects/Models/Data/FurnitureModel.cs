using FFXIVClientStructs.FFXIV.Client.LayoutEngine.Group;
using Intoner.Objects.Utils;
using System.Numerics;

namespace Intoner.Objects.Models;

internal sealed record FurnitureColorModel
{
    public byte StainId { get; init; }
    public bool UseCustomColor { get; init; }
    public Vector4 CustomColor { get; init; } = Vector4.One;

    public bool HasManualColor
        => UseCustomColor || StainId != 0;

    public bool HasSameDye(FurnitureColorModel other)
        => UseCustomColor == other.UseCustomColor && (UseCustomColor
            ? NumericsUtility.IsNearlyEqual(CustomColor, other.CustomColor)
            : StainId == other.StainId);
}

internal sealed record FurnitureModel : ObjectData
{
    internal override ObjectKind Kind => ObjectKind.Furniture;
    internal override string RootResourcePath { get => SharedGroupPath; init => SharedGroupPath = value; }

    public string SharedGroupPath { get; init; } = string.Empty;
    public bool CameraCollision { get; init; } = true;
    public bool SoundEnabled { get; init; } = true;
    public FurnitureColorModel Color { get; init; } = new();
    public float Transparency { get; init; }
    public ObjectOutlineColor OutlineColor { get; init; }
    public uint HousingRowId { get; init; }
    public uint ItemRowId { get; init; }
    public Guid? AttachmentParentId { get; init; }
    public FurnitureMaterialItemModel? MaterialItem { get; init; }

    public bool NeedsDrawUpdate(FurnitureModel previous)
        => !NumericsUtility.IsNearlyEqual(previous.Transparency, Transparency) || previous.OutlineColor != OutlineColor;

    public bool RequiresRecreateToClearColor(FurnitureModel previousModel)
        => previousModel.Color.HasManualColor && !Color.HasManualColor;

    internal override FurnitureModel? Sanitize()
    {
        if (Color is null || !float.IsFinite(Transparency) || !NumericsUtility.IsFinite(Color.CustomColor))
            return null;

        return this with
        {
            Color = Color with
            {
                StainId = Math.Min(Color.StainId, (byte)(SharedGroupLayoutInstance.ObjectStainCount - 1)),
                CustomColor = ColorUtility.ClampOpaqueNormalizedColor(Color.CustomColor),
            },
            Transparency = Math.Clamp(Transparency, 0f, 1f),
            OutlineColor = Enum.IsDefined(OutlineColor) ? OutlineColor : ObjectOutlineColor.None,
        };
    }
}
