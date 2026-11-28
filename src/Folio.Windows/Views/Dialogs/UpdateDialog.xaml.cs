using System.ComponentModel;
using Folio.Core.Services;
using Folio.Windows.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Folio.Windows.Views.Dialogs;

public sealed partial class UpdateDialog : ContentDialog
{
    private readonly MainViewModel _vm;
    private bool _suppressAutoCheck;

    public UpdateDialog(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;

        _suppressAutoCheck = true;
        AutoCheckBox.IsOnSafe(vm.UiSettings.Current.AutoCheckUpdatesOnLaunch);
        _suppressAutoCheck = false;

        _vm.PropertyChanged += OnVmPropertyChanged;
        Closed += (_, _) => _vm.PropertyChanged -= OnVmPropertyChanged;
        RefreshUi();
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.UpdateStatus))
        {
            RefreshUi();
        }
    }

    private void RefreshUi()
    {
        var st = _vm.UpdateStatus;
        CurrentVersionText.Text = $"現在のバージョン: v{_vm.Updater.CurrentVersion} ({_vm.Updater.TargetArchitecture})";

        OpenGitHubLink.Visibility = st.Release is not null ? Visibility.Visible : Visibility.Collapsed;
        ReleaseNotesBox.Visibility = ViewVisibility(st.Release is not null && !string.IsNullOrWhiteSpace(st.Release.ReleaseNotes));
        if (st.Release is not null)
        {
            ReleaseNotesText.Text = st.Release.ReleaseNotes;
        }

        switch (st.Kind)
        {
            case UpdateStatusKind.Idle:
            case UpdateStatusKind.Checking:
                ProgressPanel.Visibility = Visibility.Visible;
                DownloadBar.IsIndeterminate = true;
                ProgressLabel.Text = "GitHub Releases で新しいバージョンを確認しています...";
                MessagePanel.Visibility = Visibility.Collapsed;
                IsPrimaryButtonEnabled = false;
                IsSecondaryButtonEnabled = false;
                break;

            case UpdateStatusKind.UpToDate:
                ProgressPanel.Visibility = Visibility.Collapsed;
                MessagePanel.Visibility = Visibility.Visible;
                HeadlineText.Text = "お使いの Folio は最新です";
                HeadlineText.Foreground = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 16, 124, 16));
                DetailText.Text = $"現在のバージョン（v{_vm.Updater.CurrentVersion}）は最新のリリースです。";
                IsPrimaryButtonEnabled = false;
                IsSecondaryButtonEnabled = true;
                break;

            case UpdateStatusKind.Available:
                ProgressPanel.Visibility = Visibility.Collapsed;
                MessagePanel.Visibility = Visibility.Visible;
                HeadlineText.Text = $"Folio v{st.Release?.Version} が利用可能です";
                HeadlineText.Foreground = (Brush)Application.Current.Resources["TextFillColorPrimaryBrush"];
                DetailText.Text = st.Release?.PackageFileName is { } pkg
                    ? $"パッケージ: {pkg}" + (st.Release.PackageSizeBytes is long sz ? $" ({sz / (1024.0 * 1024.0):F1} MB)" : "")
                    : "GitHub Releases ページから最新パッケージを取得できます。";
                IsPrimaryButtonEnabled = true;
                IsSecondaryButtonEnabled = true;
                break;

            case UpdateStatusKind.Downloading:
                ProgressPanel.Visibility = Visibility.Visible;
                MessagePanel.Visibility = Visibility.Collapsed;
                DownloadBar.IsIndeterminate = st.DownloadProgress <= 0;
                DownloadBar.Maximum = 1.0;
                DownloadBar.Value = st.DownloadProgress;
                ProgressLabel.Text = $"更新パッケージをダウンロードしています ({Math.Round(st.DownloadProgress * 100)}%)...";
                IsPrimaryButtonEnabled = false;
                IsSecondaryButtonEnabled = false;
                break;

            case UpdateStatusKind.Verifying:
            case UpdateStatusKind.Installing:
                ProgressPanel.Visibility = Visibility.Visible;
                MessagePanel.Visibility = Visibility.Collapsed;
                DownloadBar.IsIndeterminate = true;
                ProgressLabel.Text = "パッケージの検証および更新を適用しています...";
                IsPrimaryButtonEnabled = false;
                IsSecondaryButtonEnabled = false;
                break;

            case UpdateStatusKind.Error:
                ProgressPanel.Visibility = Visibility.Collapsed;
                MessagePanel.Visibility = Visibility.Visible;
                HeadlineText.Text = "アップデートを確認できませんでした";
                HeadlineText.Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
                DetailText.Text = st.ErrorMessage ?? "不明なエラー";
                IsPrimaryButtonEnabled = false;
                IsSecondaryButtonEnabled = true;
                break;
        }
    }

    private static Visibility ViewVisibility(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private void AutoCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressAutoCheck) return;
        _vm.UiSettings.Current.AutoCheckUpdatesOnLaunch = AutoCheckBox.IsChecked == true;
        _vm.UiSettings.Save();
    }

    private async void OpenGitHub_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.UpdateStatus.Release is { } rel)
        {
            await Launcher.LaunchUriAsync(rel.ReleaseUrl);
        }
    }

    private async void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        await _vm.DownloadAndInstallUpdateAsync();
    }

    private async void ContentDialog_SecondaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        await _vm.CheckForUpdatesAsync(userInitiated: true);
    }
}

internal static class CheckBoxExtensions
{
    public static void IsOnSafe(this CheckBox cb, bool value) => cb.IsChecked = value;
}
