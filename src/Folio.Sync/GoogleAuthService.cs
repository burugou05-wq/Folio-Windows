using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Folio.Core.Interfaces;
using Folio.Core.Models;

namespace Folio.Sync;

public sealed class GoogleAuthException : Exception
{
    public GoogleAuthException(string message, Exception? inner = null) : base(message, inner) { }
}

public sealed class GoogleAuthService : IGoogleAuthService
{
    public const string DriveFileScope = "https://www.googleapis.com/auth/drive.file";
    private static readonly string RequestedScopes = string.Join(" ",
        DriveFileScope,
        "https://www.googleapis.com/auth/userinfo.email",
        "https://www.googleapis.com/auth/userinfo.profile");

    private readonly ILibraryStorage _storage;
    private readonly HttpClient _http;
    private GoogleSyncConfig _config;
    private GoogleAuthTokens? _tokens;

    public event Action? StateChanged;

    public GoogleAuthService(ILibraryStorage storage, HttpClient? httpClient = null)
    {
        _storage = storage;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        _config = storage.LoadSyncConfig();
        _tokens = storage.LoadAuthTokens();
    }

    public GoogleAuthTokens? Tokens => _tokens;
    public bool IsAuthenticating { get; private set; }
    public bool IsSignedIn => _tokens is not null;
    public string? SignedInEmail => _tokens?.UserEmail;
    public string? SignedInName => _tokens?.UserName;

    public GoogleSyncConfig Config => _config;

    public async Task UpdateConfigAsync(GoogleSyncConfig config, CancellationToken ct = default)
    {
        _config = config with
        {
            ClientId = config.ClientId.Trim(),
            ClientSecret = config.ClientSecret.Trim()
        };
        await _storage.SaveSyncConfigAsync(_config, ct);
        StateChanged?.Invoke();
    }

