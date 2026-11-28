using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using Intoner.Objects.Resources;
using Intoner.Services.Configuration;
using Lumina.Excel.Sheets;
using Penumbra.GameData.Data;
using GenderRace = Penumbra.GameData.Enums.GenderRace;

namespace Intoner.Objects.Assets;

internal enum AquariumAssetKind
{
    Fish,
    Trimmings,
    Water,
}

internal static class GameDataAssetPathUtility
{
    internal const string ActionTimelinePrefix = "chara/action/";
    internal const string CommonEffectFolder = "vfx/common/eff";
    internal const string OmenEffectFolder = "vfx/omen/eff";
    internal const string ChannelingEffectFolder = "vfx/channeling/eff";
    internal const string LockonEffectFolder = "vfx/lockon/eff";
    internal const string CutEventEffectFolder = "vfx/cut/general/eff";
    internal const string GroupPoseEffectFolder = "vfx/grouppose/eff";
    internal const string SharedWeaponEffectFolder = "vfx/weapon/eff";
    internal const string SharedMonsterEffectFolder = "vfx/monster/eff";
    internal const string LoVmEffectFolder = "vfx/lovm/eff";

    private static readonly string[] AquariumSizes = ["sm", "mi", "la", "ll"];

    // CompanyCraftSequence.Category selects the family, part position selects the component
    private static readonly string[][] WorkshopPartPrefixes =
    [
        [],
        ["aet"],
        ["wls", "rfs", "dor", "wid", "fnc", "osg", "orf", "owl"],
        ["wlm", "rfm", "dor", "wid", "fnc", "osg", "orf", "owl"],
        ["wll", "rfl", "dor", "wid", "fnc", "osg", "orf", "owl"],
        ["bds", "bls", "tps", "bks", "wig", "bma", "bmb", "mgc"],
        ["hol"],
        ["sbd", "shc", "stp", "sbk"],
    ];

    public static string BuildSpearfishingSharedGroupPath(byte group, byte type)
    {
        int family = group == 1 ? 7 : 8;
        int variant = group is 1 or 2 && type == 6 ? 2 : 1;
        return $"bgcommon/world/mpc/shared/for_bg/sgbg_w_mpc_{family:D3}_{variant:D2}.sgb";
    }

    /// <summary> expands workshop construction states using CompanyCraftPart.Unknown1 as the model selector </summary>
    public static IEnumerable<string> EnumerateWorkshopSharedGroupPaths(int category, int partIndex, byte modelId)
    {
        if ((uint)category >= WorkshopPartPrefixes.Length
         || (uint)partIndex >= WorkshopPartPrefixes[category].Length)
        {
            yield break;
        }

        string prefix = WorkshopPartPrefixes[category][partIndex];
        string family = category switch
        {
            1 => "aet",
            >= 2 and <= 4 => "bil",
            5 => "air",
            6 => "hol",
            7 => "sub",
            _ => throw new ArgumentOutOfRangeException(nameof(category)),
        };

        if (partIndex == 0)
        {
            if (category is >= 2 and <= 4)
            {
                char size = category switch { 2 => 's', 3 => 'm', _ => 'l' };
                yield return $"bgcommon/hou/craft/bil/house/bil_{size}_house.sgb";
            }
            else if (category is 5 or 7)
            {
                string vessel = category == 5 ? "airship" : "submarine";

                // the native assembly root has setup/custom states and two airship sizes
                foreach (char size in category == 5 ? "sl" : "s")
                {
                    yield return $"bgcommon/hou/craft/{family}/{vessel}/{family}_{size}_setup.sgb";
                    yield return $"bgcommon/hou/craft/{family}/{vessel}/{family}_{size}_custm.sgb";
                }
            }
        }

        // stages 0-3 share construction assets, stage 4 uses the selected model
        for (int stage = 0; stage <= 4; ++stage)
        {
            string directory = stage < 4 ? "common" : modelId.ToString("D4");
            int model = stage < 4 ? 0 : modelId;
            string stem = $"bgcommon/hou/craft/{family}/{partIndex:D2}/{directory}/asset/{prefix}_t{stage}_";

            if (category is >= 2 and <= 4 && partIndex == 4)
            {
                // all three house prototypes contain four distinct fence sections
                for (char section = 'a'; section <= 'd'; ++section)
                {
                    yield return $"{stem}m{model:D4}{section}.sgb";
                }
            }
            else
            {
                yield return $"{stem}m{model:D4}.sgb";

                if (category == 4 && partIndex == 2)
                {
                    // the large house prototype also references an alternate door
                    yield return $"{stem}a{model:D4}.sgb";
                }
            }
        }
    }

