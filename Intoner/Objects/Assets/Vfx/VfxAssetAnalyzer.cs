using Intoner.Objects.Resources;
using Intoner.Objects.Utils;
using Penumbra.GameData.Files;
using System.Runtime.InteropServices;
using static Intoner.Objects.Assets.AvfxChunkReader;

namespace Intoner.Objects.Assets;

internal static class VfxAssetAnalyzer
{
    private static readonly VfxAnalysis EmptyAnalysis = new(
        0,
        0,
        0,
        0,
        0,
        0,
        0,
        VfxDrawLayer.Unknown,
        default,
        VfxParticleTypes.None,
        VfxAnalysisFeatures.None,
        VfxLoopFacts.Unknown);

    private enum VfxParticleType
    {
        Parameter = 0,
        Powder = 1,
        Windmill = 2,
        Line = 3,
        Laser = 4,
        Model = 5,
        Polyline = 6,
        Reserve0 = 7,
        Quad = 8,
        Polygon = 9,
        Decal = 10,
        DecalRing = 11,
        Disc = 12,
        LightModel = 13,
        ModelSkin = 14,
        Dissolve = 15,
    }

    private enum BinderType
    {
        Point = 0,
        Linear = 1,
        Spline = 2,
        Camera = 3,
        LinearAdjust = 4,
    }

    public static bool TryAnalyzeAvfx(
        IObjectAssetFiles gameData,
        string vfxPath,
        out VfxAnalysis analysis,
        CancellationToken cancellationToken = default)
        => TryAnalyzeAvfx(gameData, ObjectResolvedPath.FromGamePath(vfxPath), out analysis, cancellationToken);

    public static bool TryAnalyzeAvfx(
        IObjectAssetFiles gameData,
        ObjectResolvedPath vfxPath,
        out VfxAnalysis analysis,
        CancellationToken cancellationToken = default)
    {
        analysis = EmptyAnalysis;
        cancellationToken.ThrowIfCancellationRequested();

        if (vfxPath.Kind != ObjectResolvedPathKind.GamePath || !GameAssetPathRules.IsFileKind(vfxPath.Path, GameAssetFileKind.Avfx))
        {
            return false;
        }

        try
        {
            using ObjectAssetFileData file = gameData.ReadFile(vfxPath.Path, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return file.IsComplete && file.Data is { } data && TryAnalyzeAvfx(data.Span, out analysis);
        }
        catch (Exception ex) when (ObjectAssetFileUtility.IsReadFailure(ex))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return false;
        }
    }

