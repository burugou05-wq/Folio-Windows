using System.Text.Json;
using System.Text.RegularExpressions;
using Folio.Core.Models;

namespace Folio.Core.Services;

public enum XLinkKindType
{
    Post,
    DirectMedia
}

public sealed record XLinkKind(
    XLinkKindType Type,
    string? ScreenName,
    string? StatusId,
    string? CanonicalUrl,
    Uri? MediaUrl);

public sealed record XDownloadResult(
    IReadOnlyList<string> ImagePaths,
    string SuggestedTitle,
    string SuggestedArtist,
    SourceLink? SourceLink,
    string Note,
    string StagingDirectory);

public sealed record XDownloadProgress(
    string Message,
    int CompletedImages,
    int TotalImages);

public sealed class XDownloadException : Exception
{
    public XDownloadException(string message, Exception? inner = null) : base(message, inner) { }
}

public sealed partial class XMediaDownloader
{
    private static readonly HttpClient SharedHttp = CreateHttpClient();

    private readonly HttpClient _http;

    public XMediaDownloader(HttpClient? httpClient = null)
    {
        _http = httpClient ?? SharedHttp;
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        var ver = typeof(XMediaDownloader).Assembly.GetName().Version?.ToString(3) ?? "1.0.1";
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"Folio-Windows/{ver}");
        return client;
    }

    [GeneratedRegex(@"https?://[^\s<>\""'\]\)]+", RegexOptions.IgnoreCase)]
    private static partial Regex UrlRegex();

    [GeneratedRegex(@"^https?://t\.co/\S+", RegexOptions.IgnoreCase)]
    private static partial Regex TcoRegex();

    [GeneratedRegex(@"t\.co/\S+", RegexOptions.IgnoreCase)]
    private static partial Regex TcoInlineRegex();

    [GeneratedRegex(@":[a-zA-Z]+$")]
    private static partial Regex LegacySizeSuffixRegex();

    public static IReadOnlyList<Uri> ExtractUrls(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<Uri>();

        var detected = new List<Uri>();
        foreach (Match m in UrlRegex().Matches(text))
        {
            var raw = m.Value.TrimEnd('.', ',', ';', ')', ']', '」', '。', '、');
            if (Uri.TryCreate(raw, UriKind.Absolute, out var uri))
            {
                detected.Add(uri);
            }
        }
        if (detected.Count > 0) return detected;

        var tokens = text.Split([' ', '\t', '\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries);
        foreach (var rawToken in tokens)
        {
            var trimmed = rawToken.Trim();
            var normalized = trimmed.Contains("://", StringComparison.Ordinal) ? trimmed : $"https://{trimmed}";
            if (Uri.TryCreate(normalized, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host))
            {
                detected.Add(uri);
            }
        }
        return detected;
    }

    public static XLinkKind? Classify(Uri url)
    {
        var host = url.Host.ToLowerInvariant();
        if (string.IsNullOrEmpty(host)) return null;
        var cleanHost = host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;

        if (cleanHost == "pbs.twimg.com" || cleanHost.EndsWith(".twimg.com", StringComparison.Ordinal))
        {
            if (url.AbsolutePath.Contains("/media/", StringComparison.Ordinal) ||
                url.AbsolutePath.Contains("/ext_tw_video_thumb/", StringComparison.Ordinal))
            {
                return new XLinkKind(XLinkKindType.DirectMedia, null, null, null, url);
            }
            return null;
        }

        string[] supportedPostHosts =
        [
            "x.com", "twitter.com", "mobile.twitter.com", "mobile.x.com",
            "fxtwitter.com", "vxtwitter.com", "fixupx.com", "fixvx.com"
        ];
        if (!supportedPostHosts.Contains(cleanHost, StringComparer.Ordinal))
        {
            return null;
        }

        var segments = url.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var statusIdx = Array.FindIndex(segments, s => string.Equals(s, "status", StringComparison.Ordinal));
        if (statusIdx >= 0 && statusIdx + 1 < segments.Length)
        {
            var rawId = segments[statusIdx + 1];
            var digits = new string(rawId.TakeWhile(char.IsDigit).ToArray());
            if (string.IsNullOrEmpty(digits)) return null;

            string? screenName = statusIdx >= 1 && !string.Equals(segments[statusIdx - 1], "web", StringComparison.Ordinal)
                ? segments[statusIdx - 1]
                : null;
            var canonicalUser = screenName ?? "i";
            var canonical = $"https://x.com/{canonicalUser}/status/{digits}";
            return new XLinkKind(XLinkKindType.Post, screenName, digits, canonical, null);
        }

        return null;
    }

    public static bool ContainsXUrl(string text)
    {
        return ExtractUrls(text).Any(u => Classify(u) is not null);
    }

    public static IReadOnlyList<Uri> PreferredOriginalMediaCandidates(Uri url)
    {
        var candidates = new List<Uri>();
        var baseUrl = url;

        var match = LegacySizeSuffixRegex().Match(url.AbsolutePath);
        if (match.Success)
        {
            var builder = new UriBuilder(url)
            {
                Path = url.AbsolutePath[..match.Index]
            };
            baseUrl = builder.Uri;
        }

        static Uri WithNameParam(Uri source, string nameValue)
        {
            var builder = new UriBuilder(source);
            var rawQuery = builder.Query.TrimStart('?');
            var parts = string.IsNullOrEmpty(rawQuery)
                ? []
                : rawQuery.Split('&', StringSplitOptions.RemoveEmptyEntries)
                    .Where(p => !p.StartsWith("name=", StringComparison.OrdinalIgnoreCase))
                    .ToList();
            parts.Add($"name={Uri.EscapeDataString(nameValue)}");
            builder.Query = string.Join("&", parts);
            return builder.Uri;
        }

        candidates.Add(WithNameParam(baseUrl, "orig"));
        candidates.Add(WithNameParam(baseUrl, "large"));
        if (!candidates.Contains(url))
        {
            candidates.Add(url);
        }
        return candidates;
    }

    public async Task<XDownloadResult> DownloadAsync(
        string input,
        IProgress<XDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        var urls = ExtractUrls(input);
        if (urls.Count == 0)
        {
            throw new XDownloadException("X の投稿 URL または画像 URL を入力してください。");
        }

        var classified = urls
            .Select(u => (Url: u, Kind: Classify(u)))
            .Where(x => x.Kind is not null)
            .Select(x => (x.Url, Kind: x.Kind!))
            .ToList();

        if (classified.Count == 0)
        {
            throw new XDownloadException("対応していない URL です。x.com / twitter.com の投稿リンク、または pbs.twimg.com の画像リンクを入力してください。");
        }

        var stagingDir = Path.Combine(Path.GetTempPath(), $"FolioXImport-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingDir);

        try
        {
            var postEntry = classified.FirstOrDefault(x => x.Kind.Type == XLinkKindType.Post);
            if (postEntry.Kind is not null)
            {
                progress?.Report(new XDownloadProgress("投稿情報を取得しています...", 0, 0));
                var post = await FetchPostMetadataAsync(
                    postEntry.Kind.ScreenName,
                    postEntry.Kind.StatusId!,
                    postEntry.Kind.CanonicalUrl!,
                    ct);

                if (post.MediaUrls.Count == 0)
                {
                    throw new XDownloadException("この投稿にはダウンロードできる画像が含まれていませんでした。");
                }

                var downloadedFiles = new List<string>();
                for (int i = 0; i < post.MediaUrls.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Report(new XDownloadProgress(
                        $"画像をダウンロードしています ({i + 1}/{post.MediaUrls.Count})...",
                        i,
                        post.MediaUrls.Count));
                    var saved = await DownloadImageAsync(
                        PreferredOriginalMediaCandidates(post.MediaUrls[i]),
                        stagingDir,
                        i + 1,
                        ct);
                    downloadedFiles.Add(saved);
                }

                progress?.Report(new XDownloadProgress("完了しました", post.MediaUrls.Count, post.MediaUrls.Count));
                return new XDownloadResult(
                    downloadedFiles,
                    post.SuggestedTitle,
                    post.Artist,
                    new SourceLink(Guid.NewGuid(), post.CanonicalUrl, "X"),
                    post.Note,
                    stagingDir);
            }

            var directUrls = classified
                .Where(x => x.Kind.Type == XLinkKindType.DirectMedia && x.Kind.MediaUrl is not null)
                .Select(x => x.Kind.MediaUrl!)
                .ToList();

            if (directUrls.Count == 0)
            {
                throw new XDownloadException("対応していない URL です。x.com / twitter.com の投稿リンク、または pbs.twimg.com の画像リンクを入力してください。");
            }

            var directFiles = new List<string>();
            for (int i = 0; i < directUrls.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(new XDownloadProgress(
                    $"画像をダウンロードしています ({i + 1}/{directUrls.Count})...",
                    i,
                    directUrls.Count));
                var saved = await DownloadImageAsync(
                    PreferredOriginalMediaCandidates(directUrls[i]),
                    stagingDir,
                    i + 1,
                    ct);
                directFiles.Add(saved);
            }

            var title = directFiles.Count > 0
                ? Path.GetFileNameWithoutExtension(directFiles[0])
                : "X画像";

            return new XDownloadResult(
                directFiles,
                title,
                string.Empty,
                new SourceLink(Guid.NewGuid(), directUrls[0].ToString(), "X"),
                string.Empty,
                stagingDir);
        }
        catch
        {
            TryDeleteDirectory(stagingDir);
            throw;
        }
    }

    public sealed record ResolvedPost(
        IReadOnlyList<Uri> MediaUrls,
        string Artist,
        string SuggestedTitle,
        string CanonicalUrl,
        string Note);

    private async Task<ResolvedPost> FetchPostMetadataAsync(
        string? screenName,
        string statusId,
        string canonicalUrl,
        CancellationToken ct)
    {
        var userSegment = string.IsNullOrEmpty(screenName) ? "i" : screenName;

        try
        {
            var fxJson = await FetchJsonAsync($"https://api.fxtwitter.com/{userSegment}/status/{statusId}", ct);
            var parsed = ParseFxTwitterJson(fxJson, canonicalUrl, statusId);
            if (parsed is not null) return parsed;
        }
        catch (OperationCanceledException) { throw; }
        catch { /* fallback to vxtwitter */ }

        try
        {
            var vxJson = await FetchJsonAsync($"https://api.vxtwitter.com/{userSegment}/status/{statusId}", ct);
            var parsed = ParseVxTwitterJson(vxJson, canonicalUrl, statusId);
            if (parsed is not null) return parsed;
        }
        catch (OperationCanceledException) { throw; }
        catch { /* surface unified message below */ }

        throw new XDownloadException("投稿を取得できませんでした。非公開アカウント・年齢制限・削除済み、または一時的な通信エラーの可能性があります。");
    }

    public static ResolvedPost? ParseFxTwitterJson(string json, string fallbackUrl, string statusId)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("tweet", out var tweet) || tweet.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var authorName = string.Empty;
            var screenName = string.Empty;
            if (tweet.TryGetProperty("author", out var author) && author.ValueKind == JsonValueKind.Object)
            {
                if (author.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String)
                    authorName = n.GetString()?.Trim() ?? string.Empty;
                if (author.TryGetProperty("screen_name", out var sn) && sn.ValueKind == JsonValueKind.String)
                    screenName = sn.GetString()?.Trim() ?? string.Empty;
            }

            var artist = FormatArtistHandle(screenName, authorName);
            var rawText = tweet.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String
                ? t.GetString() ?? string.Empty
                : string.Empty;
            var canonical = tweet.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String
                ? u.GetString() ?? fallbackUrl
                : fallbackUrl;

            var mediaUrls = new List<Uri>();
            if (tweet.TryGetProperty("media", out var media) && media.ValueKind == JsonValueKind.Object)
            {
                if (media.TryGetProperty("photos", out var photos) && photos.ValueKind == JsonValueKind.Array)
                {
                    foreach (var photo in photos.EnumerateArray())
                    {
                        if (photo.TryGetProperty("url", out var pUrl) &&
                            pUrl.ValueKind == JsonValueKind.String &&
                            Uri.TryCreate(pUrl.GetString(), UriKind.Absolute, out var uri))
                        {
                            mediaUrls.Add(uri);
                        }
                    }
                }
                if (mediaUrls.Count == 0 &&
                    media.TryGetProperty("all", out var allMedia) &&
                    allMedia.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in allMedia.EnumerateArray())
                    {
                        var type = item.TryGetProperty("type", out var tp) && tp.ValueKind == JsonValueKind.String
                            ? tp.GetString()?.ToLowerInvariant() ?? string.Empty
                            : string.Empty;
                        if ((type == "photo" || type == "image") &&
                            item.TryGetProperty("url", out var mUrl) &&
                            mUrl.ValueKind == JsonValueKind.String &&
                            Uri.TryCreate(mUrl.GetString(), UriKind.Absolute, out var uri))
                        {
                            mediaUrls.Add(uri);
                        }
                    }
                }
            }

            var suggestedTitle = BuildSuggestedTitle(rawText, $"X_{statusId}");
            return new ResolvedPost(mediaUrls, artist, suggestedTitle, canonical, rawText.Trim());
        }
        catch
        {
            return null;
        }
    }

    public static ResolvedPost? ParseVxTwitterJson(string json, string fallbackUrl, string statusId)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("tweetID", out _))
            {
                return null;
            }

            var userName = root.TryGetProperty("user_name", out var un) && un.ValueKind == JsonValueKind.String
                ? un.GetString()?.Trim() ?? string.Empty
                : string.Empty;
            var screenName = root.TryGetProperty("user_screen_name", out var usn) && usn.ValueKind == JsonValueKind.String
                ? usn.GetString()?.Trim() ?? string.Empty
                : string.Empty;
            var artist = FormatArtistHandle(screenName, userName);

            var rawText = root.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String
                ? t.GetString() ?? string.Empty
                : string.Empty;
            var tweetUrl = root.TryGetProperty("tweetURL", out var tu) && tu.ValueKind == JsonValueKind.String
                ? (tu.GetString() ?? fallbackUrl).Replace("https://twitter.com/", "https://x.com/", StringComparison.OrdinalIgnoreCase)
                : fallbackUrl;

            var mediaUrls = new List<Uri>();
            if (root.TryGetProperty("media_extended", out var extended) && extended.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in extended.EnumerateArray())
                {
                    var type = item.TryGetProperty("type", out var tp) && tp.ValueKind == JsonValueKind.String
                        ? tp.GetString()?.ToLowerInvariant() ?? string.Empty
                        : string.Empty;
                    if ((type == "image" || type == "photo") &&
                        item.TryGetProperty("url", out var mUrl) &&
                        mUrl.ValueKind == JsonValueKind.String &&
                        Uri.TryCreate(mUrl.GetString(), UriKind.Absolute, out var uri))
                    {
                        mediaUrls.Add(uri);
                    }
                }
            }
            if (mediaUrls.Count == 0 &&
                root.TryGetProperty("mediaURLs", out var urls) &&
                urls.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in urls.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String &&
                        Uri.TryCreate(item.GetString(), UriKind.Absolute, out var uri) &&
                        !uri.AbsolutePath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
                    {
                        mediaUrls.Add(uri);
                    }
                }
            }

            var suggestedTitle = BuildSuggestedTitle(rawText, $"X_{statusId}");
            return new ResolvedPost(mediaUrls, artist, suggestedTitle, tweetUrl, rawText.Trim());
        }
        catch
        {
            return null;
        }
    }

    private static string FormatArtistHandle(string screenName, string fallbackName)
    {
        var cleaned = screenName.Trim().TrimStart('@').Trim();
        return string.IsNullOrEmpty(cleaned) ? fallbackName : $"@{cleaned}";
    }

    private static string BuildSuggestedTitle(string rawText, string fallback)
    {
        var stripped = TcoInlineRegex().Replace(rawText, string.Empty).Trim();
        var firstLine = stripped
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .FirstOrDefault(s => !string.IsNullOrEmpty(s));

        if (string.IsNullOrEmpty(firstLine)) return fallback;
        return firstLine.Length > 48 ? firstLine[..48] : firstLine;
    }

    private async Task<string> FetchJsonAsync(string url, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("Accept", "application/json");
        using var resp = await _http.SendAsync(req, ct);
        if (!resp.IsSuccessStatusCode)
        {
            throw new XDownloadException("投稿を取得できませんでした。");
        }
        return await resp.Content.ReadAsStringAsync(ct);
    }

    private async Task<string> DownloadImageAsync(
        IReadOnlyList<Uri> candidates,
        string stagingDir,
        int index,
        CancellationToken ct)
    {
        var lastError = "HTTPエラー";
        foreach (var candidate in candidates)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var resp = await _http.GetAsync(candidate, HttpCompletionOption.ResponseContentRead, ct);
                if (!resp.IsSuccessStatusCode)
                {
                    lastError = $"HTTP {(int)resp.StatusCode}";
                    continue;
                }
                var bytes = await resp.Content.ReadAsByteArrayAsync(ct);
                if (bytes.Length == 0)
                {
                    lastError = "空の画像データです";
                    continue;
                }

                var mime = resp.Content.Headers.ContentType?.MediaType;
                var ext = DetectImageExtension(bytes, mime, candidate);
                if (ext is null)
                {
                    lastError = "画像データとして認識できませんでした";
                    continue;
                }

                var fileName = $"x_image_{index:D2}.{ext}";
                var filePath = Path.Combine(stagingDir, fileName);
                await File.WriteAllBytesAsync(filePath, bytes, ct);
                return filePath;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastError = ex.Message;
            }
        }

        throw new XDownloadException($"画像のダウンロードに失敗しました: {lastError}");
    }

    public static string? DetectImageExtension(byte[] data, string? mimeType, Uri url)
    {
        if (data.Length >= 8 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
            return "png";
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
            return "jpg";
        if (data.Length >= 6 && data[0] == 0x47 && data[1] == 0x49 && data[2] == 0x46)
            return "gif";
        if (data.Length >= 12 && data[0] == 0x52 && data[1] == 0x49 && data[2] == 0x46 && data[3] == 0x46 &&
            data[8] == 0x57 && data[9] == 0x45 && data[10] == 0x42 && data[11] == 0x50)
            return "webp";
        if (data.Length >= 2 && data[0] == 0x42 && data[1] == 0x4D)
            return "bmp";
        if (data.Length >= 4 && ((data[0] == 0x49 && data[1] == 0x49 && data[2] == 0x2A && data[3] == 0x00) ||
                                 (data[0] == 0x4D && data[1] == 0x4D && data[2] == 0x00 && data[3] == 0x2A)))
            return "tiff";

        var lowerMime = mimeType?.ToLowerInvariant();
        if (lowerMime is not null)
        {
            if (lowerMime.Contains("png", StringComparison.Ordinal)) return "png";
            if (lowerMime.Contains("jpeg", StringComparison.Ordinal) || lowerMime.Contains("jpg", StringComparison.Ordinal)) return "jpg";
            if (lowerMime.Contains("webp", StringComparison.Ordinal)) return "webp";
            if (lowerMime.Contains("gif", StringComparison.Ordinal)) return "gif";
            if (lowerMime.Contains("bmp", StringComparison.Ordinal)) return "bmp";
        }

        var query = url.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries);
        foreach (var q in query)
        {
            if (q.StartsWith("format=", StringComparison.OrdinalIgnoreCase))
            {
                var fmt = q["format=".Length..].ToLowerInvariant();
                if (fmt is "jpg" or "jpeg" or "png" or "webp" or "gif") return fmt;
            }
        }

        var ext = Path.GetExtension(url.AbsolutePath).TrimStart('.').ToLowerInvariant();
        return ext is "jpg" or "jpeg" or "png" or "webp" or "gif" ? ext : null;
    }

    public static void TryDeleteDirectory(string path)
    {
        try
        {
            if (!string.IsNullOrEmpty(path) && Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch { /* ignore cleanup errors */ }
    }
}