    public static IEnumerable<string> EnumerateHousingExteriorSourcePaths(HousingExterior row)
    {
        string path = row.Model.ExtractText();

        if (path.Length == 0)
        {
            string district = row.PlaceName.RowId switch
            {
                20 => "com",
                22 => "s1h0",
                23 => "f1h0",
                24 => "w1h0",
                2402 => "e1h0",
                _ => string.Empty,
            };

            if (district.Length == 0)
            {
                yield break;
            }

            string size = row.HousingSize switch { 0 => "s", 1 => "m", 2 => "l", 254 => "co", _ => string.Empty };
            int model = row.Unknown0;

            // native HousingExterior formatting uses Unknown1 as the component selector
            path = row.Unknown1 switch
            {
                1 => $"bgcommon/hou/dyna/{district}/{size}_rof/{model:D4}/asset/{district}_{size}_rof{model:D4}.sgb",
                2 => $"bgcommon/hou/dyna/{district}/{size}_wal/{model:D4}/asset/{district}_{size}_wal{model:D4}.sgb",
                3 => $"bgcommon/hou/dyna/{district}/wid/{model:D4}/asset/{district}_{size}_wid{model:D4}.sgb",
                4 => $"bgcommon/hou/dyna/{district}/dor/{model:D4}/asset/{district}_{size}_dor{model:D4}.sgb",
                5 => $"bgcommon/hou/dyna/opt/rf/{model:D4}/asset/opt_rf_m{model:D4}.sgb",
                6 => $"bgcommon/hou/dyna/opt/wl/{model:D4}/asset/opt_wl_m{model:D4}.sgb",
                7 => $"bgcommon/hou/dyna/opt/sg/{model:D4}/asset/opt_sg_m{model:D4}.sgb",
                8 => $"bgcommon/hou/dyna/{district}/c_fnc/{model:D4}/asset/{district}_f_fnc{model:D4}a.sgb",
                _ => string.Empty,
            };
        }

        path = ObjectResolvedPath.FromGamePath(path).Path;
        AssetPathKind kind = ObjectAssetPathRules.ClassifyKnownAssetPathNormalized(path);
        if (kind == AssetPathKind.Model)
        {
            yield return path;
            yield break;
        }

        if (kind != AssetPathKind.SharedGroup)
        {
            yield break;
        }

        yield return path;

        if (row.Unknown1 == 8 && path.EndsWith("a.sgb", StringComparison.OrdinalIgnoreCase))
        {
            // the setter preserves the authored fence section from each house prototype
            for (char section = 'b'; section <= 'd'; ++section)
            {
                yield return $"{path[..^5]}{section}.sgb";
            }
        }
        else if (row.Unknown1 is 3 or 4 && path.Contains("_co_", StringComparison.Ordinal))
        {
            // interior fixtures use ci/cb, doors also have an exterior ca variant
            yield return path.Replace("_co_", "_ci_", StringComparison.Ordinal);
            yield return path.Replace("_co_", "_cb_", StringComparison.Ordinal);

            if (row.Unknown1 == 4)
            {
                yield return path.Replace("_co_", "_ca_", StringComparison.Ordinal);
            }
        }
    }

    public static bool TryBuildHousingInteriorSourcePath(HousingInterior row, out string path)
    {
        string directPath = ObjectResolvedPath.FromGamePath(row.Unknown0.ExtractText()).Path;
        if (ObjectAssetPathRules.ClassifyKnownAssetPathNormalized(directPath) is AssetPathKind.SharedGroup or AssetPathKind.Model)
        {
            path = directPath;
            return true;
        }

        if (row.Unknown2 == 11 && row.Unknown1 != 0)
        {
            path = $"bgcommon/hou/dyna/lmp/lp/{row.Unknown1:0000}/asset/lmp_s0_m{row.Unknown1:0000}.sgb";
            return true;
        }

        path = string.Empty;
        return false;
    }

    public static string BuildHousingSharedGroupPath(ObjectHousingArea area, ushort modelKey)
        => area == ObjectHousingArea.Indoor
            ? $"bgcommon/hou/indoor/general/{modelKey:D4}/asset/fun_b0_m{modelKey:D4}.sgb"
            : $"bgcommon/hou/outdoor/general/{modelKey:D4}/asset/gar_b0_m{modelKey:D4}.sgb";

