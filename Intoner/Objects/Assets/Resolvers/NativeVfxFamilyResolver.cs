using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using Intoner.Objects.Resources;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;
using Penumbra.GameData.Data;
using Penumbra.GameData.Enums;
using Penumbra.GameData.Structs;
using System.Runtime.InteropServices;
using ObjectType = Penumbra.GameData.Enums.ObjectType;
using WeaponModelId = FFXIVClientStructs.FFXIV.Client.Game.Character.WeaponModelId;

namespace Intoner.Objects.Assets;

internal sealed class NativeVfxFamilyResolver(IObjectAssetGameData gameData, ResolvedVfxPaths paths, CancellationToken cancellationToken)
{
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct ModelVfxSource(
        ObjectType Type, PrimaryId PrimaryId, SecondaryId SecondaryId = default, EquipSlot Slot = EquipSlot.Unknown)
    {
        public bool IsValid => PrimaryId.Id != 0
            && (Type is ObjectType.Equipment or ObjectType.Accessory || SecondaryId.Id != 0);

        public KnownVfxFamily Family => Type switch
        {
            ObjectType.Equipment => KnownVfxFamily.Equipment,
            ObjectType.Accessory => KnownVfxFamily.Accessory,
            ObjectType.Weapon => KnownVfxFamily.Weapon,
            ObjectType.Monster => KnownVfxFamily.Monster,
            ObjectType.DemiHuman => KnownVfxFamily.DemiHuman,
            _ => KnownVfxFamily.None,
        };

        public static ModelVfxSource FromModel(EquipSlot slot, ulong model)
        {
            if (slot is EquipSlot.MainHand or EquipSlot.OffHand)
            {
                return new(ObjectType.Weapon, (PrimaryId)(ushort)model, (SecondaryId)(ushort)(model >> 16));
            }

            return new(slot.IsAccessory() ? ObjectType.Accessory : ObjectType.Equipment, (PrimaryId)(ushort)model, Slot: slot);
        }

        public string GetImcPath()
        {
            PrimaryId lookupId = PrimaryId;

            if (Type == ObjectType.Weapon)
            {
                ItemData.AdaptOffhandImc(PrimaryId, out lookupId);
            }

            return GamePaths.Imc.Path(Type, lookupId, SecondaryId);
        }

        public int PartIndex => Slot switch
        {
            EquipSlot.Body or EquipSlot.Neck => 1,
            EquipSlot.Hands or EquipSlot.Wrists => 2,
            EquipSlot.Legs or EquipSlot.RFinger => 3,
            EquipSlot.Feet or EquipSlot.LFinger => 4,
            _ => 0,
        };

        public int LocalEffectLimit => Type switch
        {
            ObjectType.Weapon or ObjectType.DemiHuman => 99,
            ObjectType.Monster => 199,
            _ => byte.MaxValue,
        };

        public string BuildVfxPath(byte effectId)
            => Type switch
            {
                ObjectType.Equipment => GamePaths.Avfx.Equipment(PrimaryId, effectId),
                ObjectType.Accessory => GamePaths.Avfx.Accessory(PrimaryId, effectId),
                ObjectType.Weapon => effectId <= LocalEffectLimit
                    ? $"chara/weapon/w{PrimaryId.Id:D4}/obj/body/b{SecondaryId.Id:D4}/vfx/eff/vw{effectId:D4}.avfx"
                    : $"{GameDataAssetPathUtility.SharedWeaponEffectFolder}/vw{effectId:D4}.avfx",
                ObjectType.Monster => effectId <= LocalEffectLimit
                    ? $"chara/monster/m{PrimaryId.Id:D4}/obj/body/b{SecondaryId.Id:D4}/vfx/eff/vm{effectId:D4}.avfx"
                    : $"{GameDataAssetPathUtility.SharedMonsterEffectFolder}/vm{effectId:D4}.avfx",
                ObjectType.DemiHuman when effectId <= LocalEffectLimit
                    => $"chara/demihuman/d{PrimaryId.Id:D4}/obj/equipment/e{SecondaryId.Id:D4}/vfx/eff/ve{effectId:D4}.avfx",
                _ => string.Empty,
            };
    }

    private readonly ImcVfxCache _imc = new(gameData, cancellationToken);
    private readonly HashSet<ModelVfxSource> _modelSources = [];

