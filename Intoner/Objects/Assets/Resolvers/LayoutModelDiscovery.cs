using Intoner.Objects.Models;
using Intoner.Objects.Utils;
using Microsoft.Extensions.Logging;
using System.Runtime.InteropServices;
using MdlFile = Penumbra.GameData.Files.Models.MdlFile;

namespace Intoner.Objects.Assets;

/// <summary> validates discovered models and combines their layout, territory and collider evidence for one rebuild </summary>
internal sealed class LayoutModelDiscovery(IObjectAssetGameData gameData, CancellationToken cancellationToken, ILogger logger)
{
    private readonly Dictionary<string, BgObjectDiscoveryState> _bgObjects = new(StringComparer.OrdinalIgnoreCase);
    private readonly BgColliderDefinitionSet _colliderDefinitions = new();
    private readonly HashSet<(string Path, string Source, uint TerritoryId)> _bgSources = [];

    public bool IsComplete { get; private set; } = true;

    public IReadOnlyList<BgObjectAsset> BuildSnapshot(bool definitionsComplete)
    {
        cancellationToken.ThrowIfCancellationRequested();
        BgObjectAsset[] assets = new BgObjectAsset[_bgObjects.Count];
        int index = 0;
        foreach ((string path, BgObjectDiscoveryState state) in _bgObjects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            assets[index++] = state.ToAsset(path, _colliderDefinitions, definitionsComplete);
        }

        cancellationToken.ThrowIfCancellationRequested();
        Array.Sort(assets, static (left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.ModelPath, right.ModelPath));
        return assets;
    }

    public bool AddCutsceneReference(string path, LayoutAssetSource source)
    {
        if (ObjectAssetPathRules.IsBgObjectModelPath(path) && (_bgObjects.ContainsKey(path) || gameData.FileExists(path)))
        {
            Merge(path, source);
            return true;
        }

        return false;
    }

    public bool AddFileReference(LayoutAssetSource source)
    {
        if (ObjectAssetPathRules.IsCatalogModelPath(source.Path) && gameData.FileExists(source.Path))
        {
            Merge(source.Path, source);
            return true;
        }

        return false;
    }

    public void CollectIndexed(SqpackIndexSnapshot index)
    {
        string[] originalModels = _bgObjects.Keys.ToArray();
        IndexedAssetPathResolver filenames = new(index, cancellationToken);
        CollectIndexedMetadata(index, originalModels, filenames);
        IReadOnlyList<string> numbered = IndexedFolderPathResolver.FindNumberedVariants(index, originalModels, cancellationToken);
        for (int i = 0; i < numbered.Count; ++i)
        {
            string path = numbered[i];

            if (AddModelFile(path, ObjectAssetCaptureSources.IndexedModel))
            {
                filenames.ReserveModelPath(path);
            }
        }

        foreach (string path in filenames.Resolve(originalModels))
        {
            AddModelFile(path, ObjectAssetCaptureSources.IndexedModel);
        }
    }

    public bool AddModelFile(string path, string source)
    {
        if (_bgObjects.ContainsKey(path) || !ObjectAssetPathRules.IsCatalogModelPath(path))
        {
            return false;
        }

        try
        {
            using ObjectAssetFileData file = gameData.ReadModelMetadata(path, cancellationToken);
            IsComplete &= file.IsComplete;

            if (file.Data is { } data)
            {
                MdlFile? model = ModelFileReader.ReadMetadata(data, out bool complete);
                IsComplete &= complete;

                if (model is not null && HasAllMaterials(path, model))
                {
                    Merge(path, new(0, source, path));
                    return true;
                }
            }
        }
        catch (Exception ex) when (ObjectAssetFileUtility.IsReadFailure(ex))
        {
            cancellationToken.ThrowIfCancellationRequested();
            IsComplete = false;
            logger.LogWarning(ex, "failed to read model {Path}", path);
        }

        return false;
    }

    private bool HasAllMaterials(string path, MdlFile model)
    {
        foreach (var material in ObjectMaterialPathUtility.ResolveModelMaterials(path, model, gameData.FileExists, cancellationToken))
        {
            if (!material.Exists)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return false;
            }
        }

