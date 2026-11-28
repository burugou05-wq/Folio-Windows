using Folio.Core.Models;
using Folio.Core.Services;
using Folio.Windows.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;

namespace Folio.Windows.Views.Dialogs;

public sealed partial class XLinkImportDialog : ContentDialog
{
    private readonly MainViewModel _vm;
    private readonly XMediaDownloader _downloader = new();
    private CancellationTokenSource? _downloadCts;

    public bool DidQueueForEditor { get; private set; }

    public XLinkImportDialog(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        IsPrimaryButtonEnabled = false;
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(UrlInputBox.Text)) return;
        try
        {
            var view = Clipboard.GetContent();
            if (view.Contains(StandardDataFormats.Text))
            {
                var clip = await view.GetTextAsync();
                if (!string.IsNullOrWhiteSpace(clip) && XMediaDownloader.ContainsXUrl(clip))
                {
                    UrlInputBox.Text = clip.Trim();
                }
            }
        }
        catch { }
    }

    private async void PasteBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var view = Clipboard.GetContent();
            if (view.Contains(StandardDataFormats.Text))
            {
                UrlInputBox.Text = (await view.GetTextAsync()).Trim();
                ErrorText.Visibility = Visibility.Collapsed;
            }
        }
        catch { }
    }

    private void UrlInputBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        IsPrimaryButtonEnabled = _downloadCts is null && !string.IsNullOrWhiteSpace(UrlInputBox.Text);
    }

    private void QuickAddCheck_Changed(object sender, RoutedEventArgs e)
    {
        PrimaryButtonText = QuickAddCheck.IsChecked == true ? "ダウンロードしてすぐ追加" : "取得して次へ";
    }

    private async void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        var query = UrlInputBox.Text.Trim();
        if (string.IsNullOrEmpty(query))
        {
            args.Cancel = true;
            deferral.Complete();
            return;
        }

        _downloadCts?.Cancel();
        _downloadCts = new CancellationTokenSource();
        var ct = _downloadCts.Token;

        ErrorText.Visibility = Visibility.Collapsed;
        ProgressPanel.Visibility = Visibility.Visible;
        DownloadProgressBar.IsIndeterminate = true;
        ProgressStatusText.Text = "画像を取得しています...";
        IsPrimaryButtonEnabled = false;

        var progress = new Progress<XDownloadProgress>(p =>
        {
            ProgressStatusText.Text = p.Message;
            if (p.TotalImages > 0)
            {
                DownloadProgressBar.IsIndeterminate = false;
                DownloadProgressBar.Maximum = p.TotalImages;
                DownloadProgressBar.Value = p.CompletedImages;
            }
        });

        try
        {
            var result = await _downloader.DownloadAsync(query, progress, ct);
            if (ct.IsCancellationRequested)
            {
                XMediaDownloader.TryDeleteDirectory(result.StagingDirectory);
                args.Cancel = true;
                return;
            }

            if (QuickAddCheck.IsChecked == true)
            {
                try
                {
                    var links = result.SourceLink is not null ? new[] { result.SourceLink } : Array.Empty<SourceLink>();
                    var created = await _vm.Store.CreateArtworkAsync(
                        result.ImagePaths,
                        result.SuggestedTitle,
                        result.SuggestedArtist,
                        WorkKind.Original,
                        string.Empty,
                        [],
                        [],
                        links,
                        result.Note);
                    XMediaDownloader.TryDeleteDirectory(result.StagingDirectory);
                    _vm.Store.OpenArtwork(created.Id);
                }
                catch (Exception saveEx)
                {
                    XMediaDownloader.TryDeleteDirectory(result.StagingDirectory);
                    args.Cancel = true;
                    ErrorText.Text = $"作品の保存に失敗しました: {saveEx.Message}";
                    ErrorText.Visibility = Visibility.Visible;
                }
            }
            else
            {
                _vm.Store.QueueImportAfterXLinkDismiss(result);
                DidQueueForEditor = true;
            }
        }
        catch (OperationCanceledException)
        {
            args.Cancel = true;
        }
        catch (Exception ex)
        {
            args.Cancel = true;
            ErrorText.Text = ex.Message;
            ErrorText.Visibility = Visibility.Visible;
        }
        finally
        {
            _downloadCts = null;
            ProgressPanel.Visibility = Visibility.Collapsed;
            IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(UrlInputBox.Text);
            deferral.Complete();
        }
    }

    private void ContentDialog_CloseButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        _downloadCts?.Cancel();
        _downloadCts = null;
    }
}
