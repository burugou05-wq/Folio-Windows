using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Folio.Core.Models;

namespace Folio.Core.Services;

public enum XLinkKindType
{
    Post,
    DirectMedia,
    PixivArtwork,
    PixivDirectMedia
}

public sealed record XLinkKind(
    XLinkKindType Type,
    string? ScreenName,
    string? StatusId,
    string? CanonicalUrl,
    Uri? MediaUrl,
    string? PixivIllustId = null);

public sealed record XDownloadResult(
    IReadOnlyList<string> ImagePaths,
    string SuggestedTitle,
    string SuggestedArtist,
    SourceLink? SourceLink,
    string Note,
    string StagingDirectory,
    WorkKind? SuggestedWorkKind = null,
    ArtworkMediaKind? SuggestedMediaKind = null,
    IReadOnlyList<string>? SuggestedTags = null);

public sealed record XDownloadProgress(
    string Message,
    int CompletedImages,
    int TotalImages);

public sealed class XDownloadException : Exception
{
    public bool RequiresPixivLogin { get; }

    public XDownloadException(string message, Exception? inner = null, bool requiresPixivLogin = false)
        : base(message, inner)
    {
        RequiresPixivLogin = requiresPixivLogin;
    }
}

public sealed partial class XMediaDownloader
{
    private const string PixivBrowserUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private static readonly HttpClient SharedHttp = CreateHttpClient();
    private static readonly HttpClient SharedPixivHttp = CreatePixivHttpClient();

    private readonly HttpClient _http;
    private readonly HttpClient _pixivHttp;

