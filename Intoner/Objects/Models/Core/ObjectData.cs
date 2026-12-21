using Intoner.Objects.Resources;
using System.Text.Json.Serialization;

namespace Intoner.Objects.Models;

[Flags]
internal enum ObjectKind
{
    Light = 1,
    BgObject = 2,
    Furniture = 4,
    Vfx = 8,
}

internal static class ObjectKindExtensions
{
    public static string GetDisplayName(this ObjectKind kind)
        => kind switch
        {
            ObjectKind.BgObject  => "BgObject",
            ObjectKind.Furniture => "Furniture",
            ObjectKind.Vfx       => "VFX",
            ObjectKind.Light     => "Light",
            _                    => kind.ToString(),
        };
}

[
    JsonPolymorphic(TypeDiscriminatorPropertyName = "$type"),
    JsonDerivedType(typeof(LightModel), typeDiscriminator: "light"),
    JsonDerivedType(typeof(BgObjectModel), typeDiscriminator: "bgobject"),
    JsonDerivedType(typeof(FurnitureModel), typeDiscriminator: "furniture"),
    JsonDerivedType(typeof(VfxModel), typeDiscriminator: "vfx"),
]
internal abstract record ObjectData
{
    internal abstract ObjectKind Kind { get; }
    internal abstract string RootResourcePath { get; init; }

    internal abstract ObjectData? Sanitize();

    internal ObjectData? NormalizeRootResourcePath()
    {
        string path = ObjectResolvedPath.FromGamePath(RootResourcePath).Path;

        if (path.Length == 0 && !string.IsNullOrWhiteSpace(RootResourcePath))
            return null;

        return string.Equals(path, RootResourcePath, StringComparison.Ordinal) ? this : this with { RootResourcePath = path };
    }
}
