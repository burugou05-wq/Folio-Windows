using Folio.Core.Models;
using Folio.Core.Services;

namespace Folio.Core.Interfaces;

public interface ILibraryStorage
{
    string RootDirectory { get; }
    string ArtworksDirectory { get; }

    Task<List<Artwork>> LoadArtworksAsync(CancellationToken ct = default);
    Task SaveArtworksAsync(IReadOnlyList<Artwork> artworks, CancellationToken ct = default);

    SyncState LoadSyncState();
    Task SaveSyncStateAsync(SyncState state, CancellationToken ct = default);

    GoogleSyncConfig LoadSyncConfig();
    Task SaveSyncConfigAsync(GoogleSyncConfig config, CancellationToken ct = default);

    GoogleAuthTokens? LoadAuthTokens();
    Task SaveAuthTokensAsync(GoogleAuthTokens tokens, CancellationToken ct = default);
    void ClearAuthTokens();

    PixivSession? LoadPixivSession();
    Task SavePixivSessionAsync(PixivSession session, CancellationToken ct = default);
    void ClearPixivSession();

    Task<ArtworkPage> ImportImageFileAsync(string sourcePath, Guid artworkId, CancellationToken ct = default);
    Task<string> WriteSyncedPageDataAsync(byte[] data, Guid artworkId, ArtworkPage page, CancellationToken ct = default);
    string GetFilePath(ArtworkPage page);
    void RemovePageFile(ArtworkPage page);
    void RemoveArtworkDirectory(Guid artworkId);

    Task SaveVisualAnalysisAsync(Guid artworkId, VisualAnalysis analysis, CancellationToken ct = default);
}

public interface IGoogleDriveTransport
{
    Task<DriveRootStructure> EnsureRootStructureAsync(
        string? cachedRootId,
        string? cachedArtworksId,
        string? cachedTombstonesId,
        CancellationToken ct = default);

    Task<IReadOnlyList<DriveFile>> ListFolioFilesAsync(CancellationToken ct = default);

    Task<DriveFile> CreateFolderAsync(
        string name,
        string parentId,
        IReadOnlyDictionary<string, string> appProperties,
        CancellationToken ct = default);

    Task<DriveFile> UploadFileAsync(
        string name,
        string mimeType,
        string parentId,
        byte[] data,
        IReadOnlyDictionary<string, string> appProperties,
        string? existingFileId,
        CancellationToken ct = default);

    Task<byte[]> DownloadDataAsync(string fileId, CancellationToken ct = default);

    Task TrashFileAsync(string fileId, CancellationToken ct = default);
}

public interface IVisualAnalyzer
{
    bool IsSemanticModelReady { get; }
    string ActiveExecutionProvider { get; }
    Task<VisualAnalysis?> AnalyzeImageAsync(string filePath, CancellationToken ct = default);
    Task<float[]?> EncodeTextQueryAsync(string query, CancellationToken ct = default);
}
