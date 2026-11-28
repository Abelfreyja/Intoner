using Intoner.Objects.Resources;
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using static Penumbra.GameData.Files.TmbFile.TmbEntry;

namespace Intoner.Objects.Assets
{
    internal sealed class TmbVfxReferenceReader(IObjectAssetFiles gameData, bool cacheParsedFiles = false)
    {
        private static readonly TmbTimeline EmptyTimeline = new([], [], VfxTimelineContext.None);

        private readonly IObjectAssetFiles _gameData = gameData;
        private readonly Dictionary<string, TmbTimeline?>? _parsedFiles = cacheParsedFiles ? new(StringComparer.OrdinalIgnoreCase) : null;

        private enum TmbVfxVisibility
        {
            DefaultNoTriggers = 0,
            DefaultWithTriggers = 1,
            AlwaysNoTriggers = 2,
            AlwaysWithTriggers = 3,
        }

        public TmbVfxReferenceCollection CollectReferences(ObjectResolvedPath timelinePath, out bool parsedRoot,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (timelinePath.Kind != ObjectResolvedPathKind.GamePath || !GameAssetPathRules.IsFileKind(timelinePath.Path, GameAssetFileKind.Tmb))
            {
                parsedRoot = false;
                return new([], false);
            }

            (TmbTimeline? Timeline, bool IsComplete) root = ReadTimeline(timelinePath.Path, cancellationToken);
            parsedRoot = root.Timeline is not null;
            return CollectReferences(root, timelinePath.Path, cancellationToken);
        }

        public bool TryCollectReferences(
            ReadOnlySpan<byte> data, out TmbVfxReferenceCollection collection, CancellationToken cancellationToken = default)
        {
            if (!TryParseTmbTimeline(data, cancellationToken, out TmbTimeline? timeline))
            {
                collection = new([], false);
                return false;
            }

            collection = CollectReferences((timeline, true), null, cancellationToken);
            return true;
        }