    public void SignOut()
    {
        var tokenToRevoke = _tokens?.RefreshToken ?? _tokens?.AccessToken;
        _tokens = null;
        _storage.ClearAuthTokens();
        StateChanged?.Invoke();

        if (!string.IsNullOrWhiteSpace(tokenToRevoke))
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    using var content = new FormUrlEncodedContent([new KeyValuePair<string, string>("token", tokenToRevoke)]);
                    using var req = new HttpRequestMessage(HttpMethod.Post, "https://oauth2.googleapis.com/revoke")
                    {
                        Content = content
                    };
                    await _http.SendAsync(req);
                }
                catch { /* best effort revoke */ }
            });
        }
    }

    public async Task SignInAsync(CancellationToken ct = default)
    {
        var clientId = _config.ClientId.Trim();
        if (string.IsNullOrEmpty(clientId))
        {
            throw new GoogleAuthException("Google OAuth Client ID が設定されていません。同期設定から入力してください。");
        }
        if (IsAuthenticating) return;

        IsAuthenticating = true;
        StateChanged?.Invoke();

        try
        {
            var codeVerifier = GenerateCodeVerifier();
            var codeChallenge = ComputeCodeChallenge(codeVerifier);
            var state = RandomUrlSafeString(24);

            using var server = new LoopbackOAuthServer(state);
            var port = server.Start();
            var redirectUri = $"http://127.0.0.1:{port}/callback";

            var query = string.Join("&", new (string K, string V)[]
            {
                ("client_id", clientId),
                ("redirect_uri", redirectUri),
                ("response_type", "code"),
                ("scope", RequestedScopes),
                ("code_challenge", codeChallenge),
                ("code_challenge_method", "S256"),
                ("access_type", "offline"),
                ("prompt", "consent"),
                ("state", state)
            }.Select(p => $"{Uri.EscapeDataString(p.K)}={Uri.EscapeDataString(p.V)}"));

            var authUrl = $"https://accounts.google.com/o/oauth2/v2/auth?{query}";
            Process.Start(new ProcessStartInfo(authUrl) { UseShellExecute = true });

            var code = await server.WaitForCodeAsync(TimeSpan.FromMinutes(3), ct);
            var newTokens = await ExchangeAuthorizationCodeAsync(
                code,
                codeVerifier,
                redirectUri,
                clientId,
                _config.ClientSecret.Trim(),
                ct);

            var userInfo = await TryFetchUserInfoAsync(newTokens.AccessToken, ct);
            if (userInfo is not null)
            {
                newTokens = newTokens with
                {
                    UserEmail = userInfo.Email,
                    UserName = userInfo.Name
                };
            }

            _tokens = newTokens;
            await _storage.SaveAuthTokensAsync(newTokens, ct);
        }
        finally
        {
            IsAuthenticating = false;
            StateChanged?.Invoke();
        }
    }

    public async Task<string> GetValidAccessTokenAsync(CancellationToken ct = default)
    {
        if (_tokens is null)
        {
            throw new GoogleAuthException("Google アカウントにサインインしていません。");
        }

        if (!_tokens.IsAccessTokenExpired)
        {
            return _tokens.AccessToken;
        }

        if (string.IsNullOrWhiteSpace(_tokens.RefreshToken))
        {
            SignOut();
            throw new GoogleAuthException("Google アカウントにサインインしていません。");
        }

        var clientId = _config.ClientId.Trim();
        if (string.IsNullOrEmpty(clientId))
        {
            throw new GoogleAuthException("Google OAuth Client ID が設定されていません。同期設定から入力してください。");
        }

        var refreshed = await RefreshAccessTokenAsync(
            _tokens.RefreshToken,
            clientId,
            _config.ClientSecret.Trim(),
            ct);

        var updated = _tokens with
        {
            AccessToken = refreshed.AccessToken,
            ExpiresAt = refreshed.ExpiresAt,
            RefreshToken = !string.IsNullOrEmpty(refreshed.RefreshToken) ? refreshed.RefreshToken : _tokens.RefreshToken,
            Scope = refreshed.Scope ?? _tokens.Scope
        };

        if (string.IsNullOrEmpty(updated.UserEmail))
        {
            var info = await TryFetchUserInfoAsync(updated.AccessToken, ct);
            if (info is not null)
            {
                updated = updated with { UserEmail = info.Email, UserName = info.Name };
            }
        }

        _tokens = updated;
        await _storage.SaveAuthTokensAsync(updated, ct);
        StateChanged?.Invoke();
        return updated.AccessToken;
    }

    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn,
        [property: JsonPropertyName("refresh_token")] string? RefreshToken,
        [property: JsonPropertyName("token_type")] string? TokenType,
        [property: JsonPropertyName("scope")] string? Scope);

    private sealed record OAuthErrorResponse(
        [property: JsonPropertyName("error")] string Error,
        [property: JsonPropertyName("error_description")] string? ErrorDescription);

    private sealed record UserInfoResponse(
        [property: JsonPropertyName("email")] string? Email,
        [property: JsonPropertyName("name")] string? Name);

    private Task<GoogleAuthTokens> ExchangeAuthorizationCodeAsync(
        string code,
        string codeVerifier,
        string redirectUri,
        string clientId,
        string clientSecret,
        CancellationToken ct)
    {
        var pairs = new List<KeyValuePair<string, string>>
        {
            new("client_id", clientId),
            new("code", code),
            new("code_verifier", codeVerifier),
            new("grant_type", "authorization_code"),
            new("redirect_uri", redirectUri)
        };
        if (!string.IsNullOrEmpty(clientSecret))
        {
            pairs.Add(new("client_secret", clientSecret));
        }
        return PostTokenRequestAsync(pairs, ct);
    }

    private Task<GoogleAuthTokens> RefreshAccessTokenAsync(
        string refreshToken,
        string clientId,
        string clientSecret,
        CancellationToken ct)
    {
        var pairs = new List<KeyValuePair<string, string>>
        {
            new("client_id", clientId),
            new("refresh_token", refreshToken),
            new("grant_type", "refresh_token")
        };
        if (!string.IsNullOrEmpty(clientSecret))
        {
            pairs.Add(new("client_secret", clientSecret));
        }
        return PostTokenRequestAsync(pairs, ct);
    }

    private async Task<GoogleAuthTokens> PostTokenRequestAsync(
        IEnumerable<KeyValuePair<string, string>> parameters,
        CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://oauth2.googleapis.com/token")
        {
            Content = new FormUrlEncodedContent(parameters)
        };
        using var resp = await _http.SendAsync(req, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
        {
            var err = JsonSerializer.Deserialize<OAuthErrorResponse>(body);
            if (err is not null && !string.IsNullOrEmpty(err.Error))
            {
                var detail = err.Error.ToLowerInvariant() switch
                {
                    "invalid_grant" => "認証トークンの有効期限が切れているか、取り消されています。再サインインしてください",
                    "access_denied" => "アクセスが拒否されました",
                    "invalid_client" or "unauthorized_client" => "OAuth クライアント設定が無効です",
                    _ => $"{err.Error}: {err.ErrorDescription ?? err.Error}"
                };
                throw new GoogleAuthException($"トークンの取得・更新に失敗しました: {detail}");
            }
            throw new GoogleAuthException($"トークンの取得・更新に失敗しました: HTTP {(int)resp.StatusCode}");
        }

        var decoded = JsonSerializer.Deserialize<TokenResponse>(body)
            ?? throw new GoogleAuthException("トークンの応答を解析できませんでした。");

        return new GoogleAuthTokens
        {
            AccessToken = decoded.AccessToken,
            RefreshToken = decoded.RefreshToken,
            ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(decoded.ExpiresIn),
            TokenType = decoded.TokenType ?? "Bearer",
            Scope = decoded.Scope
        };
    }

    private async Task<UserInfoResponse?> TryFetchUserInfoAsync(string accessToken, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://www.googleapis.com/oauth2/v2/userinfo");
            req.Headers.TryAddWithoutValidation("Authorization", $"Bearer {accessToken}");
            using var resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null;
            var json = await resp.Content.ReadAsStringAsync(ct);
            return JsonSerializer.Deserialize<UserInfoResponse>(json);
        }
        catch
        {
            return null;
        }
    }

    private static string GenerateCodeVerifier() => RandomUrlSafeString(48);

    private static string ComputeCodeChallenge(string verifier)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(verifier));
        return Base64UrlEncode(hash);
    }

    private static string RandomUrlSafeString(int byteCount)
    {
        var bytes = RandomNumberGenerator.GetBytes(byteCount);
        return Base64UrlEncode(bytes);
    }

    private static string Base64UrlEncode(byte[] data)
    {
        return Convert.ToBase64String(data)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }
}

