namespace Intoner.Objects.Assets;

internal static class VfxPathClassifier
{
    private const string EmotePrefix = "vfx/emote_sp/";
    internal const string CutsceneCategory = "Cutscene";
    internal const string ActionCategory = "Action";

    private const string CraftingEffectPrefix = "vfx/live/craft/eff/";
    private const string GatheringEffectPrefix = "vfx/live/gather/eff/";

    private static readonly string[] NativeTerms = ["native asset"];
    private static readonly string[] NativeCraftingTerms = ["native asset", "crafting"];
    private static readonly string[] NativeGatheringActionTerms = ["native asset", "gathering action"];
    private static readonly string[] NativeGatheringPointTerms = ["native asset", "gathering point"];

    private sealed record PathRule(string Category, KnownVfxFamily Family, string[] Prefixes);

    private static readonly PathRule[] Rules =
    [
        new("Common", KnownVfxFamily.Common, [GameDataAssetPathUtility.CommonEffectFolder + "/"]),
        new("Omen", KnownVfxFamily.Omen, [GameDataAssetPathUtility.OmenEffectFolder + "/"]),
        new("Channeling", KnownVfxFamily.Channeling, [GameDataAssetPathUtility.ChannelingEffectFolder + "/"]),
        new("Lockon", KnownVfxFamily.Lockon, [GameDataAssetPathUtility.LockonEffectFolder + "/"]),
        new("Event", KnownVfxFamily.Event, [GameDataAssetPathUtility.CutEventEffectFolder + "/"]),
        new("Group Pose", KnownVfxFamily.Event | KnownVfxFamily.GroupPose, [GameDataAssetPathUtility.GroupPoseEffectFolder + "/"]),
        new("Equipment", KnownVfxFamily.Equipment, ["chara/equipment/", "vfx/equipment/eff/"]),
        new("Accessory", KnownVfxFamily.Accessory, ["chara/accessory/", "vfx/accessory/eff/"]),
        new("Weapon", KnownVfxFamily.Weapon, ["chara/weapon/", GameDataAssetPathUtility.SharedWeaponEffectFolder + "/"]),
        new("Monster", KnownVfxFamily.Monster, ["chara/monster/", GameDataAssetPathUtility.SharedMonsterEffectFolder + "/", "vfx/monster/m####/eff/"]),
        new("Demihuman", KnownVfxFamily.DemiHuman, ["chara/demihuman/", "vfx/demihuman/eff/", "vfx/monster/d####/eff/"]),
        new("Lord of Verminion", KnownVfxFamily.LoVM, [GameDataAssetPathUtility.LoVmEffectFolder + "/"]),
        new(CutsceneCategory, KnownVfxFamily.None, ["vfx/cut/"]),
        new(ActionCategory, KnownVfxFamily.None, ["vfx/action/"]),
        new("Emote", KnownVfxFamily.None, [EmotePrefix]),
        new("Leve", KnownVfxFamily.None, ["vfx/guild/gl1_plate/eff/", "vfx/guild/gl2_card/eff/"]),
        new("Crafting", KnownVfxFamily.None, [CraftingEffectPrefix]),
        new("Gathering", KnownVfxFamily.None, [GatheringEffectPrefix]),
        new("Housing", KnownVfxFamily.None, ["bgcommon/hou/"]),
        new("Environment", KnownVfxFamily.None, ["bg/", "bgcommon/"]),
    ];

    internal static ReadOnlySpan<char> GetEmoteFamily(string path)
    {
        const string effects = "/eff/";
        if (!path.StartsWith(EmotePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return [];
        }

        ReadOnlySpan<char> relative = path.AsSpan(EmotePrefix.Length);
        int split = relative.IndexOf('/');
        return split > 0 && relative[split..].StartsWith(effects, StringComparison.OrdinalIgnoreCase)
            && !relative[(split + effects.Length)..].Contains('/') ? relative[..split] : [];
    }

    public static KnownVfxFamily GetFamily(string path)
        => FindRule(path)?.Family ?? KnownVfxFamily.None;

    public static string GetCategory(string path)
        => FindRule(path)?.Category ?? string.Empty;

    public static IReadOnlyList<string> GetNativeSearchTerms(string path)
    {
        if (path.StartsWith(CraftingEffectPrefix + "cft_", StringComparison.OrdinalIgnoreCase))
        {
            return NativeCraftingTerms;
        }

        if (path.StartsWith(GatheringEffectPrefix + "gat_", StringComparison.OrdinalIgnoreCase)
         || path.StartsWith(GameDataAssetPathUtility.CommonEffectFolder + "/gat_", StringComparison.OrdinalIgnoreCase)
         || path.StartsWith("vfx/live/fishing/eff/fis_secapp", StringComparison.OrdinalIgnoreCase))
        {
            return NativeGatheringActionTerms;
        }

        return IsGatheringPointMarker(path) ? NativeGatheringPointTerms : NativeTerms;
    }

    private static bool IsGatheringPointMarker(string path)
    {
        const string prefix = "bgcommon/world/common/vfx_for_live/eff/b####_";
        const string suffix = "_y.avfx";
        const int variantLength = 4;

        if (path.Length != prefix.Length + variantLength + suffix.Length
         || !MatchesPrefix(path, prefix)
         || !path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        ReadOnlySpan<char> variant = path.AsSpan(prefix.Length, variantLength);
        char third = char.ToLowerInvariant(variant[2]);
        char fourth = char.ToLowerInvariant(variant[3]);

        if (variant.StartsWith("ra", StringComparison.OrdinalIgnoreCase))
        {
            return (third is 'b' or 's') && (fourth is 'p' or 's');
        }

        return (variant.StartsWith("sa", StringComparison.OrdinalIgnoreCase) || variant.StartsWith("en", StringComparison.OrdinalIgnoreCase))
            && (third is '_' or 's') && fourth == 'p';
    }

    private static PathRule? FindRule(string path)
    {
        string normalizedPath = GameAssetPathRules.NormalizeGamePath(path);

        if (GameAssetPathRules.ClassifyNormalizedFilePath(normalizedPath) != GameAssetFileKind.Avfx)
        {
            return null;
        }

        foreach (PathRule rule in Rules)
        {
            for (int index = 0; index < rule.Prefixes.Length; ++index)
            {
                if (MatchesPrefix(normalizedPath, rule.Prefixes[index]))
                {
                    return rule;
                }
            }
        }

        return null;
    }

    private static bool MatchesPrefix(ReadOnlySpan<char> path, ReadOnlySpan<char> prefix)
    {
        int digit = prefix.IndexOf('#');

        if (digit < 0)
        {
            return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        if (path.Length < prefix.Length || !path[..digit].Equals(prefix[..digit], StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        for (int index = digit; index < prefix.Length; ++index)
        {
            if (prefix[index] == '#' ? !char.IsAsciiDigit(path[index]) : char.ToUpperInvariant(path[index]) != char.ToUpperInvariant(prefix[index]))
            {
                return false;
            }
        }

        return true;
    }
}
