using Lumina.Data.Files.Excel;
using Microsoft.Extensions.Logging;

namespace Intoner.Objects.Assets;

internal sealed class RootExlResolver
{
    private const string RootExlPath = "exd/root.exl";

    private readonly ILogger<RootExlResolver> _logger;
    private readonly IObjectAssetFiles _gameData;
    private readonly Lock _loadLock = new();

    private IReadOnlyDictionary<string, uint>? _datasetIds;

    public RootExlResolver(ILogger<RootExlResolver> logger, IObjectAssetFiles gameData)
    {
        _logger = logger;
        _gameData = gameData;
    }

    public IReadOnlyDictionary<string, uint>? Load(CancellationToken cancellationToken = default)
    {
        lock (_loadLock)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_datasetIds is not null)
            {
                return _datasetIds;
            }

            ExcelListFile? rootExl;
            try
            {
                rootExl = _gameData.GetFile<ExcelListFile>(RootExlPath);
            }
            catch (Exception ex) when (ObjectAssetFileUtility.IsReadFailure(ex)
                                       || ex is (FormatException or OverflowException or IndexOutOfRangeException or InvalidOperationException)
                                           and not ObjectDisposedException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                _logger.LogWarning(ex, "failed to load {RootExlPath}", RootExlPath);
                return null;
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (rootExl is null)
            {
                _logger.LogWarning("failed to load {RootExlPath}", RootExlPath);
                return null;
            }

            Dictionary<string, uint> datasetIds = new(StringComparer.OrdinalIgnoreCase);
            foreach ((string name, int id) in rootExl.ExdMap)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(name) || id < 0)
                {
                    continue;
                }

                datasetIds[name] = (uint)id;
            }

            cancellationToken.ThrowIfCancellationRequested();
            _datasetIds = datasetIds.AsReadOnly();

            _logger.LogInformation("loaded root.exl dataset map with {DatasetCount} entries", _datasetIds.Count);
            return _datasetIds;
        }
    }
}
