using Folio.Core.Helpers;
using Folio.Core.Models;
using Folio.Storage;
using Folio.Windows.Controls;
using Folio.Windows.Helpers;
using Folio.Windows.ViewModels;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using Windows.UI.Core;

namespace Folio.Windows.Views;

public sealed partial class ArtworkDetailView : UserControl
{
    private MainViewModel _vm = null!;
    private Guid _boundArtworkId;
    private ViewerLayoutMode _layoutMode = ViewerLayoutMode.SinglePage;
    private int _currentPageIndex;
    private double _zoomScale = 1.0;
    private bool _isInspectorVisible = true;
    private bool _suppressEditorEvents;
    private bool _isArtistQueryActive;
    private bool _isSeriesQueryActive;
    private bool _isPanArmed;
    private bool _isPanning;
    private global::Windows.Foundation.Point _panStartPoint;
    private double _panStartHOffset;
    private double _panStartVOffset;
    private readonly ViewerGestureHelper.HorizontalSwipeAccumulator _horizontalSwipe = new();

    private readonly List<FrameworkElement> _verticalPageContainers = [];

    public event Action? RequestAddPages;
    public event Action<Artwork>? RequestDeleteArtwork;
    public event Action? RequestToggleFullScreen;
    public event Action? RequestDownloadAiModels;

    public ArtworkDetailView()
    {
        InitializeComponent();

        LayoutSegmented.SelectedIndex = 1;
        CanvasHost.AddHandler(
            UIElement.PointerWheelChangedEvent,
            new PointerEventHandler(Canvas_PointerWheelChanged),
            handledEventsToo: true);

        CharactersEditor.ItemAdded += async name =>
        {
            if (_boundArtworkId != Guid.Empty) await _vm.Store.AddCharacterAsync(name, _boundArtworkId);
        };
        CharactersEditor.ItemRemoved += async name =>
        {
            if (_boundArtworkId != Guid.Empty) await _vm.Store.RemoveCharacterAsync(name, _boundArtworkId);
        };
        CharactersEditor.ItemClicked += name =>
        {
            _vm.Store.NavigateToFilter(SidebarFilter.Character(name));
        };

        TagsEditor.ItemAdded += async tag =>
        {
            if (_boundArtworkId != Guid.Empty) await _vm.Store.AddTagAsync(tag, _boundArtworkId);
        };
        TagsEditor.ItemRemoved += async tag =>
        {
            if (_boundArtworkId != Guid.Empty) await _vm.Store.RemoveTagAsync(tag, _boundArtworkId);
        };
        TagsEditor.ItemClicked += tag =>
        {
            _vm.Store.NavigateToFilter(SidebarFilter.Tag(tag));
        };
    }

    public void Bind(MainViewModel vm)
    {
        _vm = vm;
        _layoutMode = _vm.UiSettings.Current.ViewerLayoutMode;
        _isInspectorVisible = _vm.UiSettings.Current.InspectorVisible;
        _suppressEditorEvents = true;
        LayoutSegmented.SelectedIndex = _layoutMode == ViewerLayoutMode.VerticalScroll ? 0 : 1;
        _suppressEditorEvents = false;
        UpdateInspectorVisibility();
        _vm.StoreUpdated += OnStoreUpdated;
        OnStoreUpdated();
    }

    public void HandleKeyAccelerator(VirtualKey key)
    {
        if (_vm.SelectedArtwork is not { } art) return;
        if (key == VirtualKey.Left && _layoutMode == ViewerLayoutMode.SinglePage && _currentPageIndex > 0)
        {
            JumpToPage(_currentPageIndex - 1);
        }
        else if (key == VirtualKey.Right && _layoutMode == ViewerLayoutMode.SinglePage && _currentPageIndex < art.Pages.Count - 1)
        {
            JumpToPage(_currentPageIndex + 1);
        }
    }

    public void ZoomIn() => SetZoom(_zoomScale + 0.25);
    public void ZoomOut() => SetZoom(_zoomScale - 0.25);
    public void ZoomReset() => SetZoom(1.0);

