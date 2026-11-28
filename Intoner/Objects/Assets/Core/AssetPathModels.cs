namespace Intoner.Objects.Assets;

[Flags]
internal enum AssetPathSource
{
    None                 = 0,
    SqpackCollision      = 1 << 0,
    RootExl              = 1 << 1,
    NativeFamilyResolver = 1 << 2,
    SharedGroup          = 1 << 3,
    RuntimeObserved      = 1 << 4,
    Persisted            = 1 << 5,
    GameData             = 1 << 6,
}

[Flags]
internal enum AssetPathContract
{
    None                 = 0,
    SqpackNamedLeak      = 1 << 0,
    ParsedFileReference  = 1 << 1,
    DeterministicBuilder = 1 << 2,
    SheetConvention      = 1 << 3,
    RuntimeObservation   = 1 << 4,
    PersistedCache       = 1 << 5,
}

internal enum AssetPathKind
{
    Unknown,
    Model,
    SharedGroup,
    Vfx,
    Timeline,
    Material,
    Eid,
}

internal enum GameAssetFileKind
{
    Unknown,
    Mdl,
    Sgb,
    Tmb,
    Sklb,
    Pap,
    Mtrl,
    Tex,
    Shpk,
    Avfx,
    Atex,
    Scd,
    Eid,
    Pcb,
}

[Flags]
internal enum KnownVfxFamily
{
    None       = 0,
    Common     = 1 << 0,
    Omen       = 1 << 1,
    Channeling = 1 << 2,
    Lockon     = 1 << 3,
    Event      = 1 << 4,
    Equipment  = 1 << 5,
    Weapon     = 1 << 6,
    Monster    = 1 << 7,
    DemiHuman  = 1 << 8,
    Accessory  = 1 << 9,
    LoVM       = 1 << 10,
    GroupPose  = 1 << 11,
}

internal sealed record KnownAssetPath(
    string Path,
    AssetPathKind Kind,
    AssetPathSource Sources,
    AssetPathContract Contracts,
    KnownVfxFamily VfxFamily,
    IReadOnlyList<string> SearchTerms);

internal static class AssetPathFlagExtensions
{
    public static bool HasAny(this AssetPathContract value, AssetPathContract flags)
        => (value & flags) != AssetPathContract.None;

    public static bool HasAll(this AssetPathContract value, AssetPathContract flags)
        => (value & flags) == flags;

    public static bool HasAny(this KnownVfxFamily value, KnownVfxFamily flags)
        => (value & flags) != KnownVfxFamily.None;

    public static bool HasAll(this KnownVfxFamily value, KnownVfxFamily flags)
        => (value & flags) == flags;
}
