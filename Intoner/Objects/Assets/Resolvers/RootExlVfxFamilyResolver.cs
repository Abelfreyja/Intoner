using Lumina.Excel;
using Lumina.Excel.Sheets;
using Microsoft.Extensions.Logging;

namespace Intoner.Objects.Assets;

internal sealed class RootExlVfxFamilyResolver(ILogger<RootExlVfxFamilyResolver> logger, IObjectAssetGameData gameData, RootExlResolver rootExl)
{
    private const uint VfxDatasetId = 0x76;
    private const uint OmenDatasetId = 0xEE;
    private const uint ChannelingDatasetId = 0x10A;
    private const uint LockonDatasetId = 0x126;
    private const uint EventVfxDatasetId = 0x23D;

    private enum EventVfxPathType : byte
    {
        None      = 0,
        Cut       = 1,
        GroupPose = 2,
    }

    public bool Collect(
        ResolvedVfxPaths resolvedPaths,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyDictionary<string, uint>? datasetIds = rootExl.Load(cancellationToken);
        AssetSheetReader sheets = new(cancellationToken);
        bool datasetsComplete = datasetIds is not null;
        ReadSheet<VFX>("VFX", VfxDatasetId, row =>
        {
            string token = row.Location.ExtractText();
            AddPath(GameDataAssetPathUtility.CommonEffectFolder, token, KnownVfxFamily.Common, RuntimeVfxEvidence.Common, ["VFX", token]);
        });
        bool discoverOmens = HasDataset("Omen", OmenDatasetId);
        if (discoverOmens || resolvedPaths.SourceNames.HasOmenActions)
        {
            sheets.Visit(gameData.GetExcelSheet<Omen>(), row =>
            {
                AddOmen(row.RowId, row.Path.ExtractText(), ally: false);
                AddOmen(row.RowId, row.PathAlly.ExtractText(), ally: true);
            });
        }

        ReadSheet<Channeling>("Channeling", ChannelingDatasetId, row =>
        {
            string token = row.File.ExtractText();
            AddPath(GameDataAssetPathUtility.ChannelingEffectFolder, token, KnownVfxFamily.Channeling, RuntimeVfxEvidence.Channeling, ["channeling", "Channeling", token]);
        });
        ReadSheet<Lockon>("Lockon", LockonDatasetId, row =>
        {
            string token = row.IconName.ExtractText();
            AddPath(GameDataAssetPathUtility.LockonEffectFolder, token, KnownVfxFamily.Lockon, RuntimeVfxEvidence.Lockon, ["lockon", "Lockon", token]);
        });
        ReadSheet<EventVfx>("EventVfx", EventVfxDatasetId, row =>
        {
            string token = row.Unknown1.ExtractText();
            string label = row.Unknown0.ExtractText();
            switch ((EventVfxPathType)row.Unknown2)
            {
                case EventVfxPathType.Cut:
                    AddPath(GameDataAssetPathUtility.CutEventEffectFolder, token, KnownVfxFamily.Event, RuntimeVfxEvidence.Event,
                        ["event vfx", "EventVfx", token, label, "cut"]);
                    break;
                case EventVfxPathType.GroupPose:
                    AddPath(GameDataAssetPathUtility.GroupPoseEffectFolder, token, KnownVfxFamily.Event | KnownVfxFamily.GroupPose, RuntimeVfxEvidence.Event,
                        ["event vfx", "EventVfx", token, label, "grouppose"]);
                    break;
            }
        });

        cancellationToken.ThrowIfCancellationRequested();
        return datasetsComplete && sheets.IsComplete;

        void ReadSheet<T>(string name, uint datasetId, System.Action<T> collect)
            where T : struct, IExcelRow<T>
        {
            if (HasDataset(name, datasetId))
            {
                sheets.Visit(gameData.GetExcelSheet<T>(), collect);
            }
        }

        bool HasDataset(string name, uint datasetId)
        {
            if (datasetIds is null)
            {
                return false;
            }

            if (!datasetIds.TryGetValue(name, out uint actualId))
            {
                logger.LogWarning("root.exl is missing dataset {DatasetName}", name);
                datasetsComplete = false;
                return false;
            }

            if (actualId != datasetId)
            {
                logger.LogWarning(
                    "root.exl dataset id changed for {DatasetName}: expected 0x{ExpectedId:x}, got 0x{ActualId:x}; continuing with live root.exl data",
                    name, datasetId, actualId);
            }

            return true;
        }

        void AddOmen(uint id, string token, bool ally)
        {
            if (GameDataAssetPathUtility.TryBuildVfxFamilyPath(GameDataAssetPathUtility.OmenEffectFolder, token, out string path))
            {
                resolvedPaths.SourceNames.RecordOmen(id, path);
                if (discoverOmens)
                {
                    Merge(path, KnownVfxFamily.Omen, RuntimeVfxEvidence.Omen, ally ? ["omen", "Omen", "ally", token] : ["omen", "Omen", token]);
                }
            }
        }

        void AddPath(string prefix, string token, KnownVfxFamily family, RuntimeVfxEvidence evidence, string[] terms)
        {
            if (GameDataAssetPathUtility.TryBuildVfxFamilyPath(prefix, token, out string path))
            {
                Merge(path, family, evidence, terms);
            }
        }

        void Merge(string path, KnownVfxFamily family, RuntimeVfxEvidence evidence, string[] terms)
            => resolvedPaths.TryMerge(path, AssetPathSource.RootExl, AssetPathContract.DeterministicBuilder, terms, family, evidence);
    }
}