    public static bool TryAnalyzeAvfx(ReadOnlySpan<byte> data, out VfxAnalysis analysis, bool requireAttachments = false)
    {
        analysis = EmptyAnalysis;

        if (!AvfxChunkReader.TryReadRoot(data, out AvfxChunkReader.Chunk avfx))
        {
            return false;
        }

        int schedulerCount = 0;
        int schedulerItemCount = 0;
        int schedulerTriggerCount = 0;
        int timelineCount = 0;
        int timelineBinderCount = 0;
        int emitterCount = 0;
        int particleCount = 0;
        int modelCount = 0;
        int binderCount = 0;
        VfxDrawLayer drawLayer = VfxDrawLayer.Unknown;
        VfxBinderTypes binderTypes = VfxBinderTypes.None;
        VfxBinderProperties binderProperties = VfxBinderProperties.None;
        VfxParticleTypes particleTypes = VfxParticleTypes.None;
        VfxLoopSource loopSources = VfxLoopSource.None;
        bool isFitGround = false;
        bool isCameraSpace = false;
        bool isAllStopOnHide = false;
        bool hasBoundTimelineItems = false;
        AvfxChunkReader.ChunkCursor cursor = AvfxChunkReader.EnumerateChildren(data, avfx);
        while (cursor.TryReadNext(out AvfxChunkReader.Chunk chunk))
        {
            ReadOnlySpan<byte> payload = data.Slice(chunk.PayloadStart, chunk.PayloadLength);
            switch (chunk.Tag)
            {
                case AvfxMagic.Scheduler:
                    if (!TryReadSchedulerCounts(payload, out int itemCount, out int triggerCount)
                     || itemCount > int.MaxValue - schedulerItemCount
                     || triggerCount > int.MaxValue - schedulerTriggerCount)
                    {
                        return false;
                    }

                    schedulerCount++;
                    schedulerItemCount += itemCount;
                    schedulerTriggerCount += triggerCount;
                    break;
                case AvfxMagic.Timeline:
                    if (!TryReadTimelineFacts(payload, out bool hasTimelineBinder, out bool hasTimelineLoop, out bool hasBoundItems))
                    {
                        return false;
                    }

                    timelineCount++;
                    timelineBinderCount += hasTimelineBinder ? 1 : 0;
                    hasBoundTimelineItems |= hasBoundItems;

                    if (hasTimelineLoop)
                    {
                        loopSources |= VfxLoopSource.Timeline;
                    }
                    break;
                case AvfxMagic.Emitter:
                case AvfxMagic.Effector:
                    if (!TryReadBlockLoop(payload, out bool hasLoop))
                    {
                        return false;
                    }

                    if (chunk.Tag == AvfxMagic.Emitter)
                    {
                        emitterCount++;
                    }

                    if (hasLoop)
                    {
                        loopSources |= chunk.Tag == AvfxMagic.Emitter ? VfxLoopSource.Emitter : VfxLoopSource.Effector;
                    }

                    break;
                case AvfxMagic.Particle:
                    if (!TryAnalyzeParticle(payload, out VfxParticleTypes particleFlags))
                    {
                        return false;
                    }

                    particleCount++;
                    particleTypes |= particleFlags;
                    break;
                case AvfxMagic.Model:
                    modelCount++;
                    break;
                case AvfxMagic.Binder:
                    if (!TryParseBinder(payload, out BinderParseState binderState))
                    {
                        return false;
                    }

                    binderCount++;
                    binderTypes |= binderState.TypeFlags;
                    binderProperties |= binderState.PropertyFlags;
                    break;
                case AvfxMagic.DrawLayerType:
                    if (!AvfxChunkReader.TryReadBytePayload(data, chunk, out byte rawDrawLayer))
                    {
                        return false;
                    }

                    drawLayer = ReadDrawLayer((uint)(rawDrawLayer & 0x1F));
                    break;
                case AvfxMagic.IsFitGround:
                case AvfxMagic.IsCameraSpace:
                case AvfxMagic.IsAllStopOnHide:
                    if (chunk.Tag == AvfxMagic.IsCameraSpace && payload.Length < sizeof(int)
                     || !AvfxChunkReader.TryReadSignedPayload(data, chunk, out int flag))
                    {
                        return false;
                    }

                    if (chunk.Tag == AvfxMagic.IsFitGround)
                    {
                        isFitGround = (flag & 1) != 0;
                    }
                    else if (chunk.Tag == AvfxMagic.IsCameraSpace)
                    {
                        isCameraSpace = flag != 0;
                    }
                    else
                    {
                        isAllStopOnHide = (flag & 1) != 0;
                    }

                    break;
            }
        }

        if (!cursor.IsComplete)
        {
            return false;
        }

        if (requireAttachments && !hasBoundTimelineItems && timelineBinderCount == 0)
        {
            return false;
        }

        bool usesWaterLayer = drawLayer is VfxDrawLayer.InWater or VfxDrawLayer.FitWater;
        bool usesScreenLayer = drawLayer is VfxDrawLayer.Screen or VfxDrawLayer.PostUi or VfxDrawLayer.PrevUi;
        VfxAnalysisFeatures featureFlags =
            (isFitGround ? VfxAnalysisFeatures.FitGround : VfxAnalysisFeatures.None)
          | (isCameraSpace ? VfxAnalysisFeatures.CameraSpace : VfxAnalysisFeatures.None)
          | (isAllStopOnHide ? VfxAnalysisFeatures.AllStopOnHide : VfxAnalysisFeatures.None)
          | (usesWaterLayer ? VfxAnalysisFeatures.UsesWaterLayer : VfxAnalysisFeatures.None)
          | (usesScreenLayer ? VfxAnalysisFeatures.UsesScreenLayer : VfxAnalysisFeatures.None)
          | (hasBoundTimelineItems ? VfxAnalysisFeatures.BoundTimelineItem : VfxAnalysisFeatures.None);
        VfxLoopFacts loopFacts = loopSources == VfxLoopSource.None
            ? VfxLoopFacts.Unknown
            : new VfxLoopFacts(VfxLoopBehavior.Permanent, loopSources);

        analysis = new VfxAnalysis(
            schedulerCount,
            schedulerItemCount,
            schedulerTriggerCount,
            timelineCount,
            emitterCount,
            particleCount,
            modelCount,
            drawLayer,
            new VfxBinderFacts(binderCount, timelineBinderCount, binderTypes, binderProperties),
            particleTypes,
            featureFlags,
            loopFacts);
        return true;
    }

