using Folio.Core.Models;
using Folio.Windows.Helpers;
using Folio.Windows.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Folio.Windows.Views;

public sealed partial class SidebarView : UserControl
{
    private MainViewModel _vm = null!;
    public event Action? SyncSettingsRequested;
    public event Action? HelpRequested;

    public SidebarView()
    {
        InitializeComponent();
        Loaded += (_, _) => Rebuild();
        ActualThemeChanged += (_, _) => Rebuild();
    }

    public void Bind(MainViewModel vm)
    {
        _vm = vm;
        _vm.StoreUpdated += Rebuild;
        Rebuild();
    }

    public void Rebuild()
    {
        if (_vm is null) return;

        SectionsPanel.Children.Clear();
        var s = _vm.Store;
        var ui = _vm.UiSettings.Current;

        AddSection(
            "ライブラリ",
            ui.LibraryExpanded,
            expanded => { ui.LibraryExpanded = expanded; _vm.UiSettings.Save(); },
            [
                ("すべての作品", "\uE80A", s.Artworks.Count, SidebarFilter.All),
                ("お気に入り", "\uE734", s.FavoritesCount, SidebarFilter.Favorites),
                ("複数ページ作品", "\uE81E", s.MultiPageCount, SidebarFilter.MultiPage)
            ]);

        AddSection(
            "区分",
            ui.KindExpanded,
            expanded => { ui.KindExpanded = expanded; _vm.UiSettings.Save(); },
            [
                ("オリジナル", "\uE70F", s.OriginalCount, SidebarFilter.Original),
                ("二次創作", "\uE736", s.DerivativeCount, SidebarFilter.Derivative)
            ]);

        if (s.AllSeries.Count > 0)
        {
            AddSection(
                "元作品",
                ui.SeriesExpanded,
                expanded => { ui.SeriesExpanded = expanded; _vm.UiSettings.Save(); },
                s.AllSeries.Select(x => (x.Name, "\uE8F1", x.Count, SidebarFilter.Series(x.Name))));
        }

        if (s.AllCharacters.Count > 0)
        {
            AddSection(
                "キャラクター",
                ui.CharactersExpanded,
                expanded => { ui.CharactersExpanded = expanded; _vm.UiSettings.Save(); },
                s.AllCharacters.Select(x => (x.Name, "\uE77B", x.Count, SidebarFilter.Character(x.Name))));
        }

        if (s.AllArtists.Count > 0)
        {
            AddSection(
                "作者",
                ui.ArtistsExpanded,
                expanded => { ui.ArtistsExpanded = expanded; _vm.UiSettings.Save(); },
                s.AllArtists.Select(x => (x.Name, "\uE77B", x.Count, SidebarFilter.Artist(x.Name))));
        }

        if (s.AllTags.Count > 0)
        {
            AddSection(
                "タグ",
                ui.TagsExpanded,
                expanded => { ui.TagsExpanded = expanded; _vm.UiSettings.Save(); },
                s.AllTags.Select(x => (x.Name, "\uE8EC", x.Count, SidebarFilter.Tag(x.Name))));
        }

        // Bottom Google Drive status
        if (_vm.AuthService.IsSignedIn)
        {
            SyncStatusIcon.Glyph = "\uE73E";
            SyncStatusIcon.Foreground = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 16, 124, 16));
            SyncStatusSubtitle.Text = _vm.AuthService.SignedInEmail ?? "連携中";
        }
        else
        {
            SyncStatusIcon.Glyph = "\uE753";
            SyncStatusIcon.Foreground = ThemeBrushes.Get(this, "TextFillColorSecondaryBrush");
            SyncStatusSubtitle.Text = "未連携・クリックで設定";
        }
    }

    private void AddSection(
        string title,
        bool isExpanded,
        Action<bool> onExpandedChanged,
        IEnumerable<(string Title, string Glyph, int Count, SidebarFilter Filter)> rows)
    {
        var rowList = rows.ToList();
        var sectionStack = new StackPanel { Spacing = 2 };

        var itemsStack = new StackPanel
        {
            Spacing = 2,
            Visibility = isExpanded ? Visibility.Visible : Visibility.Collapsed
        };

        var chevron = new FontIcon
        {
            Glyph = isExpanded ? "\uE70D" : "\uE76C",
            FontSize = 10,
            Foreground = ThemeBrushes.Get(this, "TextFillColorSecondaryBrush")
        };

        var headerBtn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(8, 5, 8, 4),
            MinHeight = 26
        };

        var headerGrid = new Grid();
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var headerText = new TextBlock
        {
            Text = title,
            FontSize = 11,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = ThemeBrushes.Get(this, "TextFillColorSecondaryBrush"),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(headerText, 0);
        Grid.SetColumn(chevron, 1);
        headerGrid.Children.Add(headerText);
        headerGrid.Children.Add(chevron);
        headerBtn.Content = headerGrid;

        bool currentExpanded = isExpanded;
        headerBtn.Click += (_, _) =>
        {
            currentExpanded = !currentExpanded;
            itemsStack.Visibility = currentExpanded ? Visibility.Visible : Visibility.Collapsed;
            chevron.Glyph = currentExpanded ? "\uE70D" : "\uE76C";
            onExpandedChanged(currentExpanded);
        };

        sectionStack.Children.Add(headerBtn);

        foreach (var (rowTitle, glyph, count, filter) in rowList)
        {
            bool isSelected = _vm.Store.SelectedFilter == filter && _vm.Store.SelectedArtworkId is null && _vm.Store.SimilarityAnchorId is null;
            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(10, 6, 10, 6),
                MinHeight = 32,
                CornerRadius = new CornerRadius(5),
                BorderThickness = new Thickness(0),
                Background = isSelected
                    ? ThemeBrushes.Get(this, "SubtleFillColorTertiaryBrush")
                    : new SolidColorBrush(Microsoft.UI.Colors.Transparent)
            };

            var rowGrid = new Grid { ColumnSpacing = 9 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // Subtle Windows 11 NavigationView active accent indicator pill on the left
            var indicatorAndIcon = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center };
            indicatorAndIcon.Children.Add(new Border
            {
                Width = 3,
                Height = 14,
                CornerRadius = new CornerRadius(1.5),
                Background = isSelected
                    ? ThemeBrushes.Get(this, "AccentFillColorDefaultBrush")
                    : new SolidColorBrush(Microsoft.UI.Colors.Transparent)
            });
            indicatorAndIcon.Children.Add(new FontIcon
            {
                Glyph = glyph,
                FontSize = 14
            });
            Grid.SetColumn(indicatorAndIcon, 0);
            rowGrid.Children.Add(indicatorAndIcon);

            var label = new TextBlock
            {
                Text = rowTitle,
                FontSize = 13,
                FontWeight = isSelected ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(label, 1);
            rowGrid.Children.Add(label);

            if (count > 0)
            {
                var countText = new TextBlock
                {
                    Text = count.ToString(),
                    FontSize = 12,
                    Foreground = ThemeBrushes.Get(this, "TextFillColorSecondaryBrush"),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(countText, 2);
                rowGrid.Children.Add(countText);
            }

            btn.Content = rowGrid;
            var capturedFilter = filter;
            btn.Click += (_, _) => _vm.Store.NavigateToFilter(capturedFilter);
            itemsStack.Children.Add(btn);
        }

        sectionStack.Children.Add(itemsStack);
        SectionsPanel.Children.Add(sectionStack);
    }

    private void SyncStatusButton_Click(object sender, RoutedEventArgs e) => SyncSettingsRequested?.Invoke();
    private void HelpButton_Click(object sender, RoutedEventArgs e) => HelpRequested?.Invoke();
}