    public static IEnumerable<string> EnumerateAquariumSharedGroupPaths(uint modelId, AquariumAssetKind kind)
    {
        if (modelId == 0)
        {
            yield break;
        }

        (string family, string prefix) = kind switch
        {
            AquariumAssetKind.Fish => ("gyo", "fsh"),
            AquariumAssetKind.Trimmings => ("aqa", "aqa"),
            AquariumAssetKind.Water => ("wat", "wat"),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        foreach (string size in AquariumSizes)
        {
            yield return $"bgcommon/hou/indoor/{family}/{size}/{modelId:D4}/asset/{prefix}_{size}_m{modelId:D4}.sgb";
        }
    }

    public static IEnumerable<string> EnumerateGardeningSharedGroupPaths(ushort modelId, bool flower)
    {
        if (modelId == 0)
        {
            yield break;
        }

        // paths reserve one digit for growth and one for flower color
        for (int stage = 0; stage < 10; ++stage)
        {
            int colors = flower && stage == 4 ? 9 : 1;
            for (int color = 0; color < colors; ++color)
            {
                yield return $"bgcommon/hou/outdoor/frm/{modelId:D4}/asset/frm_f{stage}_m{color}{modelId % 1000:D3}.sgb";
            }
        }
    }

    public static string BuildVaseFlowerSharedGroupPath(VaseFlower row)
    {
        if (row.Item.RowId == 0 || row.Unknown0 is 0 or > 9999 || row.Unknown1 > 9 || row.Unknown2 > 9)
        {
            return string.Empty;
        }

        // the vase template uses hana, the SGB references the flower model under frm
        return $"bgcommon/hou/outdoor/hana/{row.Unknown0:D4}/asset/han_f{row.Unknown1}_m{row.Unknown2}{row.Unknown0 % 1000:D3}.sgb";
    }

    public static string BuildCutscenePath(string token)
    {
        string path = ObjectResolvedPath.FromGamePath(token).Path;
        return path.Length == 0 ? string.Empty : $"cut/{path}.cutb";
    }

    public static string BuildTerritoryLayoutPath(string bgToken)
    {
        string normalizedToken = ObjectResolvedPath.FromGamePath(bgToken).Path;
        if (string.IsNullOrWhiteSpace(normalizedToken))
        {
            return string.Empty;
        }

        if (normalizedToken.EndsWith(".lvb", StringComparison.OrdinalIgnoreCase))
        {
            return normalizedToken;
        }

        string path = normalizedToken.StartsWith("bg/", StringComparison.OrdinalIgnoreCase)
            ? $"{normalizedToken}.lvb"
            : $"bg/{normalizedToken}.lvb";
        return ObjectResolvedPath.FromGamePath(path).Path;
    }

    /// <summary> actor timeline folders include appearance and disappearance actions </summary>
    public static IEnumerable<string> EnumerateActorTimelineFolders(IEnumerable<ModelChara> models, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        HashSet<string> actors = new(StringComparer.Ordinal);
        foreach (ModelChara model in models)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch ((CharacterBase.ModelType)model.Type)
            {
                case CharacterBase.ModelType.Monster:
                    actors.Add($"m{model.Model:D4}");
                    break;
                case CharacterBase.ModelType.DemiHuman:
                    actors.Add($"d{model.Model:D4}");
                    break;
            }
        }

        foreach (GenderRace race in Enum.GetValues<GenderRace>())
        {
            actors.Add($"c{(ushort)race:D4}");
        }

        foreach (string actor in actors)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string folder = $"{ActionTimelinePrefix}mon_sp/{actor}";
            yield return folder;
            yield return folder + "/show";
            yield return folder + "/hide";
        }
    }

    public static bool TryBuildCommonEffectVfxPath(string token, out string path)
    {
        string normalizedToken = ObjectResolvedPath.FromGamePath(token).Path;
        if (string.IsNullOrWhiteSpace(normalizedToken))
        {
            path = string.Empty;
            return false;
        }

        if (GameAssetPathRules.IsFileKind(normalizedToken, GameAssetFileKind.Avfx))
        {
            path = normalizedToken;
            return true;
        }

        return TryBuildVfxFamilyPath(CommonEffectFolder, normalizedToken, out path);
    }

    public static bool TryBuildVfxFamilyPath(string prefix, string token, out string path)
    {
        string normalizedPrefix = ObjectResolvedPath.FromGamePath(prefix).Path;
        string normalizedToken = ObjectResolvedPath.FromGamePath(token).Path;
        if (string.IsNullOrWhiteSpace(normalizedPrefix) || string.IsNullOrWhiteSpace(normalizedToken))
        {
            path = string.Empty;
            return false;
        }

        bool hasExtension = GameAssetPathRules.IsFileKind(normalizedToken, GameAssetFileKind.Avfx);
        if (normalizedToken.StartsWith("vfx/", StringComparison.OrdinalIgnoreCase))
        {
            path = hasExtension ? normalizedToken : $"{normalizedToken}.avfx";
        }
        else
        {
            path = hasExtension
                ? $"{normalizedPrefix}/{normalizedToken}"
                : $"{normalizedPrefix}/{normalizedToken}.avfx";
        }

        path = ObjectResolvedPath.FromGamePath(path).Path;
        return path.Length > 0;
    }

    public static bool TryBuildActionTimelinePath(string key, out string path)
    {
        string normalizedKey = ObjectResolvedPath.FromGamePath(key).Path;
        if (string.IsNullOrWhiteSpace(normalizedKey)
         || normalizedKey.Contains("[SKL_ID]", StringComparison.OrdinalIgnoreCase))
        {
            path = string.Empty;
            return false;
        }

        if (GameAssetPathRules.IsFileKind(normalizedKey, GameAssetFileKind.Tmb))
        {
            if (normalizedKey.Contains('/'))
            {
                path = normalizedKey;
                return true;
            }

            normalizedKey = normalizedKey[..^4];
            if (normalizedKey.Length == 0)
            {
                path = string.Empty;
                return false;
            }
        }

        if (normalizedKey.StartsWith(ActionTimelinePrefix, StringComparison.OrdinalIgnoreCase))
        {
            path = ObjectResolvedPath.FromGamePath($"{normalizedKey}.tmb").Path;
            return path.Length > 0;
        }

        path = ObjectResolvedPath.FromGamePath(GamePaths.Tmb.Action(normalizedKey)).Path;
        return path.Length > 0;
    }
}