    public static AssetDependencyPaths CollectAvfxDependencyPaths(
        IObjectAssetFiles gameData,
        ObjectResolvedPath vfxPath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (vfxPath.Kind == ObjectResolvedPathKind.GamePath
         && !GameAssetPathRules.IsFileKind(vfxPath.Path, GameAssetFileKind.Avfx))
        {
            return AssetDependencyPaths.Empty;
        }

        using ObjectAssetFileData file = ObjectAssetFileUtility.ReadResolvedFile(gameData, vfxPath, cancellationToken);
        return CollectAvfxDependencyPaths(file, cancellationToken);
    }

    internal static AssetDependencyPaths CollectAvfxDependencyPaths(ObjectAssetFileData file, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return file.Data is { } data
            ? CollectAvfxDependencyPaths(data.Span, cancellationToken).WithReadStatus(file.IsComplete)
            : new([], file.IsComplete);
    }

    internal static AssetDependencyPaths CollectAvfxDependencyPaths(
        ReadOnlySpan<byte> data,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!AvfxChunkReader.TryReadRoot(data, out AvfxChunkReader.Chunk avfx))
        {
            return AssetDependencyPaths.Incomplete;
        }

        DistinctStringSet dependencyPaths = new();
        AvfxChunkReader.ChunkCursor cursor = AvfxChunkReader.EnumerateChildren(data, avfx);
        while (cursor.TryReadNext(out AvfxChunkReader.Chunk chunk))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string path;
            bool valid;
            switch (chunk.Tag)
            {
                case AvfxMagic.Texture:
                    valid = TryReadAvfxDependencyPath(data, chunk, GameAssetFileKind.Atex, out path);
                    break;
                case AvfxMagic.Emitter:
                    valid = TryReadAvfxSoundPath(data, chunk, out path, cancellationToken);
                    break;
                default:
                    continue;
            }

            if (!valid)
            {
                return AssetDependencyPaths.Incomplete;
            }

            dependencyPaths.Add(path);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (!cursor.IsComplete)
        {
            return AssetDependencyPaths.Incomplete;
        }

