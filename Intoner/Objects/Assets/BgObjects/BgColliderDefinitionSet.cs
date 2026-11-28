using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using Intoner.Objects.Models;
using System.Collections.Frozen;
using System.Runtime.CompilerServices;

namespace Intoner.Objects.Assets;

internal sealed class BgColliderDefinitionSet
{
    private readonly record struct Variant(BgCollisionKind Kind, string PcbPath, ulong MaterialId, ulong MaterialMask, BgAnalyticShape? Shape)
    {
        public Variant(BgColliderDefinition definition)
            : this(definition.Kind, definition.PcbPath, definition.MaterialId, definition.MaterialMask, definition.Shape)
        {
        }

        public bool Matches(BgColliderDefinition definition)
            => Kind == definition.Kind && MaterialId == definition.MaterialId && MaterialMask == definition.MaterialMask
                && Shape == definition.Shape && StringComparer.OrdinalIgnoreCase.Equals(PcbPath, definition.PcbPath);
    }

    private static readonly IComparer<BgColliderDefinition> DefinitionComparer = Comparer<BgColliderDefinition>.Create(static (left, right) =>
    {
        int order = left.Kind.CompareTo(right.Kind);

        if (order == 0)
        {
            order = StringComparer.Ordinal.Compare(left.PcbPath, right.PcbPath);
        }

        return order != 0 ? order : StringComparer.Ordinal.Compare(left.SourcePath, right.SourcePath);
    });

    private readonly Dictionary<string, List<BgColliderDefinition>> _definitions = new(StringComparer.OrdinalIgnoreCase);

    public void Add(BgColliderDefinition definition)
    {
        int index = FindVariant(definition.ModelPath, new(definition), out List<BgColliderDefinition>? variants);

        if (variants is null || index < 0 || StringComparer.Ordinal.Compare(definition.SourcePath, variants[index].SourcePath) < 0)
        {
            StoreVariant(definition, variants, index);
        }
    }

    public void Read(LayoutFileReader reader, int offset, in FileLayerGroupInstanceBgPart bg, string modelPath)
    {
        BgCollisionKind kind;
        BgAnalyticShape? shape = null;
        string pcb = string.Empty;
        switch (bg.ColliderType)
        {
            case FileLayerGroupInstanceBgPart.Collider.None:
                kind = BgCollisionKind.None;
                break;
            case FileLayerGroupInstanceBgPart.Collider.Mesh:
                kind = BgCollisionKind.Mesh;
                pcb = reader.ReadGamePath(offset, bg.OffsetPathPcb);
                break;
            case FileLayerGroupInstanceBgPart.Collider.Analytic:
                if (bg.OffsetColliderAnalyticData == 0)
                {
                    kind = BgCollisionKind.None;
                    break;
                }

                FileLayerGroupAnalyticCollider analytic = reader.Read<FileLayerGroupAnalyticCollider>(
                    reader.RelativeOffset(offset, bg.OffsetColliderAnalyticData, Unsafe.SizeOf<FileLayerGroupAnalyticCollider>()));
                kind = analytic.ColliderType switch
                {
                    FileLayerGroupAnalyticCollider.Type.None => BgCollisionKind.None,
                    FileLayerGroupAnalyticCollider.Type.Box => BgCollisionKind.Box,
                    FileLayerGroupAnalyticCollider.Type.Sphere => BgCollisionKind.Sphere,
                    FileLayerGroupAnalyticCollider.Type.Cylinder => BgCollisionKind.Cylinder,
                    FileLayerGroupAnalyticCollider.Type.Plane => BgCollisionKind.Plane,
                    _ => throw reader.Invalid("unsupported analytic collider"),
                };

                if (kind != BgCollisionKind.None)
                {
                    shape = new(analytic.Transform.Translation, analytic.Transform.Rotation, analytic.Transform.Scale,
                        analytic.Bounds.Min, analytic.Bounds.Max, analytic.MaterialId, analytic.MaterialMask);
                }

                break;
            default:
                throw reader.Invalid("unsupported BG collider");
        }

        Variant variant = new(kind, pcb,
            kind == BgCollisionKind.None ? 0 : ((ulong)bg.MaterialIdHigh << 32) | bg.MaterialIdLow,
            kind == BgCollisionKind.None ? 0 : ((ulong)bg.MaterialMaskHigh << 32) | bg.MaterialMaskLow, shape);

        int index = FindVariant(modelPath, variant, out List<BgColliderDefinition>? variants);

        if (variants is not null && index >= 0 && StringComparer.Ordinal.Compare(reader.FilePath, variants[index].SourcePath) >= 0)
        {
            if (!BgColliderDefinitionUtility.IsValid(variants[index], modelPath))
            {
                throw reader.Invalid("invalid BG collider data");
            }

            return;
        }

        BgColliderDefinition definition = new(modelPath, reader.FilePath, variant.Kind, variant.PcbPath,
            variant.MaterialId, variant.MaterialMask, variant.Shape);

        if (!BgColliderDefinitionUtility.IsValid(definition, modelPath))
        {
            throw reader.Invalid("invalid BG collider data");
        }

        StoreVariant(definition, variants, index);
    }

    private void StoreVariant(BgColliderDefinition definition, List<BgColliderDefinition>? variants, int index)
    {
        if (variants is null)
        {
            _definitions.Add(definition.ModelPath, [definition]);
        }
        else if (index < 0)
        {
            variants.Add(definition);
        }
        else
        {
            variants[index] = definition;
        }
    }

    private int FindVariant(string modelPath, in Variant variant, out List<BgColliderDefinition>? variants)
    {
        if (!_definitions.TryGetValue(modelPath, out variants))
        {
            return -1;
        }

        for (int index = 0; index < variants.Count; index++)
        {
            if (variant.Matches(variants[index]))
            {
                return index;
            }
        }

        return -1;
    }

    public void AddRange(IReadOnlyList<BgColliderDefinition> definitions)
    {
        for (int i = 0; i < definitions.Count; ++i)
        {
            Add(definitions[i]);
        }
    }

    public IReadOnlyList<BgColliderDefinition> GetDefinitions(string modelPath)
        => _definitions.TryGetValue(modelPath, out List<BgColliderDefinition>? variants) ? Snapshot(variants) : [];

    private static IReadOnlyList<BgColliderDefinition> Snapshot(List<BgColliderDefinition> variants)
        => variants.Count == 1 ? variants.ToArray() : variants.Order(DefinitionComparer).ToArray();

    public BgColliderDefinition[] ToArray()
        => _definitions.Values.SelectMany(static variants => variants).ToArray();

    public IReadOnlyDictionary<string, IReadOnlyList<BgColliderDefinition>> Build()
        => _definitions.Count == 0 ? FrozenDictionary<string, IReadOnlyList<BgColliderDefinition>>.Empty
            : _definitions.ToDictionary(static pair => pair.Key, static pair => Snapshot(pair.Value), _definitions.Comparer);
}
