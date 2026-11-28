using Folio.Core.Helpers;
using Folio.Windows.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Folio.Windows.Controls;

public sealed partial class ChipTokenEditor : UserControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title), typeof(string), typeof(ChipTokenEditor),
        new PropertyMetadata(string.Empty, (d, _) => ((ChipTokenEditor)d).RefreshHeader()));

    public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.Register(
        nameof(Placeholder), typeof(string), typeof(ChipTokenEditor),
        new PropertyMetadata(string.Empty, (d, _) => ((ChipTokenEditor)d).RefreshPlaceholder()));

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Placeholder
    {
        get => (string)GetValue(PlaceholderProperty);
        set => SetValue(PlaceholderProperty, value);
    }

    private IReadOnlyList<string> _items = [];
    private IReadOnlyList<string> _suggestions = [];

    public event Action<string>? ItemAdded;
    public event Action<string>? ItemRemoved;
    public event Action<string>? ItemClicked;

    public bool AllowItemClick { get; set; } = true;

    public ChipTokenEditor()
    {
        InitializeComponent();
    }

    public void SetData(IReadOnlyList<string> items, IReadOnlyList<string> suggestions)
    {
        _items = items;
        _suggestions = suggestions;
        RebuildChips();
        RebuildSuggestions();
    }

    private void RefreshHeader()
    {
        TitleText.Text = Title ?? string.Empty;
        TitleText.Visibility = string.IsNullOrWhiteSpace(Title) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RefreshPlaceholder()
    {
        InputBox.PlaceholderText = Placeholder ?? string.Empty;
    }

    private void RebuildChips()
    {
        ItemsPanel.Children.Clear();
        ItemsPanel.Visibility = _items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var item in _items)
        {
            var container = new Border
            {
                CornerRadius = new CornerRadius(4),
                Background = ThemeBrushes.Get(this, "SubtleFillColorSecondaryBrush"),
                BorderBrush = ThemeBrushes.Get(this, "ControlStrokeColorDefaultBrush"),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 3, 4, 3)
            };

            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            if (AllowItemClick)
            {
                var labelBtn = new HyperlinkButton
                {
                    Content = item,
                    Padding = new Thickness(0),
                    MinHeight = 0,
                    MinWidth = 0,
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center
                };
                ToolTipService.SetToolTip(labelBtn, $"「{item}」で絞り込む");
                var captured = item;
                labelBtn.Click += (_, _) => ItemClicked?.Invoke(captured);
                row.Children.Add(labelBtn);
            }
            else
            {
                row.Children.Add(new TextBlock
                {
                    Text = item,
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }

            var removeBtn = new Button
            {
                Content = new FontIcon { Glyph = "\uE711", FontSize = 10 },
                Padding = new Thickness(3),
                MinWidth = 0,
                MinHeight = 0,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTipService.SetToolTip(removeBtn, "削除");
            var capturedRemove = item;
            removeBtn.Click += (_, _) => ItemRemoved?.Invoke(capturedRemove);
            row.Children.Add(removeBtn);

            container.Child = row;
            ItemsPanel.Children.Add(container);
        }
    }

    private void RebuildSuggestions()
    {
        SuggestionsPanel.Children.Clear();
        var query = SuggestionHelper.ExtractActiveQuery(InputBox.Text);
        var available = SuggestionHelper.FilterSuggestions(_suggestions, query, _items, maxCount: 8);
        SuggestionsPanel.Visibility = available.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var s in available)
        {
            var btn = new Button
            {
                Content = $"+ {s}",
                Padding = new Thickness(8, 2, 8, 2),
                FontSize = 11,
                MinHeight = 24
            };
            var captured = s;
            btn.Click += (_, _) =>
            {
                InputBox.Text = SuggestionHelper.StripActiveQuery(InputBox.Text);
                ItemAdded?.Invoke(captured);
            };
            SuggestionsPanel.Children.Add(btn);
        }
    }

    private void InputBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        AddButton.IsEnabled = !string.IsNullOrWhiteSpace(InputBox.Text);
        RebuildSuggestions();
    }

    private void InputBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            CommitInput();
        }
    }

    private void AddButton_Click(object sender, RoutedEventArgs e)
    {
        CommitInput();
    }

    private void CommitInput()
    {
        var raw = InputBox.Text ?? string.Empty;
        var parts = raw.Split([',', '、'], StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim())
            .Where(p => !string.IsNullOrEmpty(p));

        foreach (var part in parts)
        {
            ItemAdded?.Invoke(part);
        }
        InputBox.Text = string.Empty;
    }
}
