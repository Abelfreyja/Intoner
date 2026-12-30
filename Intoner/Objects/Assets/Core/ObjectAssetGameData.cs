using Dalamud.Game;
using Dalamud.Plugin.Services;
using Intoner.Objects.Resources;
using Intoner.Services.Loading;
using Lumina.Data;
using Lumina.Excel;
using Lumina.Excel.Exceptions;

namespace Intoner.Objects.Assets;

internal delegate bool SqpackFileStreamVisitor(ReadOnlySpan<SqpackIndex1EntryKey> aliases, Stream file);
internal delegate bool SqpackFileVisitor(ReadOnlySpan<SqpackIndex1EntryKey> aliases, ReadOnlySpan<byte> data);

/// <summary> reads game sheets and their active language </summary>
internal interface IObjectAssetSheets
{
    /// <summary> gets the client language used for asset names and search terms </summary>
    ClientLanguage Language { get; }

    /// <summary> gets a language specific excel sheet using the current client language </summary>
    /// <typeparam name="T">the excel row type</typeparam>
    /// <returns>the current language sheet when available</returns>
    ExcelSheet<T>? GetCurrentLanguageExcelSheet<T>()
        where T : struct, IExcelRow<T>;

    /// <summary> gets an excel sheet without forcing a client language lookup </summary>
    /// <typeparam name="T">the excel row type</typeparam>
    /// <returns>the sheet when available</returns>
    ExcelSheet<T>? GetExcelSheet<T>()
        where T : struct, IExcelRow<T>;
}

/// <summary> visits discovery sheets and tracks whether every requested sheet was available </summary>
internal sealed class AssetSheetReader(CancellationToken cancellationToken)
{
    public bool IsComplete { get; private set; } = true;

    public void Visit<T>(ExcelSheet<T>? rows, System.Action<T> collect, LoadProgress progress = default)
        where T : struct, IExcelRow<T>
    {
        if (rows is null)
        {
            IsComplete = false;
            progress.Report(1d);
            return;
        }

        int rowCount = progress.IsReported ? rows.Count : 0;
        int reportInterval = LoadProgress.GetReportInterval(rowCount);
        int completed = 0;
        foreach (T row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            collect(row);

            if (rowCount > 0)
            {
                progress.ReportItems(++completed, rowCount, reportInterval);
            }
        }

        if (rowCount == 0)
        {
            progress.Report(1d);
        }
    }
}

/// <summary> reads named asset files and model metadata </summary>
internal interface IObjectAssetFiles
{
    /// <summary> gets whether a normalized game path exists </summary>
    /// <param name="path">the game path to test</param>
    /// <returns>true when the file exists</returns>
    bool FileExists(string path);

    /// <summary> reads file bytes; the caller must dispose the result after parsing </summary>
    /// <param name="path">the game path to load</param>
    /// <param name="cancellationToken">cancels the read between blocks</param>
    /// <returns>file bytes, complete absence, or an incomplete read; read errors may throw</returns>
    ObjectAssetFileData ReadFile(string path, CancellationToken cancellationToken);

    /// <summary> reads registered bytes by their private memory path </summary>
    ObjectAssetFileData ReadMemoryFile(string path);

    /// <summary> visits a standard resource without allocating its complete contents </summary>
    /// <returns>false if the provider could not complete the read, read and callback errors may throw</returns>
    bool VisitFile(string path, Action<Stream> visitor, CancellationToken cancellationToken);

    /// <summary> reads the exact model header and metadata, the caller must dispose the result </summary>
    ObjectAssetFileData ReadModelMetadata(string path, CancellationToken cancellationToken);

    /// <summary> gets a typed file resource by game path </summary>
    /// <typeparam name="T">the file resource type</typeparam>
    /// <param name="path">the game path to load</param>
    /// <returns>the loaded typed file resource when available</returns>
    T? GetFile<T>(string path)
        where T : FileResource;

    /// <summary> gets a typed file resource by local disk path while preserving the original game path context </summary>
    /// <typeparam name="T">the file resource type</typeparam>
    /// <param name="localPath">the rooted local file path to load</param>
    /// <param name="originalPath">the original game path represented by the local file</param>
    /// <returns>the loaded typed file resource when available</returns>
    T? GetFileFromDisk<T>(string localPath, string originalPath)
        where T : FileResource;
}

/// <summary> reads assets by archive identity and scans indexed folders </summary>
internal interface IIndexedAssetFiles
{
    /// <summary> reads a standard file by index1 identity if its payload has the requested magic </summary>
    ObjectAssetFileData ReadIndexedFile(SqpackIndex1EntryKey key, uint magic, CancellationToken cancellationToken);

    /// <summary> visits indexed resources with the requested magic after reading a bounded prefix </summary>
    /// <returns>false if a selected index, read, or visitor could not complete, callback errors may throw</returns>
    bool VisitFileStreamsInFolders(IReadOnlyCollection<string> folders, uint magic, int prefixLength,
        SqpackFileStreamVisitor visitor, LoadProgress progress);

