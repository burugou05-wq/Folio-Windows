using System.ComponentModel;
using Folio.Core.Models;
using Folio.Core.Services;
using Folio.Storage;
using Folio.Windows.Helpers;
using Folio.Windows.ViewModels;
using Folio.Windows.Views.Dialogs;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI.Core;
using WinRT.Interop;

namespace Folio.Windows.Views;

public sealed partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly bool _openFirstOnLoad;
    private AppWindow? _appWindow;
    private bool _isSuppressingUiEvents;
    private bool _isClosed;
    private readonly SemaphoreSlim _dialogGate = new(1, 1);
    private ContentDialog? _activeDialog;

    public MainWindow(string? dataDirectoryOverride = null, bool openFirstOnLoad = false)
    {
        InitializeComponent();
        _openFirstOnLoad = openFirstOnLoad;

        SystemBackdrop = new MicaBackdrop { Kind = Microsoft.UI.Composition.SystemBackdrops.MicaKind.Base };
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        ConfigureAppWindow();

        _vm = new MainViewModel(dataDirectoryOverride);
        ApplyTheme(_vm.UiSettings.Current.Theme);

        _isSuppressingUiEvents = true;
        MainSplitView.IsPaneOpen = _vm.IsSidebarOpen;
        SyncSortMenuChecks();
        SyncThemeMenuChecks();
        _isSuppressingUiEvents = false;

        Sidebar.Bind(_vm);
        GalleryView.Bind(_vm);
        DetailView.Bind(_vm);

        Sidebar.SyncSettingsRequested += async () => await ShowGoogleSyncDialogAsync();
        Sidebar.HelpRequested += async () => await ShowHelpDialogAsync();
        GalleryView.RequestImportFromFiles += async () => await OpenFileImportPickerAsync();
        GalleryView.RequestImportFromX += async () => await ShowXLinkDialogAsync();
        GalleryView.FilesDropped += async paths => await ShowImportDialogForPathsAsync(paths);
        GalleryView.RequestAddPagesToArtwork += async artId => await OpenAddPagesPickerAsync(artId);
        GalleryView.RequestDeleteArtwork += async art => await ConfirmAndDeleteArtworkAsync(art);

        DetailView.RequestAddPages += async () =>
        {
            if (_vm.SelectedArtwork is { } art) await OpenAddPagesPickerAsync(art.Id);
        };
        DetailView.RequestDeleteArtwork += async art => await ConfirmAndDeleteArtworkAsync(art);
        DetailView.RequestToggleFullScreen += ToggleFullScreen;
        DetailView.RequestDownloadAiModels += async () => await ShowAiModelDownloadDialogAsync();

        _vm.StoreUpdated += OnStoreUpdated;
        _vm.PropertyChanged += OnVmPropertyChanged;
        _vm.ErrorOccurred += async msg => await ShowErrorDialogAsync(msg);
        _vm.RequestGracefulShutdown += GracefulShutdownForUpdate;
        _vm.Store.SyncSettingsRequested += async () => await ShowGoogleSyncDialogAsync();
        _vm.Store.ImportQueuedFromXLink += async () => await ShowImportDialogFromQueuedXAsync();

        Closed += (_, _) =>
        {
            _isClosed = true;
            try { _activeDialog?.Hide(); } catch { }
            _vm.Dispose();
        };
        _ = InitializeAsync();
    }

    private void GracefulShutdownForUpdate()
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            _isClosed = true;
            try { _activeDialog?.Hide(); } catch { }
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                try { Close(); } catch { }
                App.Current.Exit();
            });
        });
    }

    private void ConfigureAppWindow()
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);
        _appWindow.Resize(new SizeInt32(1280, 820));
        _appWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Folio.ico"));

        if (_appWindow.Presenter is OverlappedPresenter overlapped)
        {
            overlapped.PreferredMinimumWidth = 880;
            overlapped.PreferredMinimumHeight = 580;
        }
        _appWindow.Changed += AppWindow_Changed;
    }

    private void AppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!args.DidPresenterChange || _vm is null) return;
        if (_vm.IsFullScreen && sender.Presenter.Kind != AppWindowPresenterKind.FullScreen)
        {
            _vm.IsFullScreen = false;
            TitleBarRow.Height = new GridLength(48);
            AppTitleBar.Visibility = Visibility.Visible;
            MainSplitView.IsPaneOpen = _vm.IsSidebarOpen;
            DetailView.ApplyFullScreenPresentation(false);
        }
    }

    private async Task InitializeAsync()
    {
        await _vm.InitializeAsync();
        if (_openFirstOnLoad && _vm.Store.Artworks.Count > 0)
        {
            _vm.Store.OpenArtwork(_vm.Store.Artworks[0].Id);
        }
        OnStoreUpdated();
    }

    private void ApplyTheme(ThemePreference pref)
    {
        WindowRoot.RequestedTheme = pref switch
        {
            ThemePreference.Light => ElementTheme.Light,
            ThemePreference.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.UpdateStatus))
        {
            bool hasUpdate = _vm.UpdateStatus.Kind == UpdateStatusKind.Available;
            UpdateDot.Visibility = hasUpdate ? Visibility.Visible : Visibility.Collapsed;
            ToolTipService.SetToolTip(UpdateBtn, hasUpdate && _vm.UpdateStatus.Release is { } rel
                ? $"v{rel.Version} が利用可能"
                : "GitHub Releases でアップデートを確認");
        }
    }

    private void OnStoreUpdated()
    {
        TitleText.Text = _vm.NavigationTitle;
        SubtitleText.Text = _vm.NavigationSubtitle;
        SubtitleText.Visibility = string.IsNullOrEmpty(_vm.NavigationSubtitle) ? Visibility.Collapsed : Visibility.Visible;

        BackBtn.IsEnabled = _vm.CanGoBack;
        ForwardBtn.IsEnabled = _vm.CanGoForward;

        bool showingDetail = _vm.IsShowingDetail;
        GalleryView.Visibility = showingDetail ? Visibility.Collapsed : Visibility.Visible;
        DetailView.Visibility = showingDetail ? Visibility.Visible : Visibility.Collapsed;

        SearchBox.Visibility = showingDetail ? Visibility.Collapsed : Visibility.Visible;

        if (!showingDetail && SearchBox.Text != _vm.SearchText)
        {
            _isSuppressingUiEvents = true;
            SearchBox.Text = _vm.SearchText;
            _isSuppressingUiEvents = false;
        }

        if (_vm.IsSyncing)
        {
            SyncIcon.Visibility = Visibility.Collapsed;
            SyncSpinner.IsActive = true;
            SyncSpinner.Visibility = Visibility.Visible;
            SyncBtn.IsEnabled = false;
        }
        else
        {
            SyncSpinner.IsActive = false;
            SyncSpinner.Visibility = Visibility.Collapsed;
            SyncIcon.Visibility = Visibility.Visible;
            SyncIcon.Glyph = _vm.AuthService.IsSignedIn ? "\uE895" : "\uE753";
            SyncBtn.IsEnabled = true;
        }

        UpdateTitleBarPassthroughRegions();
    }

    private void AppTitleBar_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateTitleBarPassthroughRegions();

    private void UpdateTitleBarPassthroughRegions()
    {
        if (_appWindow is null || AppTitleBar.XamlRoot is null) return;
        try
        {
            var scale = AppTitleBar.XamlRoot.RasterizationScale;
            var nonClient = InputNonClientPointerSource.GetForWindowId(_appWindow.Id);
            var rects = new List<RectInt32>();

            void AddInteractiveRect(FrameworkElement elem)
            {
                if (elem.Visibility != Visibility.Visible || elem.ActualWidth <= 0 || elem.ActualHeight <= 0) return;
                var pt = elem.TransformToVisual(AppTitleBar).TransformPoint(new global::Windows.Foundation.Point(0, 0));
                rects.Add(new RectInt32(
                    (int)Math.Floor(pt.X * scale),
                    (int)Math.Floor(pt.Y * scale),
                    (int)Math.Ceiling(elem.ActualWidth * scale),
                    (int)Math.Ceiling(elem.ActualHeight * scale)));
            }

            AddInteractiveRect(ToggleSidebarBtn);
            AddInteractiveRect(BackBtn);
            AddInteractiveRect(ForwardBtn);
            AddInteractiveRect(RightBarCluster);

            nonClient.SetRegionRects(NonClientRegionKind.Passthrough, rects.ToArray());
        }
        catch { }
    }

    // MARK: - Fullscreen & Keyboard Accelerators

    private void ToggleFullScreen()
    {
        if (_appWindow is null) return;
        bool enter = !_vm.IsFullScreen;
        _vm.IsFullScreen = enter;

        if (enter)
        {
            TitleBarRow.Height = new GridLength(0);
            AppTitleBar.Visibility = Visibility.Collapsed;
            MainSplitView.IsPaneOpen = false;
            _appWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        }
        else
        {
            _appWindow.SetPresenter(AppWindowPresenterKind.Overlapped);
            TitleBarRow.Height = new GridLength(48);
            AppTitleBar.Visibility = Visibility.Visible;
            MainSplitView.IsPaneOpen = _vm.IsSidebarOpen;
        }

        DetailView.ApplyFullScreenPresentation(enter);
    }

    private async void WindowRoot_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        var ctrl = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);
        var shift = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(CoreVirtualKeyStates.Down);
        var alt = InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Menu).HasFlag(CoreVirtualKeyStates.Down);

        if (ctrl && e.Key == VirtualKey.F)
        {
            if (_vm.IsShowingDetail) _vm.Store.CloseArtwork();
            SearchBox.Focus(FocusState.Keyboard);
            e.Handled = true;
            return;
        }
        if (ctrl && (e.Key == VirtualKey.O || e.Key == VirtualKey.N))
        {
            e.Handled = true;
            await OpenFileImportPickerAsync();
            return;
        }
        if (ctrl && e.Key == VirtualKey.L)
        {
            e.Handled = true;
            await ShowXLinkDialogAsync();
            return;
        }
        if (ctrl && shift && e.Key == VirtualKey.S)
        {
            e.Handled = true;
            await _vm.Store.SyncWithGoogleDriveAsync(userInitiated: true);
            return;
        }
        if (alt && e.Key == VirtualKey.Left)
        {
            e.Handled = true;
            _vm.Store.GoBack();
            return;
        }
        if (alt && e.Key == VirtualKey.Right)
        {
            e.Handled = true;
            _vm.Store.GoForward();
            return;
        }
        if (e.Key == VirtualKey.F1 || (ctrl && shift && e.Key == (VirtualKey)191))
        {
            e.Handled = true;
            await ShowHelpDialogAsync();
            return;
        }
        if (e.Key == VirtualKey.F11 && _vm.IsShowingDetail)
        {
            e.Handled = true;
            ToggleFullScreen();
            return;
        }
        if (e.Key == VirtualKey.Escape && _vm.IsFullScreen)
        {
            e.Handled = true;
            ToggleFullScreen();
            return;
        }

        if (_vm.IsShowingDetail)
        {
            if (ctrl && (e.Key == (VirtualKey)187 || e.Key == VirtualKey.Add)) // '+'
            {
                DetailView.ZoomIn();
                e.Handled = true;
            }
            else if (ctrl && (e.Key == (VirtualKey)189 || e.Key == VirtualKey.Subtract)) // '-'
            {
                DetailView.ZoomOut();
                e.Handled = true;
            }
            else if (ctrl && e.Key == VirtualKey.Number0)
            {
                DetailView.ZoomReset();
                e.Handled = true;
            }
            else if (!ctrl && !alt && (e.Key == VirtualKey.Left || e.Key == VirtualKey.Right))
            {
                var focused = Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(WindowRoot.XamlRoot);
                if (focused is not TextBox && focused is not PasswordBox)
                {
                    DetailView.HandleKeyAccelerator(e.Key);
                    e.Handled = true;
                }
            }
        }
    }

    // MARK: - Title Bar Actions

    private void ToggleSidebar_Click(object sender, RoutedEventArgs e)
    {
        _vm.IsSidebarOpen = !_vm.IsSidebarOpen;
        MainSplitView.IsPaneOpen = _vm.IsSidebarOpen;
    }

    private void Back_Click(object sender, RoutedEventArgs e) => _vm.Store.GoBack();
    private void Forward_Click(object sender, RoutedEventArgs e) => _vm.Store.GoForward();

    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (_isSuppressingUiEvents) return;
        _vm.SearchText = sender.Text ?? string.Empty;
    }

    private void SyncSortMenuChecks()
    {
        SortNewestItem.IsChecked = _vm.SortOrder == SortOrder.Newest;
        SortOldestItem.IsChecked = _vm.SortOrder == SortOrder.Oldest;
        SortTitleItem.IsChecked = _vm.SortOrder == SortOrder.TitleAscending;
        SortArtistItem.IsChecked = _vm.SortOrder == SortOrder.ArtistAscending;
    }

    private void SyncThemeMenuChecks()
    {
        var t = _vm.UiSettings.Current.Theme;
        ThemeSystemItem.IsChecked = t == ThemePreference.System;
        ThemeLightItem.IsChecked = t == ThemePreference.Light;
        ThemeDarkItem.IsChecked = t == ThemePreference.Dark;
    }

    private void SortNewest_Click(object sender, RoutedEventArgs e) { _vm.SortOrder = SortOrder.Newest; SyncSortMenuChecks(); }
    private void SortOldest_Click(object sender, RoutedEventArgs e) { _vm.SortOrder = SortOrder.Oldest; SyncSortMenuChecks(); }
    private void SortTitle_Click(object sender, RoutedEventArgs e) { _vm.SortOrder = SortOrder.TitleAscending; SyncSortMenuChecks(); }
    private void SortArtist_Click(object sender, RoutedEventArgs e) { _vm.SortOrder = SortOrder.ArtistAscending; SyncSortMenuChecks(); }

    private void SetTheme(ThemePreference pref)
    {
        _vm.UiSettings.Current.Theme = pref;
        _vm.UiSettings.Save();
        ApplyTheme(pref);
        SyncThemeMenuChecks();
    }

    private void ThemeSystem_Click(object sender, RoutedEventArgs e) => SetTheme(ThemePreference.System);
    private void ThemeLight_Click(object sender, RoutedEventArgs e) => SetTheme(ThemePreference.Light);
    private void ThemeDark_Click(object sender, RoutedEventArgs e) => SetTheme(ThemePreference.Dark);

    private void ReindexAi_Click(object sender, RoutedEventArgs e) => _vm.Store.ReindexAllArtworks();
    private async void DownloadAiModels_Click(object sender, RoutedEventArgs e) => await ShowAiModelDownloadDialogAsync();
    private async void OpenSyncSettings_Click(object sender, RoutedEventArgs e) => await ShowGoogleSyncDialogAsync();

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        _ = _vm.CheckForUpdatesAsync(userInitiated: true);
        await ShowUpdateDialogAsync();
    }

    private async void HelpMenu_Click(object sender, RoutedEventArgs e) => await ShowHelpDialogAsync();

    private async void SyncBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.AuthService.IsSignedIn)
        {
            await _vm.Store.SyncWithGoogleDriveAsync(userInitiated: true);
        }
        else
        {
            await ShowGoogleSyncDialogAsync();
        }
    }

    private async void UpdateBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.UpdateStatus.Kind != UpdateStatusKind.Available)
        {
            _ = _vm.CheckForUpdatesAsync(userInitiated: true);
        }
        await ShowUpdateDialogAsync();
    }

    private async void XLinkBtn_Click(object sender, RoutedEventArgs e) => await ShowXLinkDialogAsync();
    private async void AddFilesBtn_Click(object sender, RoutedEventArgs e) => await OpenFileImportPickerAsync();
    private async void ImportFolder_Click(object sender, RoutedEventArgs e) => await OpenFolderImportPickerAsync();

    // MARK: - Pickers & Dialogs

    private async Task OpenFileImportPickerAsync()
    {
        var picker = new FileOpenPicker
        {
            ViewMode = PickerViewMode.Thumbnail,
            SuggestedStartLocation = PickerLocationId.PicturesLibrary
        };
        foreach (var ext in new[] { ".png", ".jpg", ".jpeg", ".webp", ".gif", ".heic", ".heif", ".tiff", ".tif", ".bmp", ".avif" })
        {
            picker.FileTypeFilter.Add(ext);
        }
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));

        var files = await picker.PickMultipleFilesAsync();
        if (files is null || files.Count == 0) return;

        var paths = files.Select(f => f.Path).Where(p => !string.IsNullOrEmpty(p)).ToList();
        await ShowImportDialogForPathsAsync(paths);
    }

    private async Task OpenFolderImportPickerAsync()
    {
        var picker = new FolderPicker
        {
            SuggestedStartLocation = PickerLocationId.PicturesLibrary
        };
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));

        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;

        var expanded = LibraryStorage.ExpandImagePaths([folder.Path]);
        if (expanded.Count == 0)
        {
            await ShowErrorDialogAsync("選択されたフォルダ内に対応している画像ファイルが見つかりませんでした。");
            return;
        }
        await ShowImportDialogForPathsAsync(expanded);
    }

    private async Task OpenAddPagesPickerAsync(Guid artworkId)
    {
        var picker = new FileOpenPicker
        {
            ViewMode = PickerViewMode.Thumbnail,
            SuggestedStartLocation = PickerLocationId.PicturesLibrary
        };
        foreach (var ext in new[] { ".png", ".jpg", ".jpeg", ".webp", ".gif", ".heic", ".heif", ".tiff", ".tif", ".bmp", ".avif" })
        {
            picker.FileTypeFilter.Add(ext);
        }
        InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));

        var files = await picker.PickMultipleFilesAsync();
        if (files is null || files.Count == 0) return;
        var paths = files.Select(f => f.Path).Where(p => !string.IsNullOrEmpty(p)).ToList();
        await _vm.Store.AppendPagesAsync(paths, artworkId);
    }

    private async Task<ContentDialogResult> ShowContentDialogSafelyAsync(ContentDialog dialog)
    {
        if (_isClosed || WindowRoot.XamlRoot is null) return ContentDialogResult.None;
        await _dialogGate.WaitAsync();
        try
        {
            if (_isClosed || WindowRoot.XamlRoot is null) return ContentDialogResult.None;
            dialog.XamlRoot = WindowRoot.XamlRoot;
            _activeDialog = dialog;
            return await dialog.ShowAsync();
        }
        catch (Exception)
        {
            return ContentDialogResult.None;
        }
        finally
        {
            if (ReferenceEquals(_activeDialog, dialog))
            {
                _activeDialog = null;
            }
            _dialogGate.Release();
        }
    }

    private async Task ShowImportDialogForPathsAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        _vm.Store.SetPendingImportPaths(paths);
        await ShowContentDialogSafelyAsync(new ImportArtworkDialog(_vm));
    }

    private async Task ShowImportDialogFromQueuedXAsync()
    {
        await ShowContentDialogSafelyAsync(new ImportArtworkDialog(_vm));
    }

    private async Task ShowXLinkDialogAsync()
    {
        string? savedInput = null;
        bool savedQuickAdd = false;

        while (true)
        {
            var dlg = new XLinkImportDialog(_vm, savedInput, savedQuickAdd);
            await ShowContentDialogSafelyAsync(dlg);
            if (dlg.DidRequestPixivLogin)
            {
                savedInput = dlg.PreservedInputText;
                savedQuickAdd = dlg.PreservedQuickAdd;
                await ShowPixivLoginDialogAsync();
                continue;
            }
            if (dlg.DidQueueForEditor)
            {
                _vm.Store.ConsumeQueuedImportFromXLink();
            }
            break;
        }
    }

    private async Task ShowPixivLoginDialogAsync()
    {
        await ShowContentDialogSafelyAsync(new PixivLoginDialog(_vm.PixivAuthService));
    }

    private async Task ShowHelpDialogAsync()
    {
        var dlg = new HelpDialog(_vm);
        await ShowContentDialogSafelyAsync(dlg);
        switch (dlg.RequestedAction)
        {
            case HelpActionRequest.OpenSyncSettings:
                await ShowGoogleSyncDialogAsync();
                break;
            case HelpActionRequest.CheckUpdates:
                _ = _vm.CheckForUpdatesAsync(userInitiated: true);
                await ShowUpdateDialogAsync();
                break;
        }
    }

    private async Task ShowGoogleSyncDialogAsync()
    {
        await ShowContentDialogSafelyAsync(new GoogleSyncDialog(_vm));
    }

    private async Task ShowUpdateDialogAsync()
    {
        await ShowContentDialogSafelyAsync(new UpdateDialog(_vm));
    }

    private async Task ConfirmAndDeleteArtworkAsync(Artwork artwork)
    {
        var dlg = new ContentDialog
        {
            Title = $"「{artwork.DisplayTitle}」を削除しますか？",
            Content = "ライブラリ内のコピー画像とメタデータが削除されます。",
            PrimaryButtonText = "削除",
            CloseButtonText = "キャンセル",
            DefaultButton = ContentDialogButton.Close
        };
        if (await ShowContentDialogSafelyAsync(dlg) == ContentDialogResult.Primary)
        {
            if (_vm.IsFullScreen) ToggleFullScreen();
            await _vm.Store.DeleteArtworkAsync(artwork.Id);
        }
    }

    private async Task ShowAiModelDownloadDialogAsync()
    {
        if (_vm.VisualAnalyzer.ModelManager.IsReady)
        {
            bool valid = await _vm.VisualAnalyzer.ModelManager.VerifyChecksumsAsync();
            var infoDlg = new ContentDialog
            {
                Title = "オンデバイス AI 検索モデル",
                Content = valid
                    ? $"モデルは導入済みで整合性（SHA-256）も正常です。\nモデル: {Folio.AI.ClipModelManager.ModelId}\nライセンス: {Folio.AI.ClipModelManager.LicenseSummary}"
                    : "モデルファイルの検証に失敗しました。再ダウンロードを行いますか？",
                PrimaryButtonText = valid ? "インデックスを再構築" : "再ダウンロード",
                CloseButtonText = "閉じる"
            };
            if (await ShowContentDialogSafelyAsync(infoDlg) == ContentDialogResult.Primary)
            {
                _vm.Store.ReindexAllArtworks();
            }
            return;
        }

        var bar = new ProgressBar { IsIndeterminate = false, Maximum = 1.0 };
        var statusTxt = new TextBlock
        {
            Text = $"Hugging Face からローカル推論モデル（{Folio.AI.ClipModelManager.ModelId}, 約 143 MB）を取得します。\n取得後は完全にオフラインで動作し、外部へ画像は送信されません。",
            TextWrapping = TextWrapping.Wrap
        };
        var panel = new StackPanel { Spacing = 10, Width = 420 };
        panel.Children.Add(statusTxt);
        panel.Children.Add(bar);

        var cts = new CancellationTokenSource();
        var dlg = new ContentDialog
        {
            Title = "AI検索モデルのダウンロード",
            Content = panel,
            CloseButtonText = "キャンセル"
        };
        dlg.CloseButtonClick += (_, _) => cts.Cancel();

        var downloadTask = Task.Run(async () =>
        {
            var progress = new Progress<(string Message, double Progress)>(p =>
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    statusTxt.Text = p.Message;
                    bar.Value = p.Progress;
                });
            });
            await _vm.VisualAnalyzer.ModelManager.EnsureModelsDownloadedAsync(progress, null, cts.Token);
        });

        var showTask = ShowContentDialogSafelyAsync(dlg);
        try
        {
            await downloadTask;
            try { dlg.Hide(); } catch { }
            _vm.Store.ReindexAllArtworks();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            try { dlg.Hide(); } catch { }
            await ShowErrorDialogAsync($"AIモデルの取得に失敗しました: {ex.Message}");
        }
        await showTask;
    }

    private async Task ShowErrorDialogAsync(string message)
    {
        var dlg = new ContentDialog
        {
            Title = "エラー",
            Content = message,
            CloseButtonText = "OK"
        };
        await ShowContentDialogSafelyAsync(dlg);
    }
}
