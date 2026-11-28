using Penumbra.GameData.Files;
using System.Runtime.InteropServices;
using static Intoner.Objects.Assets.AvfxChunkReader;

namespace Intoner.Objects.Assets;

internal static class AvfxStandaloneRewriter
{
    [StructLayout(LayoutKind.Auto)]
    public readonly record struct RewriteResult(
        int TimelineBindPointCount,
        int TimelineBinderCount,
        int BinderPropertyCount)
    {
        public int TotalCount
            => TimelineBindPointCount + TimelineBinderCount + BinderPropertyCount;

        public Capability AppliedCapabilities
            => (TimelineBindPointCount > 0 ? Capability.TimelineBindPoint : Capability.None)
             | (TimelineBinderCount > 0 ? Capability.TimelineBinder : Capability.None)
             | (BinderPropertyCount > 0 ? Capability.BinderAttachPoint : Capability.None);
    }

    [Flags]
    public enum Capability
    {
        None              = 0,
        TimelineBindPoint = 1 << 0,
        TimelineBinder    = 1 << 1,
        BinderAttachPoint = 1 << 2,
    }

    public static bool HasRewritableAttachments(ReadOnlySpan<byte> data)
        => VfxAssetAnalyzer.TryAnalyzeAvfx(data, out _, requireAttachments: true);

    public static RewriteResult RewriteForStandaloneSpawn(Span<byte> data)
    {
        if (!TryReadRoot(data, out Chunk avfx)
         || !VfxAssetAnalyzer.TryAnalyzeAvfx(data, out VfxAnalysis analysis, requireAttachments: true)
         || !AvfxRewritePolicy.CanRewriteForStandaloneSpawn(analysis))
        {
            return default;
        }

        return RewriteAttachments(data, avfx);
    }

    private static RewriteResult RewriteAttachments(Span<byte> data, in Chunk avfx)
    {
        int timelineBindPointCount = 0;
        int timelineBinderCount = 0;
        int binderPropertyCount = 0;
        ChunkCursor cursor = EnumerateChildren(data, avfx);
        while (cursor.TryReadNext(out Chunk child))
        {
            switch (child.Tag)
            {
                case AvfxMagic.Timeline:
                    (int bindPoints, int binders) = RewriteTimeline(data, child);
                    timelineBindPointCount += bindPoints;
                    timelineBinderCount += binders;
                    break;
                case AvfxMagic.Binder:
                    binderPropertyCount += RewriteBinderProperties(data, child);
                    break;
            }
        }

        return new RewriteResult(timelineBindPointCount, timelineBinderCount, binderPropertyCount);
    }

    private static (int BindPoints, int Binders) RewriteTimeline(Span<byte> data, in Chunk timeline)
    {
        int bindPoints = 0;
        int binders = 0;
        ChunkCursor cursor = EnumerateChildren(data, timeline);
        while (cursor.TryReadNext(out Chunk child))
        {
            if (child.Tag == AvfxChunkReader.Tags.TimelineBinderNumber
             && TryReadBytePayload(data, child, out byte binderNumber)
             && binderNumber != DetachedTimelineBinder)
            {
                WriteIntegerPayload(data, child, uint.MaxValue);
                binders++;
            }
            else if (child.Tag == AvfxChunkReader.Tags.TimelineItem)
            {
                ChunkCursor items = EnumerateChildren(data, child);
                while (items.TryReadNext(out Chunk bindPointChunk))
                {
                    if (bindPointChunk.Tag == AvfxChunkReader.Tags.TimelineBindPoint
                     && TryReadBytePayload(data, bindPointChunk, out byte bindPoint)
                     && IsTimelineBindPointBound(bindPoint))
                    {
                        WriteIntegerPayload(data, bindPointChunk, uint.MaxValue);
                        bindPoints++;
                    }
                }
            }
        }

        return (bindPoints, binders);
    }

    private static int RewriteBinderProperties(Span<byte> data, in Chunk binder)
    {
        int rewritten = 0;
        ChunkCursor cursor = EnumerateChildren(data, binder);
        while (cursor.TryReadNext(out Chunk child))
        {
            if (IsBinderPropertyTag(child.Tag))
            {
                rewritten += RewriteBinderProperty(data, child);
            }
        }

        return rewritten;
    }

    private static int RewriteBinderProperty(Span<byte> data, in Chunk property)
    {
        if (!TryReadBinderProperty(data, property, out BinderProperty fields))
        {
            return 0;
        }

        bool rewritten = false;

        if (fields.BindPoint is { Value: (byte)BinderBindPoint.Target } point)
        {
            WriteIntegerPayload(data, point.Chunk, (byte)BinderBindPoint.Caster);
            rewritten = true;
        }

        if (fields.BindTargetPoint is { Value: (byte)BinderBindTargetPoint.ByName } target)
        {
            WriteIntegerPayload(data, target.Chunk, (byte)BinderBindTargetPoint.Origin);
            rewritten = true;
        }

        if (fields.BindPointId is { Value: not 0 } id)
        {
            WriteIntegerPayload(data, id.Chunk, 0);
            rewritten = true;
        }

        return rewritten ? 1 : 0;
    }
}