    public bool Collect()
    {
        cancellationToken.ThrowIfCancellationRequested();
        AssetSheetReader sheets = new(cancellationToken);
        sheets.Visit(gameData.GetCurrentLanguageExcelSheet<Item>(), row => ResolveItemModels(
            ((EquipSlot)row.EquipSlotCategory.RowId).ToSlot(), (WeaponCategory)row.ItemUICategory.RowId, row.ModelMain, row.ModelSub, row.Name));
        sheets.Visit(gameData.GetExcelSheet<NpcEquip>(), row => AddNpcModels(row));
        sheets.Visit(gameData.GetExcelSheet<ENpcBase>(), CollectNpcEquipment);
        sheets.Visit(gameData.GetExcelSheet<ModelChara>(), TryAddModelCharaPath);
        sheets.Visit(gameData.GetCurrentLanguageExcelSheet<Glasses>(), CollectGlasses);
        sheets.Visit(gameData.GetExcelSheet<Companion>(), CollectLoVmCompanion);
        ResolveLoVmKnownConstantFamily();
        sheets.Visit(gameData.GetExcelSheet<MinionStage>(), CollectLoVmStage);
        CollectIndexedImcSources();
        return CollectModelEffects() && sheets.IsComplete;
    }

    internal bool CollectModelEffects()
    {
        ResolveImcVariants();
        ResolveIndexedEffects();
        cancellationToken.ThrowIfCancellationRequested();
        return _imc.IsComplete;
    }

    private void CollectNpcEquipment(ENpcBase row)
    {
        if (row.ModelChara.ValueNullable is not { } actor)
        {
            return;
        }

        CharacterBase.ModelType actorType = (CharacterBase.ModelType)actor.Type;
        PrimaryId actorModel = (PrimaryId)actor.Model;
        AddNpcModels([row.ModelHead, row.ModelBody, row.ModelHands, row.ModelLegs, row.ModelFeet,
            row.ModelEars, row.ModelNeck, row.ModelWrists, row.ModelRightRing, row.ModelLeftRing,
            row.ModelMainHand, row.ModelOffHand], actorType, actorModel);

        if (row.NpcEquip.RowId != 0 && row.NpcEquip.ValueNullable is { } outfit)
        {
            AddNpcModels(outfit, actorType, actorModel);
        }
    }

    private void AddNpcModels(NpcEquip row, CharacterBase.ModelType actorType = CharacterBase.ModelType.Human, PrimaryId actorModel = default)
        => AddNpcModels([row.ModelHead, row.ModelBody, row.ModelHands, row.ModelLegs, row.ModelFeet,
            row.ModelEars, row.ModelNeck, row.ModelWrists, row.ModelRightRing, row.ModelLeftRing,
            row.ModelMainHand, row.ModelOffHand], actorType, actorModel);

    private void AddNpcModels(ReadOnlySpan<ulong> models, CharacterBase.ModelType actorType = CharacterBase.ModelType.Human, PrimaryId actorModel = default)
    {
        if (actorType is not (CharacterBase.ModelType.Human or CharacterBase.ModelType.DemiHuman))
        {
            return;
        }

        bool demihuman = actorType == CharacterBase.ModelType.DemiHuman;
        for (int slot = 0; slot < models.Length; ++slot)
        {
            if (demihuman && slot is >= 5 and < 10)
            {
                continue;
            }

            ModelVfxSource source = demihuman && slot < 5
                ? new(ObjectType.DemiHuman, actorModel, (SecondaryId)(ushort)models[slot])
                : ModelVfxSource.FromModel(((uint)slot).ToEquipSlot(), models[slot]);

            if (source.IsValid)
            {
                _modelSources.Add(source);
            }
        }
    }

    private void ResolveItemModels(
        EquipSlot slot,
        WeaponCategory weaponCategory,
        ulong modelMain,
        ulong modelSub,
        ReadOnlySeString itemName)
    {
        bool weapon = slot is EquipSlot.MainHand or EquipSlot.OffHand;
        if (modelMain != 0 && (weapon || slot.IsEquipment() || slot.IsAccessory()))
        {
            TryAddItemPath(modelMain, slot, itemName);
        }

        if (!weapon || modelSub == 0)
        {
            return;
        }

        FullEquipType type = slot.ToEquipType(weaponCategory);
        if (type == FullEquipType.Fists && modelSub < 0x100000000)
        {
            // fist gauntlets use the secondary field and the offhand weapon is derived from the primary
            TryAddItemPath(modelSub, EquipSlot.Hands, itemName);
            WeaponModelId offhand = new() { Value = modelMain };
            offhand.Id += 50;
            TryAddItemPath(offhand.Value, EquipSlot.OffHand, itemName);
        }
        else if (type.IsWeapon() || type.IsTool())
        {
            TryAddItemPath(modelSub, EquipSlot.OffHand, itemName);
        }
    }

