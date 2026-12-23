using Intoner.Objects.Utils;
using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Intoner.Scene;

/// <summary> immutable flat hierarchy used to accelerate scene geometry raycasts </summary>
internal sealed class SceneGeometryAcceleration
{
    private const int LeafTriangleCount = 8;
    private const int MinimumTriangleCount = LeafTriangleCount * 2;
    private const int MaximumDepth = 64;
    private const float SplitEpsilon = 0.000001f;

    [StructLayout(LayoutKind.Sequential)]
    private struct Node
    {
        public Vector3 BoundsMin;
        public int First;
        public Vector3 BoundsMax;
        public int Count;

        public readonly bool IsLeaf
            => Count > 0;
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct BuildItem(int NodeIndex, int Depth, int First, int Count);

    [StructLayout(LayoutKind.Sequential)]
    private struct TriangleBuildData
    {
        public Vector3 BoundsMin;
        public Vector3 BoundsMax;
        public Vector3 Centroid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds
    {
        public Vector3 Min;
        public Vector3 Max;

        public static Bounds Empty => new()
        {
            Min = new Vector3(float.PositiveInfinity),
            Max = new Vector3(float.NegativeInfinity),
        };

        public void Include(Vector3 min, Vector3 max)
        {
            Min = Vector3.Min(Min, min);
            Max = Vector3.Max(Max, max);
        }

        public void Include(in TriangleBuildData triangle)
            => Include(triangle.BoundsMin, triangle.BoundsMax);
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct TraversalEntry(int NodeIndex, float NearDistance);

    private readonly int[] _triangleOrder;
    private Node[] _nodes;
    internal long EstimatedBytes => (long)_triangleOrder.Length * sizeof(int) + (long)_nodes.Length * Unsafe.SizeOf<Node>();

    private SceneGeometryAcceleration(TriangleBuildData[] buildData, int[] triangleOrder, CancellationToken cancellationToken)
    {
        _triangleOrder = triangleOrder;
        int estimatedLeafCount = (triangleOrder.Length + LeafTriangleCount - 1) / LeafTriangleCount;
        _nodes = new Node[Math.Max(1, checked(estimatedLeafCount * 2))];
        int nodeCount = 1;
        Span<BuildItem> pending = stackalloc BuildItem[MaximumDepth];
        int pendingCount = 1;
        pending[0] = new(0, 1, 0, triangleOrder.Length);
        while (pendingCount > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            BuildItem item = pending[--pendingCount];
            Span<int> order = triangleOrder.AsSpan(item.First, item.Count);
            Bounds bounds = Bounds.Empty;
            Bounds centers = Bounds.Empty;
            foreach (int index in order)
            {
                ref readonly TriangleBuildData triangle = ref buildData[index];
                bounds.Include(triangle);
                centers.Include(triangle.Centroid, triangle.Centroid);
            }

            Node node = new() { BoundsMin = bounds.Min, BoundsMax = bounds.Max, First = item.First, Count = item.Count };
            if (item.Count > LeafTriangleCount && item.Depth < MaximumDepth)
            {
                int left = Partition(order, buildData, centers);
                if (left > 0 && left < item.Count)
                {
                    EnsureNodeCapacity(nodeCount + 2);
                    node.First = nodeCount;
                    node.Count = 0;
                    pending[pendingCount++] = new(nodeCount, item.Depth + 1, item.First, left);
                    pending[pendingCount++] = new(nodeCount + 1, item.Depth + 1, item.First + left, item.Count - left);
                    nodeCount += 2;
                }
            }

            _nodes[item.NodeIndex] = node;
        }

        if (nodeCount != _nodes.Length)
        {
            Array.Resize(ref _nodes, nodeCount);
        }
    }

    public static SceneGeometryAcceleration? Build(SceneSelectionGeometry geometry, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        int count = geometry.Indices.Length / 3;
        if (count < MinimumTriangleCount)
            return null;

        var buildData = ArrayPool<TriangleBuildData>.Shared.Rent(count);
        try
        {
            int[] order = BuildTriangleOrder(geometry, buildData, cancellationToken);
            return order.Length >= MinimumTriangleCount
                ? new SceneGeometryAcceleration(buildData, order, cancellationToken)
                : null;
        }
        finally
        {
            ArrayPool<TriangleBuildData>.Shared.Return(buildData);
        }
    }

    public bool TryRaycast(
        SceneSelectionGeometry geometry,
        ScenePointerRay ray,
        float maxDistance,
        out int closestTriangle,
        out float closestDistance)
    {
        closestTriangle = -1;
        closestDistance = maxDistance;
        if (!SceneRaycastMath.TryIntersectBounds(
                ray,
                _nodes[0].BoundsMin,
                _nodes[0].BoundsMax,
                maxDistance,
                out float rootNearDistance))
        {
            return false;
        }

        Span<TraversalEntry> stack = stackalloc TraversalEntry[MaximumDepth];
        stack[0] = new TraversalEntry(0, rootNearDistance);
        int stackCount = 1;
        while (stackCount > 0)
        {
            TraversalEntry entry = stack[--stackCount];
            if (entry.NearDistance > closestDistance)
            {
                continue;
            }

            ref readonly Node node = ref _nodes[entry.NodeIndex];
            if (node.IsLeaf)
            {
                int end = node.First + node.Count;
                for (int index = node.First; index < end; index++)
                {
                    int triangleIndex = _triangleOrder[index];
                    if (!SceneGeometryRaycaster.TryRaycastTriangleDistance(
                            geometry,
                            triangleIndex,
                            ray,
                            out float distance)
                        || distance >= maxDistance
                        || distance > closestDistance
                        || (distance == closestDistance && triangleIndex >= closestTriangle))
                    {
                        continue;
                    }

                    closestDistance = distance;
                    closestTriangle = triangleIndex;
                }

                continue;
            }

            int leftIndex = node.First;
            int rightIndex = leftIndex + 1;
            ref readonly Node left = ref _nodes[leftIndex];
            ref readonly Node right = ref _nodes[rightIndex];
            bool intersectsLeft = SceneRaycastMath.TryIntersectBounds(
                ray,
                left.BoundsMin,
                left.BoundsMax,
                closestDistance,
                out float leftNearDistance);
            bool intersectsRight = SceneRaycastMath.TryIntersectBounds(
                ray,
                right.BoundsMin,
                right.BoundsMax,
                closestDistance,
                out float rightNearDistance);

            if (intersectsLeft && intersectsRight)
            {
                if (leftNearDistance <= rightNearDistance)
                {
                    stack[stackCount++] = new TraversalEntry(rightIndex, rightNearDistance);
                    stack[stackCount++] = new TraversalEntry(leftIndex, leftNearDistance);
                }
                else
                {
                    stack[stackCount++] = new TraversalEntry(leftIndex, leftNearDistance);
                    stack[stackCount++] = new TraversalEntry(rightIndex, rightNearDistance);
                }
            }
            else if (intersectsLeft)
            {
                stack[stackCount++] = new TraversalEntry(leftIndex, leftNearDistance);
            }
            else if (intersectsRight)
            {
                stack[stackCount++] = new TraversalEntry(rightIndex, rightNearDistance);
            }
        }

        return closestTriangle >= 0;
    }

    private static int[] BuildTriangleOrder(
        SceneSelectionGeometry geometry,
        TriangleBuildData[] buildData,
        CancellationToken cancellationToken)
    {
        int triangleCount = geometry.Indices.Length / 3;
        var triangleOrder = new int[triangleCount];
        int validTriangleCount = 0;
        for (int triangleIndex = 0; triangleIndex < triangleCount; triangleIndex++)
        {
            if ((triangleIndex & 1023) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (!geometry.TryGetTriangle(triangleIndex, out var triangle))
            {
                continue;
            }

            (Vector3 v0, Vector3 v1, Vector3 v2) = triangle;
            Vector3 normal = Vector3.Cross(v1 - v0, v2 - v0);
            if (!NumericsUtility.IsFinite(v0)
                || !NumericsUtility.IsFinite(v1)
                || !NumericsUtility.IsFinite(v2)
                || !NumericsUtility.HasLength(normal))
            {
                continue;
            }

            buildData[triangleIndex] = new TriangleBuildData
            {
                BoundsMin = Vector3.Min(v0, Vector3.Min(v1, v2)),
                BoundsMax = Vector3.Max(v0, Vector3.Max(v1, v2)),
                Centroid = (v0 + v1 + v2) / 3f,
            };
            triangleOrder[validTriangleCount++] = triangleIndex;
        }

        Array.Resize(ref triangleOrder, validTriangleCount);
        return triangleOrder;
    }

    private static int Partition(Span<int> order, TriangleBuildData[] buildData, Bounds centers)
    {
        Vector3 extent = centers.Max - centers.Min;
        int axis = LargestAxis(extent);
        float split = centers.Min[axis] + extent[axis] * 0.5f;
        if (!float.IsFinite(split) || extent[axis] <= SplitEpsilon)
            return 0;

        int left = 0;
        int right = order.Length - 1;
        while (left <= right)
        {
            if (buildData[order[left]].Centroid[axis] < split)
            {
                ++left;
                continue;
            }

            (order[left], order[right]) = (order[right], order[left]);
            --right;
        }

        return left;
    }

    private void EnsureNodeCapacity(int required)
    {
        if (required <= _nodes.Length)
        {
            return;
        }

        int maximum = checked((_triangleOrder.Length * 2) - 1);
        int capacity = Math.Min(maximum, Math.Max(required, checked(_nodes.Length * 2)));
        Array.Resize(ref _nodes, capacity);
    }

    private static int LargestAxis(Vector3 extent)
    {
        if (extent.Y > extent.X)
        {
            return extent.Z > extent.Y ? 2 : 1;
        }

        return extent.Z > extent.X ? 2 : 0;
    }
}