        return true;
    }

    private void CollectIndexedMetadata(SqpackIndexSnapshot index, IReadOnlyCollection<string> knownModels,
        IndexedAssetPathResolver filenames)
    {
        IndexedModelPathResolver paths = new(index, knownModels, cancellationToken);

        if (paths.Folders.Count == 0)
        {
            return;
        }

        bool complete = gameData.VisitModelMetadataInFolders(paths.Folders, knownModels, CollectFile, cancellationToken);
        IsComplete &= complete;

        bool CollectFile(ReadOnlySpan<SqpackIndex1EntryKey> aliases, ReadOnlySpan<byte> data)
        {
            try
            {
                MdlFile? model = ModelFileReader.ReadBorrowedMetadata(data, out bool metadataComplete);

                if (model is null)
                {
                    return metadataComplete;
                }

                IReadOnlyList<string> candidates = paths.Resolve(aliases, model.Materials);
                for (int i = 0; i < candidates.Count; ++i)
                {
                    string path = candidates[i];

                    if (!_bgObjects.ContainsKey(path) && HasAllMaterials(path, model)
                        && AddFileReference(new(0, ObjectAssetCaptureSources.IndexedModel, path)))
                    {
                        filenames.AddMaterialModel(path);
                    }
                }

                return true;
            }
            catch (Exception ex) when (ObjectAssetFileUtility.IsReadFailure(ex))
            {
                cancellationToken.ThrowIfCancellationRequested();
                logger.LogWarning(ex, "failed to read indexed model metadata");
                return false;
            }
        }
    }

    public void AddLayout(LayoutAssetInfo assets, LayoutAssetSource source)
    {
        IsComplete &= assets.BgObjectsComplete;
        if ((assets.BgObjectsComplete && !_bgSources.Add((source.Path, source.Name, source.Territory.TerritoryId)))
            || assets.BgObjectModelPaths.Count == 0)
        {
            return;
        }

        foreach (string modelPath in assets.BgObjectModelPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Merge(modelPath, source).AddSearchTerms(assets.Sources[modelPath]);
            if (assets.ColliderDefinitions.TryGetValue(modelPath, out IReadOnlyList<BgColliderDefinition>? definitions))
            {
                _colliderDefinitions.AddRange(definitions);
            }
        }
    }

    private BgObjectDiscoveryState Merge(string modelPath, LayoutAssetSource source)
    {
        ref BgObjectDiscoveryState? state = ref CollectionsMarshal.GetValueRefOrAddDefault(_bgObjects, modelPath, out _);
        state ??= new(source);
        state.AddSource(source);
        return state;
    }

    private sealed class BgObjectDiscoveryState(LayoutAssetSource firstSource)
    {
        private List<IReadOnlyList<string>>? _additionalTerms;
        private ObjectTerritoryUsage.Builder _territories = new();

        public void AddSearchTerms(IReadOnlyList<string> terms)
        {
            if (terms.Count > 0)
            {
                (_additionalTerms ??= []).Add(terms);
            }
        }

        public void AddSource(LayoutAssetSource source)
        {
            _ = _territories.Add(source.Territory);
            if (!ReferenceEquals(source, firstSource))
            {
                AddSearchTerms(source.BgObjectSearchTerms);
            }
        }

        public BgObjectAsset ToAsset(string modelPath, BgColliderDefinitionSet colliders, bool definitionsComplete)
        {
            using var lease = SearchTermUtility.RentSet(out HashSet<string> terms);
            _ = SearchTermUtility.AddTerm(terms, modelPath);
            _ = SearchTermUtility.AddTerms(terms, firstSource.BgObjectSearchTerms);

            if (_additionalTerms is not null)
            {
                foreach (IReadOnlyList<string> sourceTerms in _additionalTerms)
                {
                    _ = SearchTermUtility.AddTerms(terms, sourceTerms);
                }
            }

            ObjectTerritoryUsage territories = _territories.Build();
            territories.AddSearchTerms(terms);
            return new BgObjectAsset(modelPath, firstSource.Name, firstSource.RowId, firstSource.Path, territories.Ids,
                territories.Names, DistinctStringSet.ToSortedArray(terms))
            {
                ColliderDefinitions = colliders.GetDefinitions(modelPath),
                ColliderDefinitionsComplete = definitionsComplete,
            };
        }
    }
}
