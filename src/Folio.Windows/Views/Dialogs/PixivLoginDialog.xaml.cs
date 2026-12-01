using Folio.Core.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace Folio.Windows.Views.Dialogs;

public sealed partial class PixivLoginDialog : ContentDialog
{
    private static readonly Uri LoginUri = new("https://accounts.pixiv.net/login?return_to=https%3A%2F%2Fwww.pixiv.net%2F");

    private readonly PixivAuthService _authService;
    private bool _isSaving;
    private bool _isClosed;

    public bool DidSignIn { get; private set; }

    public PixivLoginDialog(PixivAuthService authService)
    {
        InitializeComponent();
        _authService = authService;
        Loaded += OnLoaded;
        Closed += (_, _) => _isClosed = true;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await LoginWebView.EnsureCoreWebView2Async();
            if (_isClosed) return;

            var core = LoginWebView.CoreWebView2;
            core.NavigationStarting += Core_NavigationStarting;
            core.NavigationCompleted += Core_NavigationCompleted;
            core.NewWindowRequested += Core_NewWindowRequested;

            if (!_authService.IsSignedIn)
            {
                try
                {
                    var existing = await core.CookieManager.GetCookiesAsync("https://www.pixiv.net");
                    foreach (var cookie in existing)
                    {
                        if (cookie.Domain.Contains("pixiv.net", StringComparison.OrdinalIgnoreCase))
                        {
                            core.CookieManager.DeleteCookie(cookie);
                        }
                    }
                }
                catch { }
            }

            core.Navigate(LoginUri.ToString());
        }
        catch (Exception ex)
        {
            LoadingRing.IsActive = false;
            ShowStatus($"内蔵ブラウザの初期化に失敗しました（下の PHPSESSID 直接入力をご利用ください）: {ex.Message}");
        }
    }

    private void Core_NavigationStarting(CoreWebView2 sender, CoreWebView2NavigationStartingEventArgs args)
    {
        LoadingRing.IsActive = true;
    }

    private void Core_NewWindowRequested(CoreWebView2 sender, CoreWebView2NewWindowRequestedEventArgs args)
    {
        args.Handled = true;
        if (!string.IsNullOrEmpty(args.Uri))
        {
            sender.Navigate(args.Uri);
        }
    }

    private async void Core_NavigationCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        LoadingRing.IsActive = false;
        if (_isClosed) return;

        if (Uri.TryCreate(sender.Source, UriKind.Absolute, out var currentUri))
        {
            var host = currentUri.Host.ToLowerInvariant();
            if (host is "www.pixiv.net" or "pixiv.net")
            {
                await CaptureCookiesAsync(autoDismissIfValid: true);
            }
        }
    }

    private async void ContentDialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        try
        {
            var ok = await CaptureCookiesAsync(autoDismissIfValid: false);
            if (!ok)
            {
                args.Cancel = true;
            }
        }
        finally
        {
            deferral.Complete();
        }
    }

    private async Task<bool> CaptureCookiesAsync(bool autoDismissIfValid)
    {
        if (_isSaving || _isClosed) return false;
        _isSaving = true;
        try
        {
            var core = LoginWebView.CoreWebView2;
            if (core is null)
            {
                if (!autoDismissIfValid)
                {
                    ShowStatus("ブラウザがまだ準備できていません。");
                }
                return false;
            }

            var cookies = await core.CookieManager.GetCookiesAsync("https://www.pixiv.net");
            var pairs = cookies.Select(c => new PixivCookiePair(c.Name, c.Value, c.Domain)).ToList();
            bool saved = await _authService.SaveFromCookiesAsync(pairs);
            if (saved)
            {
                DidSignIn = true;
                if (autoDismissIfValid && !_isClosed)
                {
                    Hide();
                }
                return true;
            }

            if (!autoDismissIfValid)
            {
                ShowStatus("ログイン済みの pixiv セッションがまだ確認できません。サインイン完了後にもう一度お試しください。");
            }
            return false;
        }
        catch (Exception ex)
        {
            ShowStatus($"セッションの保存に失敗しました: {ex.Message}");
            return false;
        }
        finally
        {
            _isSaving = false;
        }
    }

    private void ManualSessionBox_PasswordChanged(object sender, RoutedEventArgs e)
    {
        SaveManualBtn.IsEnabled = !_isSaving && !string.IsNullOrWhiteSpace(ManualSessionBox.Password);
    }

    private async void SaveManual_Click(object sender, RoutedEventArgs e)
    {
        var raw = ManualSessionBox.Password.Trim();
        if (string.IsNullOrEmpty(raw) || _isSaving) return;

        _isSaving = true;
        SaveManualBtn.IsEnabled = false;
        StatusText.Visibility = Visibility.Collapsed;
        try
        {
            bool ok = await _authService.SaveManualSessionIdAsync(raw);
            if (ok)
            {
                DidSignIn = true;
                Hide();
            }
            else
            {
                ShowStatus("有効な PHPSESSID を入力してください。");
            }
        }
        catch (Exception ex)
        {
            ShowStatus($"保存に失敗しました: {ex.Message}");
        }
        finally
        {
            _isSaving = false;
            SaveManualBtn.IsEnabled = !string.IsNullOrWhiteSpace(ManualSessionBox.Password);
        }
    }

    private void ShowStatus(string message)
    {
        StatusText.Text = message;
        StatusText.Visibility = Visibility.Visible;
    }
}
