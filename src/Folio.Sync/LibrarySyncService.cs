using Folio.Core.Interfaces;
using Folio.Core.Models;

namespace Folio.Sync;

public sealed class LibrarySyncService : ILibrarySyncService
{
    private readonly IGoogleAuthService? _authService;

    public LibrarySyncService(IGoogleAuthService? authService = null)
    {
        _authService = authService;
    }

    public async Task<SyncExecutionOutcome> SyncAsync(
        IReadOnlyList<Artwork> localArtworks,
        SyncState initialState,
        ILibraryStorage storage,
        IGoogleDriveTransport? customTransport = null,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        IGoogleDriveTransport transport;
        if (customTransport is not null)
        {
            transport = customTransport;
        }
        else if (_authService is not null)
        {
            transport = new GoogleDriveClient(tokenCt => _authService.GetValidAccessTokenAsync(tokenCt));
        }
        else
        {
            throw new InvalidOperationException("Google Drive 認証サービスが構成されていません。");
        }

        var engine = new LibrarySyncEngine(transport);
        var result = await engine.SyncAsync(localArtworks, initialState, storage, progress, ct);
        return new SyncExecutionOutcome(
            result.Artworks,
            result.SyncState,
            result.Summary,
            result.ArtworkIdsNeedingVisualIndex);
    }
}
