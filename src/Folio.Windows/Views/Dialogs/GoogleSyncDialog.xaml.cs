using Folio.Core.Models;
using Folio.Storage;
using Folio.Windows.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.System;

namespace Folio.Windows.Views.Dialogs;

public sealed partial class GoogleSyncDialog : ContentDialog
{
    private readonly MainViewModel _vm;
    private bool _suppressEvents;

    public GoogleSyncDialog(MainViewModel vm)
    {
        InitializeComponent();
        _vm = vm;

        _suppressEvents = true;
        var defaults = LibraryStorage.BundledDefaultSyncConfig();
        bool usingBundled = defaults.IsConfigured &&
            _vm.AuthService.Config.ClientId == defaults.ClientId &&
            _vm.AuthService.Config.ClientSecret == defaults.ClientSecret;
        ClientIdBox.Text = usingBundled ? string.Empty : vm.AuthService.Config.ClientId;
        ClientSecretBox.Password = usingBundled ? string.Empty : vm.AuthService.Config.ClientSecret;
        AutoSyncToggle.IsOn = vm.AuthService.Config.AutoSyncEnabled;
        OAuthExpander.IsExpanded = !vm.AuthService.Config.IsConfigured;
        _suppressEvents = false;

        _vm.StoreUpdated += RefreshUi;
        Closed += (_, _) => _vm.StoreUpdated -= RefreshUi;
        RefreshUi();
    }