    public void ApplyFullScreenPresentation(bool isFullScreen)
    {
        FullScreenHeader.Visibility = isFullScreen ? Visibility.Visible : Visibility.Collapsed;
        BackToListButton.Visibility = isFullScreen ? Visibility.Collapsed : Visibility.Visible;
        InspectorToggleBtn.Visibility = isFullScreen ? Visibility.Collapsed : Visibility.Visible;
        FullScreenIcon.Glyph = isFullScreen ? "\uE73F" : "\uE740";
        ToolTipService.SetToolTip(FullScreenToggleBtn, isFullScreen ? "全画面表示を終了 (Esc)" : "全画面表示 (F11)");

        if (isFullScreen)
        {
            CanvasHost.Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 12, 12, 14));
            InspectorPane.Visibility = Visibility.Collapsed;
            InspectorColumn.Width = new GridLength(0);
        }
        else
        {
            CanvasHost.Background = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 16, 16, 20));
            UpdateInspectorVisibility();
        }
    }

    private void OnStoreUpdated()
    {
        if (_vm?.SelectedArtwork is not { } artwork)
        {
            _boundArtworkId = Guid.Empty;
            return;
        }

        bool isNewArtwork = _boundArtworkId != artwork.Id;
        if (isNewArtwork)
        {
            _boundArtworkId = artwork.Id;
            _currentPageIndex = 0;
            _zoomScale = 1.0;
            _isArtistQueryActive = false;
            _isSeriesQueryActive = false;
        }
        else if (_currentPageIndex >= artwork.Pages.Count)
        {
            _currentPageIndex = Math.Max(0, artwork.Pages.Count - 1);
        }

        ApplyFullScreenPresentation(_vm.IsFullScreen);
        PopulateInspector(artwork);
        RebuildCanvas(artwork, resetScroll: isNewArtwork);
        UpdateHud(artwork);
    }

    private void PopulateInspector(Artwork artwork)
    {
        _suppressEditorEvents = true;
        try
        {
            FsTitleText.Text = artwork.DisplayTitle;
            FsSubtitleText.Text = artwork.WorkKind == WorkKind.Derivative && !string.IsNullOrWhiteSpace(artwork.SourceSeries)
                ? $"{artwork.DisplayArtist}・{artwork.SourceSeries}"
                : artwork.DisplayArtist;

            FavoriteIcon.Glyph = artwork.IsFavorite ? "\uE735" : "\uE734";
            FavoriteIcon.Foreground = artwork.IsFavorite
                ? new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 229, 160, 13))
                : ThemeBrushes.Get(this, "TextFillColorPrimaryBrush");

            MediaKindBadgeText.Text = artwork.MediaKind.DisplayName();
            MediaKindBadge.Background = artwork.MediaKind == ArtworkMediaKind.Manga
                ? new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(40, 230, 126, 34))
                : ThemeBrushes.Get(this, "SubtleFillColorSecondaryBrush");

            KindBadgeText.Text = artwork.WorkKind.DisplayName();
            if (artwork.WorkKind == WorkKind.Derivative && !string.IsNullOrWhiteSpace(artwork.SourceSeries))
            {
                SeriesQuickLink.Content = artwork.SourceSeries;
                SeriesQuickLink.Visibility = Visibility.Visible;
            }
            else
            {
                SeriesQuickLink.Visibility = Visibility.Collapsed;
            }

            if (TitleBox.FocusState == FocusState.Unfocused) TitleBox.Text = artwork.Title;
            if (ArtistBox.FocusState == FocusState.Unfocused) ArtistBox.Text = artwork.Artist;
            if (SeriesBox.FocusState == FocusState.Unfocused) SeriesBox.Text = artwork.SourceSeries;
            if (NoteBox.FocusState == FocusState.Unfocused) NoteBox.Text = artwork.Note;

            FilterByArtistLink.Visibility = string.IsNullOrWhiteSpace(artwork.Artist) ? Visibility.Collapsed : Visibility.Visible;
            MediaKindSegmented.SelectedIndex = artwork.MediaKind == ArtworkMediaKind.Manga ? 1 : 0;
            WorkKindSegmented.SelectedIndex = artwork.WorkKind == WorkKind.Derivative ? 1 : 0;

            SourceSeriesPanel.Visibility = artwork.WorkKind == WorkKind.Derivative ? Visibility.Visible : Visibility.Collapsed;
            FilterBySeriesLink.Visibility = string.IsNullOrWhiteSpace(artwork.SourceSeries) ? Visibility.Collapsed : Visibility.Visible;

            if (ArtistBox.FocusState == FocusState.Unfocused) _isArtistQueryActive = false;
            if (SeriesBox.FocusState == FocusState.Unfocused) _isSeriesQueryActive = false;
            RebuildArtistSuggestions(artwork);
            RebuildSeriesSuggestions(artwork);

            CharactersEditor.SetData(artwork.Characters, _vm.Store.AllCharacters.Select(c => c.Name).ToList());
            TagsEditor.SetData(artwork.UserVisibleTags, _vm.Store.AllTags.Select(t => t.Name).ToList());

            RebuildSourceLinks(artwork);
            RebuildPagesList(artwork);
            RebuildAiSection(artwork);
        }
        finally
        {
            _suppressEditorEvents = false;
        }
    }

    private void RebuildSourceLinks(Artwork artwork)
    {
        SourceLinksPanel.Children.Clear();
        NoLinksText.Visibility = artwork.SourceLinks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var link in artwork.SourceLinks)
        {
            var grid = new Grid { ColumnSpacing = 4 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var openBtn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(8, 5, 8, 5)
            };
            var inner = new StackPanel { Spacing = 1 };
            inner.Children.Add(new TextBlock { Text = link.PlatformName, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            inner.Children.Add(new TextBlock
            {
                Text = link.UrlString,
                FontSize = 11,
                Foreground = ThemeBrushes.Get(this, "TextFillColorSecondaryBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxLines = 1
            });
            openBtn.Content = inner;
            var capturedUrl = link.Url;
            openBtn.Click += async (_, _) =>
            {
                if (capturedUrl is not null) await Launcher.LaunchUriAsync(capturedUrl);
            };
            Grid.SetColumn(openBtn, 0);
            grid.Children.Add(openBtn);

            var copyBtn = new Button
            {
                Content = new FontIcon { Glyph = "\uE8C8", FontSize = 12 },
                Padding = new Thickness(6),
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(copyBtn, "URLをコピー");
            var rawUrl = link.UrlString;
            copyBtn.Click += (_, _) =>
            {
                var dp = new DataPackage();
                dp.SetText(rawUrl);
                Clipboard.SetContent(dp);
            };
            Grid.SetColumn(copyBtn, 1);
            grid.Children.Add(copyBtn);

            var delBtn = new Button
            {
                Content = new FontIcon { Glyph = "\uE711", FontSize = 11 },
                Padding = new Thickness(6),
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(delBtn, "リンクを削除");
            var linkId = link.Id;
            delBtn.Click += async (_, _) => await _vm.Store.RemoveSourceLinkAsync(linkId, artwork.Id);
            Grid.SetColumn(delBtn, 2);
            grid.Children.Add(delBtn);

            SourceLinksPanel.Children.Add(grid);
        }
    }

    private void RebuildPagesList(Artwork artwork)
    {
        PagesHeaderText.Text = $"ページ ({artwork.Pages.Count} 枚)";
        PagesListPanel.Children.Clear();

        for (int i = 0; i < artwork.Pages.Count; i++)
        {
            var page = artwork.Pages[i];
            int idx = i;
            bool isCurrent = idx == _currentPageIndex;

            var rowBorder = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6),
                Background = isCurrent
                    ? ThemeBrushes.Get(this, "SubtleFillColorTertiaryBrush")
                    : ThemeBrushes.Get(this, "SubtleFillColorSecondaryBrush"),
                BorderBrush = isCurrent
                    ? ThemeBrushes.Get(this, "AccentFillColorDefaultBrush")
                    : ThemeBrushes.Get(this, "ControlStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(1)
            };

            var rowGrid = new Grid { ColumnSpacing = 8 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var thumbBorder = new Border
            {
                Width = 40,
                Height = 48,
                CornerRadius = new CornerRadius(4),
                Child = new AsyncArtworkImage
                {
                    FilePath = _vm.Storage.GetFilePath(page),
                    MaxPixelSize = 160,
                    Stretch = Stretch.UniformToFill
                }
            };
            Grid.SetColumn(thumbBorder, 0);
            rowGrid.Children.Add(thumbBorder);

            var metaStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            var titleLine = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
            titleLine.Children.Add(new TextBlock
            {
                Text = $"{idx + 1}ページ目",
                FontSize = 12,
                FontWeight = isCurrent ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal
            });
            if (idx == 0)
            {
                titleLine.Children.Add(new Border
                {
                    Padding = new Thickness(5, 1, 5, 1),
                    CornerRadius = new CornerRadius(3),
                    Background = ThemeBrushes.Get(this, "AccentFillColorDefaultBrush"),
                    Child = new TextBlock
                    {
                        Text = "表紙",
                        FontSize = 10,
                        Foreground = ThemeBrushes.Get(this, "TextOnAccentFillColorPrimaryBrush")
                    }
                });
            }
            metaStack.Children.Add(titleLine);

            if (page.PixelWidth > 0 && page.PixelHeight > 0)
            {
                metaStack.Children.Add(new TextBlock
                {
                    Text = $"{page.PixelWidth} × {page.PixelHeight}",
                    FontSize = 11,
                    Foreground = ThemeBrushes.Get(this, "TextFillColorSecondaryBrush")
                });
            }
            Grid.SetColumn(metaStack, 1);
            rowGrid.Children.Add(metaStack);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center };

            if (idx > 0)
            {
                var coverBtn = new Button
                {
                    Content = new FontIcon { Glyph = "\uE734", FontSize = 10 },
                    Padding = new Thickness(5),
                    MinWidth = 0,
                    MinHeight = 0
                };
                ToolTipService.SetToolTip(coverBtn, "表紙にする");
                var pageId = page.Id;
                coverBtn.Click += async (_, _) => await _vm.Store.SetCoverPageAsync(artwork.Id, pageId);
                btns.Children.Add(coverBtn);
            }

            var upBtn = new Button
            {
                Content = new FontIcon { Glyph = "\uE70E", FontSize = 10 },
                Padding = new Thickness(5),
                MinWidth = 0,
                MinHeight = 0,
                IsEnabled = idx > 0
            };
            upBtn.Click += async (_, _) => await _vm.Store.MovePageAsync(artwork.Id, idx, idx - 1);
            btns.Children.Add(upBtn);

            var downBtn = new Button
            {
                Content = new FontIcon { Glyph = "\uE70D", FontSize = 10 },
                Padding = new Thickness(5),
                MinWidth = 0,
                MinHeight = 0,
                IsEnabled = idx < artwork.Pages.Count - 1
            };
            downBtn.Click += async (_, _) => await _vm.Store.MovePageAsync(artwork.Id, idx, idx + 1);
            btns.Children.Add(downBtn);

            if (artwork.Pages.Count > 1)
            {
                var remBtn = new Button
                {
                    Content = new FontIcon { Glyph = "\uE74D", FontSize = 10 },
                    Padding = new Thickness(5),
                    MinWidth = 0,
                    MinHeight = 0
                };
                ToolTipService.SetToolTip(remBtn, "ページを削除");
                var pageId = page.Id;
                remBtn.Click += async (_, _) => await _vm.Store.RemovePageAsync(artwork.Id, pageId);
                btns.Children.Add(remBtn);
            }

            Grid.SetColumn(btns, 2);
            rowGrid.Children.Add(btns);

            rowBorder.Child = rowGrid;
            rowBorder.Tapped += (_, _) => JumpToPage(idx);
            PagesListPanel.Children.Add(rowBorder);
        }
    }

    private void RebuildAiSection(Artwork artwork)
    {
        ColorTagsPanel.Children.Clear();
        FindSimilarBtn.IsEnabled = artwork.VisualAnalysis is not null;

        if (artwork.VisualAnalysis is { } analysis)
        {
            foreach (var tag in analysis.ColorTags)
            {
                ColorTagsPanel.Children.Add(new Border
                {
                    Padding = new Thickness(7, 2, 7, 2),
                    CornerRadius = new CornerRadius(4),
                    Background = ThemeBrushes.Get(this, "SubtleFillColorSecondaryBrush"),
                    Child = new TextBlock { Text = tag, FontSize = 11 }
                });
            }

            AiLabelsText.Text = analysis.Labels.Count > 0
                ? "検出キーワード: " + string.Join(", ", analysis.Labels)
                : string.Empty;
            AiLabelsText.Visibility = string.IsNullOrEmpty(AiLabelsText.Text) ? Visibility.Collapsed : Visibility.Visible;

            AiStatusText.Text = _vm.VisualAnalyzer.IsSemanticModelReady
                ? $"推論エンジン: {_vm.VisualAnalyzer.ActiveExecutionProvider}"
                : "色調プロファイル解析済み（CLIPモデル未導入）";
            DownloadAiModelLink.Visibility = _vm.VisualAnalyzer.IsSemanticModelReady
                ? Visibility.Collapsed
                : Visibility.Visible;
        }
        else
        {
            AiLabelsText.Visibility = Visibility.Collapsed;
            AiStatusText.Text = "解析インデックスを作成中です...";
            DownloadAiModelLink.Visibility = Visibility.Collapsed;
        }
    }

    private void RebuildCanvas(Artwork artwork, bool resetScroll)
    {
        if (artwork.Pages.Count == 0)
        {
            VerticalScrollViewer.Visibility = Visibility.Collapsed;
            SinglePageScrollViewer.Visibility = Visibility.Collapsed;
            NoPagesPanel.Visibility = Visibility.Visible;
            return;
        }

        NoPagesPanel.Visibility = Visibility.Collapsed;
        if (_layoutMode == ViewerLayoutMode.VerticalScroll)
        {
            VerticalScrollViewer.Visibility = Visibility.Visible;
            SinglePageScrollViewer.Visibility = Visibility.Collapsed;
            BuildVerticalPages(artwork);
            if (resetScroll) VerticalScrollViewer.ChangeView(0, 0, null, disableAnimation: true);
        }
        else
        {
            VerticalScrollViewer.Visibility = Visibility.Collapsed;
            SinglePageScrollViewer.Visibility = Visibility.Visible;
            RenderSinglePage(artwork);
            if (resetScroll) SinglePageScrollViewer.ChangeView(0, 0, null, disableAnimation: true);
        }
    }

    private void BuildVerticalPages(Artwork artwork)
    {
        VerticalPagesPanel.Children.Clear();
        _verticalPageContainers.Clear();

        double viewportW = Math.Max(320, CanvasHost.ActualWidth - 64);
        double targetW = Math.Max(220, viewportW * _zoomScale);

        for (int i = 0; i < artwork.Pages.Count; i++)
        {
            var page = artwork.Pages[i];
            var stack = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };

            double pageW = page.PixelWidth > 0 && page.PixelHeight > 0
                ? Math.Min(targetW, Math.Max(page.PixelWidth * _zoomScale, 760 * _zoomScale))
                : targetW;
            double pageH = page.PixelWidth > 0 && page.PixelHeight > 0
                ? pageW * page.PixelHeight / page.PixelWidth
                : pageW * 1.25;

            var imgBorder = new Border
            {
                Width = pageW,
                Height = pageH,
                CornerRadius = new CornerRadius(6),
                Child = new AsyncArtworkImage
                {
                    FilePath = _vm.Storage.GetFilePath(page),
                    FullResolution = true,
                    Stretch = Stretch.Uniform
                }
            };
            stack.Children.Add(imgBorder);

            if (artwork.Pages.Count > 1)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = $"{i + 1} / {artwork.Pages.Count}",
                    FontSize = 11,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Foreground = ThemeBrushes.Get(this, "TextFillColorSecondaryBrush")
                });
            }

            _verticalPageContainers.Add(stack);
            VerticalPagesPanel.Children.Add(stack);
        }
    }

    private void RenderSinglePage(Artwork artwork)
    {
        if (artwork.Pages.Count == 0) return;
        int idx = Math.Clamp(_currentPageIndex, 0, artwork.Pages.Count - 1);
        var page = artwork.Pages[idx];

        double maxW = Math.Max(240, CanvasHost.ActualWidth - 112) * _zoomScale;
        double maxH = Math.Max(240, CanvasHost.ActualHeight - 140) * _zoomScale;

        double w = maxW;
        double h = maxH;
        if (page.PixelWidth > 0 && page.PixelHeight > 0)
        {
            double scale = Math.Min(maxW / page.PixelWidth, maxH / page.PixelHeight);
            w = page.PixelWidth * scale;
            h = page.PixelHeight * scale;
        }

        SinglePageImage.Width = w;
        SinglePageImage.Height = h;
        SinglePageImage.FilePath = _vm.Storage.GetFilePath(page);
    }

    private void UpdateHud(Artwork artwork)
    {
        bool multiPage = artwork.Pages.Count > 1;
        bool isSingle = _layoutMode == ViewerLayoutMode.SinglePage;

        PageNavGroup.Visibility = multiPage ? Visibility.Visible : Visibility.Collapsed;
        PageCounterText.Text = $"{_currentPageIndex + 1} / {artwork.Pages.Count}";
        PrevPageBtn.IsEnabled = _currentPageIndex > 0;
        NextPageBtn.IsEnabled = _currentPageIndex < artwork.Pages.Count - 1;
        ZoomResetBtn.Content = $"{Math.Round(_zoomScale * 100)}%";

        CanvasPageBadge.Visibility = multiPage ? Visibility.Visible : Visibility.Collapsed;
        CanvasPageBadgeText.Text = $"{_currentPageIndex + 1} / {artwork.Pages.Count}";

        SidePrevBtn.Visibility = (multiPage && isSingle && _currentPageIndex > 0)
            ? Visibility.Visible
            : Visibility.Collapsed;
        SideNextBtn.Visibility = (multiPage && isSingle && _currentPageIndex < artwork.Pages.Count - 1)
            ? Visibility.Visible
            : Visibility.Collapsed;

        PageDotsPanel.Children.Clear();
        if (multiPage && isSingle && artwork.Pages.Count <= 12)
        {
            PageDotsPanel.Visibility = Visibility.Visible;
            for (int i = 0; i < artwork.Pages.Count; i++)
            {
                int target = i;
                bool active = i == _currentPageIndex;
                var dot = new Button
                {
                    Width = active ? 10 : 7,
                    Height = active ? 10 : 7,
                    Padding = new Thickness(0),
                    MinWidth = 0,
                    MinHeight = 0,
                    CornerRadius = new CornerRadius(5),
                    BorderThickness = new Thickness(0),
                    Background = active
                        ? ThemeBrushes.Get(this, "AccentFillColorDefaultBrush")
                        : ThemeBrushes.Get(this, "TextFillColorTertiaryBrush")
                };
                ToolTipService.SetToolTip(dot, $"{target + 1}ページ目へ");
                dot.Click += (_, _) => JumpToPage(target);
                PageDotsPanel.Children.Add(dot);
            }
        }
        else
        {
            PageDotsPanel.Visibility = Visibility.Collapsed;
        }
    }

    private void Stage_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        SetZoom(_zoomScale > 1.15 ? 1.0 : 2.0, preserveCenter: true);
        e.Handled = true;
    }

    private void Stage_ManipulationDelta(object sender, ManipulationDeltaRoutedEventArgs e)
    {
        if (Math.Abs(e.Delta.Scale - 1.0f) > 0.002f)
        {
            SetZoom(_zoomScale * e.Delta.Scale, preserveCenter: true);
            e.Handled = true;
        }
    }

    private void SinglePageScrollViewer_PointerPressed(object sender, PointerRoutedEventArgs e) =>
        HandleScrollViewerPointerPressed(SinglePageScrollViewer, e);

    private void SinglePageScrollViewer_PointerMoved(object sender, PointerRoutedEventArgs e) =>
        HandleScrollViewerPointerMoved(SinglePageScrollViewer, e);

    private void SinglePageScrollViewer_PointerReleased(object sender, PointerRoutedEventArgs e) =>
        HandleScrollViewerPointerReleased(SinglePageScrollViewer, e);

    private void VerticalScrollViewer_PointerPressed(object sender, PointerRoutedEventArgs e) =>
        HandleScrollViewerPointerPressed(VerticalScrollViewer, e);

    private void VerticalScrollViewer_PointerMoved(object sender, PointerRoutedEventArgs e) =>
        HandleScrollViewerPointerMoved(VerticalScrollViewer, e);

    private void VerticalScrollViewer_PointerReleased(object sender, PointerRoutedEventArgs e) =>
        HandleScrollViewerPointerReleased(VerticalScrollViewer, e);

    private void HandleScrollViewerPointerPressed(ScrollViewer sv, PointerRoutedEventArgs e)
    {
        if (_zoomScale <= 1.02) return;
        var ptr = e.GetCurrentPoint(sv);
        if (!ptr.Properties.IsLeftButtonPressed) return;
        _isPanArmed = true;
        _isPanning = false;
        _panStartPoint = ptr.Position;
        _panStartHOffset = sv.HorizontalOffset;
        _panStartVOffset = sv.VerticalOffset;
    }

    private void HandleScrollViewerPointerMoved(ScrollViewer sv, PointerRoutedEventArgs e)
    {
        if (!_isPanArmed && !_isPanning) return;
        var pos = e.GetCurrentPoint(sv).Position;
        double dx = pos.X - _panStartPoint.X;
        double dy = pos.Y - _panStartPoint.Y;
        if (_isPanArmed && (Math.Abs(dx) > 4 || Math.Abs(dy) > 4))
        {
            _isPanArmed = false;
            _isPanning = true;
            sv.CapturePointer(e.Pointer);
        }
        if (_isPanning)
        {
            sv.ChangeView(_panStartHOffset - dx, _panStartVOffset - dy, null, disableAnimation: true);
        }
    }

    private void HandleScrollViewerPointerReleased(ScrollViewer sv, PointerRoutedEventArgs e)
    {
        _isPanArmed = false;
        if (!_isPanning) return;
        _isPanning = false;
        try { sv.ReleasePointerCapture(e.Pointer); } catch { }
    }

    private void JumpToPage(int index)
    {
        if (_vm.SelectedArtwork is not { } artwork || artwork.Pages.Count == 0) return;
        _currentPageIndex = Math.Clamp(index, 0, artwork.Pages.Count - 1);
        _horizontalSwipe.Reset();
        UpdateHud(artwork);
        RebuildPagesList(artwork);

        if (_layoutMode == ViewerLayoutMode.SinglePage)
        {
            RenderSinglePage(artwork);
            SinglePageScrollViewer.ChangeView(0, 0, null, disableAnimation: true);
        }
        else if (_currentPageIndex < _verticalPageContainers.Count)
        {
            _verticalPageContainers[_currentPageIndex].StartBringIntoView(new BringIntoViewOptions
            {
                AnimationDesired = true,
                VerticalAlignmentRatio = 0.05
            });
        }
    }

    private void SetZoom(double newScale, bool preserveCenter = false)
    {
        double clamped = Math.Clamp(newScale, ViewerGestureHelper.MinZoomScale, ViewerGestureHelper.MaxZoomScale);
        if (Math.Abs(clamped - _zoomScale) < 0.0001) return;

        ScrollViewer activeScroller = _layoutMode == ViewerLayoutMode.SinglePage ? SinglePageScrollViewer : VerticalScrollViewer;
        double hRatio = 0.5;
        double vRatio = 0.5;
        if (preserveCenter && activeScroller.ExtentWidth > 0 && activeScroller.ExtentHeight > 0)
        {
            hRatio = (activeScroller.HorizontalOffset + activeScroller.ViewportWidth / 2.0) / activeScroller.ExtentWidth;
            vRatio = (activeScroller.VerticalOffset + activeScroller.ViewportHeight / 2.0) / activeScroller.ExtentHeight;
        }

        _zoomScale = clamped;
        if (_vm.SelectedArtwork is { } artwork)
        {
            UpdateHud(artwork);
            RebuildCanvas(artwork, resetScroll: false);
            if (preserveCenter)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (activeScroller.ExtentWidth > activeScroller.ViewportWidth || activeScroller.ExtentHeight > activeScroller.ViewportHeight)
                    {
                        double targetH = Math.Max(0, hRatio * activeScroller.ExtentWidth - activeScroller.ViewportWidth / 2.0);
                        double targetV = Math.Max(0, vRatio * activeScroller.ExtentHeight - activeScroller.ViewportHeight / 2.0);
                        activeScroller.ChangeView(targetH, targetV, null, disableAnimation: true);
                    }
                });
            }
        }
    }

    private void UpdateInspectorVisibility()
    {
        if (_vm.IsFullScreen) return;
        InspectorPane.Visibility = _isInspectorVisible ? Visibility.Visible : Visibility.Collapsed;
        InspectorColumn.Width = _isInspectorVisible ? new GridLength(336) : new GridLength(0);
    }

    // MARK: - Event Handlers

    private void CanvasHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_vm?.SelectedArtwork is { } artwork)
        {
            RebuildCanvas(artwork, resetScroll: false);
        }
    }

    private void VerticalScrollViewer_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_layoutMode != ViewerLayoutMode.VerticalScroll || _zoomScale > 1.05 || _verticalPageContainers.Count == 0) return;
        double offset = VerticalScrollViewer.VerticalOffset;
        double acc = 24;
        for (int i = 0; i < _verticalPageContainers.Count; i++)
        {
            double h = _verticalPageContainers[i].ActualHeight + 16;
            if (offset < acc + h * 0.65)
            {
                if (_currentPageIndex != i && _vm?.SelectedArtwork is { } art)
                {
                    _currentPageIndex = i;
                    UpdateHud(art);
                    RebuildPagesList(art);
                }
                break;
            }
            acc += h;
        }
    }

    private void Canvas_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var props = e.GetCurrentPoint(CanvasHost).Properties;
        int delta = props.MouseWheelDelta;
        if (delta == 0) return;

        bool ctrl = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control) ||
            InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);

        // Precision touchpad pinch-to-zoom arrives as Ctrl + vertical wheel with fine deltas
        if (ctrl && !props.IsHorizontalMouseWheel)
        {
            double nextScale = ViewerGestureHelper.ComputeWheelZoomScale(_zoomScale, delta);
            SetZoom(nextScale, preserveCenter: true);
            e.Handled = true;
            return;
        }

        // Precision touchpad 2-finger horizontal swipe flips pages when fit at 100% in SinglePage mode
        if (props.IsHorizontalMouseWheel &&
            _layoutMode == ViewerLayoutMode.SinglePage &&
            _zoomScale <= 1.02 &&
            _vm?.SelectedArtwork is { Pages.Count: > 1 })
        {
            int step = _horizontalSwipe.Feed(delta, Environment.TickCount64);
            if (step != 0)
            {
                JumpToPage(_currentPageIndex + step);
            }
            e.Handled = true;
        }
    }

    private void BackToList_Click(object sender, RoutedEventArgs e) => _vm.Store.CloseArtwork();

    private void LayoutSegmented_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEditorEvents || _vm is null || LayoutSegmented.SelectedItem is not CommunityToolkit.WinUI.Controls.SegmentedItem item) return;
        _layoutMode = string.Equals(item.Tag as string, "single", StringComparison.Ordinal)
            ? ViewerLayoutMode.SinglePage
            : ViewerLayoutMode.VerticalScroll;
        _vm.UiSettings.Current.ViewerLayoutMode = _layoutMode;
        _vm.UiSettings.Save();
        if (_vm.SelectedArtwork is { } art)
        {
            UpdateHud(art);
            RebuildCanvas(art, resetScroll: false);
        }
    }

    private void PrevPage_Click(object sender, RoutedEventArgs e) => JumpToPage(_currentPageIndex - 1);
    private void NextPage_Click(object sender, RoutedEventArgs e) => JumpToPage(_currentPageIndex + 1);
    private void ZoomOut_Click(object sender, RoutedEventArgs e) => ZoomOut();
    private void ZoomIn_Click(object sender, RoutedEventArgs e) => ZoomIn();
    private void ZoomReset_Click(object sender, RoutedEventArgs e) => ZoomReset();

    private void ZoomFit_Click(object sender, RoutedEventArgs e)
    {
        _zoomScale = 1.0;
        if (_layoutMode != ViewerLayoutMode.SinglePage)
        {
            LayoutSegmented.SelectedIndex = 1;
        }
        else if (_vm.SelectedArtwork is { } art)
        {
            UpdateHud(art);
            RebuildCanvas(art, resetScroll: false);
        }
    }

    private void ToggleInspector_Click(object sender, RoutedEventArgs e)
    {
        _isInspectorVisible = !_isInspectorVisible;
        _vm.UiSettings.Current.InspectorVisible = _isInspectorVisible;
        _vm.UiSettings.Save();
        UpdateInspectorVisibility();
    }

    private void ToggleFullScreen_Click(object sender, RoutedEventArgs e) => RequestToggleFullScreen?.Invoke();

    private async void FavoriteBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.SelectedArtwork is { } art) await _vm.Store.ToggleFavoriteAsync(art.Id);
    }

    private void DeleteBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.SelectedArtwork is { } art) RequestDeleteArtwork?.Invoke(art);
    }

    private async void TitleBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_suppressEditorEvents || _vm.SelectedArtwork is not { } art) return;
        if (art.Title != TitleBox.Text) await _vm.Store.UpdateArtworkAsync(art with { Title = TitleBox.Text });
    }

    private void RebuildArtistSuggestions(Artwork artwork)
    {
        SuggestionButtonHelper.PopulateSingleValueButtons(
            ArtistSuggestionsPanel,
            _vm.Store.AllArtists.Select(a => a.Name),
            query: _isArtistQueryActive ? ArtistBox.Text : null,
            currentValue: artwork.Artist,
            onSelect: async captured =>
            {
                _isArtistQueryActive = false;
                if (_vm.SelectedArtwork is { } cur)
                {
                    _suppressEditorEvents = true;
                    ArtistBox.Text = captured;
                    _suppressEditorEvents = false;
                    await _vm.Store.UpdateArtworkAsync(cur with { Artist = captured });
                }
            });
    }

    private void RebuildSeriesSuggestions(Artwork artwork)
    {
        SuggestionButtonHelper.PopulateSingleValueButtons(
            SeriesSuggestionsPanel,
            _vm.Store.AllSeries.Select(s => s.Name),
            query: _isSeriesQueryActive ? SeriesBox.Text : null,
            currentValue: artwork.SourceSeries,
            onSelect: async captured =>
            {
                _isSeriesQueryActive = false;
                if (_vm.SelectedArtwork is { } cur)
                {
                    _suppressEditorEvents = true;
                    SeriesBox.Text = captured;
                    _suppressEditorEvents = false;
                    await _vm.Store.UpdateArtworkAsync(cur with { SourceSeries = captured });
                }
            });
    }

    private void ArtistBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressEditorEvents || _vm?.SelectedArtwork is not { } art) return;
        _isArtistQueryActive = true;
        RebuildArtistSuggestions(art);
    }

    private async void ArtistBox_LostFocus(object sender, RoutedEventArgs e)
    {
        _isArtistQueryActive = false;
        if (_suppressEditorEvents || _vm.SelectedArtwork is not { } art) return;
        if (art.Artist != ArtistBox.Text)
            await _vm.Store.UpdateArtworkAsync(art with { Artist = ArtistBox.Text });
        else
            RebuildArtistSuggestions(art);
    }

    private void SeriesBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressEditorEvents || _vm?.SelectedArtwork is not { } art) return;
        _isSeriesQueryActive = true;
        RebuildSeriesSuggestions(art);
    }

    private async void SeriesBox_LostFocus(object sender, RoutedEventArgs e)
    {
        _isSeriesQueryActive = false;
        if (_suppressEditorEvents || _vm.SelectedArtwork is not { } art) return;
        if (art.SourceSeries != SeriesBox.Text)
            await _vm.Store.UpdateArtworkAsync(art with { SourceSeries = SeriesBox.Text });
        else
            RebuildSeriesSuggestions(art);
    }

    private async void NoteBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_suppressEditorEvents || _vm.SelectedArtwork is not { } art) return;
        if (art.Note != NoteBox.Text) await _vm.Store.UpdateArtworkAsync(art with { Note = NoteBox.Text });
    }

    private async void MediaKindSegmented_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEditorEvents || _vm?.SelectedArtwork is not { } art) return;
        if (MediaKindSegmented.SelectedItem is not CommunityToolkit.WinUI.Controls.SegmentedItem item) return;
        var kind = string.Equals(item.Tag as string, "manga", StringComparison.Ordinal)
            ? ArtworkMediaKind.Manga
            : ArtworkMediaKind.Illustration;
        if (art.MediaKind != kind)
        {
            await _vm.Store.SetMediaKindAsync(kind, art.Id);
        }
    }

    private async void WorkKindSegmented_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressEditorEvents || _vm?.SelectedArtwork is not { } art) return;
        if (WorkKindSegmented.SelectedItem is not CommunityToolkit.WinUI.Controls.SegmentedItem item) return;
        var kind = string.Equals(item.Tag as string, "derivative", StringComparison.Ordinal)
            ? WorkKind.Derivative
            : WorkKind.Original;
        if (art.WorkKind != kind)
        {
            await _vm.Store.UpdateArtworkAsync(art with { WorkKind = kind });
        }
    }

    private void FilterByArtist_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.SelectedArtwork is { } art && !string.IsNullOrWhiteSpace(art.Artist))
            _vm.Store.NavigateToFilter(SidebarFilter.Artist(art.Artist));
    }

    private void FilterBySeries_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.SelectedArtwork is { } art && !string.IsNullOrWhiteSpace(art.SourceSeries))
            _vm.Store.NavigateToFilter(SidebarFilter.Series(art.SourceSeries));
    }

    private void NewLinkUrlBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        AddLinkBtn.IsEnabled = !string.IsNullOrWhiteSpace(NewLinkUrlBox.Text);
    }

    private void NewLink_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && !string.IsNullOrWhiteSpace(NewLinkUrlBox.Text))
        {
            e.Handled = true;
            CommitNewLink();
        }
    }

    private void AddLinkBtn_Click(object sender, RoutedEventArgs e) => CommitNewLink();

    private async void CommitNewLink()
    {
        if (_vm.SelectedArtwork is not { } art) return;
        var url = NewLinkUrlBox.Text.Trim();
        if (string.IsNullOrEmpty(url)) return;
        var label = NewLinkLabelBox.Text.Trim();
        await _vm.Store.AddSourceLinkAsync(new SourceLink(Guid.NewGuid(), url, string.IsNullOrEmpty(label) ? null : label), art.Id);
        NewLinkUrlBox.Text = string.Empty;
        NewLinkLabelBox.Text = string.Empty;
    }

    private async void PasteLink_Click(object sender, RoutedEventArgs e)
    {
        var view = Clipboard.GetContent();
        if (view.Contains(StandardDataFormats.Text))
        {
            var text = await view.GetTextAsync();
            NewLinkUrlBox.Text = text.Trim();
        }
    }

    private void AddPagesBtn_Click(object sender, RoutedEventArgs e) => RequestAddPages?.Invoke();

    private void FindSimilarBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.SelectedArtwork is { } art) _vm.Store.FindSimilarArtworks(art.Id);
    }

    private void DownloadAiModel_Click(object sender, RoutedEventArgs e) => RequestDownloadAiModels?.Invoke();

    private void Canvas_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            AppendDropOverlay.Visibility = Visibility.Visible;
        }
    }

    private void Canvas_DragLeave(object sender, DragEventArgs e) => AppendDropOverlay.Visibility = Visibility.Collapsed;

    private async void Canvas_Drop(object sender, DragEventArgs e)
    {
        AppendDropOverlay.Visibility = Visibility.Collapsed;
        if (_vm.SelectedArtwork is not { } art || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;

        var items = await e.DataView.GetStorageItemsAsync();
        var expanded = LibraryStorage.ExpandImagePaths(items.Select(i => i.Path));
        if (expanded.Count > 0)
        {
            await _vm.Store.AppendPagesAsync(expanded, art.Id);
        }
    }
}