        private (TmbTimeline? Timeline, bool IsComplete) ReadTimeline(string path, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (_parsedFiles?.TryGetValue(path, out TmbTimeline? cached) is true)
            {
                return (cached, true);
            }

            (TmbTimeline? timeline, bool complete) = ReadTimelineFile(path, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            if (complete)
            {
                _parsedFiles?.Add(path, timeline);
            }

            return (timeline, complete);
        }

        private (TmbTimeline? Timeline, bool IsComplete) ReadTimelineFile(string path, CancellationToken cancellationToken)
        {
            try
            {
                using ObjectAssetFileData file = _gameData.ReadFile(path, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (file.Data is not { } data)
                {
                    return (null, file.IsComplete);
                }

                bool parsed = TryParseTmbTimeline(data.Span, cancellationToken, out TmbTimeline? timeline);
                return (timeline, file.IsComplete && parsed);
            }
            catch (Exception ex) when (ObjectAssetFileUtility.IsReadFailure(ex))
            {
                cancellationToken.ThrowIfCancellationRequested();
                return (null, false);
            }
        }

        private TmbVfxReferenceCollection CollectReferences(
            (TmbTimeline? Timeline, bool IsComplete) root,
            string? normalizedTimelinePath,
            CancellationToken cancellationToken)
        {
            if (root.Timeline is null or { IsEmpty: true })
            {
                return new([], root.IsComplete);
            }

            if (root.Timeline.NestedTimelinePaths.Count == 0)
            {
                return new(root.Timeline.References, root.IsComplete);
            }

            Dictionary<string, VfxTimelineReferenceInfo> references = new(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, TmbTimelineNode?> timelineNodes = new(StringComparer.OrdinalIgnoreCase);
            Queue<TmbTimelineNode> pendingTimelines = new();
            TmbTimelineNode first = new(root.Timeline);
            bool isComplete = root.IsComplete;

            if (normalizedTimelinePath is not null)
            {
                timelineNodes.Add(normalizedTimelinePath, first);
            }

            QueueTimeline(first, VfxTimelineContext.None);
            while (pendingTimelines.TryDequeue(out TmbTimelineNode? node))
            {
                cancellationToken.ThrowIfCancellationRequested();
                node.IsQueued = false;
                node.HasProcessed = true;
                TmbTimeline currentTimeline = node.Timeline;
                VfxTimelineContext context = node.Context;
                MergeReferences(references, currentTimeline.References, context, cancellationToken);

                foreach (string nestedTimelinePath in currentTimeline.NestedTimelinePaths)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (!timelineNodes.TryGetValue(nestedTimelinePath, out TmbTimelineNode? nestedNode))
                    {
                        (TmbTimeline? nested, bool complete) = ReadTimeline(nestedTimelinePath, cancellationToken);
                        isComplete &= complete;
                        nestedNode = nested is null or { IsEmpty: true } ? null : new(nested);
                        timelineNodes.Add(nestedTimelinePath, nestedNode);
                    }

                    if (nestedNode is not null)
                    {
                        QueueTimeline(nestedNode, context | VfxTimelineContext.NestedTimeline);
                    }
                }
            }

            return new(BuildReferences(references, cancellationToken), isComplete);

            void QueueTimeline(TmbTimelineNode node, VfxTimelineContext inheritedContext)
            {
                VfxTimelineContext context = node.Context | inheritedContext;

                if (node.HasProcessed && context == node.Context)
                {
                    return;
                }

                node.Context = context;

                if (!node.IsQueued)
                {
                    node.IsQueued = true;
                    pendingTimelines.Enqueue(node);
                }
            }
        }

        private static void MergeReferences(Dictionary<string, VfxTimelineReferenceInfo> target, IReadOnlyList<TmbVfxReference> source,
            VfxTimelineContext context, CancellationToken cancellationToken)
        {
            for (int i = 0; i < source.Count; ++i)
            {
                cancellationToken.ThrowIfCancellationRequested();
                TmbVfxReference reference = source[i];
                ref VfxTimelineReferenceInfo info = ref CollectionsMarshal.GetValueRefOrAddDefault(target, reference.Path, out _);
                info = info.Merge(new(reference.Evidence, context | reference.ContextFlags));
            }
        }

        private static TmbVfxReference[] BuildReferences(Dictionary<string, VfxTimelineReferenceInfo> references, CancellationToken cancellationToken)
        {
            TmbVfxReference[] snapshot = new TmbVfxReference[references.Count];
            int i = 0;
            foreach ((string path, VfxTimelineReferenceInfo info) in references)
            {
                cancellationToken.ThrowIfCancellationRequested();
                snapshot[i++] = new(path, info.Evidence, info.Context);
            }

            Array.Sort(snapshot, static (left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Path, right.Path));
            cancellationToken.ThrowIfCancellationRequested();
            return snapshot;
        }

        private static bool TryParseTmbTimeline(
            ReadOnlySpan<byte> data,
            CancellationToken cancellationToken,
            [NotNullWhen(true)] out TmbTimeline? timeline)
        {
            cancellationToken.ThrowIfCancellationRequested();
            timeline = null;

            if (data.Length < 12 || BinaryPrimitives.ReadUInt32LittleEndian(data) != MagicTMLB)
            {
                return false;
            }

            int fileSize = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
            int itemCount = BinaryPrimitives.ReadInt32LittleEndian(data[8..]);

            if (fileSize != data.Length || itemCount < 0 || itemCount > (fileSize - 12) / 8)
            {
                return false;
            }

            List<TmbVfxReference>? directReferences = null;
            HashSet<string>? nestedTimelinePaths = null;
            VfxTimelineContext fileContextFlags = VfxTimelineContext.None;
            int itemStart = 12;

            for (int i = 0; i < itemCount; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (itemStart > fileSize - 8)
                {
                    return false;
                }

                ReadOnlySpan<byte> entry = data[itemStart..];
                uint magic = BinaryPrimitives.ReadUInt32LittleEndian(entry);
                int size = BinaryPrimitives.ReadInt32LittleEndian(entry[4..]);
                (int minimumSize, int pathOffsetField, string suffix) = magic switch
                {
                    MagicC002 => (28, 24, ".tmb"),
                    MagicC009 => (24, 20, ".pap"),
                    MagicC010 => (40, 32, ".pap"),
                    MagicC012 => (72, 20, string.Empty),
                    MagicC063 => (32, 20, string.Empty),
                    MagicC173 => (68, 20, string.Empty),
                    _         => (8, 0, string.Empty),
                };

                if (size < minimumSize || size > entry.Length)
                {
                    return false;
                }

                entry = entry[..size];
                string path = string.Empty;

                if (pathOffsetField != 0 && !TryReadOffsetGamePath(data, itemStart,
                        BinaryPrimitives.ReadInt32LittleEndian(entry[pathOffsetField..]), suffix, cancellationToken, out path))
                {
                    return false;
                }

                if (path.Length > 0)
                {
                    switch (magic)
                    {
                        case MagicC002:
                            (nestedTimelinePaths ??= new(StringComparer.OrdinalIgnoreCase)).Add(path);
                            break;
                        case MagicC009:
                        case MagicC010:
                            fileContextFlags |= VfxTimelineContext.AnimationReferenced;
                            break;
                        case MagicC063:
                            fileContextFlags |= VfxTimelineContext.SoundReferenced;
                            break;
                        case MagicC012:
                        case MagicC173:
                            (directReferences ??= []).Add(ReadVfxReference(entry, path, magic == MagicC173));
                            break;
                    }
                }

                itemStart += size;
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (nestedTimelinePaths is not null)
            {
                timeline = new(directReferences ?? [], nestedTimelinePaths.ToArray(), fileContextFlags);
            }
            else if (directReferences is null)
            {
                timeline = EmptyTimeline;
            }
            else if (directReferences.Count == 1)
            {
                TmbVfxReference reference = directReferences[0];
                directReferences[0] = reference with { ContextFlags = reference.ContextFlags | fileContextFlags };
                timeline = new(directReferences, [], fileContextFlags);
            }
            else
            {
                Dictionary<string, VfxTimelineReferenceInfo> references = new(directReferences.Count, StringComparer.OrdinalIgnoreCase);
                MergeReferences(references, directReferences, fileContextFlags, cancellationToken);
                timeline = new(BuildReferences(references, cancellationToken), [], fileContextFlags);
            }

            return true;
        }

        private static TmbVfxReference ReadVfxReference(ReadOnlySpan<byte> entry, string path, bool isAsync)
        {
            RuntimeVfxEvidence evidence = RuntimeVfxEvidence.TimelineReferenced;

            if (isAsync)
            {
                evidence |= RuntimeVfxEvidence.AsyncTimelineReferenced;
            }
            else if ((TmbVfxVisibility)BinaryPrimitives.ReadInt32LittleEndian(entry[64..])
                is TmbVfxVisibility.DefaultWithTriggers or TmbVfxVisibility.AlwaysWithTriggers)
            {
                evidence |= RuntimeVfxEvidence.TriggerReferenced;
            }

            ReadOnlySpan<short> defaultBindPoints = isAsync ? [1, 0xFF] : [1, 0xFF, 2, 0xFF];
            VfxTimelineContext context = HasNonDefaultBindPoints(entry[24..], defaultBindPoints)
                ? VfxTimelineContext.NonDefaultBindPoints
                : VfxTimelineContext.None;
            return new(path, evidence, context);
        }

        private static bool TryReadOffsetGamePath(
            ReadOnlySpan<byte> data,
            int itemStart,
            int offset,
            string suffix,
            CancellationToken cancellationToken,
            out string path)
        {
            cancellationToken.ThrowIfCancellationRequested();
            path = string.Empty;

            if (offset == 0)
            {
                return true;
            }

            long targetPosition = itemStart + 8L + offset;

            if (offset < 0 || targetPosition >= data.Length)
            {
                return false;
            }

            ReadOnlySpan<byte> bytes = data[(int)targetPosition..];
            bytes = bytes[..Math.Min(bytes.Length, ObjectResourcePathEncoding.MaxGamePathByteCount)];
            int terminator = bytes.IndexOf((byte)0);
            cancellationToken.ThrowIfCancellationRequested();

            if (terminator == 0)
            {
                return true;
            }

            if (terminator < 0 || !ObjectResourcePathEncoding.TryDecodeUtf8(bytes[..terminator], out string decodedPath))
            {
                return false;
            }

            string normalizedPath = ObjectResolvedPath.FromGamePath(decodedPath).Path;
            path = normalizedPath.Length == 0 || suffix.Length == 0
                ? normalizedPath
                : ObjectResolvedPath.FromGamePath(normalizedPath + suffix).Path;
            return true;
        }

        private static bool HasNonDefaultBindPoints(ReadOnlySpan<byte> data, ReadOnlySpan<short> defaultBindPoints)
        {
            for (int i = 0; i < defaultBindPoints.Length; i++)
            {
                if (BinaryPrimitives.ReadInt16LittleEndian(data[(i * sizeof(short))..]) != defaultBindPoints[i])
                {
                    return true;
                }
            }

            return false;
        }

        private sealed class TmbTimelineNode(TmbTimeline timeline)
        {
            public TmbTimeline Timeline { get; } = timeline;
            public VfxTimelineContext Context { get; set; } = timeline.ContextFlags;
            public bool HasProcessed { get; set; }
            public bool IsQueued { get; set; }
        }

        private sealed record TmbTimeline(
            IReadOnlyList<TmbVfxReference> References,
            IReadOnlyList<string> NestedTimelinePaths,
            VfxTimelineContext ContextFlags)
        {
            public bool IsEmpty => References.Count == 0 && NestedTimelinePaths.Count == 0;
        }
    }
}
