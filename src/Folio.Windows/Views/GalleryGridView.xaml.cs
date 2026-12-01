using Folio.Core.Models;
using Folio.Storage;
using Folio.Windows.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.System;

namespace Folio.Windows.Views;

public sealed partial class GalleryGridView : UserControl
{
    public MainViewModel ViewModel { get; private set; } = null!;

    private ScrollViewer? _gridScrollViewer;
    private readonly Dictionary<string, double> _savedOffsetsByContext = new(StringComparer.Ordinal);
    private string _activeContextKey = string.Empty;
    private bool _wasDetailShowing;
    private double? _pendingRestoreOffset;
    private bool _suppressMediaKindSelection;

    public event Action? RequestImportFromFiles;
    public event Action? RequestImportFromX;
    public event Action<IReadOnlyList<string>>? FilesDropped;
    public event Action<Guid>? RequestAddPagesToArtwork;
    public event Action<Artwork>? RequestDeleteArtwork;

    public GalleryGridView()
    {
        InitializeComponent();
        ArtworksGrid.Loaded += ArtworksGrid_Loaded;
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) =>
        {
            if (Visibility == Visibility.Visible && _pendingRestoreOffset is { } target)
            {
                TryRestoreScrollOffset(target);
            }
        });
    }

    public void Bind(MainViewModel viewModel)
    {
        ViewModel = viewModel;
        _activeContextKey = BuildContextKey();
        ViewModel.StoreUpdated += RefreshViewStates;
        RefreshViewStates();
    }

    private string BuildContextKey() =>
        $"{ViewModel.Store.SelectedFilter.Title}|{ViewModel.Store.SelectedMediaKindFilter}|{ViewModel.SearchText}|{ViewModel.SortOrder}|{ViewModel.Store.SimilarityAnchorId}";

    private void ArtworksGrid_Loaded(object sender, RoutedEventArgs e)
    {
        AttachScrollViewer();
        if (_pendingRestoreOffset is { } target)
        {
            TryRestoreScrollOffset(target);
        }
    }

    private void AttachScrollViewer()
    {
        if (_gridScrollViewer is not null) return;
        _gridScrollViewer = FindDescendantScrollViewer(ArtworksGrid);
        if (_gridScrollViewer is not null)
        {
            _gridScrollViewer.ViewChanged += GridScrollViewer_ViewChanged;
        }
    }

    private void GridScrollViewer_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_gridScrollViewer is null || ViewModel is null || ViewModel.IsShowingDetail || Visibility != Visibility.Visible) return;
        _savedOffsetsByContext[_activeContextKey] = _gridScrollViewer.VerticalOffset;
    }

    private void TryRestoreScrollOffset(double offset)
    {
        AttachScrollViewer();
        if (_gridScrollViewer is null) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_gridScrollViewer is null || ViewModel.IsShowingDetail) return;
            _gridScrollViewer.ChangeView(null, offset, null, disableAnimation: true);
            _pendingRestoreOffset = null;
        });
    }

    private static ScrollViewer? FindDescendantScrollViewer(DependencyObject root)
    {
        int count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer sv) return sv;
            var found = FindDescendantScrollViewer(child);
            if (found is not null) return found;
        }
        return null;
    }

    public void RefreshViewStates()
    {
        if (ViewModel is null) return;

        bool isDetailNow = ViewModel.IsShowingDetail;
        if (isDetailNow && !_wasDetailShowing && _gridScrollViewer is not null)
        {
            _savedOffsetsByContext[_activeContextKey] = _gridScrollViewer.VerticalOffset;
        }

        string nextKey = BuildContextKey();
        if (!string.Equals(nextKey, _activeContextKey, StringComparison.Ordinal))
        {
            _activeContextKey = nextKey;
            double restored = _savedOffsetsByContext.TryGetValue(nextKey, out var prev) ? prev : 0.0;
            _pendingRestoreOffset = restored;
            if (!isDetailNow)
            {
                TryRestoreScrollOffset(restored);
            }
        }
        else if (!isDetailNow && _wasDetailShowing && _savedOffsetsByContext.TryGetValue(_activeContextKey, out var backOffset))
        {
            _pendingRestoreOffset = backOffset;
            if (Visibility == Visibility.Visible)
            {
                TryRestoreScrollOffset(backOffset);
            }
        }
        _wasDetailShowing = isDetailNow;

        var totalArtworks = ViewModel.Store.Artworks.Count;
        var displayedCount = ViewModel.DisplayedResults.Count;

        _suppressMediaKindSelection = true;
        MediaKindSegmented.SelectedIndex = ViewModel.MediaKindFilter switch
        {
            MediaKindFilter.Illustration => 1,
            MediaKindFilter.Manga => 2,
            _ => 0
        };
        _suppressMediaKindSelection = false;
        SubheaderBar.Visibility = totalArtworks > 0 ? Visibility.Visible : Visibility.Collapsed;
        SubheaderSummaryText.Text = totalArtworks > 0
            ? $"{displayedCount} / {totalArtworks} 作品"
            : string.Empty;

        if (ViewModel.SimilarityAnchorArtwork is { } anchor)
        {
            SimilarityBanner.Visibility = Visibility.Visible;
            SimilarityBannerText.Text = $"「{anchor.DisplayTitle}」に視覚的に似ている作品を表示中";
        }
        else
        {
            SimilarityBanner.Visibility = Visibility.Collapsed;
        }

        if (totalArtworks == 0)
        {
            EmptyLibraryPanel.Visibility = Visibility.Visible;
            EmptySearchPanel.Visibility = Visibility.Collapsed;
            ArtworksGrid.Visibility = Visibility.Collapsed;
        }
        else if (displayedCount == 0)
        {
            EmptyLibraryPanel.Visibility = Visibility.Collapsed;
            EmptySearchPanel.Visibility = Visibility.Visible;
            ArtworksGrid.Visibility = Visibility.Collapsed;
            EmptySearchDescription.Text = "検索条件や種別（すべて / イラスト / 漫画）・フィルタを変更してお試しください。";
            ClearSearchButton.Visibility = string.IsNullOrEmpty(ViewModel.SearchText)
                ? Visibility.Collapsed
                : Visibility.Visible;
        }
        else
        {
            EmptyLibraryPanel.Visibility = Visibility.Collapsed;
            EmptySearchPanel.Visibility = Visibility.Collapsed;
            ArtworksGrid.Visibility = Visibility.Visible;
        }

        ArtworkCountText.Text = $"{displayedCount} 作品";

        if (ViewModel.Store.IsIndexingInBackground)
        {
            IndexingStatusPanel.Visibility = Visibility.Visible;
            IndexingStatusText.Text = $"AI検索インデックスを作成中 ({ViewModel.Store.IndexingCompleted}/{ViewModel.Store.IndexingTotal})";
        }
        else
        {
            IndexingStatusPanel.Visibility = Visibility.Collapsed;
        }
    }

    private void ArtworksGrid_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is ArtworkCardItem item)
        {
            ViewModel.Store.OpenArtwork(item.Id);
        }
    }

    private void Card_RightTapped(object sender, Microsoft.UI.Xaml.Input.RightTappedRoutedEventArgs e)
    {
        if (sender is not FrameworkElement fe || fe.Tag is not ArtworkCardItem card) return;
        var artwork = card.Artwork;

        var flyout = new MenuFlyout();

        var openItem = new MenuFlyoutItem { Text = "作品を開く", Icon = new FontIcon { Glyph = "\uE8A7" } };
        openItem.Click += (_, _) => ViewModel.Store.OpenArtwork(artwork.Id);
        flyout.Items.Add(openItem);

        var favItem = new MenuFlyoutItem
        {
            Text = artwork.IsFavorite ? "お気に入りから外す" : "お気に入りに追加",
            Icon = new FontIcon { Glyph = artwork.IsFavorite ? "\uE735" : "\uE734" }
        };
        favItem.Click += async (_, _) => await ViewModel.Store.ToggleFavoriteAsync(artwork.Id);
        flyout.Items.Add(favItem);

        var similarItem = new MenuFlyoutItem
        {
            Text = "似たイラストを探す",
            Icon = new FontIcon { Glyph = "\uE8B9" },
            IsEnabled = artwork.VisualAnalysis is not null
        };
        similarItem.Click += (_, _) => ViewModel.Store.FindSimilarArtworks(artwork.Id);
        flyout.Items.Add(similarItem);

        if (artwork.SourceLinks.Count > 0)
        {
            var linksSub = new MenuFlyoutSubItem
            {
                Text = "元リンクを開く",
                Icon = new FontIcon { Glyph = "\uE71B" }
            };
            foreach (var link in artwork.SourceLinks)
            {
                if (link.Url is { } uri)
                {
                    var sub = new MenuFlyoutItem { Text = $"{link.platformNameSafe()} ({link.UrlString})" };
                    sub.Click += async (_, _) => await Launcher.LaunchUriAsync(uri);
                    linksSub.Items.Add(sub);
                }
            }
            if (linksSub.Items.Count > 0)
            {
                flyout.Items.Add(linksSub);
            }
        }

        flyout.Items.Add(new MenuFlyoutSeparator());

        var addPagesItem = new MenuFlyoutItem
        {
            Text = "画像ページを追加...",
            Icon = new FontIcon { Glyph = "\uE710" }
        };
        addPagesItem.Click += (_, _) => RequestAddPagesToArtwork?.Invoke(artwork.Id);
        flyout.Items.Add(addPagesItem);

        flyout.Items.Add(new MenuFlyoutSeparator());

        var deleteItem = new MenuFlyoutItem
        {
            Text = "作品を削除",
            Icon = new FontIcon { Glyph = "\uE74D" }
        };
        deleteItem.Click += (_, _) => RequestDeleteArtwork?.Invoke(artwork);
        flyout.Items.Add(deleteItem);

        flyout.ShowAt(fe, e.GetPosition(fe));
    }

    private void MediaKindSegmented_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressMediaKindSelection || ViewModel is null) return;
        if (MediaKindSegmented.SelectedItem is not CommunityToolkit.WinUI.Controls.SegmentedItem item) return;
        ViewModel.MediaKindFilter = (item.Tag as string) switch
        {
            "illustration" => MediaKindFilter.Illustration,
            "manga" => MediaKindFilter.Manga,
            _ => MediaKindFilter.All
        };
    }

    private void ClearSimilarity_Click(object sender, RoutedEventArgs e) => ViewModel.Store.ClearSimilaritySearch();
    private void AddFromFiles_Click(object sender, RoutedEventArgs e) => RequestImportFromFiles?.Invoke();
    private void AddFromX_Click(object sender, RoutedEventArgs e) => RequestImportFromX?.Invoke();
    private void ClearSearch_Click(object sender, RoutedEventArgs e) => ViewModel.SearchText = string.Empty;

    private void Root_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            DropOverlay.Visibility = Visibility.Visible;
        }
    }

    private void Root_DragLeave(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
    }

    private async void Root_Drop(object sender, DragEventArgs e)
    {
        DropOverlay.Visibility = Visibility.Collapsed;
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;

        var items = await e.DataView.GetStorageItemsAsync();
        var rawPaths = items.Select(i => i.Path).Where(p => !string.IsNullOrEmpty(p)).ToList();
        var expanded = LibraryStorage.ExpandImagePaths(rawPaths);
        if (expanded.Count > 0)
        {
            FilesDropped?.Invoke(expanded);
        }
    }
}

internal static class SourceLinkUiExtensions
{
    public static string platformNameSafe(this SourceLink link) => link.PlatformName;
}
