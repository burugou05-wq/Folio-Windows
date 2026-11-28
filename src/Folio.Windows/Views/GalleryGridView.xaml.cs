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

    public event Action? RequestImportFromFiles;
    public event Action? RequestImportFromX;
    public event Action<IReadOnlyList<string>>? FilesDropped;
    public event Action<Guid>? RequestAddPagesToArtwork;
    public event Action<Artwork>? RequestDeleteArtwork;

    public GalleryGridView()
    {
        InitializeComponent();
    }

    public void Bind(MainViewModel viewModel)
    {
        ViewModel = viewModel;
        ViewModel.StoreUpdated += RefreshViewStates;
        RefreshViewStates();
    }

    public void RefreshViewStates()
    {
        if (ViewModel is null) return;

        var totalArtworks = ViewModel.Store.Artworks.Count;
        var displayedCount = ViewModel.DisplayedResults.Count;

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
            EmptySearchDescription.Text = ViewModel.SearchMode == SearchMode.Ai
                ? "AI検索のキーワードを変えるか、文字検索に切り替えてお試しください。"
                : "検索条件やフィルタを変更してお試しください。";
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
