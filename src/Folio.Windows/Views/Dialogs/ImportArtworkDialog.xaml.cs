using Folio.Core.Models;
using Folio.Windows.Controls;
using Folio.Windows.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace Folio.Windows.Views.Dialogs;

public sealed partial class ImportArtworkDialog : ContentDialog
{
    private readonly MainViewModel _vm;
    private readonly List<string> _paths;
    private readonly List<string> _characters = [];
    private readonly List<string> _tags = [];
    private bool _importAsSingleArtwork = true;

    public ImportArtworkDialog(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        _paths = vm.Store.PendingImportPaths.ToList();

        WorkKindSegmented.SelectedIndex = 0;

        CharactersEditor.AllowItemClick = false;
        CharactersEditor.ItemAdded += c =>
        {
            if (!_characters.Contains(c, StringComparer.Ordinal)) _characters.Add(c);
            CharactersEditor.SetData(_characters, _vm.Store.AllCharacters.Select(x => x.Name).ToList());
        };
        CharactersEditor.ItemRemoved += c =>
        {
            _characters.Remove(c);
            CharactersEditor.SetData(_characters, _vm.Store.AllCharacters.Select(x => x.Name).ToList());
        };
        CharactersEditor.SetData(_characters, _vm.Store.AllCharacters.Select(x => x.Name).ToList());

        TagsEditor.AllowItemClick = false;
        TagsEditor.ItemAdded += t =>
        {
            if (!_tags.Contains(t, StringComparer.Ordinal)) _tags.Add(t);
            TagsEditor.SetData(_tags, _vm.Store.AllTags.Select(x => x.Name).ToList());
        };
        TagsEditor.ItemRemoved += t =>
        {
            _tags.Remove(t);
            TagsEditor.SetData(_tags, _vm.Store.AllTags.Select(x => x.Name).ToList());
        };
        TagsEditor.SetData(_tags, _vm.Store.AllTags.Select(x => x.Name).ToList());

        // Pre-populate from X link download or file selection
        if (!string.IsNullOrEmpty(_vm.Store.PendingImportTitle))
        {
            TitleBox.Text = _vm.Store.PendingImportTitle;
        }
        else if (_paths.Count > 0)
        {
            TitleBox.Text = Path.GetFileNameWithoutExtension(_paths[0]);
        }

        ArtistBox.Text = _vm.Store.PendingImportArtist;
        SourceUrlBox.Text = _vm.Store.PendingImportSourceUrl;
        SourceLabelBox.Text = _vm.Store.PendingImportSourceLabel;
        NoteBox.Text = _vm.Store.PendingImportNote;

        PopulateSuggestions();
        RefreshPageStrip();
    }

    private void PopulateSuggestions()
    {
        var artists = _vm.Store.AllArtists.Take(8).ToList();
        ArtistSuggestionsScroller.Visibility = artists.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var a in artists)
        {
            var btn = new Button { Content = a.Name, Padding = new Thickness(8, 2, 8, 2), FontSize = 11, MinHeight = 24 };
            var name = a.Name;
            btn.Click += (_, _) => ArtistBox.Text = name;
            ArtistSuggestionsPanel.Children.Add(btn);
        }

