using Folio.Core.Models;

namespace Folio.Core.Interfaces;

public interface IGoogleAuthService
{
    event Action? StateChanged;
    bool IsSignedIn { get; }
    bool IsAuthenticating { get; }
    string? SignedInEmail { get; }
    string? SignedInName { get; }
    GoogleSyncConfig Config { get; }

    Task UpdateConfigAsync(GoogleSyncConfig config, CancellationToken ct = default);
    Task SignInAsync(CancellationToken ct = default);
    void SignOut();
    Task<string> GetValidAccessTokenAsync(CancellationToken ct = default);
}

public sealed record SyncExecutionOutcome(
    List<Artwork> Artworks,
    SyncState SyncState,
    SyncSummary Summary,
    List<Guid> ArtworkIdsNeedingVisualIndex);

public interface ILibrarySyncService
{
    Task<SyncExecutionOutcome> SyncAsync(
        IReadOnlyList<Artwork> localArtworks,
        SyncState initialState,
        ILibraryStorage storage,
        IGoogleDriveTransport? customTransport = null,
        IProgress<string>? progress = null,
        CancellationToken ct = default);
}