    private void CollectGlasses(Glasses row)
    {
        PrimaryId equipmentId = (PrimaryId)(ushort)row.Model;
        Variant variant = (Variant)(row.Model >> 16);
        if (equipmentId.Id == 0 || variant.Id == 0)
        {
            return;
        }

        ModelVfxSource source = new(ObjectType.Equipment, equipmentId, Slot: EquipSlot.Head);

        if (!TryReadImcVfxId(source, variant, out byte effectId))
        {
            return;
        }

        TryAddResolvedPath(source.BuildVfxPath(effectId), source.Family, RuntimeVfxEvidence.Glasses,
            [
                "glasses effect", "glasses", row.RowId.ToString(), row.Name.ExtractText(),
                $"e{equipmentId.Id:D4}", $"variant {variant.Id:D2}"
            ]);
    }

    private void CollectLoVmCompanion(Companion row)
    {
        if (row.Unknown1 == 0)
        {
            return;
        }

        // native lovm callers read effect ids from selector 0xac -> Companion
        TryAddLoVmPath(
            row.Unknown1,
            [
                "lovm effect", "lovm", "Lord of Verminion", "verminion", "Companion",
                "minion", row.RowId.ToString(), $"lovm {row.Unknown1:D3}",
                row.Singular.ExtractText()
            ]);
    }