        var series = _vm.Store.AllSeries.Take(8).ToList();
        SeriesSuggestionsScroller.Visibility = series.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var s in series)
        {
            var btn = new Button { Content = s.Name, Padding = new Thickness(8, 2, 8, 2), FontSize = 11, MinHeight = 24 };
            var name = s.Name;
            btn.Click += (_, _) => SeriesBox.Text = name;
            SeriesSuggestionsPanel.Children.Add(btn);
        }
    }

    private void RefreshPageStrip()
    {
        ImagesCountText.Text = $"選択された画像 ({_paths.Count} 枚)";
        ImportModeRadio.Visibility = _paths.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        IsPrimaryButtonEnabled = _paths.Count > 0;
        UpdatePrimaryButtonLabel();

        PageStripPanel.Children.Clear();
        for (int i = 0; i < _paths.Count; i++)
        {
            int idx = i;
            var stack = new StackPanel { Spacing = 4 };

            var frame = new Border
            {
                Width = 78,
                Height = 96,
                CornerRadius = new CornerRadius(6),
                BorderBrush = (Brush)Application.Current.Resources["ControlStrokeColorDefaultBrush"],
                BorderThickness = new Thickness(1),
                Child = new Grid
                {
                    Children =
                    {
                        new AsyncArtworkImage { FilePath = _paths[idx], MaxPixelSize = 220, Stretch = Stretch.UniformToFill },
                        new Border
                        {
                            HorizontalAlignment = HorizontalAlignment.Left,
                            VerticalAlignment = VerticalAlignment.Top,
                            Margin = new Thickness(4),
                            Padding = new Thickness(5, 1, 5, 1),
                            CornerRadius = new CornerRadius(8),
                            Background = (Brush)Application.Current.Resources["AcrylicBackgroundFillColorDefaultBrush"],
                            Child = new TextBlock { Text = (idx + 1).ToString(), FontSize = 10, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold }
                        }
                    }
                }
            };
            stack.Children.Add(frame);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Spacing = 4 };
            var leftBtn = new Button { Content = new FontIcon { Glyph = "\uE76B", FontSize = 10 }, Padding = new Thickness(4), MinWidth = 0, MinHeight = 0, IsEnabled = idx > 0 };
            leftBtn.Click += (_, _) => MovePath(idx, -1);
            var delBtn = new Button { Content = new FontIcon { Glyph = "\uE711", FontSize = 10 }, Padding = new Thickness(4), MinWidth = 0, MinHeight = 0, IsEnabled = _paths.Count > 1 };
            delBtn.Click += (_, _) => { _paths.RemoveAt(idx); RefreshPageStrip(); };
            var rightBtn = new Button { Content = new FontIcon { Glyph = "\uE76C", FontSize = 10 }, Padding = new Thickness(4), MinWidth = 0, MinHeight = 0, IsEnabled = idx < _paths.Count - 1 };
            rightBtn.Click += (_, _) => MovePath(idx, 1);

            btns.Children.Add(leftBtn);
            btns.Children.Add(delBtn);
            btns.Children.Add(rightBtn);
            stack.Children.Add(btns);
            PageStripPanel.Children.Add(stack);
        }
    }

    private void MovePath(int index, int delta)
    {
        int target = index + delta;
        if (target < 0 || target >= _paths.Count) return;
        var item = _paths[index];
        _paths.RemoveAt(index);
        _paths.Insert(target, item);
        RefreshPageStrip();
    }

    private void ImportModeRadio_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _importAsSingleArtwork = ImportModeRadio.SelectedIndex != 1;
        TitlePanel.Visibility = (_importAsSingleArtwork || _paths.Count <= 1) ? Visibility.Visible : Visibility.Collapsed;
        NotePanel.Visibility = (_importAsSingleArtwork || _paths.Count <= 1) ? Visibility.Visible : Visibility.Collapsed;
        UpdatePrimaryButtonLabel();
    }

    private void UpdatePrimaryButtonLabel()
    {
        PrimaryButtonText = (_importAsSingleArtwork || _paths.Count <= 1)
            ? "作品を追加"
            : $"{_paths.Count} 件を追加";
    }

    private void WorkKindSegmented_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (WorkKindSegmented.SelectedItem is CommunityToolkit.WinUI.Controls.SegmentedItem item)
        {
            SeriesPanel.Visibility = string.Equals(item.Tag as string, "derivative", StringComparison.Ordinal)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    private async void PasteUrl_Click(object sender, RoutedEventArgs e)
    {
        var view = Clipboard.GetContent();
        if (view.Contains(StandardDataFormats.Text))
        {
            SourceUrlBox.Text = (await view.GetTextAsync()).Trim();
        }
    }

    private async void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            var kind = WorkKindSegmented.SelectedIndex == 1 ? WorkKind.Derivative : WorkKind.Original;
            var cleanedUrl = SourceUrlBox.Text.Trim();
            var label = SourceLabelBox.Text.Trim();
            List<SourceLink> links = string.IsNullOrEmpty(cleanedUrl)
                ? []
                : [new SourceLink(Guid.NewGuid(), cleanedUrl, string.IsNullOrEmpty(label) ? null : label)];

            if (_importAsSingleArtwork || _paths.Count <= 1)
            {
                var created = await _vm.Store.CreateArtworkAsync(
                    _paths,
                    TitleBox.Text,
                    ArtistBox.Text,
                    kind,
                    SeriesBox.Text,
                    _characters,
                    _tags,
                    links,
                    NoteBox.Text);
                _vm.Store.OpenArtwork(created.Id);
            }
            else
            {
                await _vm.Store.CreateIndividualArtworksAsync(
                    _paths,
                    ArtistBox.Text,
                    kind,
                    SeriesBox.Text,
                    _characters,
                    _tags,
                    links);
            }
            _vm.Store.ClearPendingImport();
        }
        catch (Exception ex)
        {
            args.Cancel = true;
            ErrorText.Text = $"登録に失敗しました: {ex.Message}";
            ErrorText.Visibility = Visibility.Visible;
        }
        finally
        {
            deferral.Complete();
        }
    }

    private void ContentDialog_CloseButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        _vm.Store.ClearPendingImport();
    }
}
