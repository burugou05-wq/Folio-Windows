using Folio.Core.Helpers;
using Folio.Core.Interfaces;
using Folio.Core.Models;
using Folio.Core.Services;

namespace Folio.Core.Store;

public sealed record NavigationSnapshot(
    SidebarFilter SelectedFilter,
    MediaKindFilter SelectedMediaKindFilter,
    Guid? SelectedArtworkId,
    Guid? SimilarityAnchorId,
    string SearchText,
    SearchMode SearchMode);

public sealed record CountedName(string Name, int Count);

public sealed class LibraryStore
{
    private readonly List<Artwork> _artworks = [];
    private readonly object _artworksLock = new();
    private readonly List<NavigationSnapshot> _backStack = [];
    private readonly List<NavigationSnapshot> _forwardStack = [];
    private readonly SemanticSearchEngine _searchEngine = new();

    private CancellationTokenSource? _autoSyncCts;
    private CancellationTokenSource? _indexingCts;
    private CancellationTokenSource? _syncCts;
    private bool _hasPerformedLaunchSync;
    private bool _hasQueuedImportAfterXLinkDismiss;

    public ILibraryStorage Storage { get; }
    public IGoogleAuthService? AuthService { get; }
    public ILibrarySyncService? SyncService { get; }
    public IVisualAnalyzer? VisualAnalyzer { get; }
    public IGoogleDriveTransport? CustomDriveTransport { get; }

    public IReadOnlyList<Artwork> Artworks => SnapshotArtworks();

    private List<Artwork> SnapshotArtworks()
    {
        lock (_artworksLock)
        {
            return _artworks.ToList();
        }
    }
    public SidebarFilter SelectedFilter { get; set; } = SidebarFilter.All;
    public MediaKindFilter SelectedMediaKindFilter { get; set; } = MediaKindFilter.All;
    public string SearchText { get; set; } = string.Empty;
    public SearchMode SearchMode { get; set; } = SearchMode.Unified;
    public SortOrder SortOrder { get; set; } = SortOrder.Newest;
    public Guid? SelectedArtworkId { get; set; }
    public Guid? SimilarityAnchorId { get; set; }

    public SyncState SyncState { get; private set; }
    public SyncStatus SyncStatus { get; private set; } = SyncStatus.Idle;

    public bool IsIndexingInBackground { get; private set; }
    public int IndexingCompleted { get; private set; }
    public int IndexingTotal { get; private set; }
    public string? LastErrorMessage { get; set; }

    public List<string> PendingImportPaths { get; private set; } = [];
    public string PendingImportTitle { get; private set; } = string.Empty;
    public string PendingImportArtist { get; private set; } = string.Empty;
    public WorkKind? PendingImportWorkKind { get; private set; }
    public ArtworkMediaKind? PendingImportMediaKind { get; private set; }
    public List<string> PendingImportTags { get; private set; } = [];
    public string PendingImportSourceUrl { get; private set; } = string.Empty;
    public string PendingImportSourceLabel { get; private set; } = string.Empty;
    public string PendingImportNote { get; private set; } = string.Empty;
    public string? PendingStagingDirectory { get; private set; }

    public bool CanGoBack => _backStack.Count > 0;
    public bool CanGoForward => _forwardStack.Count > 0;

    public bool IsSyncing => SyncStatus.Kind is SyncStatusKind.Authenticating or SyncStatusKind.Syncing;
    public DateTimeOffset? LastSyncedAt => SyncState.LastSyncedAt;
    public string? DriveRootFolderUrl => string.IsNullOrWhiteSpace(SyncState.RootFolderId)
        ? null
        : $"https://drive.google.com/drive/folders/{SyncState.RootFolderId}";

    public event Action? StateChanged;
    public event Action? ImportQueuedFromXLink;
    public event Action? SyncSettingsRequested;

