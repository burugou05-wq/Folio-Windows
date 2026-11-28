using Folio.Windows.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace Folio.Windows.Controls;

public sealed class AsyncArtworkImage : Grid
{
    public static readonly DependencyProperty FilePathProperty = DependencyProperty.Register(
        nameof(FilePath),
        typeof(string),
        typeof(AsyncArtworkImage),
        new PropertyMetadata(null, OnSourceChanged));

    public static readonly DependencyProperty MaxPixelSizeProperty = DependencyProperty.Register(
        nameof(MaxPixelSize),
        typeof(int),
        typeof(AsyncArtworkImage),
        new PropertyMetadata(520, OnSourceChanged));

    public static readonly DependencyProperty StretchProperty = DependencyProperty.Register(
        nameof(Stretch),
        typeof(Stretch),
        typeof(AsyncArtworkImage),
        new PropertyMetadata(Stretch.UniformToFill, OnStretchChanged));

    public static readonly DependencyProperty FullResolutionProperty = DependencyProperty.Register(
        nameof(FullResolution),
        typeof(bool),
        typeof(AsyncArtworkImage),
        new PropertyMetadata(false, OnSourceChanged));

    private readonly Image _image;
    private readonly FontIcon _placeholderIcon;
    private CancellationTokenSource? _cts;
    private string? _loadedKey;

    public string? FilePath
    {
        get => (string?)GetValue(FilePathProperty);
        set => SetValue(FilePathProperty, value);
    }

    public int MaxPixelSize
    {
        get => (int)GetValue(MaxPixelSizeProperty);
        set => SetValue(MaxPixelSizeProperty, value);
    }

    public Stretch Stretch
    {
        get => (Stretch)GetValue(StretchProperty);
        set => SetValue(StretchProperty, value);
    }

    public bool FullResolution
    {
        get => (bool)GetValue(FullResolutionProperty);
        set => SetValue(FullResolutionProperty, value);
    }

    public AsyncArtworkImage()
    {
        _placeholderIcon = new FontIcon
        {
            Glyph = "\uE91B",
            FontSize = 22,
            Opacity = 0.35,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };

        _image = new Image
        {
            Stretch = Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };

        Children.Add(_placeholderIcon);
        Children.Add(_image);

        Unloaded += (_, _) =>
        {
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;
        };
    }

    private static void OnStretchChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AsyncArtworkImage ctrl && e.NewValue is Stretch s)
        {
            ctrl._image.Stretch = s;
        }
    }

    private static void OnSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AsyncArtworkImage ctrl)
        {
            _ = ctrl.ReloadAsync();
        }
    }

    private async Task ReloadAsync()
    {
        var path = FilePath;
        var maxPx = MaxPixelSize;
        var full = FullResolution;
        var key = $"{path}|{maxPx}|{full}";

        if (string.IsNullOrWhiteSpace(path))
        {
            _cts?.Cancel();
            _loadedKey = null;
            _image.Source = null;
            _placeholderIcon.Visibility = Visibility.Visible;
            return;
        }

        if (_loadedKey == key && _image.Source is not null)
        {
            return;
        }

        _cts?.Cancel();
        _cts?.Dispose();
        var cts = new CancellationTokenSource();
        _cts = cts;

        _image.Source = null;
        _placeholderIcon.Visibility = Visibility.Visible;

        try
        {
            var bmp = full
                ? await BitmapLoader.LoadFullBitmapAsync(path, 4096, cts.Token)
                : await BitmapLoader.LoadThumbnailBitmapAsync(path, maxPx, cts.Token);

            if (cts.Token.IsCancellationRequested) return;

            if (bmp is not null)
            {
                _image.Source = bmp;
                _placeholderIcon.Visibility = Visibility.Collapsed;
                _loadedKey = key;
            }
        }
        catch (OperationCanceledException) { }
        catch { }
    }
}
