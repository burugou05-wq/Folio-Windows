using Folio.Core.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Folio.Windows.Helpers;

/// <summary>
/// Populates compact suggestion chip buttons for single-value inputs such as artist and source series.
/// </summary>
internal static class SuggestionButtonHelper
{
    public static void PopulateSingleValueButtons(
        Panel panel,
        IEnumerable<string> candidates,
        string? query,
        string? currentValue,
        Action<string> onSelect,
        int maxCount = 8)
    {
        panel.Children.Clear();
        string[]? exclude = string.IsNullOrWhiteSpace(currentValue) ? null : [currentValue.Trim()];
        var matches = SuggestionHelper.FilterSuggestions(candidates, query, exclude, maxCount);

        panel.Visibility = matches.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var candidate in matches)
        {
            var btn = new Button
            {
                Content = candidate,
                Padding = new Thickness(8, 2, 8, 2),
                FontSize = 11,
                MinHeight = 24
            };
            var captured = candidate;
            btn.Click += (_, _) => onSelect(captured);
            panel.Children.Add(btn);
        }
    }
}