/// <summary>
/// Ephemeral loopback TCP HTTP server for PKCE OAuth callback without requiring Windows URLACL elevation.
/// </summary>
internal sealed class LoopbackOAuthServer : IDisposable
{
    private readonly string _expectedState;
    private TcpListener? _listener;
    private readonly TaskCompletionSource<string> _tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public LoopbackOAuthServer(string expectedState)
    {
        _expectedState = expectedState;
    }

    public int Start()
    {
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = AcceptLoopAsync(_listener);
        return port;
    }

    public async Task<string> WaitForCodeAsync(TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        await using var reg = cts.Token.Register(() =>
        {
            _tcs.TrySetException(new GoogleAuthException("Google サインインがキャンセルされたかタイムアウトしました。"));
        });
        return await _tcs.Task;
    }

    private async Task AcceptLoopAsync(TcpListener listener)
    {
        try
        {
            while (!_tcs.Task.IsCompleted)
            {
                var client = await listener.AcceptTcpClientAsync();
                _ = Task.Run(() => HandleClientAsync(client));
            }
        }
        catch
        {
            // Listener stopped
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        await using (var stream = client.GetStream())
        {
            var buffer = new byte[16384];
            var read = await stream.ReadAsync(buffer);
            if (read <= 0) return;

            var reqText = Encoding.UTF8.GetString(buffer, 0, read);
            var firstLine = reqText.Split("\r\n", StringSplitOptions.None).FirstOrDefault() ?? string.Empty;
            var parts = firstLine.Split(' ');
            if (parts.Length < 2) return;

            var target = parts[1];
            if (target.StartsWith("/favicon.ico", StringComparison.Ordinal))
            {
                await SendHttpAsync(stream, "404 Not Found", "");
                return;
            }

            if (!Uri.TryCreate("http://127.0.0.1" + target, UriKind.Absolute, out var uri) ||
                !string.Equals(uri.AbsolutePath, "/callback", StringComparison.Ordinal))
            {
                await SendHttpAsync(stream, "404 Not Found", "Not Found");
                return;
            }

            var query = ParseQuery(uri.Query);
            if (query.TryGetValue("error", out var err))
            {
                var safeErr = WebUtility.HtmlEncode(err);
                var html = $"""
                    <!doctype html><html lang="ja"><meta charset="utf-8">
                    <body style="font-family:'Segoe UI',sans-serif;padding:40px;text-align:center;">
                    <h2>Google 連携をキャンセルしました</h2>
                    <p>エラー: {safeErr}</p><p>このタブを閉じて Folio に戻ってください。</p>
                    </body></html>
                    """;
                await SendHttpAsync(stream, "200 OK", html);
                _tcs.TrySetException(new GoogleAuthException($"Google 認証に失敗しました: {err}"));
                return;
            }

            if (!query.TryGetValue("state", out var state) ||
                !string.Equals(state, _expectedState, StringComparison.Ordinal) ||
                !query.TryGetValue("code", out var code) ||
                string.IsNullOrWhiteSpace(code))
            {
                var html = """
                    <!doctype html><html lang="ja"><meta charset="utf-8">
                    <body style="font-family:'Segoe UI',sans-serif;padding:40px;text-align:center;">
                    <h2>認証パラメータが一致しませんでした</h2>
                    <p>このタブを閉じて Folio からもう一度お試しください。</p>
                    </body></html>
                    """;
                await SendHttpAsync(stream, "400 Bad Request", html);
                _tcs.TrySetException(new GoogleAuthException("Google 認証に失敗しました: state が一致しません"));
                return;
            }

            var okHtml = """
                <!doctype html><html lang="ja"><meta charset="utf-8">
                <body style="font-family:'Segoe UI',sans-serif;padding:48px;text-align:center;">
                <h2>Folio の Google アカウント連携が完了しました</h2>
                <p>このタブを閉じて Folio アプリに戻ってください。</p>
                </body></html>
                """;
            await SendHttpAsync(stream, "200 OK", okHtml);
            _tcs.TrySetResult(code);
        }
    }

    private static Dictionary<string, string> ParseQuery(string query)
    {
        var dict = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var idx = pair.IndexOf('=');
            if (idx <= 0) continue;
            var k = Uri.UnescapeDataString(pair[..idx].Replace('+', ' '));
            var v = Uri.UnescapeDataString(pair[(idx + 1)..].Replace('+', ' '));
            dict.TryAdd(k, v);
        }
        return dict;
    }

    private static async Task SendHttpAsync(NetworkStream stream, string status, string body)
    {
        var bodyBytes = Encoding.UTF8.GetBytes(body);
        var header = $"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n";
        var headerBytes = Encoding.ASCII.GetBytes(header);
        await stream.WriteAsync(headerBytes);
        if (bodyBytes.Length > 0) await stream.WriteAsync(bodyBytes);
        await stream.FlushAsync();
    }

    public void Dispose()
    {
        try { _listener?.Stop(); } catch { }
        _listener = null;
    }
}