    /// <summary> visits indexed standard files with the requested magic in game folders </summary>
    /// <param name="onExcluded">receives one excluded path per matching physical file in the selected index1 folders</param>
    /// <returns>false if a selected index, read, or visitor could not complete</returns>
    bool VisitFilesInFolders(IReadOnlyCollection<string> folders, IReadOnlyCollection<string> excludedPaths,
        uint magic, SqpackFileVisitor visitor, CancellationToken cancellationToken, Action<string>? onExcluded = null);

    /// <summary> visits borrowed model metadata in selected folders, excluding known physical files </summary>
    /// <returns>false if a selected index, read, or visitor could not complete</returns>
    bool VisitModelMetadataInFolders(IReadOnlyCollection<string> folders, IReadOnlyCollection<string> excludedPaths,
        SqpackFileVisitor visitor, CancellationToken cancellationToken);
}

/// <summary> provides the sources used to discover assets in the installed game </summary>
internal interface IObjectAssetGameData : IObjectAssetSheets, IObjectAssetFiles, IIndexedAssetFiles
{
    /// <summary> reads supported literal asset roots from the installed client executable </summary>
    AssetDependencyPaths ReadNativeAssetPaths(CancellationToken cancellationToken);
}

internal sealed class DalamudObjectAssetGameData(IDataManager gameData, SqpackAssetReader reader, ObjectMemoryResourceRegistry memory) : IObjectAssetGameData
{
    public ClientLanguage Language
        => gameData.Language;

    public ExcelSheet<T>? GetCurrentLanguageExcelSheet<T>()
        where T : struct, IExcelRow<T>
        => GetExcelSheet<T>(gameData.Language);

    public ExcelSheet<T>? GetExcelSheet<T>()
        where T : struct, IExcelRow<T>
        => GetExcelSheet<T>(null);

    private ExcelSheet<T>? GetExcelSheet<T>(ClientLanguage? language)
        where T : struct, IExcelRow<T>
    {
        try
        {
            return gameData.GetExcelSheet<T>(language);
        }
        catch (Exception ex) when (ex is SheetNotFoundException or UnsupportedLanguageException
                                      or MismatchedColumnHashException || ObjectAssetFileUtility.IsReadFailure(ex))
        {
            return null;
        }
    }

    public bool FileExists(string path)
        => gameData.FileExists(path);

    public ObjectAssetFileData ReadFile(string path, CancellationToken cancellationToken)
        => reader.ReadFile(path, cancellationToken);

    public ObjectAssetFileData ReadMemoryFile(string path)
        => memory.TryGetResource(path, out ObjectMemoryResource resource) ? new(resource.Data, true) : default;

    public ObjectAssetFileData ReadIndexedFile(SqpackIndex1EntryKey key, uint magic, CancellationToken cancellationToken)
        => reader.ReadIndexedFile(key, magic, cancellationToken);

    public bool VisitFile(string path, Action<Stream> visitor, CancellationToken cancellationToken)
        => reader.VisitFile(path, visitor, cancellationToken);

    public ObjectAssetFileData ReadModelMetadata(string path, CancellationToken cancellationToken)
        => reader.ReadModelMetadata(path, cancellationToken);

    public bool VisitFileStreamsInFolders(IReadOnlyCollection<string> folders, uint magic, int prefixLength,
        SqpackFileStreamVisitor visitor, LoadProgress progress)
        => reader.VisitFileStreamsInFolders(folders, magic, prefixLength, visitor, progress);

    public bool VisitFilesInFolders(IReadOnlyCollection<string> folders, IReadOnlyCollection<string> excludedPaths,
        uint magic, SqpackFileVisitor visitor, CancellationToken cancellationToken, Action<string>? onExcluded = null)
        => reader.VisitFilesInFolders(folders, excludedPaths, magic, visitor, cancellationToken, onExcluded);

    public bool VisitModelMetadataInFolders(IReadOnlyCollection<string> folders, IReadOnlyCollection<string> excludedPaths,
        SqpackFileVisitor visitor, CancellationToken cancellationToken)
        => reader.VisitModelMetadataInFolders(folders, excludedPaths, visitor, cancellationToken);

    public AssetDependencyPaths ReadNativeAssetPaths(CancellationToken cancellationToken)
        => new(NativeAssetPathReader.Read(Path.GetFullPath(Path.Combine(gameData.GameData.DataPath.FullName,
            "..", "ffxiv_dx11.exe")), cancellationToken));

    public T? GetFile<T>(string path)
        where T : FileResource
        => gameData.GetFile<T>(path);

    public T? GetFileFromDisk<T>(string localPath, string originalPath)
        where T : FileResource
        => gameData.GameData.GetFileFromDisk<T>(localPath, originalPath);
}
