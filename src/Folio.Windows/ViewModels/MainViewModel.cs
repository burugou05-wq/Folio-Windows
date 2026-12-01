using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO.Compression;
using CommunityToolkit.Mvvm.ComponentModel;
using Folio.AI;
using Folio.Core.Models;
using Folio.Core.Services;
using Folio.Core.Store;
using Folio.Storage;
using Folio.Sync;
using Folio.Windows.Helpers;
using Microsoft.UI.Dispatching;

namespace Folio.Windows.ViewModels;

public sealed record ArtworkCardItem(
    Artwork Artwork,
    string CoverPath,
    string MatchReasonText,
    bool ShowMatchReason,
    double CardWidth,
    double ImageHeight)
{
    public Guid Id => Artwork.Id;
    public string DisplayTitle => Artwork.DisplayTitle;
    public string Subtitle
    {
        get
        {
            if (Artwork.WorkKind == WorkKind.Derivative && !string.IsNullOrWhiteSpace(Artwork.SourceSeries))
            {
                return $"{Artwork.DisplayArtist} / {Artwork.SourceSeries}";
            }
            return Artwork.DisplayArtist;
        }
    }
    public bool IsFavorite => Artwork.IsFavorite;
    public bool HasMultiplePages => Artwork.PageCount > 1;
    public string PageCountText => Artwork.PageCount.ToString();
    public bool HasCover => !string.IsNullOrEmpty(CoverPath);
}

public partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly DispatcherQueue _dispatcher;
    private readonly LibraryStorage _storage;
    private readonly GoogleAuthService _authService;
    private readonly PixivAuthService _pixivAuthService;
    private readonly LibrarySyncService _syncService;
    private readonly OnnxVisualAnalyzer _visualAnalyzer;
    private readonly AppUpdater _updater;
    private readonly UiSettingsService _uiSettings;
    private readonly LibraryStore _store;

    private CancellationTokenSource? _searchDebounceCts;
    private CancellationTokenSource? _updateCts;
    private bool _hasPerformedLaunchUpdateCheck;

    public LibraryStore Store => _store;
    public LibraryStorage Storage => _storage;
    public GoogleAuthService AuthService => _authService;
    public PixivAuthService PixivAuthService => _pixivAuthService;
    public OnnxVisualAnalyzer VisualAnalyzer => _visualAnalyzer;
    public AppUpdater Updater => _updater;
    public UiSettingsService UiSettings => _uiSettings;

    public ObservableCollection<ArtworkCardItem> DisplayedResults { get; } = [];

    [ObservableProperty] public partial string SearchText { get; set; } = string.Empty;
    [ObservableProperty] public partial SearchMode SearchMode { get; set; } = SearchMode.Unified;
    [ObservableProperty] public partial MediaKindFilter MediaKindFilter { get; set; } = MediaKindFilter.All;
    [ObservableProperty] public partial SortOrder SortOrder { get; set; } = SortOrder.Newest;
    [ObservableProperty] public partial double ThumbnailSize { get; set; } = 200;
    [ObservableProperty] public partial bool IsSidebarOpen { get; set; } = true;
    [ObservableProperty] public partial bool IsFullScreen { get; set; }
    [ObservableProperty] public partial UpdateStatus UpdateStatus { get; set; } = new(UpdateStatusKind.Idle);

    public bool CanGoBack => _store.CanGoBack;
    public bool CanGoForward => _store.CanGoForward;
    public Artwork? SelectedArtwork => _store.SelectedArtwork;
    public Artwork? SimilarityAnchorArtwork => _store.SimilarityAnchorArtwork;
    public bool IsShowingDetail => _store.SelectedArtwork is not null;
    public bool IsSyncing => _store.IsSyncing;
    public SyncStatus SyncStatus => _store.SyncStatus;

    public string NavigationTitle => _store.SelectedArtwork?.DisplayTitle ?? _store.SelectedFilter.Title;

    public string NavigationSubtitle
    {
        get
        {
            if (_store.SelectedArtwork is { } art)
            {
                if (art.WorkKind == WorkKind.Derivative && !string.IsNullOrWhiteSpace(art.SourceSeries))
                {
                    return $"{art.DisplayArtist} / {art.SourceSeries}";
                }
                return art.DisplayArtist;
            }
            return string.Empty;
        }
    }

    public event Action? StoreUpdated;
    public event Action<string>? ErrorOccurred;
    public event Action? RequestGracefulShutdown;

    public MainViewModel(string? dataDirectoryOverride = null)
    {
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        _storage = new LibraryStorage(dataDirectoryOverride);
        _storage.EnsureDirectories();
        _uiSettings = new UiSettingsService(_storage.RootDirectory);
        _authService = new GoogleAuthService(_storage);
        _pixivAuthService = new PixivAuthService(_storage);
        _syncService = new LibrarySyncService(_authService);
        _visualAnalyzer = new OnnxVisualAnalyzer();
        _updater = new AppUpdater();

        _store = new LibraryStore(
            _storage,
            _authService,
            _syncService,
            _visualAnalyzer);

        ThumbnailSize = Math.Clamp(_uiSettings.Current.ThumbnailSize, 140, 320);
        IsSidebarOpen = _uiSettings.Current.SidebarOpen;

        _store.StateChanged += OnStoreStateChanged;
        _authService.StateChanged += OnStoreStateChanged;
        _pixivAuthService.StateChanged += OnStoreStateChanged;
    }

    public async Task InitializeAsync()
    {
        await _store.LoadAsync();
        await RefreshFilteredResultsAsync();

        _store.PerformLaunchSyncIfNeeded();
        if (_uiSettings.Current.AutoCheckUpdatesOnLaunch && !_hasPerformedLaunchUpdateCheck)
        {
            _hasPerformedLaunchUpdateCheck = true;
            _ = CheckForUpdatesAsync(userInitiated: false);
        }
    }

    partial void OnSearchTextChanged(string value)
    {
        _store.SearchText = value ?? string.Empty;
        DebouncedRefreshSearch();
    }

    partial void OnSearchModeChanged(SearchMode value)
    {
        _store.SearchMode = value;
        DebouncedRefreshSearch(immediate: true);
    }

    partial void OnMediaKindFilterChanged(MediaKindFilter value)
    {
        if (_store.SelectedMediaKindFilter != value)
        {
            _store.SelectedMediaKindFilter = value;
        }
        _ = RefreshFilteredResultsAsync();
    }

    partial void OnSortOrderChanged(SortOrder value)
    {
        _store.SortOrder = value;
        _ = RefreshFilteredResultsAsync();
    }

    partial void OnThumbnailSizeChanged(double value)
    {
        _uiSettings.Current.ThumbnailSize = value;
        _uiSettings.Save();
        RebuildCardDimensions();
    }

    partial void OnIsSidebarOpenChanged(bool value)
    {
        _uiSettings.Current.SidebarOpen = value;
        _uiSettings.Save();
    }

    private void OnStoreStateChanged()
    {
        if (!_dispatcher.HasThreadAccess)
        {
            _dispatcher.TryEnqueue(OnStoreStateChanged);
            return;
        }

        if (!string.Equals(SearchText, _store.SearchText, StringComparison.Ordinal))
        {
            SearchText = _store.SearchText;
        }
        if (SearchMode != _store.SearchMode)
        {
            SearchMode = _store.SearchMode;
        }
        if (MediaKindFilter != _store.SelectedMediaKindFilter)
        {
            MediaKindFilter = _store.SelectedMediaKindFilter;
        }

        if (_store.SelectedArtwork is null && IsFullScreen)
        {
            IsFullScreen = false;
        }

        if (!string.IsNullOrEmpty(_store.LastErrorMessage))
        {
            var err = _store.LastErrorMessage;
            _store.LastErrorMessage = null;
            ErrorOccurred?.Invoke(err);
        }

        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
        OnPropertyChanged(nameof(SelectedArtwork));
        OnPropertyChanged(nameof(SimilarityAnchorArtwork));
        OnPropertyChanged(nameof(IsShowingDetail));
        OnPropertyChanged(nameof(IsSyncing));
        OnPropertyChanged(nameof(SyncStatus));
        OnPropertyChanged(nameof(NavigationTitle));
        OnPropertyChanged(nameof(NavigationSubtitle));

        _ = RefreshFilteredResultsAsync();
        StoreUpdated?.Invoke();
    }

    private void DebouncedRefreshSearch(bool immediate = false)
    {
        _searchDebounceCts?.Cancel();
        _searchDebounceCts = new CancellationTokenSource();
        var ct = _searchDebounceCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                if (!immediate)
                {
                    await Task.Delay(160, ct);
                }
                if (!ct.IsCancellationRequested)
                {
                    await RefreshFilteredResultsAsync(ct);
                }
            }
            catch (OperationCanceledException) { }
        }, ct);
    }

    public async Task RefreshFilteredResultsAsync(CancellationToken ct = default)
    {
        var results = await _store.GetFilteredResultsAsync(ct);
        if (ct.IsCancellationRequested) return;

        bool showReason = !string.IsNullOrWhiteSpace(_store.SearchText) || _store.SimilarityAnchorId is not null;
        double cardW = Math.Clamp(ThumbnailSize, 140, 320);
        double imgH = Math.Round(cardW * 1.25); // 4:5 aspect ratio

        var cards = results.Select(r =>
        {
            var coverPath = r.Artwork.CoverPage is { } cover ? _storage.GetFilePath(cover) : string.Empty;
            var reasonText = showReason && r.Reasons.Count > 0
                ? string.Join("・", r.Reasons.Take(2))
                : string.Empty;
            return new ArtworkCardItem(r.Artwork, coverPath, reasonText, !string.IsNullOrEmpty(reasonText), cardW, imgH);
        }).ToList();

        void Apply()
        {
            if (DisplayedResults.Count == cards.Count)
            {
                bool allSameIds = true;
                for (int i = 0; i < cards.Count; i++)
                {
                    if (DisplayedResults[i].Id != cards[i].Id)
                    {
                        allSameIds = false;
                        break;
                    }
                }

                if (allSameIds)
                {
                    bool anyChanged = false;
                    for (int i = 0; i < cards.Count; i++)
                    {
                        if (!CardsVisuallyEqual(DisplayedResults[i], cards[i]))
                        {
                            DisplayedResults[i] = cards[i];
                            anyChanged = true;
                        }
                    }

                    if (anyChanged)
                    {
                        OnPropertyChanged(nameof(DisplayedResults));
                        StoreUpdated?.Invoke();
                    }
                    return;
                }
            }

            DisplayedResults.Clear();
            foreach (var c in cards) DisplayedResults.Add(c);
            OnPropertyChanged(nameof(DisplayedResults));
            StoreUpdated?.Invoke();
        }

        if (_dispatcher.HasThreadAccess) Apply();
        else _dispatcher.TryEnqueue(Apply);
    }

    private static bool CardsVisuallyEqual(ArtworkCardItem a, ArtworkCardItem b) =>
        a.Id == b.Id &&
        string.Equals(a.CoverPath, b.CoverPath, StringComparison.Ordinal) &&
        string.Equals(a.DisplayTitle, b.DisplayTitle, StringComparison.Ordinal) &&
        string.Equals(a.Subtitle, b.Subtitle, StringComparison.Ordinal) &&
        a.IsFavorite == b.IsFavorite &&
        a.HasMultiplePages == b.HasMultiplePages &&
        string.Equals(a.PageCountText, b.PageCountText, StringComparison.Ordinal) &&
        string.Equals(a.MatchReasonText, b.MatchReasonText, StringComparison.Ordinal) &&
        a.ShowMatchReason == b.ShowMatchReason &&
        Math.Abs(a.CardWidth - b.CardWidth) < 0.1 &&
        Math.Abs(a.ImageHeight - b.ImageHeight) < 0.1;

    private void RebuildCardDimensions()
    {
        double cardW = Math.Clamp(ThumbnailSize, 140, 320);
        double imgH = Math.Round(cardW * 1.25);
        var updated = DisplayedResults
            .Select(c => c with { CardWidth = cardW, ImageHeight = imgH })
            .ToList();
        DisplayedResults.Clear();
        foreach (var c in updated) DisplayedResults.Add(c);
    }

    public async Task EnsureAiModelsReadyAndReindexAsync(IProgress<(string Message, double Progress)>? progress = null)
    {
        if (!_visualAnalyzer.ModelManager.IsReady)
        {
            await _visualAnalyzer.ModelManager.EnsureModelsDownloadedAsync(progress);
        }
        _store.ReindexAllArtworks();
    }

    public async Task CheckForUpdatesAsync(bool userInitiated)
    {
        if (UpdateStatus.Kind is UpdateStatusKind.Checking or UpdateStatusKind.Downloading or UpdateStatusKind.Installing)
        {
            return;
        }

        UpdateStatus = new UpdateStatus(UpdateStatusKind.Checking, _updater.CurrentVersion);
        _updateCts?.Cancel();
        _updateCts = new CancellationTokenSource();

        var (available, release, error) = await _updater.CheckForUpdatesAsync(_updateCts.Token);
        if (error is not null)
        {
            UpdateStatus = userInitiated
                ? new UpdateStatus(UpdateStatusKind.Error, _updater.CurrentVersion, ErrorMessage: error)
                : new UpdateStatus(UpdateStatusKind.Idle, _updater.CurrentVersion);
            return;
        }

        if (available && release is not null)
        {
            UpdateStatus = new UpdateStatus(UpdateStatusKind.Available, _updater.CurrentVersion, release);
        }
        else
        {
            UpdateStatus = new UpdateStatus(UpdateStatusKind.UpToDate, _updater.CurrentVersion, release);
        }
    }

    public async Task DownloadAndInstallUpdateAsync()
    {
        var release = UpdateStatus.Release;
        if (release is null) return;

        if (release.PackageDownloadUrl is null)
        {
            Process.Start(new ProcessStartInfo(release.ReleaseUrl.ToString()) { UseShellExecute = true });
            return;
        }

        try
        {
            UpdateStatus = new UpdateStatus(UpdateStatusKind.Downloading, _updater.CurrentVersion, release, 0);
            var progress = new Progress<double>(p =>
            {
                _dispatcher.TryEnqueue(() =>
                    UpdateStatus = new UpdateStatus(UpdateStatusKind.Downloading, _updater.CurrentVersion, release, p));
            });

            var downloadedPath = await _updater.DownloadAndVerifyPackageAsync(release, progress);
            UpdateStatus = new UpdateStatus(UpdateStatusKind.Installing, _updater.CurrentVersion, release, 1.0);

            var ext = Path.GetExtension(downloadedPath).ToLowerInvariant();
            if (ext == ".exe")
            {
                // Standard installer (Inno Setup / NSIS): launch with Windows shell so SmartScreen & UAC operate natively
                Process.Start(new ProcessStartInfo(downloadedPath) { UseShellExecute = true });
                RequestGracefulShutdown?.Invoke();
                return;
            }

            if (ext == ".zip")
            {
                var currentExe = Environment.ProcessPath;
                var appDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (!string.IsNullOrEmpty(currentExe) && IsDirectoryWritable(appDir))
                {
                    var stageExtractDir = Path.Combine(Path.GetTempPath(), $"FolioExtract-{Guid.NewGuid():N}");
                    ZipFile.ExtractToDirectory(downloadedPath, stageExtractDir, overwriteFiles: true);
                    LaunchSelfReplaceAndRestart(stageExtractDir, appDir, Path.GetFileName(currentExe), Environment.ProcessId);
                    RequestGracefulShutdown?.Invoke();
                    return;
                }
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{downloadedPath}\"") { UseShellExecute = true });
                UpdateStatus = new UpdateStatus(UpdateStatusKind.Available, _updater.CurrentVersion, release);
            }
        }
        catch (Exception ex)
        {
            UpdateStatus = new UpdateStatus(UpdateStatusKind.Error, _updater.CurrentVersion, release, ErrorMessage: ex.Message);
        }
    }

    private static bool IsDirectoryWritable(string dir)
    {
        try
        {
            var probe = Path.Combine(dir, $".write-probe-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "1");
            File.Delete(probe);
            return true;
        }
        catch { return false; }
    }

    private static void LaunchSelfReplaceAndRestart(string sourceDir, string targetDir, string exeName, int pid)
    {
        // Note: User library data lives in %LOCALAPPDATA%\Folio, completely separate from application binaries.
        var scriptPath = Path.Combine(Path.GetTempPath(), $"folio-update-{Guid.NewGuid():N}.ps1");
        var script = $$"""
            $pidToWait = {{pid}}
            while (Get-Process -Id $pidToWait -ErrorAction SilentlyContinue) { Start-Sleep -Milliseconds 250 }
            Copy-Item -Path "{{sourceDir}}\*" -Destination "{{targetDir}}" -Recurse -Force
            Remove-Item -Path "{{sourceDir}}" -Recurse -Force -ErrorAction SilentlyContinue
            Start-Process -FilePath (Join-Path "{{targetDir}}" "{{exeName}}")
            Remove-Item -Path $MyInvocation.MyCommand.Path -Force -ErrorAction SilentlyContinue
            """;
        File.WriteAllText(scriptPath, script);
        Process.Start(new ProcessStartInfo("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false
        });
    }

    public void Dispose()
    {
        _searchDebounceCts?.Cancel();
        _updateCts?.Cancel();
        _visualAnalyzer.Dispose();
    }
}