    public XMediaDownloader(HttpClient? httpClient = null, HttpClient? pixivHttpClient = null)
    {
        _http = httpClient ?? SharedHttp;
        _pixivHttp = pixivHttpClient ?? httpClient ?? SharedPixivHttp;
    }

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
        var ver = typeof(XMediaDownloader).Assembly.GetName().Version?.ToString(3) ?? "1.1.0";
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"Folio-Windows/{ver}");
        return client;
    }

    private static HttpClient CreatePixivHttpClient()
    {
        var handler = new HttpClientHandler
        {
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli
        };
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(25) };
    }

    [GeneratedRegex(@"https?://[^\s<>\""'\]\)]+", RegexOptions.IgnoreCase)]
    private static partial Regex UrlRegex();

    [GeneratedRegex(@"t\.co/\S+", RegexOptions.IgnoreCase)]
    private static partial Regex TcoInlineRegex();

    [GeneratedRegex(@":[a-zA-Z]+$")]
    private static partial Regex LegacySizeSuffixRegex();

    [GeneratedRegex(@"<br\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlBreakRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex HtmlTagRegex();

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

        if (cleanHost == "i.pximg.net" || cleanHost.EndsWith(".pximg.net", StringComparison.Ordinal))
        {
            return new XLinkKind(XLinkKindType.PixivDirectMedia, null, null, null, url);
        }

        if (cleanHost == "pixiv.net" || cleanHost == "touch.pixiv.net")
        {
            var pixivSegments = url.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var artworksIdx = Array.FindIndex(pixivSegments, s => string.Equals(s, "artworks", StringComparison.OrdinalIgnoreCase));
            if (artworksIdx >= 0 && artworksIdx + 1 < pixivSegments.Length)
            {
                var illustId = new string(pixivSegments[artworksIdx + 1].TakeWhile(char.IsDigit).ToArray());
                if (!string.IsNullOrEmpty(illustId))
                {
                    return new XLinkKind(
                        XLinkKindType.PixivArtwork,
                        null,
                        null,
                        $"https://www.pixiv.net/artworks/{illustId}",
                        null,
                        illustId);
                }
            }
            if (pixivSegments.Length >= 2 && string.Equals(pixivSegments[0], "i", StringComparison.OrdinalIgnoreCase))
            {
                var illustId = new string(pixivSegments[1].TakeWhile(char.IsDigit).ToArray());
                if (!string.IsNullOrEmpty(illustId))
                {
                    return new XLinkKind(
                        XLinkKindType.PixivArtwork,
                        null,
                        null,
                        $"https://www.pixiv.net/artworks/{illustId}",
                        null,
                        illustId);
                }
            }
            if (url.AbsolutePath.Contains("member_illust.php", StringComparison.OrdinalIgnoreCase))
            {
                var queryPairs = url.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries);
                foreach (var q in queryPairs)
                {
                    if (q.StartsWith("illust_id=", StringComparison.OrdinalIgnoreCase))
                    {
                        var val = Uri.UnescapeDataString(q["illust_id=".Length..]);
                        var illustId = new string(val.TakeWhile(char.IsDigit).ToArray());
                        if (!string.IsNullOrEmpty(illustId))
                        {
                            return new XLinkKind(
                                XLinkKindType.PixivArtwork,
                                null,
                                null,
                                $"https://www.pixiv.net/artworks/{illustId}",
                                null,
                                illustId);
                        }
                    }
                }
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

    public Task<XDownloadResult> DownloadAsync(
        string input,
        IProgress<XDownloadProgress>? progress = null,
        CancellationToken ct = default) =>
        DownloadAsync(input, pixivCookieHeader: null, progress: progress, ct: ct);

    public async Task<XDownloadResult> DownloadAsync(
        string input,
        string? pixivCookieHeader,
        IProgress<XDownloadProgress>? progress = null,
        CancellationToken ct = default)
    {
        var urls = ExtractUrls(input);
        if (urls.Count == 0)
        {
            throw new XDownloadException("X または pixiv の投稿 URL・画像 URL を入力してください。");
        }

        var classified = urls
            .Select(u => (Url: u, Kind: Classify(u)))
            .Where(x => x.Kind is not null)
            .Select(x => (x.Url, Kind: x.Kind!))
            .ToList();

        if (classified.Count == 0)
        {
            throw new XDownloadException(
                "対応していない URL です。x.com / twitter.com / pixiv.net の作品リンク、または pbs.twimg.com / i.pximg.net の画像リンクを入力してください。");
        }

        var stagingDir = Path.Combine(Path.GetTempPath(), $"FolioXImport-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingDir);

        try
        {
            // 1. Pixiv artwork page URL
            var pixivEntry = classified.FirstOrDefault(x => x.Kind.Type == XLinkKindType.PixivArtwork);
            if (pixivEntry.Kind is not null)
            {
                var illustId = pixivEntry.Kind.PixivIllustId!;
                var canonicalUrl = pixivEntry.Kind.CanonicalUrl!;
                progress?.Report(new XDownloadProgress("pixiv の作品情報を取得しています...", 0, 0));
                var pixivData = await FetchPixivArtworkAsync(illustId, canonicalUrl, pixivCookieHeader, ct);
                if (pixivData.PageUrlCandidates.Count == 0)
                {
                    throw new XDownloadException("この作品にはダウンロードできる画像が含まれていませんでした。");
                }

                var downloadedFiles = new List<string>();
                for (int i = 0; i < pixivData.PageUrlCandidates.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Report(new XDownloadProgress(
                        $"画像をダウンロードしています ({i + 1}/{pixivData.PageUrlCandidates.Count})...",
                        i,
                        pixivData.PageUrlCandidates.Count));
                    var saved = await DownloadImageAsync(
                        pixivData.PageUrlCandidates[i],
                        stagingDir,
                        i + 1,
                        ct,
                        referer: "https://www.pixiv.net/",
                        cookieHeader: pixivCookieHeader,
                        filePrefix: $"pixiv_{illustId}");
                    downloadedFiles.Add(saved);
                }

                progress?.Report(new XDownloadProgress("完了しました", pixivData.PageUrlCandidates.Count, pixivData.PageUrlCandidates.Count));
                return new XDownloadResult(
                    downloadedFiles,
                    pixivData.SuggestedTitle,
                    pixivData.Artist,
                    new SourceLink(Guid.NewGuid(), pixivData.CanonicalUrl, "pixiv"),
                    pixivData.Note,
                    stagingDir,
                    pixivData.SuggestedWorkKind,
                    pixivData.SuggestedMediaKind,
                    pixivData.SuggestedTags);
            }

            // 2. X post URL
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
                    stagingDir,
                    SuggestedMediaKind: downloadedFiles.Count > 1 ? ArtworkMediaKind.Manga : ArtworkMediaKind.Illustration);
            }

            // 3. Direct pximg.net image links
            var pixivDirectUrls = classified
                .Where(x => x.Kind.Type == XLinkKindType.PixivDirectMedia && x.Kind.MediaUrl is not null)
                .Select(x => x.Kind.MediaUrl!)
                .ToList();
            if (pixivDirectUrls.Count > 0)
            {
                var pixivDirectFiles = new List<string>();
                for (int i = 0; i < pixivDirectUrls.Count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    progress?.Report(new XDownloadProgress(
                        $"画像をダウンロードしています ({i + 1}/{pixivDirectUrls.Count})...",
                        i,
                        pixivDirectUrls.Count));
                    var saved = await DownloadImageAsync(
                        [pixivDirectUrls[i]],
                        stagingDir,
                        i + 1,
                        ct,
                        referer: "https://www.pixiv.net/",
                        cookieHeader: pixivCookieHeader,
                        filePrefix: "pixiv_image");
                    pixivDirectFiles.Add(saved);
                }

                var pixivTitle = pixivDirectFiles.Count > 0
                    ? Path.GetFileNameWithoutExtension(pixivDirectFiles[0])
                    : "pixiv画像";
                return new XDownloadResult(
                    pixivDirectFiles,
                    pixivTitle,
                    string.Empty,
                    new SourceLink(Guid.NewGuid(), pixivDirectUrls[0].ToString(), "pixiv"),
                    string.Empty,
                    stagingDir,
                    SuggestedMediaKind: pixivDirectFiles.Count > 1 ? ArtworkMediaKind.Manga : ArtworkMediaKind.Illustration);
            }

            // 4. Direct pbs.twimg.com media links
            var directUrls = classified
                .Where(x => x.Kind.Type == XLinkKindType.DirectMedia && x.Kind.MediaUrl is not null)
                .Select(x => x.Kind.MediaUrl!)
                .ToList();

            if (directUrls.Count == 0)
            {
                throw new XDownloadException(
                    "対応していない URL です。x.com / twitter.com / pixiv.net の作品リンク、または pbs.twimg.com / i.pximg.net の画像リンクを入力してください。");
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
                stagingDir,
                SuggestedMediaKind: directFiles.Count > 1 ? ArtworkMediaKind.Manga : ArtworkMediaKind.Illustration);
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

    public sealed record ResolvedPixivIllust(
        IReadOnlyList<IReadOnlyList<Uri>> PageUrlCandidates,
        string Artist,
        string SuggestedTitle,
        WorkKind? SuggestedWorkKind,
        ArtworkMediaKind SuggestedMediaKind,
        IReadOnlyList<string> SuggestedTags,
        string CanonicalUrl,
        string Note,
        int PageCount,
        bool IsRestricted);

    private async Task<ResolvedPixivIllust> FetchPixivArtworkAsync(
        string illustId,
        string canonicalUrl,
        string? cookieHeader,
        CancellationToken ct)
    {
        var (json, statusCode) = await FetchPixivJsonAsync(
            $"https://www.pixiv.net/ajax/illust/{illustId}",
            "https://www.pixiv.net/",
            cookieHeader,
            ct);

        if (ExtractPixivErrorMessage(json) is { } errMsg)
        {
            if (statusCode is 401 or 403)
            {
                throw new XDownloadException(
                    $"pixiv 作品を取得できませんでした（HTTP {statusCode}: {errMsg} — 再ログインをお試しください）。",
                    requiresPixivLogin: true);
            }
            throw new XDownloadException($"pixiv 作品を取得できませんでした（{errMsg}）。");
        }

        if (statusCode is < 200 or > 299)
        {
            if (statusCode is 401 or 403)
            {
                throw new XDownloadException(
                    $"pixiv 作品を取得できませんでした（HTTP {statusCode} アクセス拒否 — pixiv を一度ログアウトして再ログインをお試しください）。",
                    requiresPixivLogin: true);
            }
            if (statusCode == 404)
            {
                throw new XDownloadException("pixiv 作品が見つかりませんでした (404)。");
            }
            throw new XDownloadException($"pixiv 作品を取得できませんでした（HTTP {statusCode}）。");
        }

        var parsed = ParsePixivIllustJson(json, illustId, canonicalUrl)
            ?? throw new XDownloadException("pixiv 作品データの解析に失敗しました。");

        if (parsed.IsRestricted)
        {
            if (!string.IsNullOrWhiteSpace(cookieHeader))
            {
                throw new XDownloadException(
                    "この pixiv 作品は現在のアカウント設定（R-18 表示設定が OFF 等）または非公開・削除済みのため取得できません。");
            }
            throw new XDownloadException(
                "年齢制限（R-18等）またはログインが必要な pixiv 作品のため、未ログイン状態では画像を取得できません。「pixiv にログイン」してからお試しください。",
                requiresPixivLogin: true);
        }

        if (parsed.PageCount > 1)
        {
            try
            {
                var (pagesJson, pagesStatus) = await FetchPixivJsonAsync(
                    $"https://www.pixiv.net/ajax/illust/{illustId}/pages",
                    canonicalUrl,
                    cookieHeader,
                    ct);
                if (pagesStatus is >= 200 and <= 299)
                {
                    var pages = ParsePixivPagesJson(pagesJson);
                    if (pages.Count > 0)
                    {
                        return parsed with { PageUrlCandidates = pages };
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { /* fallback to first page url */ }
        }

        if (parsed.PageUrlCandidates.Count == 0)
        {
            throw new XDownloadException("この作品にはダウンロードできる画像が含まれていませんでした。");
        }
        return parsed;
    }

    private async Task<(string Json, int StatusCode)> FetchPixivJsonAsync(
        string url,
        string referer,
        string? cookieHeader,
        CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent", PixivBrowserUserAgent);
        req.Headers.TryAddWithoutValidation("Accept", "application/json");
        req.Headers.TryAddWithoutValidation("Accept-Language", "ja,en-US;q=0.9,en;q=0.8");
        req.Headers.TryAddWithoutValidation("Referer", referer);
        if (!string.IsNullOrWhiteSpace(cookieHeader))
        {
            req.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
        }

        using var resp = await _pixivHttp.SendAsync(req, ct);
        var content = await resp.Content.ReadAsStringAsync(ct);
        return (content, (int)resp.StatusCode);
    }

    private static string? ExtractPixivErrorMessage(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("error", out var err) || err.ValueKind != JsonValueKind.True) return null;

            var msg = root.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String
                ? m.GetString()?.Trim() ?? string.Empty
                : string.Empty;
            return string.IsNullOrEmpty(msg) ? "非公開・削除済み、またはアクセス制限されています" : msg;
        }
        catch
        {
            return null;
        }
    }

    public static ResolvedPixivIllust? ParsePixivIllustJson(string json, string illustId, string canonicalUrl)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.True) return null;
            if (!root.TryGetProperty("body", out var body) || body.ValueKind != JsonValueKind.Object) return null;

            int illustType = body.TryGetProperty("illustType", out var it) && it.ValueKind == JsonValueKind.Number
                ? it.GetInt32()
                : 0;
            var rawTitle = body.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String
                ? t.GetString()?.Trim() ?? string.Empty
                : string.Empty;
            var userName = body.TryGetProperty("userName", out var un) && un.ValueKind == JsonValueKind.String
                ? un.GetString()?.Trim() ?? string.Empty
                : string.Empty;
            var rawDescription = body.TryGetProperty("description", out var desc) && desc.ValueKind == JsonValueKind.String
                ? desc.GetString() ?? string.Empty
                : string.Empty;
            int pageCount = body.TryGetProperty("pageCount", out var pc) && pc.ValueKind == JsonValueKind.Number
                ? pc.GetInt32()
                : 1;

            var candidateUrls = new List<Uri>();
            if (body.TryGetProperty("urls", out var urls) && urls.ValueKind == JsonValueKind.Object)
            {
                if (urls.TryGetProperty("original", out var orig) &&
                    orig.ValueKind == JsonValueKind.String &&
                    Uri.TryCreate(orig.GetString(), UriKind.Absolute, out var origUri))
                {
                    candidateUrls.Add(origUri);
                }
                if (urls.TryGetProperty("regular", out var reg) &&
                    reg.ValueKind == JsonValueKind.String &&
                    Uri.TryCreate(reg.GetString(), UriKind.Absolute, out var regUri) &&
                    !candidateUrls.Contains(regUri))
                {
                    candidateUrls.Add(regUri);
                }
            }

            bool isRestricted = candidateUrls.Count == 0;

            var rawTags = new List<string>();
            if (body.TryGetProperty("tags", out var tagsContainer) &&
                tagsContainer.ValueKind == JsonValueKind.Object &&
                tagsContainer.TryGetProperty("tags", out var tagEntries) &&
                tagEntries.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in tagEntries.EnumerateArray())
                {
                    if (entry.TryGetProperty("tag", out var tagProp) && tagProp.ValueKind == JsonValueKind.String)
                    {
                        var tag = tagProp.GetString()?.Trim();
                        if (!string.IsNullOrEmpty(tag))
                        {
                            rawTags.Add(tag);
                        }
                    }
                }
            }

            bool isOriginal = rawTags.Any(x =>
                string.Equals(x, "オリジナル", StringComparison.Ordinal) ||
                string.Equals(x, "original", StringComparison.OrdinalIgnoreCase));

            bool isManga = illustType == 1 ||
                           pageCount > 1 ||
                           rawTags.Any(x =>
                               string.Equals(x, "漫画", StringComparison.Ordinal) ||
                               string.Equals(x, "マンガ", StringComparison.Ordinal) ||
                               string.Equals(x, "manga", StringComparison.OrdinalIgnoreCase));

            var filteredTags = rawTags
                .Where(x =>
                    !string.Equals(x, "オリジナル", StringComparison.Ordinal) &&
                    !ArtworkMediaKindExtensions.ReservedTagNames.Contains(x) &&
                    !string.Equals(x, "original", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(x, "r-18", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(x, "r-18g", StringComparison.OrdinalIgnoreCase))
                .Take(8)
                .ToList();

            var cleanTitle = string.IsNullOrEmpty(rawTitle) ? $"pixiv_{illustId}" : rawTitle;
            var cleanNote = StripHtmlTags(rawDescription);

            IReadOnlyList<IReadOnlyList<Uri>> pageCandidates = isRestricted
                ? Array.Empty<IReadOnlyList<Uri>>()
                : [candidateUrls];

            return new ResolvedPixivIllust(
                pageCandidates,
                userName,
                cleanTitle,
                isOriginal ? WorkKind.Original : null,
                isManga ? ArtworkMediaKind.Manga : ArtworkMediaKind.Illustration,
                filteredTags,
                canonicalUrl,
                cleanNote,
                pageCount,
                isRestricted);
        }
        catch
        {
            return null;
        }
    }

    public static IReadOnlyList<IReadOnlyList<Uri>> ParsePixivPagesJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Array.Empty<IReadOnlyList<Uri>>();
            if (root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.True) return Array.Empty<IReadOnlyList<Uri>>();
            if (!root.TryGetProperty("body", out var pages) || pages.ValueKind != JsonValueKind.Array) return Array.Empty<IReadOnlyList<Uri>>();

            var result = new List<IReadOnlyList<Uri>>();
            foreach (var page in pages.EnumerateArray())
            {
                if (!page.TryGetProperty("urls", out var urls) || urls.ValueKind != JsonValueKind.Object) continue;
                var candidates = new List<Uri>();
                if (urls.TryGetProperty("original", out var orig) &&
                    orig.ValueKind == JsonValueKind.String &&
                    Uri.TryCreate(orig.GetString(), UriKind.Absolute, out var origUri))
                {
                    candidates.Add(origUri);
                }
                if (urls.TryGetProperty("regular", out var reg) &&
                    reg.ValueKind == JsonValueKind.String &&
                    Uri.TryCreate(reg.GetString(), UriKind.Absolute, out var regUri) &&
                    !candidates.Contains(regUri))
                {
                    candidates.Add(regUri);
                }
                if (candidates.Count > 0)
                {
                    result.Add(candidates);
                }
            }
            return result;
        }
        catch
        {
            return Array.Empty<IReadOnlyList<Uri>>();
        }
    }

    private static string StripHtmlTags(string html)
    {
        if (string.IsNullOrEmpty(html)) return string.Empty;
        var withNewlines = HtmlBreakRegex().Replace(html, "\n");
        var withoutTags = HtmlTagRegex().Replace(withNewlines, string.Empty);
        return WebUtility.HtmlDecode(withoutTags).Trim();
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
        CancellationToken ct,
        string? referer = null,
        string? cookieHeader = null,
        string filePrefix = "x_image")
    {
        var lastError = "HTTPエラー";
        var client = referer is not null ? _pixivHttp : _http;
        foreach (var candidate in candidates)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, candidate);
                if (referer is not null)
                {
                    req.Headers.TryAddWithoutValidation("User-Agent", PixivBrowserUserAgent);
                    req.Headers.TryAddWithoutValidation("Referer", referer);
                }
                if (!string.IsNullOrWhiteSpace(cookieHeader))
                {
                    req.Headers.TryAddWithoutValidation("Cookie", cookieHeader);
                }

                using var resp = await client.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct);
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

                var fileName = $"{filePrefix}_{index:D2}.{ext}";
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