    private void ResolveLoVmKnownConstantFamily()
    {
        // these ids are used directly by native lovm callers without a sheet lookup
        foreach (ushort effectId in LoVmKnownConstantEffectIds)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TryAddLoVmPath(
                effectId,
                [
                    "lovm effect", "lovm", "Lord of Verminion", "verminion", "native constant",
                    $"lovm {effectId:D3}"
                ]);
        }
    }

    private void CollectLoVmStage(MinionStage row)
    {
        if (row.Unknown1 == 0)
        {
            return;
        }

        // stage rows also expose lovm effect ids
        TryAddLoVmPath(
            row.Unknown1,
            [
                "lovm effect", "lovm", "Lord of Verminion", "verminion", "MinionStage",
                row.RowId.ToString(), $"lovm {row.Unknown1:D3}", row.Unknown0.ExtractText(),
                row.Unknown2 ? "challenge stage" : string.Empty
            ]);
    }

    private void TryAddItemPath(ulong model, EquipSlot slot, ReadOnlySeString itemName)
    {
        ModelVfxSource source = ModelVfxSource.FromModel(slot, model);
        bool weapon = source.Type == ObjectType.Weapon;
        Variant variant = (Variant)(ushort)(model >> (weapon ? 32 : 16));

        if (!TryReadImcVfxId(source, variant, out byte effectId))
        {
            return;
        }

        if (weapon)
        {
            TryAddResolvedPath(source.BuildVfxPath(effectId), source.Family, RuntimeVfxEvidence.Weapon,
                [
                    slot == EquipSlot.OffHand ? "offhand" : "mainhand", itemName.ExtractText(),
                    $"w{source.PrimaryId.Id:D4}", $"b{source.SecondaryId.Id:D4}", $"variant {variant.Id:D2}"
                ]);
            return;
        }

        bool accessory = source.Type == ObjectType.Accessory;
        TryAddResolvedPath(source.BuildVfxPath(effectId), source.Family,
            accessory ? RuntimeVfxEvidence.Accessory : RuntimeVfxEvidence.Equipment,
            [
                slot.ToString(), itemName.ExtractText(),
                $"{(accessory ? 'a' : 'e')}{source.PrimaryId.Id:D4}", $"variant {variant.Id:D2}"
            ]);
    }

    private void TryAddModelCharaPath(ModelChara row)
    {
        CharacterBase.ModelType type = (CharacterBase.ModelType)row.Type;

        if (row.Model == 0 || row.Base == 0
         || type is not (CharacterBase.ModelType.Monster or CharacterBase.ModelType.DemiHuman))
        {
            return;
        }

        bool monster = type == CharacterBase.ModelType.Monster;
        ModelVfxSource source = new(monster ? ObjectType.Monster : ObjectType.DemiHuman, (PrimaryId)row.Model, (SecondaryId)row.Base);
        Variant variant = (Variant)row.Variant;

        if (!TryReadImcVfxId(source, variant, out byte effectId))
        {
            return;
        }

        RuntimeVfxEvidence evidence = monster ? RuntimeVfxEvidence.Monster : RuntimeVfxEvidence.DemiHuman;
        TryAddResolvedPath(source.BuildVfxPath(effectId), source.Family, evidence,
            [
                "ModelChara", row.RowId.ToString(),
                $"{(monster ? 'm' : 'd')}{source.PrimaryId.Id:D4}", $"{(monster ? 'b' : 'e')}{source.SecondaryId.Id:D4}", $"variant {variant.Id:D2}"
            ]);
    }

    private bool TryReadImcVfxId(ModelVfxSource source, Variant variant, out byte effectId)
    {
        effectId = 0;

        if (!source.IsValid)
        {
            return false;
        }

        _modelSources.Add(source);

        ReadOnlySpan<byte> variants = _imc.GetEffectIds(source.GetImcPath(), source.PartIndex);
        effectId = variant.Id < variants.Length ? variants[variant.Id] : (byte)0;
        return effectId != 0;
    }

    private void CollectIndexedImcSources()
    {
        const byte CharacterCategory = 4;

        if (!paths.Index.EnumerateIndex1Entries(CharacterCategory).Any())
        {
            return;
        }

        Span<byte> zeros = stackalloc byte[5];
        Span<char> prefixText = stackalloc char[ObjectResourcePathEncoding.MaxGamePathByteCount];
        Span<char> filename = stackalloc char[10];
        Span<char> bodyText = stackalloc char[5];
        Dictionary<SqpackIndex1EntryKey, ModelVfxSource?> candidates = [];
        Dictionary<uint, ushort?> filenames = new(ushort.MaxValue);
        Dictionary<(int Width, uint Hash), ushort?> prefixes = new(2 * ushort.MaxValue);
        zeros.Clear();
        foreach (ObjectType type in new[] { ObjectType.Weapon, ObjectType.Monster, ObjectType.DemiHuman })
        {
            filenames.Clear();
            prefixes.Clear();
            string template = GamePaths.Imc.Path(type, 0, 0);
            int primaryStart = template.IndexOf("0000", StringComparison.Ordinal);
            int folderEnd = template.LastIndexOf('/');
            ReadOnlySpan<char> afterPrimary = template.AsSpan(primaryStart + 4, folderEnd - primaryStart - 8);
            template.AsSpan(0, primaryStart).CopyTo(prefixText);
            filename[0] = template[folderEnd + 1];

            for (int id = 1; id <= ushort.MaxValue; ++id)
            {
                cancellationToken.ThrowIfCancellationRequested();
                id.TryFormat(prefixText[primaryStart..], out int primaryWidth, "D4", System.Globalization.CultureInfo.InvariantCulture);
                afterPrimary.CopyTo(prefixText[(primaryStart + primaryWidth)..]);
                uint prefix = Lumina.Misc.Crc32.Get(prefixText[..(primaryStart + primaryWidth + afterPrimary.Length)]);
                for (int width = 4; width <= 5; ++width)
                {
                    (int, uint) key = (width, Lumina.Misc.Crc32.Get(zeros[..width], prefix));

                    if (!prefixes.TryAdd(key, (ushort)id))
                    {
                        prefixes[key] = null;
                    }
                }

                id.TryFormat(filename[1..], out int fileWidth, "D4", System.Globalization.CultureInfo.InvariantCulture);
                ".imc".AsSpan().CopyTo(filename[(1 + fileWidth)..]);
                uint fileHash = Lumina.Misc.Crc32.Get(filename[..(1 + fileWidth + 4)]);

                if (!filenames.TryAdd(fileHash, (ushort)id))
                {
                    filenames[fileHash] = null;
                }
            }

            foreach (SqpackIndex1EntryKey entry in paths.Index.EnumerateIndex1Entries(CharacterCategory))
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!filenames.TryGetValue(entry.FileHash, out ushort? secondary) || secondary is not { } body)
                {
                    continue;
                }

                body.TryFormat(bodyText, out int bodyWidth, "D4", System.Globalization.CultureInfo.InvariantCulture);
                uint suffixHash = Lumina.Misc.Crc32.Get(bodyText[..bodyWidth]);

                if (!prefixes.TryGetValue((bodyWidth, entry.FolderHash ^ suffixHash), out ushort? primary) || primary is not { } id)
                {
                    continue;
                }

                ModelVfxSource source = new(type, (PrimaryId)id, (SecondaryId)body);

                if (!SqpackPathHash.TryCompute(source.GetImcPath(), out SqpackPathHash hash)
                    || hash.Index1 != entry
                    || !paths.Index.Contains(hash.Index2))
                {
                    continue;
                }

                if (!candidates.TryAdd(entry, source))
                {
                    candidates[entry] = null;
                }
            }
        }

        foreach (ModelVfxSource? source in candidates.Values)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (source is { } unambiguous)
            {
                _modelSources.Add(unambiguous);
            }
        }
    }

    private void ResolveImcVariants()
    {
        Span<bool> seen = stackalloc bool[256];
        foreach (ModelVfxSource source in _modelSources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string imcPath = source.GetImcPath();

            seen.Clear();
            int firstPart = source.Type == ObjectType.DemiHuman ? 0 : source.PartIndex;
            int lastPart = source.Type == ObjectType.DemiHuman ? 4 : firstPart;
            for (int partIndex = firstPart; partIndex <= lastPart; ++partIndex)
            {
                foreach (byte effectId in _imc.GetEffectIds(imcPath, partIndex))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (effectId == 0 || seen[effectId])
                    {
                        continue;
                    }

                    seen[effectId] = true;
                    string path = source.BuildVfxPath(effectId);

                    if (path.Length == 0 || paths.ContainsSource(path, AssetPathSource.NativeFamilyResolver))
                    {
                        continue;
                    }

                    TryAddResolvedPath(path, source.Family, RuntimeVfxEvidence.None, ["imc", imcPath]);
                }
            }
        }
    }

    private void ResolveIndexedEffects()
    {
        Dictionary<ObjectType, SqpackCrcField> filenames = [];
        HashSet<ModelVfxSource> folders = [];
        HashSet<ObjectType> sharedFamilies = [];
        foreach (ModelVfxSource source in _modelSources)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!folders.Add(source with { Slot = EquipSlot.Unknown }))
            {
                continue;
            }

            ResolveFolder(source, 1, source.LocalEffectLimit);

            if (source.Type is ObjectType.Weapon or ObjectType.Monster && sharedFamilies.Add(source.Type))
            {
                ResolveFolder(source, source.LocalEffectLimit + 1, byte.MaxValue);
            }
        }

        void ResolveFolder(ModelVfxSource source, int first, int last)
        {
            string firstPath = source.BuildVfxPath((byte)first);
            if (!SqpackPathHash.TryCompute(firstPath, out SqpackPathHash folder)
                || !paths.Index.ContainsFolder(folder.IndexId, folder.FolderHash))
            {
                return;
            }

            if (!filenames.TryGetValue(source.Type, out SqpackCrcField effects))
            {
                ReadOnlySpan<char> filename = firstPath.AsSpan(firstPath.LastIndexOf('/') + 1);
                effects = new(filename, filename.Length - ".avfx".Length - 4, 4);
                filenames.Add(source.Type, effects);
            }

            foreach (SqpackIndex1EntryKey entry in paths.Index.EnumerateIndex1Entries(folder.IndexId, folder.FolderHash))
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!effects.TryReadNumber(entry.FileHash, out int effectId) || effectId < first || effectId > last)
                {
                    continue;
                }

                string path = source.BuildVfxPath((byte)effectId);
                if (!paths.ContainsSource(path, AssetPathSource.NativeFamilyResolver) && SqpackPathHash.TryCompute(path, out SqpackPathHash hash)
                    && hash.Index1 == entry && paths.Index.Contains(hash.Index2))
                {
                    TryAddResolvedPath(path, source.Family, RuntimeVfxEvidence.None, []);
                }
            }
        }
    }

    private void TryAddResolvedPath(
        string path,
        KnownVfxFamily family,
        RuntimeVfxEvidence evidence,
        IEnumerable<string> searchTerms)
        => _ = paths.TryMerge(path, AssetPathSource.NativeFamilyResolver, AssetPathContract.DeterministicBuilder,
            searchTerms, family, evidence);

    private void TryAddLoVmPath(
        ushort effectId,
        IEnumerable<string> searchTerms)
        => TryAddResolvedPath(
            BuildLoVmPath(effectId),
            KnownVfxFamily.LoVM,
            RuntimeVfxEvidence.LoVM,
            searchTerms);

    private static string BuildLoVmPath(ushort effectId)
        => $"{GameDataAssetPathUtility.LoVmEffectFolder}/{effectId:D3}.avfx";

    private static ReadOnlySpan<ushort> LoVmKnownConstantEffectIds
        => [1, 12, 16, 22];
}