    private void RefreshUi()
    {
        bool signedIn = _vm.AuthService.IsSignedIn;
        bool syncing = _vm.IsSyncing;

        SignedInPanel.Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;
        SignedOutPanel.Visibility = signedIn ? Visibility.Collapsed : Visibility.Visible;

        if (signedIn)
        {
            AccountNameText.Text = _vm.AuthService.SignedInName ?? "Google アカウント";
            AccountEmailText.Text = _vm.AuthService.SignedInEmail ?? "サインイン済み";
        }

        SignInBtn.IsEnabled = !syncing && (_vm.AuthService.Config.IsConfigured || !string.IsNullOrWhiteSpace(ClientIdBox.Text));
        SignOutBtn.IsEnabled = !syncing;
        SwitchAccountBtn.IsEnabled = !syncing;
        IsPrimaryButtonEnabled = signedIn && !syncing;
        IsSecondaryButtonEnabled = _vm.Store.DriveRootFolderUrl is not null;

        var status = _vm.SyncStatus;
        switch (status.Kind)
        {
            case SyncStatusKind.Idle:
                SyncProgressPanel.Visibility = Visibility.Collapsed;
                SyncMessageText.Visibility = Visibility.Visible;
                SyncMessageText.Foreground = (Brush)Application.Current.Resources["TextFillColorSecondaryBrush"];
                SyncMessageText.Text = signedIn
                    ? "「今すぐ同期」またはツールバーの同期ボタンで最新化できます。"
                    : "サインインすると同期を開始できます。";
                break;

            case SyncStatusKind.Authenticating:
                SyncProgressPanel.Visibility = Visibility.Visible;
                SyncProgressText.Text = "ブラウザで Google 認証を完了してください...";
                SyncMessageText.Visibility = Visibility.Collapsed;
                break;

            case SyncStatusKind.Syncing:
                SyncProgressPanel.Visibility = Visibility.Visible;
                SyncProgressText.Text = status.Message ?? "同期しています...";
                SyncMessageText.Visibility = Visibility.Collapsed;
                break;

            case SyncStatusKind.Succeeded:
                SyncProgressPanel.Visibility = Visibility.Collapsed;
                SyncMessageText.Visibility = Visibility.Visible;
                SyncMessageText.Foreground = new SolidColorBrush(Microsoft.UI.ColorHelper.FromArgb(255, 16, 124, 16));
                SyncMessageText.Text = status.Summary?.SummaryText ?? "同期が完了しました";
                break;

            case SyncStatusKind.Error:
                SyncProgressPanel.Visibility = Visibility.Collapsed;
                SyncMessageText.Visibility = Visibility.Visible;
                SyncMessageText.Foreground = (Brush)Application.Current.Resources["SystemFillColorCriticalBrush"];
                SyncMessageText.Text = status.Message ?? "同期中にエラーが発生しました";
                break;
        }

        if (_vm.Store.LastSyncedAt is DateTimeOffset last)
        {
            LastSyncMetaText.Visibility = Visibility.Visible;
            LastSyncMetaText.Text = $"最終同期: {last.ToLocalTime():yyyy/MM/dd HH:mm}（同期済み作品 {_vm.Store.SyncState.SyncedArtworks.Count}件）";
        }
        else
        {
            LastSyncMetaText.Visibility = Visibility.Collapsed;
        }

        var defaults = LibraryStorage.BundledDefaultSyncConfig();
        bool usingBundled = defaults.IsConfigured &&
            _vm.AuthService.Config.ClientId == defaults.ClientId &&
            _vm.AuthService.Config.ClientSecret == defaults.ClientSecret;

        OAuthInfoText.Text = usingBundled
            ? "現在、組み込み済みの公式クライアント設定を使用中です（画面上には非表示）。独自の Google Cloud プロジェクトで上書きする場合のみ入力してください。"
            : "独自の Google Cloud プロジェクトのデスクトップアプリ用 OAuth Client ID（PKCE + ループバックリダイレクト）を使用する場合は以下に入力してください。";
        ClientIdBox.PlaceholderText = defaults.IsConfigured ? "組み込み済み（変更時のみ入力）" : "xxxx.apps.googleusercontent.com";
        ClientSecretBox.PlaceholderText = defaults.IsConfigured ? "組み込み済み（変更時のみ入力）" : "GOCSPX-...";

        RestoreDefaultOAuthBtn.Visibility = defaults.IsConfigured && !usingBundled
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private async Task ApplyOAuthConfigAsync()
    {
        var defaults = LibraryStorage.BundledDefaultSyncConfig();
        var enteredId = ClientIdBox.Text.Trim();
        var enteredSecret = ClientSecretBox.Password.Trim();

        if (string.IsNullOrEmpty(enteredId) && string.IsNullOrEmpty(enteredSecret) && defaults.IsConfigured)
        {
            await _vm.AuthService.UpdateConfigAsync(_vm.AuthService.Config with
            {
                ClientId = defaults.ClientId,
                ClientSecret = defaults.ClientSecret
            });
            return;
        }

        if (!string.IsNullOrEmpty(enteredId))
        {
            var updated = _vm.AuthService.Config with
            {
                ClientId = enteredId,
                ClientSecret = enteredSecret
            };
            await _vm.AuthService.UpdateConfigAsync(updated);
        }
    }

    private void ClientIdBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshUi();

    private async void OAuthField_LostFocus(object sender, RoutedEventArgs e)
    {
        if (!_suppressEvents) await ApplyOAuthConfigAsync();
    }

    private async void RestoreDefaultOAuth_Click(object sender, RoutedEventArgs e)
    {
        var defaults = LibraryStorage.BundledDefaultSyncConfig();
        _suppressEvents = true;
        ClientIdBox.Text = string.Empty;
        ClientSecretBox.Password = string.Empty;
        _suppressEvents = false;
        await _vm.AuthService.UpdateConfigAsync(_vm.AuthService.Config with
        {
            ClientId = defaults.ClientId,
            ClientSecret = defaults.ClientSecret
        });
        RefreshUi();
    }

    private async void AutoSyncToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressEvents) return;
        await _vm.AuthService.UpdateConfigAsync(_vm.AuthService.Config with { AutoSyncEnabled = AutoSyncToggle.IsOn });
    }

    private async void SignIn_Click(object sender, RoutedEventArgs e)
    {
        await ApplyOAuthConfigAsync();
        await _vm.Store.SignInToGoogleDriveAsync();
    }

    private async void SignOut_Click(object sender, RoutedEventArgs e)
    {
        await _vm.Store.SignOutFromGoogleDriveAsync();
    }

    private async void SwitchAccount_Click(object sender, RoutedEventArgs e)
    {
        await _vm.Store.SignOutFromGoogleDriveAsync();
        await ApplyOAuthConfigAsync();
        await _vm.Store.SignInToGoogleDriveAsync();
    }

    private async void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true; // keep dialog open to display live progress & summary
        await _vm.Store.SyncWithGoogleDriveAsync(userInitiated: true);
    }

    private async void ContentDialog_SecondaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        if (_vm.Store.DriveRootFolderUrl is { } url && Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            await Launcher.LaunchUriAsync(uri);
        }
    }
}