    public LibraryStore(
        ILibraryStorage storage,
        IGoogleAuthService? authService = null,
        ILibrarySyncService? syncService = null,
        IVisualAnalyzer? visualAnalyzer = null,
        IGoogleDriveTransport? customDriveTransport = null)
    {
        Storage = storage;
        AuthService = authService;
        SyncService = syncService;
        VisualAnalyzer = visualAnalyzer;
        CustomDriveTransport = customDriveTransport;
        SyncState = storage.LoadSyncState();
    }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        try
        {
            var loaded = await Storage.LoadArtworksAsync(ct);
            _artworks.Clear();
            _artworks.AddRange(loaded);
            NotifyChanged();
            ScheduleMissingVisualAnalysis();
        }
        catch (Exception ex)
        {
            LastErrorMessage = $"ライブラリの読み込みに失敗しました: {ex.Message}";
            NotifyChanged();
        }
    }

    public async Task SaveAsync(bool triggerAutoSync = true, CancellationToken ct = default)
    {
        try
        {
            await Storage.SaveArtworksAsync(SnapshotArtworks(), ct);
            if (triggerAutoSync)
            {
                ScheduleAutoSyncIfNeeded();
            }
        }
        catch (Exception ex)
        {
            LastErrorMessage = $"ライブラリの保存に失敗しました: {ex.Message}";
            NotifyChanged();
        }
    }

    public Artwork? GetArtwork(Guid id)
    {
        lock (_artworksLock)
        {
            return _artworks.FirstOrDefault(a => a.Id == id);
        }
    }
    public Artwork? SelectedArtwork => SelectedArtworkId is Guid id ? GetArtwork(id) : null;
    public Artwork? SimilarityAnchorArtwork => SimilarityAnchorId is Guid id ? GetArtwork(id) : null;

    public int FavoritesCount => SnapshotArtworks().Count(a => a.IsFavorite);
    public int OriginalCount => SnapshotArtworks().Count(a => a.WorkKind == WorkKind.Original);
    public int DerivativeCount => SnapshotArtworks().Count(a => a.WorkKind == WorkKind.Derivative);
    public int MultiPageCount => SnapshotArtworks().Count(a => a.Pages.Count > 1);

    public IReadOnlyList<CountedName> AllTags => CountStrings(SnapshotArtworks().Select(a => (IEnumerable<string>)a.UserVisibleTags));
    public IReadOnlyList<CountedName> AllCharacters => CountStrings(SnapshotArtworks().Select(a => (IEnumerable<string>)a.Characters));

    public IReadOnlyList<CountedName> AllArtists
    {
        get
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var a in _artworks)
            {
                var name = a.Artist.Trim();
                if (!string.IsNullOrEmpty(name))
                {
                    counts[name] = counts.GetValueOrDefault(name) + 1;
                }
            }
            return SortCounts(counts);
        }
    }

    public IReadOnlyList<CountedName> AllSeries
    {
        get
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var a in _artworks.Where(x => x.WorkKind == WorkKind.Derivative))
            {
                var name = a.SourceSeries.Trim();
                if (!string.IsNullOrEmpty(name))
                {
                    counts[name] = counts.GetValueOrDefault(name) + 1;
                }
            }
            return SortCounts(counts);
        }
    }

    public async Task<IReadOnlyList<ArtworkSearchResult>> GetFilteredResultsAsync(CancellationToken ct = default)
    {
        var snapshot = SnapshotArtworks();
        if (SimilarityAnchorId is Guid anchorId && snapshot.FirstOrDefault(a => a.Id == anchorId) is { } anchor)
        {
            var similar = _searchEngine.FindVisuallySimilar(anchor, snapshot)
                .Where(r => MatchesMediaKind(r.Artwork))
                .ToList();
            var trimmedSimQuery = SearchText.Trim();
            if (string.IsNullOrEmpty(trimmedSimQuery))
            {
                return similar;
            }
            var subMatches = await _searchEngine.SearchAsync(
                trimmedSimQuery,
                similar.Select(s => s.Artwork).ToList(),
                SearchMode,
                VisualAnalyzer,
                ct);
            var matchIds = subMatches.Select(m => m.Id).ToHashSet();
            return similar.Where(s => matchIds.Contains(s.Id)).ToList();
        }

        var filtered = snapshot.Where(a => MatchesMediaKind(a) && MatchesSelectedFilter(a)).ToList();
        var trimmed = SearchText.Trim();
        if (!string.IsNullOrEmpty(trimmed))
        {
            return await _searchEngine.SearchAsync(trimmed, filtered, SearchMode, VisualAnalyzer, ct);
        }

        return SortArtworks(filtered).Select(a => new ArtworkSearchResult(a)).ToList();
    }

    public IReadOnlyList<ArtworkSearchResult> GetFilteredResultsSync()
    {
        var snapshot = SnapshotArtworks();
        if (SimilarityAnchorId is Guid anchorId && snapshot.FirstOrDefault(a => a.Id == anchorId) is { } anchor)
        {
            var similar = _searchEngine.FindVisuallySimilar(anchor, snapshot)
                .Where(r => MatchesMediaKind(r.Artwork))
                .ToList();
            var trimmedSimQuery = SearchText.Trim();
            if (string.IsNullOrEmpty(trimmedSimQuery))
            {
                return similar;
            }
            var matchIds = _searchEngine.Search(trimmedSimQuery, similar.Select(s => s.Artwork).ToList(), SearchMode)
                .Select(m => m.Id).ToHashSet();
            return similar.Where(s => matchIds.Contains(s.Id)).ToList();
        }

        var filtered = snapshot.Where(a => MatchesMediaKind(a) && MatchesSelectedFilter(a)).ToList();
        var trimmed = SearchText.Trim();
        if (!string.IsNullOrEmpty(trimmed))
        {
            return _searchEngine.Search(trimmed, filtered, SearchMode);
        }

        return SortArtworks(filtered).Select(a => new ArtworkSearchResult(a)).ToList();
    }

    private bool MatchesMediaKind(Artwork artwork) => SelectedMediaKindFilter switch
    {
        MediaKindFilter.Illustration => artwork.MediaKind == ArtworkMediaKind.Illustration,
        MediaKindFilter.Manga => artwork.MediaKind == ArtworkMediaKind.Manga,
        _ => true
    };

    private bool MatchesSelectedFilter(Artwork artwork) => SelectedFilter.Kind switch
    {
        SidebarFilterKind.All => true,
        SidebarFilterKind.Favorites => artwork.IsFavorite,
        SidebarFilterKind.Original => artwork.WorkKind == WorkKind.Original,
        SidebarFilterKind.Derivative => artwork.WorkKind == WorkKind.Derivative,
        SidebarFilterKind.MultiPage => artwork.Pages.Count > 1,
        SidebarFilterKind.Tag => artwork.Tags.Contains(SelectedFilter.Value, StringComparer.Ordinal),
        SidebarFilterKind.Character => artwork.Characters.Contains(SelectedFilter.Value, StringComparer.Ordinal),
        SidebarFilterKind.Artist => string.Equals(artwork.Artist, SelectedFilter.Value, StringComparison.Ordinal),
        SidebarFilterKind.Series => artwork.WorkKind == WorkKind.Derivative &&
                                    string.Equals(artwork.SourceSeries, SelectedFilter.Value, StringComparison.Ordinal),
        _ => true
    };

    // MARK: - Mutations

    public Task<Artwork> CreateArtworkAsync(
        IReadOnlyList<string> imagePaths,
        string title,
        string artist,
        WorkKind workKind,
        string sourceSeries,
        IReadOnlyList<string>? characters,
        IReadOnlyList<string> tags,
        IReadOnlyList<SourceLink> sourceLinks,
        string note = "",
        CancellationToken ct = default) =>
        CreateArtworkAsync(
            imagePaths,
            title,
            artist,
            workKind,
            ArtworkMediaKind.Illustration,
            sourceSeries,
            characters,
            tags,
            sourceLinks,
            note,
            ct);

    public async Task<Artwork> CreateArtworkAsync(
        IReadOnlyList<string> imagePaths,
        string title,
        string artist,
        WorkKind workKind,
        ArtworkMediaKind mediaKind,
        string sourceSeries,
        IReadOnlyList<string>? characters,
        IReadOnlyList<string> tags,
        IReadOnlyList<SourceLink> sourceLinks,
        string note = "",
        CancellationToken ct = default)
    {
        var artworkId = Guid.NewGuid();
        var pages = new List<ArtworkPage>();
        foreach (var path in imagePaths)
        {
            ct.ThrowIfCancellationRequested();
            if (!File.Exists(path)) continue;
            var page = await Storage.ImportImageFileAsync(path, artworkId, ct);
            pages.Add(page);
        }

        var cleanedTitle = title.Trim();
        var fallbackTitle = imagePaths.Count > 0
            ? Path.GetFileNameWithoutExtension(imagePaths[0])
            : "無題";
        if (string.IsNullOrEmpty(fallbackTitle)) fallbackTitle = "無題";

        var visibleTags = NormalizeStringList(
            tags.Where(t => !ArtworkMediaKindExtensions.ReservedTagNames.Contains(t)));

        var now = DateTimeOffset.UtcNow;
        var artwork = new Artwork
        {
            Id = artworkId,
            Title = string.IsNullOrEmpty(cleanedTitle) ? fallbackTitle : cleanedTitle,
            Artist = artist.Trim(),
            WorkKind = workKind,
            SourceSeries = workKind == WorkKind.Derivative ? sourceSeries.Trim() : string.Empty,
            Characters = NormalizeStringList(characters ?? []),
            Tags = visibleTags,
            SourceLinks = sourceLinks.Where(l => !string.IsNullOrWhiteSpace(l.UrlString)).ToList(),
            Pages = pages,
            Note = note.Trim(),
            IsFavorite = false,
            CreatedAt = now,
            UpdatedAt = now
        }.WithMediaKind(mediaKind);

        _artworks.Insert(0, artwork);
        await SaveAsync(triggerAutoSync: true, ct);
        NotifyChanged();
        IndexArtworkInBackground(artwork.Id);
        return artwork;
    }

    public Task<List<Artwork>> CreateIndividualArtworksAsync(
        IReadOnlyList<string> imagePaths,
        string artist,
        WorkKind workKind,
        string sourceSeries,
        IReadOnlyList<string>? characters,
        IReadOnlyList<string> tags,
        IReadOnlyList<SourceLink> sourceLinks,
        CancellationToken ct = default) =>
        CreateIndividualArtworksAsync(
            imagePaths,
            artist,
            workKind,
            ArtworkMediaKind.Illustration,
            sourceSeries,
            characters,
            tags,
            sourceLinks,
            ct);

    public async Task<List<Artwork>> CreateIndividualArtworksAsync(
        IReadOnlyList<string> imagePaths,
        string artist,
        WorkKind workKind,
        ArtworkMediaKind mediaKind,
        string sourceSeries,
        IReadOnlyList<string>? characters,
        IReadOnlyList<string> tags,
        IReadOnlyList<SourceLink> sourceLinks,
        CancellationToken ct = default)
    {
        var created = new List<Artwork>();
        foreach (var path in imagePaths)
        {
            var title = Path.GetFileNameWithoutExtension(path);
            var item = await CreateArtworkAsync(
                [path],
                title,
                artist,
                workKind,
                mediaKind,
                sourceSeries,
                characters,
                tags,
                sourceLinks,
                string.Empty,
                ct);
            created.Add(item);
        }
        return created;
    }

    public async Task SetMediaKindAsync(ArtworkMediaKind mediaKind, Guid artworkId, CancellationToken ct = default)
    {
        var idx = _artworks.FindIndex(a => a.Id == artworkId);
        if (idx < 0) return;
        _artworks[idx] = _artworks[idx].WithMediaKind(mediaKind) with { UpdatedAt = DateTimeOffset.UtcNow };
        await SaveAsync(triggerAutoSync: true, ct);
        NotifyChanged();
    }

    public async Task UpdateArtworkAsync(Artwork updated, CancellationToken ct = default)
    {
        var idx = _artworks.FindIndex(a => a.Id == updated.Id);
        if (idx < 0) return;

        var copy = updated with
        {
            Characters = NormalizeStringList(updated.Characters),
            Tags = NormalizeStringList(updated.Tags),
            SourceSeries = updated.WorkKind == WorkKind.Original ? string.Empty : updated.SourceSeries,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        _artworks[idx] = copy;
        await SaveAsync(triggerAutoSync: true, ct);
        NotifyChanged();
    }

    public async Task ToggleFavoriteAsync(Guid artworkId, CancellationToken ct = default)
    {
        var idx = _artworks.FindIndex(a => a.Id == artworkId);
        if (idx < 0) return;
        _artworks[idx] = _artworks[idx] with
        {
            IsFavorite = !_artworks[idx].IsFavorite,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        await SaveAsync(triggerAutoSync: true, ct);
        NotifyChanged();
    }

    public Task AddTagAsync(string tag, Guid artworkId)
    {
        var cleaned = tag.Trim();
        if (string.Equals(cleaned, ArtworkMediaKind.Manga.TagName(), StringComparison.Ordinal))
        {
            return SetMediaKindAsync(ArtworkMediaKind.Manga, artworkId);
        }
        if (string.Equals(cleaned, ArtworkMediaKind.Illustration.TagName(), StringComparison.Ordinal))
        {
            return SetMediaKindAsync(ArtworkMediaKind.Illustration, artworkId);
        }
        return AppendStringAsync(cleaned, artworkId, isCharacter: false);
    }
    public Task RemoveTagAsync(string tag, Guid artworkId) => RemoveStringAsync(tag, artworkId, isCharacter: false);
    public Task AddCharacterAsync(string character, Guid artworkId) => AppendStringAsync(character, artworkId, isCharacter: true);
    public Task RemoveCharacterAsync(string character, Guid artworkId) => RemoveStringAsync(character, artworkId, isCharacter: true);

    private async Task AppendStringAsync(string value, Guid artworkId, bool isCharacter)
    {
        var cleaned = value.Trim();
        if (string.IsNullOrEmpty(cleaned)) return;
        var idx = _artworks.FindIndex(a => a.Id == artworkId);
        if (idx < 0) return;

        var current = _artworks[idx];
        var list = (isCharacter ? current.Characters : current.Tags).ToList();
        if (list.Contains(cleaned, StringComparer.Ordinal)) return;
        list.Add(cleaned);

        _artworks[idx] = isCharacter
            ? current with { Characters = list, UpdatedAt = DateTimeOffset.UtcNow }
            : current with { Tags = list, UpdatedAt = DateTimeOffset.UtcNow };
        await SaveAsync(triggerAutoSync: true);
        NotifyChanged();
    }

    private async Task RemoveStringAsync(string value, Guid artworkId, bool isCharacter)
    {
        var idx = _artworks.FindIndex(a => a.Id == artworkId);
        if (idx < 0) return;

        var current = _artworks[idx];
        var list = (isCharacter ? current.Characters : current.Tags).Where(x => x != value).ToList();
        _artworks[idx] = isCharacter
            ? current with { Characters = list, UpdatedAt = DateTimeOffset.UtcNow }
            : current with { Tags = list, UpdatedAt = DateTimeOffset.UtcNow };
        await SaveAsync(triggerAutoSync: true);
        NotifyChanged();
    }

    public async Task AddSourceLinkAsync(SourceLink link, Guid artworkId)
    {
        if (string.IsNullOrWhiteSpace(link.UrlString)) return;
        var idx = _artworks.FindIndex(a => a.Id == artworkId);
        if (idx < 0) return;
        var links = _artworks[idx].SourceLinks.ToList();
        links.Add(link);
        _artworks[idx] = _artworks[idx] with { SourceLinks = links, UpdatedAt = DateTimeOffset.UtcNow };
        await SaveAsync(triggerAutoSync: true);
        NotifyChanged();
    }

    public async Task RemoveSourceLinkAsync(Guid linkId, Guid artworkId)
    {
        var idx = _artworks.FindIndex(a => a.Id == artworkId);
        if (idx < 0) return;
        var links = _artworks[idx].SourceLinks.Where(l => l.Id != linkId).ToList();
        _artworks[idx] = _artworks[idx] with { SourceLinks = links, UpdatedAt = DateTimeOffset.UtcNow };
        await SaveAsync(triggerAutoSync: true);
        NotifyChanged();
    }

    public async Task AppendPagesAsync(IReadOnlyList<string> paths, Guid artworkId, CancellationToken ct = default)
    {
        var idx = _artworks.FindIndex(a => a.Id == artworkId);
        if (idx < 0) return;
        var validPaths = paths.Where(File.Exists).ToList();
        if (validPaths.Count == 0) return;

        var wasEmpty = _artworks[idx].Pages.Count == 0;
        var pages = _artworks[idx].Pages.ToList();
        foreach (var path in validPaths)
        {
            var page = await Storage.ImportImageFileAsync(path, artworkId, ct);
            pages.Add(page);
        }

        _artworks[idx] = _artworks[idx] with { Pages = pages, UpdatedAt = DateTimeOffset.UtcNow };
        await SaveAsync(triggerAutoSync: true, ct);
        NotifyChanged();

        if (wasEmpty || _artworks[idx].VisualAnalysis is null)
        {
            IndexArtworkInBackground(artworkId);
        }
    }

    public async Task MovePageAsync(Guid artworkId, int sourceIndex, int destinationIndex)
    {
        var idx = _artworks.FindIndex(a => a.Id == artworkId);
        if (idx < 0) return;
        var pages = _artworks[idx].Pages.ToList();
        if (sourceIndex < 0 || sourceIndex >= pages.Count ||
            destinationIndex < 0 || destinationIndex >= pages.Count ||
            sourceIndex == destinationIndex)
        {
            return;
        }

        var moved = pages[sourceIndex];
        pages.RemoveAt(sourceIndex);
        pages.Insert(destinationIndex, moved);

        _artworks[idx] = _artworks[idx] with { Pages = pages, UpdatedAt = DateTimeOffset.UtcNow };
        await SaveAsync(triggerAutoSync: true);
        NotifyChanged();

        if (sourceIndex == 0 || destinationIndex == 0)
        {
            IndexArtworkInBackground(artworkId);
        }
    }

    public Task SetCoverPageAsync(Guid artworkId, Guid pageId)
    {
        var art = GetArtwork(artworkId);
        if (art is null) return Task.CompletedTask;
        var pageIdx = art.Pages.FindIndex(p => p.Id == pageId);
        return pageIdx > 0 ? MovePageAsync(artworkId, pageIdx, 0) : Task.CompletedTask;
    }

    public async Task RemovePageAsync(Guid artworkId, Guid pageId)
    {
        var idx = _artworks.FindIndex(a => a.Id == artworkId);
        if (idx < 0) return;
        var pages = _artworks[idx].Pages.ToList();
        if (pages.Count <= 1) return; // keep at least 1 page

        var pageIdx = pages.FindIndex(p => p.Id == pageId);
        if (pageIdx < 0) return;

        var removed = pages[pageIdx];
        pages.RemoveAt(pageIdx);
        Storage.RemovePageFile(removed);

        _artworks[idx] = _artworks[idx] with { Pages = pages, UpdatedAt = DateTimeOffset.UtcNow };
        await SaveAsync(triggerAutoSync: true);
        NotifyChanged();

        if (pageIdx == 0)
        {
            IndexArtworkInBackground(artworkId);
        }
    }

    public async Task DeleteArtworkAsync(Guid artworkId)
    {
        var idx = _artworks.FindIndex(a => a.Id == artworkId);
        if (idx < 0) return;

        _artworks.RemoveAt(idx);
        Storage.RemoveArtworkDirectory(artworkId);

        if (SyncState.GetRecord(artworkId) is not null)
        {
            SyncState.MarkPendingDeletion(artworkId, DateTimeOffset.UtcNow);
            await Storage.SaveSyncStateAsync(SyncState);
        }

        if (SelectedArtworkId == artworkId) SelectedArtworkId = null;
        if (SimilarityAnchorId == artworkId) SimilarityAnchorId = null;

        _backStack.RemoveAll(s => s.SelectedArtworkId == artworkId || s.SimilarityAnchorId == artworkId);
        _forwardStack.RemoveAll(s => s.SelectedArtworkId == artworkId || s.SimilarityAnchorId == artworkId);

        await SaveAsync(triggerAutoSync: true);
        NotifyChanged();
    }

    // MARK: - Navigation History

    public void OpenArtwork(Guid artworkId) => PerformNavigation(() => SelectedArtworkId = artworkId);

    public void CloseArtwork()
    {
        if (SelectedArtworkId is null) return;
        PerformNavigation(() => SelectedArtworkId = null);
    }

    public void NavigateToFilter(SidebarFilter filter) => PerformNavigation(() =>
    {
        SimilarityAnchorId = null;
        SelectedArtworkId = null;
        SelectedFilter = filter;
    });

    public void FindSimilarArtworks(Guid artworkId) => PerformNavigation(() =>
    {
        SimilarityAnchorId = artworkId;
        SelectedArtworkId = null;
    });

    public void ClearSimilaritySearch()
    {
        if (SimilarityAnchorId is null) return;
        PerformNavigation(() => SimilarityAnchorId = null);
    }

    public bool GoBack()
    {
        while (_backStack.Count > 0)
        {
            var prev = _backStack[^1];
            _backStack.RemoveAt(_backStack.Count - 1);
            if (!IsSnapshotValid(prev)) continue;
            _forwardStack.Add(CurrentSnapshot);
            ApplySnapshot(prev);
            NotifyChanged();
            return true;
        }
        return false;
    }

    public bool GoForward()
    {
        while (_forwardStack.Count > 0)
        {
            var next = _forwardStack[^1];
            _forwardStack.RemoveAt(_forwardStack.Count - 1);
            if (!IsSnapshotValid(next)) continue;
            _backStack.Add(CurrentSnapshot);
            ApplySnapshot(next);
            NotifyChanged();
            return true;
        }
        return false;
    }

    private NavigationSnapshot CurrentSnapshot => new(
        SelectedFilter,
        SelectedMediaKindFilter,
        SelectedArtworkId,
        SimilarityAnchorId,
        SearchText,
        SearchMode);

    private void PerformNavigation(Action mutate)
    {
        var before = CurrentSnapshot;
        mutate();
        var after = CurrentSnapshot;
        if (before == after) return;

        if (_backStack.Count == 0 || _backStack[^1] != before)
        {
            _backStack.Add(before);
            if (_backStack.Count > 50)
            {
                _backStack.RemoveRange(0, _backStack.Count - 50);
            }
        }
        _forwardStack.Clear();
        NotifyChanged();
    }

    private void ApplySnapshot(NavigationSnapshot snapshot)
    {
        SelectedFilter = snapshot.SelectedFilter;
        SelectedMediaKindFilter = snapshot.SelectedMediaKindFilter;
        SelectedArtworkId = snapshot.SelectedArtworkId;
        SimilarityAnchorId = snapshot.SimilarityAnchorId;
        SearchText = snapshot.SearchText;
        SearchMode = snapshot.SearchMode;
    }

    private bool IsSnapshotValid(NavigationSnapshot snapshot)
    {
        if (snapshot.SelectedArtworkId is Guid artId && GetArtwork(artId) is null) return false;
        if (snapshot.SimilarityAnchorId is Guid anchorId && GetArtwork(anchorId) is null) return false;
        return true;
    }

    // MARK: - Pending Import Staging

    public void SetPendingImportPaths(IEnumerable<string> paths)
    {
        ClearPendingImport();
        PendingImportPaths = paths.ToList();
    }

    public void QueueImportAfterXLinkDismiss(XDownloadResult result)
    {
        ClearPendingImport();
        PendingImportPaths = result.ImagePaths.ToList();
        PendingImportTitle = result.SuggestedTitle;
        PendingImportArtist = result.SuggestedArtist;
        PendingImportWorkKind = result.SuggestedWorkKind;
        PendingImportMediaKind = result.SuggestedMediaKind;
        PendingImportTags = result.SuggestedTags?.ToList() ?? [];
        PendingImportSourceUrl = result.SourceLink?.UrlString ?? string.Empty;
        PendingImportSourceLabel = result.SourceLink?.Label ?? string.Empty;
        PendingImportNote = result.Note;
        PendingStagingDirectory = result.StagingDirectory;
        _hasQueuedImportAfterXLinkDismiss = true;
    }

    public bool ConsumeQueuedImportFromXLink()
    {
        if (!_hasQueuedImportAfterXLinkDismiss || PendingImportPaths.Count == 0) return false;
        _hasQueuedImportAfterXLinkDismiss = false;
        ImportQueuedFromXLink?.Invoke();
        return true;
    }

    public void ClearPendingImport()
    {
        _hasQueuedImportAfterXLinkDismiss = false;
        if (!string.IsNullOrEmpty(PendingStagingDirectory))
        {
            XMediaDownloader.TryDeleteDirectory(PendingStagingDirectory);
        }
        PendingStagingDirectory = null;
        PendingImportPaths = [];
        PendingImportTitle = string.Empty;
        PendingImportArtist = string.Empty;
        PendingImportWorkKind = null;
        PendingImportMediaKind = null;
        PendingImportTags = [];
        PendingImportSourceUrl = string.Empty;
        PendingImportSourceLabel = string.Empty;
        PendingImportNote = string.Empty;
    }

    // MARK: - Google Drive Sync

    public void PerformLaunchSyncIfNeeded()
    {
        if (_hasPerformedLaunchSync) return;
        _hasPerformedLaunchSync = true;
        if (AuthService is { IsSignedIn: true, Config.AutoSyncEnabled: true })
        {
            _ = SyncWithGoogleDriveAsync(userInitiated: false);
        }
    }

    public async Task SignInToGoogleDriveAsync(CancellationToken ct = default)
    {
        if (AuthService is null || IsSyncing) return;
        SyncStatus = SyncStatus.Authenticating;
        NotifyChanged();

        try
        {
            await AuthService.SignInAsync(ct);
            SyncStatus = SyncStatus.Idle;
            NotifyChanged();
            await SyncWithGoogleDriveAsync(userInitiated: true, ct);
        }
        catch (Exception ex)
        {
            var friendly = Helpers.ErrorMessageFormatter.FormatSyncError(ex);
            SyncStatus = SyncStatus.Error(friendly);
            NotifyChanged();
        }
    }

    public async Task SignOutFromGoogleDriveAsync()
    {
        _autoSyncCts?.Cancel();
        _syncCts?.Cancel();
        AuthService?.SignOut();
        SyncState = new SyncState();
        await Storage.SaveSyncStateAsync(SyncState);
        SyncStatus = SyncStatus.Idle;
        NotifyChanged();
    }

    public void CancelOngoingSync()
    {
        _syncCts?.Cancel();
    }

    public async Task SyncWithGoogleDriveAsync(bool userInitiated = true, CancellationToken ct = default)
    {
        if (SyncService is null || IsSyncing) return;

        if (CustomDriveTransport is null && AuthService is { IsSignedIn: false })
        {
            if (userInitiated)
            {
                SyncSettingsRequested?.Invoke();
            }
            return;
        }

        _autoSyncCts?.Cancel();
        _syncCts?.Cancel();
        _syncCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var linkedCt = _syncCts.Token;

        SyncStatus = SyncStatus.Syncing("同期の準備をしています...");
        NotifyChanged();

        var snapshotArtworks = _artworks.ToList();
        var snapshotState = SyncState;

        var progress = new Progress<string>(msg =>
        {
            SyncStatus = SyncStatus.Syncing(msg);
            NotifyChanged();
        });

        try
        {
            var outcome = await SyncService.SyncAsync(
                snapshotArtworks,
                snapshotState,
                Storage,
                CustomDriveTransport,
                progress,
                linkedCt);

            // Preserve any local edits made while network requests were in flight
            var snapshotById = snapshotArtworks.ToDictionary(a => a.Id);
            var merged = outcome.Artworks.ToList();
            var mergedIds = merged.Select(a => a.Id).ToHashSet();

            foreach (var current in _artworks)
            {
                if (snapshotById.TryGetValue(current.Id, out var before))
                {
                    if (current.UpdatedAt > before.UpdatedAt)
                    {
                        var idx = merged.FindIndex(a => a.Id == current.Id);
                        if (idx >= 0 && current.UpdatedAt >= merged[idx].UpdatedAt)
                        {
                            merged[idx] = current;
                        }
                    }
                }
                else if (outcome.SyncState.GetPendingDeletionDate(current.Id) is null &&
                         !mergedIds.Contains(current.Id))
                {
                    merged.Insert(0, current);
                    mergedIds.Add(current.Id);
                }
            }

            _artworks.Clear();
            _artworks.AddRange(merged);
            SyncState = outcome.SyncState;

            if (SelectedArtworkId is Guid selId && GetArtwork(selId) is null) SelectedArtworkId = null;
            if (SimilarityAnchorId is Guid ancId && GetArtwork(ancId) is null) SimilarityAnchorId = null;

            var validIds = _artworks.Select(a => a.Id).ToHashSet();
            _backStack.RemoveAll(s =>
                (s.SelectedArtworkId is Guid a1 && !validIds.Contains(a1)) ||
                (s.SimilarityAnchorId is Guid a2 && !validIds.Contains(a2)));
            _forwardStack.RemoveAll(s =>
                (s.SelectedArtworkId is Guid a1 && !validIds.Contains(a1)) ||
                (s.SimilarityAnchorId is Guid a2 && !validIds.Contains(a2)));

            await SaveAsync(triggerAutoSync: false, CancellationToken.None);
            await Storage.SaveSyncStateAsync(SyncState, CancellationToken.None);
            SyncStatus = SyncStatus.Succeeded(outcome.Summary);
            NotifyChanged();

            if (outcome.ArtworkIdsNeedingVisualIndex.Count > 0)
            {
                ScheduleMissingVisualAnalysis();
            }
        }
        catch (OperationCanceledException)
        {
            SyncStatus = SyncStatus.Idle;
            NotifyChanged();
        }
        catch (Exception ex)
        {
            var friendly = Helpers.ErrorMessageFormatter.FormatSyncError(ex);
            SyncStatus = SyncStatus.Error(friendly);
            if (userInitiated)
            {
                LastErrorMessage = $"Google Drive 同期エラー: {friendly}";
            }
            NotifyChanged();
        }
    }

    private void ScheduleAutoSyncIfNeeded()
    {
        if (CustomDriveTransport is null && AuthService is not { IsSignedIn: true, Config.AutoSyncEnabled: true })
        {
            return;
        }
        _autoSyncCts?.Cancel();
        _autoSyncCts = new CancellationTokenSource();
        var token = _autoSyncCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2.5), token);
                if (!token.IsCancellationRequested)
                {
                    await SyncWithGoogleDriveAsync(userInitiated: false, token);
                }
            }
            catch (OperationCanceledException) { }
        }, token);
    }

    // MARK: - Background Visual Indexing

    public void ReindexAllArtworks()
    {
        RunBatchIndexing(_artworks.Select(a => a.Id).ToList());
    }

    private void ScheduleMissingVisualAnalysis()
    {
        var missing = _artworks
            .Where(a => a.VisualAnalysis is null && a.CoverPage is not null)
            .Select(a => a.Id)
            .ToList();
        if (missing.Count > 0)
        {
            RunBatchIndexing(missing);
        }
    }

    private void IndexArtworkInBackground(Guid artworkId)
    {
        if (VisualAnalyzer is null) return;
        var artwork = GetArtwork(artworkId);
        if (artwork?.CoverPage is not { } cover) return;
        var path = Storage.GetFilePath(cover);

        _ = Task.Run(async () =>
        {
            var analysis = await VisualAnalyzer.AnalyzeImageAsync(path);
            if (analysis is null) return;

            var idx = _artworks.FindIndex(a => a.Id == artworkId);
            if (idx >= 0)
            {
                lock (_artworksLock)
                {
                    idx = _artworks.FindIndex(a => a.Id == artworkId);
                    if (idx >= 0)
                    {
                        _artworks[idx] = _artworks[idx] with { VisualAnalysis = analysis };
                    }
                }
                await Storage.SaveVisualAnalysisAsync(artworkId, analysis);
                NotifyChanged();
            }
        });
    }

    private void RunBatchIndexing(List<Guid> ids)
    {
        if (VisualAnalyzer is null || ids.Count == 0) return;

        _indexingCts?.Cancel();
        _indexingCts = new CancellationTokenSource();
        var ct = _indexingCts.Token;

        IsIndexingInBackground = true;
        IndexingCompleted = 0;
        IndexingTotal = ids.Count;
        NotifyChanged();

        _ = Task.Run(async () =>
        {
            try
            {
                bool didUpdate = false;
                foreach (var id in ids)
                {
                    if (ct.IsCancellationRequested) break;
                    var artwork = GetArtwork(id);
                    if (artwork?.CoverPage is { } cover)
                    {
                        var path = Storage.GetFilePath(cover);
                        var analysis = await VisualAnalyzer.AnalyzeImageAsync(path, ct);
                        if (analysis is not null)
                        {
                            lock (_artworksLock)
                            {
                                var idx = _artworks.FindIndex(a => a.Id == id);
                                if (idx >= 0)
                                {
                                    _artworks[idx] = _artworks[idx] with { VisualAnalysis = analysis };
                                    didUpdate = true;
                                }
                            }
                            await Storage.SaveVisualAnalysisAsync(id, analysis, ct);
                        }
                    }
                    IndexingCompleted++;
                    if (IndexingCompleted % 10 == 0 || IndexingCompleted == IndexingTotal)
                    {
                        NotifyChanged();
                    }
                }
                if (didUpdate)
                {
                    await SaveAsync(triggerAutoSync: false, CancellationToken.None);
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                IsIndexingInBackground = false;
                NotifyChanged();
            }
        }, ct);
    }

    // MARK: - Helpers

    private void NotifyChanged() => StateChanged?.Invoke();

    private static IReadOnlyList<CountedName> CountStrings(IEnumerable<IEnumerable<string>> groups)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var group in groups)
        {
            foreach (var item in group.Distinct(StringComparer.Ordinal))
            {
                if (!string.IsNullOrWhiteSpace(item))
                {
                    counts[item] = counts.GetValueOrDefault(item) + 1;
                }
            }
        }
        return SortCounts(counts);
    }

    private static IReadOnlyList<CountedName> SortCounts(Dictionary<string, int> counts)
    {
        return counts
            .Select(kv => new CountedName(kv.Key, kv.Value))
            .OrderByDescending(c => c.Count)
            .ThenBy(c => c.Name, NaturalStringComparer.Instance)
            .ToList();
    }

    private static List<string> NormalizeStringList(IEnumerable<string> items)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>();
        foreach (var raw in items)
        {
            var trimmed = raw.Trim();
            if (!string.IsNullOrEmpty(trimmed) && seen.Add(trimmed))
            {
                result.Add(trimmed);
            }
        }
        return result;
    }

    private IReadOnlyList<Artwork> SortArtworks(IReadOnlyList<Artwork> list) => SortOrder switch
    {
        SortOrder.Newest => list.OrderByDescending(a => a.CreatedAt).ToList(),
        SortOrder.Oldest => list.OrderBy(a => a.CreatedAt).ToList(),
        SortOrder.TitleAscending => list.OrderBy(a => a.DisplayTitle, NaturalStringComparer.Instance).ToList(),
        SortOrder.ArtistAscending => list.OrderBy(a => a.DisplayArtist, NaturalStringComparer.Instance).ToList(),
        _ => list.OrderByDescending(a => a.CreatedAt).ToList()
    };
}