        return new(dependencyPaths.ToSortedArray());
    }

    private static bool TryReadSchedulerCounts(ReadOnlySpan<byte> data, out int itemCount, out int triggerCount)
    {
        itemCount = 0;
        triggerCount = 0;
        AvfxChunkReader.ChunkCursor cursor = AvfxChunkReader.EnumerateChunks(data);
        while (cursor.TryReadNext(out AvfxChunkReader.Chunk chunk))
        {
            if (chunk.Tag != AvfxChunkReader.Tags.SchedulerItemCount
             && chunk.Tag != AvfxChunkReader.Tags.SchedulerTriggerCount)
            {
                continue;
            }

            if (!AvfxChunkReader.TryReadBytePayload(data, chunk, out byte value))
            {
                return false;
            }

            int count = Math.Max(0, (int)unchecked((sbyte)value));

            if (chunk.Tag == AvfxChunkReader.Tags.SchedulerItemCount)
            {
                itemCount = count;
            }
            else
            {
                triggerCount = count;
            }
        }

        return cursor.IsComplete;
    }

    private static bool TryReadTimelineFacts(
        ReadOnlySpan<byte> data,
        out bool hasTimelineBinder,
        out bool hasPermanentLoop,
        out bool hasBoundTimelineItems)
    {
        hasTimelineBinder = false;
        hasBoundTimelineItems = false;
        LoopFrames loop = default;
        AvfxChunkReader.ChunkCursor cursor = AvfxChunkReader.EnumerateChunks(data);
        while (cursor.TryReadNext(out AvfxChunkReader.Chunk chunk))
        {
            if (chunk.Tag == AvfxChunkReader.Tags.TimelineBinderNumber)
            {
                if (!AvfxChunkReader.TryReadBytePayload(data, chunk, out byte binderNumber))
                {
                    hasPermanentLoop = false;
                    return false;
                }

                hasTimelineBinder = binderNumber != DetachedTimelineBinder;
            }

            if (chunk.Tag == AvfxChunkReader.Tags.TimelineItem)
            {
                if (!AvfxChunkReader.TryReadTimelineItemBinding(data, chunk, out bool isBound))
                {
                    hasPermanentLoop = false;
                    return false;
                }

                hasBoundTimelineItems |= isBound;
            }

            if (!loop.TryObserve(data, chunk))
            {
                hasPermanentLoop = false;
                return false;
            }
        }

        hasPermanentLoop = loop.IsTimelinePermanent;
        return cursor.IsComplete;
    }

    private static bool TryReadBlockLoop(ReadOnlySpan<byte> data, out bool hasPermanentLoop)
    {
        LoopFrames loop = default;
        AvfxChunkReader.ChunkCursor cursor = AvfxChunkReader.EnumerateChunks(data);
        while (cursor.TryReadNext(out AvfxChunkReader.Chunk chunk))
        {
            if (!loop.TryObserve(data, chunk))
            {
                hasPermanentLoop = false;
                return false;
            }
        }

        hasPermanentLoop = loop.IsPermanent;
        return cursor.IsComplete;
    }

    [StructLayout(LayoutKind.Auto)]
    private struct LoopFrames
    {
        private int? _start;
        private int? _end;

        public readonly bool IsPermanent
            => _end > _start;

        public readonly bool IsTimelinePermanent
            => (_end & 0x00FFFFFF) > (_start & 0x00FFFFFF);

        public bool TryObserve(ReadOnlySpan<byte> data, AvfxChunkReader.Chunk chunk)
        {
            if (chunk.Tag is not (AvfxChunkReader.Tags.LoopStart or AvfxChunkReader.Tags.LoopEnd))
            {
                return true;
            }

            if (chunk.PayloadLength < sizeof(short) || !AvfxChunkReader.TryReadSignedPayload(data, chunk, out int value))
            {
                return false;
            }

            if (chunk.Tag == AvfxChunkReader.Tags.LoopStart)
            {
                _start = unchecked((short)value);
            }
            else
            {
                _end = unchecked((short)value);
            }

            return true;
        }
    }

    private static bool TryParseBinder(ReadOnlySpan<byte> data, out BinderParseState state)
    {
        state = new();
        Span<VfxBinderProperties> properties = stackalloc VfxBinderProperties[4];
        properties.Clear();
        AvfxChunkReader.ChunkCursor cursor = AvfxChunkReader.EnumerateChunks(data);
        while (cursor.TryReadNext(out AvfxChunkReader.Chunk chunk))
        {
            switch (chunk.Tag)
            {
                case AvfxChunkReader.Tags.BinderType:
                    if (!AvfxChunkReader.TryReadBytePayload(data, chunk, out byte binderType))
                    {
                        return false;
                    }

                    state.TypeFlags = GetBinderTypeFlags((BinderType)binderType);
                    break;
                case uint tag when AvfxChunkReader.IsBinderPropertyTag(tag):
                    if (!AvfxChunkReader.TryReadBinderProperty(data, chunk, out AvfxChunkReader.BinderProperty property))
                    {
                        return false;
                    }

                    int index = tag switch
                    {
                        AvfxChunkReader.Tags.BinderStartProperty => 0,
                        AvfxChunkReader.Tags.BinderPrimaryProperty => 1,
                        AvfxChunkReader.Tags.BinderSecondaryProperty => 2,
                        _ => 3,
                    };
                    properties[index] = GetBinderPropertyFlags(property);
                    break;
            }
        }

        foreach (VfxBinderProperties propertiesForRole in properties)
        {
            state.PropertyFlags |= propertiesForRole;
        }

        return cursor.IsComplete;
    }

    private static VfxDrawLayer ReadDrawLayer(uint rawValue)
        => Enum.IsDefined((VfxDrawLayer)rawValue)
            ? (VfxDrawLayer)(int)rawValue
            : VfxDrawLayer.Unknown;

    private static bool TryAnalyzeParticle(ReadOnlySpan<byte> data, out VfxParticleTypes particleTypes)
    {
        particleTypes = VfxParticleTypes.None;
        AvfxChunkReader.ChunkCursor cursor = AvfxChunkReader.EnumerateChunks(data);
        while (cursor.TryReadNext(out AvfxChunkReader.Chunk chunk))
        {
            if (chunk.Tag != AvfxChunkReader.Tags.ParticleType)
            {
                continue;
            }

            if (!AvfxChunkReader.TryReadBytePayload(data, chunk, out byte particleType))
            {
                return false;
            }

            particleTypes = GetParticleTypeFlag((VfxParticleType)particleType);
        }

        return cursor.IsComplete;
    }

    private static bool TryReadAvfxSoundPath(
        ReadOnlySpan<byte> data,
        in AvfxChunkReader.Chunk emitter,
        out string soundPath,
        CancellationToken cancellationToken)
    {
        soundPath = string.Empty;
        AvfxChunkReader.ChunkCursor cursor = AvfxChunkReader.EnumerateChildren(data, emitter);

        while (cursor.TryReadNext(out AvfxChunkReader.Chunk chunk))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (chunk.Tag == AvfxChunkReader.Tags.EmitterSound
             && !TryReadAvfxDependencyPath(data, chunk, GameAssetFileKind.Scd, out soundPath))
            {
                return false;
            }
        }

        return cursor.IsComplete;
    }

    private static bool TryReadAvfxDependencyPath(
        ReadOnlySpan<byte> data,
        in AvfxChunkReader.Chunk chunk,
        GameAssetFileKind kind,
        out string dependencyPath)
    {
        dependencyPath = string.Empty;
        if (!AvfxChunkReader.TryReadPathPayload(data, chunk, out string path))
        {
            return false;
        }

        string normalizedPath = ObjectResolvedPath.FromGamePath(path).Path;

        if (GameAssetPathRules.ClassifyNormalizedFilePath(normalizedPath) == kind)
        {
            dependencyPath = normalizedPath;
        }

        return true;
    }

    private static VfxBinderTypes GetBinderTypeFlags(BinderType binderType)
        => binderType switch
        {
            BinderType.Point => VfxBinderTypes.Point,
            BinderType.Linear => VfxBinderTypes.Linear,
            BinderType.Spline => VfxBinderTypes.Spline,
            BinderType.Camera => VfxBinderTypes.Camera,
            BinderType.LinearAdjust => VfxBinderTypes.LinearAdjust,
            _ => VfxBinderTypes.None,
        };

    private static VfxBinderProperties GetBinderPropertyFlags(AvfxChunkReader.BinderProperty property)
        => (property.BindPointId is { Value: not 0 } ? VfxBinderProperties.ExplicitBindPointId : VfxBinderProperties.None)
         | GetBinderPropertyFlags(
             (BinderBindPoint)(property.BindPoint?.Value ?? (byte)BinderBindPoint.Caster),
             (BinderBindTargetPoint)(property.BindTargetPoint?.Value ?? (byte)BinderBindTargetPoint.Origin));

    private static VfxBinderProperties GetBinderPropertyFlags(BinderBindPoint bindPoint, BinderBindTargetPoint bindTargetPoint)
        => (bindPoint, bindTargetPoint) switch
        {
            (BinderBindPoint.Caster, BinderBindTargetPoint.Origin) => VfxBinderProperties.CasterOrigin,
            (BinderBindPoint.Target, BinderBindTargetPoint.Origin) => VfxBinderProperties.TargetOrigin,
            (BinderBindPoint.Caster, BinderBindTargetPoint.FitGround) => VfxBinderProperties.CasterFitGround,
            (BinderBindPoint.Target, BinderBindTargetPoint.FitGround) => VfxBinderProperties.TargetFitGround,
            (BinderBindPoint.Caster, BinderBindTargetPoint.DamageCircle) => VfxBinderProperties.CasterDamageCircle,
            (BinderBindPoint.Target, BinderBindTargetPoint.DamageCircle) => VfxBinderProperties.TargetDamageCircle,
            (BinderBindPoint.Caster, BinderBindTargetPoint.ByName) => VfxBinderProperties.CasterByName,
            (BinderBindPoint.Target, BinderBindTargetPoint.ByName) => VfxBinderProperties.TargetByName,
            _ => VfxBinderProperties.None,
        };

    private static VfxParticleTypes GetParticleTypeFlag(VfxParticleType particleType)
        => particleType switch
        {
            VfxParticleType.Parameter => VfxParticleTypes.Parameter,
            VfxParticleType.Powder => VfxParticleTypes.Powder,
            VfxParticleType.Windmill => VfxParticleTypes.Windmill,
            VfxParticleType.Line => VfxParticleTypes.Line,
            VfxParticleType.Laser => VfxParticleTypes.Laser,
            VfxParticleType.Model => VfxParticleTypes.Model,
            VfxParticleType.Polyline => VfxParticleTypes.Polyline,
            VfxParticleType.Reserve0 => VfxParticleTypes.Reserve0,
            VfxParticleType.Quad => VfxParticleTypes.Quad,
            VfxParticleType.Polygon => VfxParticleTypes.Polygon,
            VfxParticleType.Decal => VfxParticleTypes.Decal,
            VfxParticleType.DecalRing => VfxParticleTypes.DecalRing,
            VfxParticleType.Disc => VfxParticleTypes.Disc,
            VfxParticleType.LightModel => VfxParticleTypes.LightModel,
            VfxParticleType.ModelSkin => VfxParticleTypes.ModelSkin,
            VfxParticleType.Dissolve => VfxParticleTypes.Dissolve,
            _ => VfxParticleTypes.None,
        };

    [StructLayout(LayoutKind.Auto)]
    private struct BinderParseState
    {
        public VfxBinderTypes TypeFlags { get; set; }
        public VfxBinderProperties PropertyFlags { get; set; }
    }
}
