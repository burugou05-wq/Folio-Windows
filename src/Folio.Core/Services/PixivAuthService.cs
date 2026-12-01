using System.Text.Json;
using Folio.Core.Interfaces;
using Folio.Core.Models;

namespace Folio.Core.Services;

public sealed record PixivSession
{
    public string PhpSessionId { get; init; } = string.Empty;
    public string CookieHeader { get; init; } = string.Empty;
    public string? UserId { get; init; }
    public string? UserName { get; init; }
    public DateTimeOffset SavedAt { get; init; } = DateTimeOffset.UtcNow;

    public PixivSession() { }

    public PixivSession(
        string phpSessionId,
        string cookieHeader,
        string? userId = null,
        string? userName = null,
        DateTimeOffset? savedAt = null)
    {
        PhpSessionId = phpSessionId;
        CookieHeader = cookieHeader;
        UserId = userId;
        UserName = userName;
        SavedAt = savedAt ?? DateTimeOffset.UtcNow;
    }
}

public sealed record PixivCookiePair(string Name, string Value, string Domain);

public sealed class PixivAuthService
{
    private static readonly HttpClient SharedHttp = CreateHttpClient();
    private static readonly HashSet<string> IgnoredCloudflareCookies = new(StringComparer.OrdinalIgnoreCase)
    {
        "__cf_bm", "_cfuvid", "cf_clearance"
    };

    private readonly ILibraryStorage _storage;
    private readonly HttpClient _http;

    public PixivSession? Session { get; private set; }
    public event Action? StateChanged;

    public PixivAuthService(ILibraryStorage storage, HttpClient? httpClient = null)
    {
        _storage = storage;
        _http = httpClient ?? SharedHttp;
        Session = storage.LoadPixivSession();
    }

    private static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler { UseCookies = false, AllowAutoRedirect = true };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        return client;
    }

    public bool IsSignedIn => Session is not null && !string.IsNullOrWhiteSpace(Session.PhpSessionId);

    public string? CookieHeaderValue
    {
        get
        {
            if (Session is null) return null;
            var rawHeader = Session.CookieHeader.Trim();
            var cleanedHeader = StripEphemeralCloudflareCookies(rawHeader);
            if (!string.IsNullOrEmpty(cleanedHeader))
            {
                return cleanedHeader;
            }
            var sid = Session.PhpSessionId.Trim();
            return string.IsNullOrEmpty(sid) ? null : $"PHPSESSID={sid}";
        }
    }

    public string DisplayAccountLabel
    {
        get
        {
            if (Session is null) return "未ログイン";
            if (!string.IsNullOrWhiteSpace(Session.UserName)) return Session.UserName;
            if (!string.IsNullOrWhiteSpace(Session.UserId)) return $"ID: {Session.UserId}";
            return "ログイン済み";
        }
    }

    public static string StripEphemeralCloudflareCookies(string cookieHeader)
    {
        if (string.IsNullOrWhiteSpace(cookieHeader)) return string.Empty;

        var kept = new List<string>();
        foreach (var rawPair in cookieHeader.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = rawPair.Trim();
            var eqIdx = pair.IndexOf('=');
            if (eqIdx <= 0) continue;
            var name = pair[..eqIdx].Trim();
            if (!string.IsNullOrEmpty(name) && !IgnoredCloudflareCookies.Contains(name))
            {
                kept.Add(pair);
            }
        }
        return string.Join("; ", kept);
    }

    public static bool IsAuthenticatedSessionId(string rawValue)
    {
        var sid = NormalizePhpSessionId(rawValue);
        var underscore = sid.IndexOf('_');
        if (underscore <= 0 || underscore >= sid.Length - 1) return false;
        var prefix = sid[..underscore];
        var suffix = sid[(underscore + 1)..];
        return prefix.All(char.IsDigit) && !string.IsNullOrWhiteSpace(suffix);
    }

    public static string? ExtractUserId(string rawValue)
    {
        var sid = NormalizePhpSessionId(rawValue);
        if (!IsAuthenticatedSessionId(sid)) return null;
        var underscore = sid.IndexOf('_');
        return sid[..underscore];
    }

    public static string NormalizePhpSessionId(string rawInput)
    {
        if (string.IsNullOrWhiteSpace(rawInput)) return string.Empty;
        var cleaned = rawInput.Trim();
        var markerIdx = cleaned.IndexOf("PHPSESSID=", StringComparison.OrdinalIgnoreCase);
        if (markerIdx >= 0)
        {
            cleaned = cleaned[(markerIdx + "PHPSESSID=".Length)..];
            var semiIdx = cleaned.IndexOf(';');
            if (semiIdx >= 0)
            {
                cleaned = cleaned[..semiIdx];
            }
        }
        return cleaned.Trim();
    }

    public async Task<bool> SaveManualSessionIdAsync(string rawInput, CancellationToken ct = default)
    {
        var sid = NormalizePhpSessionId(rawInput);
        if (string.IsNullOrEmpty(sid)) return false;

        var userId = ExtractUserId(sid);
        string? userName = null;
        if (!string.IsNullOrEmpty(userId))
        {
            userName = await FetchUserNameAsync(userId, $"PHPSESSID={sid}", ct);
        }

        var newSession = new PixivSession(sid, $"PHPSESSID={sid}", userId, userName, DateTimeOffset.UtcNow);
        Session = newSession;
        await _storage.SavePixivSessionAsync(newSession, ct);
        StateChanged?.Invoke();
        return true;
    }

    public async Task<bool> SaveFromCookiesAsync(IEnumerable<PixivCookiePair> cookies, CancellationToken ct = default)
    {
        var pixivCookies = cookies
            .Where(c => c.Domain.Contains("pixiv.net", StringComparison.OrdinalIgnoreCase) &&
                        !IgnoredCloudflareCookies.Contains(c.Name.Trim()))
            .ToList();

        var phpCookie = pixivCookies.FirstOrDefault(c =>
            string.Equals(c.Name.Trim(), "PHPSESSID", StringComparison.OrdinalIgnoreCase));
        if (phpCookie is null || !IsAuthenticatedSessionId(phpCookie.Value))
        {
            return false;
        }

        var header = string.Join("; ", pixivCookies.Select(c => $"{c.Name}={c.Value}"));
        var userId = ExtractUserId(phpCookie.Value);
        string? userName = null;
        if (!string.IsNullOrEmpty(userId))
        {
            userName = await FetchUserNameAsync(userId, header, ct);
        }

        var newSession = new PixivSession(phpCookie.Value, header, userId, userName, DateTimeOffset.UtcNow);
        Session = newSession;
        await _storage.SavePixivSessionAsync(newSession, ct);
        StateChanged?.Invoke();
        return true;
    }

    public void SignOut()
    {
        Session = null;
        _storage.ClearPixivSession();
        StateChanged?.Invoke();
    }

    private async Task<string?> FetchUserNameAsync(string userId, string cookieHeader, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://www.pixiv.net/ajax/user/{userId}");
            req.Headers.TryAddWithoutValidation("User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
            req.Headers.TryAddWithoutValidation("Accept", "application/json");
            req.Headers.TryAddWithoutValidation("Referer", "https://www.pixiv.net/");
            req.Headers.TryAddWithoutValidation("Cookie", cookieHeader);

            using var resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return null;

            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.True) return null;
            if (root.TryGetProperty("body", out var body) &&
                body.TryGetProperty("name", out var nameProp) &&
                nameProp.ValueKind == JsonValueKind.String)
            {
                var name = nameProp.GetString()?.Trim();
                return string.IsNullOrEmpty(name) ? null : name;
            }
        }
        catch { }
        return null;
    }
}
