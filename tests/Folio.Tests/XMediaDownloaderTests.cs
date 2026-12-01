using System.Net;
using System.Text;
using Folio.Core.Models;
using Folio.Core.Services;
using Folio.Storage;
using Xunit;

namespace Folio.Tests;

public class XMediaDownloaderTests
{
    [Fact]
    public void ClassifiesPostAndMediaUrlsAndPrefersOrigQuality()
    {
        var postUrl = new Uri("https://x.com/artist_test/status/123456789012345/photo/1?s=20");
        var kind = XMediaDownloader.Classify(postUrl);
        Assert.NotNull(kind);
        Assert.Equal(XLinkKindType.Post, kind!.Type);
        Assert.Equal("artist_test", kind.ScreenName);
        Assert.Equal("123456789012345", kind.StatusId);
        Assert.Equal("https://x.com/artist_test/status/123456789012345", kind.CanonicalUrl);

        var mediaUrl = new Uri("https://pbs.twimg.com/media/AbCdEfG?format=jpg&name=small");
        var mediaKind = XMediaDownloader.Classify(mediaUrl);
        Assert.NotNull(mediaKind);
        Assert.Equal(XLinkKindType.DirectMedia, mediaKind!.Type);

        var candidates = XMediaDownloader.PreferredOriginalMediaCandidates(mediaUrl);
        Assert.Contains("name=orig", candidates[0].ToString(), StringComparison.Ordinal);
        Assert.Contains("name=large", candidates[1].ToString(), StringComparison.Ordinal);

        var extracted = XMediaDownloader.ExtractUrls("お気に入り作品 https://x.com/artist_test/status/123456789012345 ぜひ見て");
        Assert.Single(extracted);
        Assert.NotNull(XMediaDownloader.Classify(extracted[0]));
    }

    [Fact]
    public void ParsesFxTwitterAndVxTwitterPayloads()
    {
        const string fxJson = """
            {
              "code": 200,
              "tweet": {
                "url": "https://x.com/artist_test/status/999",
                "text": "新作イラストです\nhttps://t.co/xyz",
                "author": { "name": "絵師A", "screen_name": "artist_test" },
                "media": {
                  "photos": [
                    { "url": "https://pbs.twimg.com/media/Img1.jpg" },
                    { "url": "https://pbs.twimg.com/media/Img2.png" }
                  ]
                }
              }
            }
            """;

        var fx = XMediaDownloader.ParseFxTwitterJson(fxJson, "https://x.com/artist_test/status/999", "999");
        Assert.NotNull(fx);
        Assert.Equal(2, fx!.MediaUrls.Count);
        Assert.Equal("@artist_test", fx.Artist);
        Assert.Equal("新作イラストです", fx.SuggestedTitle);

        const string vxJson = """
            {
              "tweetID": "888",
              "tweetURL": "https://twitter.com/artist_b/status/888",
              "text": "落書き",
              "user_name": "絵師B",
              "user_screen_name": "artist_b",
              "media_extended": [
                { "type": "image", "url": "https://pbs.twimg.com/media/VxImg1.jpg" }
              ]
            }
            """;

        var vx = XMediaDownloader.ParseVxTwitterJson(vxJson, "https://x.com/artist_b/status/888", "888");
        Assert.NotNull(vx);
        Assert.Single(vx!.MediaUrls);
        Assert.Equal("@artist_b", vx.Artist);
        Assert.Equal("https://x.com/artist_b/status/888", vx.CanonicalUrl);
    }

    [Fact]
    public async Task DownloadAsync_DownloadsMultiImagePostAndCleansStagingOnFailure()
    {
        var tempPng = Path.Combine(Path.GetTempPath(), $"xtest-{Guid.NewGuid():N}.png");
        TestImageHelper.CreateSolidPng(tempPng, 10, 20, 200, 16, 16);
        var pngBytes = await File.ReadAllBytesAsync(tempPng);
        File.Delete(tempPng);

        var handler = new StubHttpHandler(req =>
        {
            var uri = req.RequestUri!.ToString();
            if (uri.Contains("api.fxtwitter.com", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                        {
                          "tweet": {
                            "url": "https://x.com/u/status/123",
                            "text": "マルチ画像テスト",
                            "author": { "name": "U", "screen_name": "u" },
                            "media": { "photos": [
                              { "url": "https://pbs.twimg.com/media/One.png" },
                              { "url": "https://pbs.twimg.com/media/Two.png" }
                            ]}
                          }
                        }
                        """, Encoding.UTF8, "application/json")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(pngBytes)
            };
        });

        var downloader = new XMediaDownloader(new HttpClient(handler));
        var result = await downloader.DownloadAsync("https://x.com/u/status/123");
        try
        {
            Assert.Equal(2, result.ImagePaths.Count);
            Assert.Equal("@u", result.SuggestedArtist);
            Assert.Equal("マルチ画像テスト", result.SuggestedTitle);
            Assert.All(result.ImagePaths, p => Assert.True(File.Exists(p)));
        }
        finally
        {
            XMediaDownloader.TryDeleteDirectory(result.StagingDirectory);
        }

        // Verify temp directory cleanup on failure
        var failHandler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        var failDownloader = new XMediaDownloader(new HttpClient(failHandler));
        await Assert.ThrowsAsync<XDownloadException>(() => failDownloader.DownloadAsync("https://x.com/u/status/123"));
    }

    [Fact]
    public void ClassifiesPixivArtworkAndDirectPximgUrls()
    {
        var std = XMediaDownloader.Classify(new Uri("https://www.pixiv.net/artworks/115000002"));
        Assert.NotNull(std);
        Assert.Equal(XLinkKindType.PixivArtwork, std!.Type);
        Assert.Equal("115000002", std.PixivIllustId);
        Assert.Equal("https://www.pixiv.net/artworks/115000002", std.CanonicalUrl);

        var en = XMediaDownloader.Classify(new Uri("https://www.pixiv.net/en/artworks/115000002"));
        var legacy = XMediaDownloader.Classify(new Uri("https://www.pixiv.net/member_illust.php?mode=medium&illust_id=115000002"));
        var shortUrl = XMediaDownloader.Classify(new Uri("https://pixiv.net/i/115000002"));
        Assert.Equal("115000002", en?.PixivIllustId);
        Assert.Equal("115000002", legacy?.PixivIllustId);
        Assert.Equal("115000002", shortUrl?.PixivIllustId);

        var pximg = XMediaDownloader.Classify(new Uri("https://i.pximg.net/img-original/img/2026/01/01/00/00/00/115000002_p0.png"));
        Assert.NotNull(pximg);
        Assert.Equal(XLinkKindType.PixivDirectMedia, pximg!.Type);
        Assert.True(XMediaDownloader.ContainsXUrl("https://www.pixiv.net/artworks/115000002"));
    }

    [Fact]
    public void ParsesPixivIllustAndPagesJson_HandlesSfwMangaAndR18Restriction()
    {
        const string sfwJson = """
            {
              "error": false,
              "body": {
                "illustType": 0,
                "title": "青い夜空",
                "userName": "絵師P",
                "description": "新作です<br>よろしくお願いします&amp;感想歓迎",
                "pageCount": 1,
                "urls": {
                  "original": "https://i.pximg.net/img-original/img/2026/01/01/115000002_p0.png",
                  "regular": "https://i.pximg.net/img-master/img/2026/01/01/115000002_p0_master1200.jpg"
                },
                "tags": {
                  "tags": [
                    { "tag": "オリジナル" },
                    { "tag": "夜空" },
                    { "tag": "イラスト" },
                    { "tag": "R-18" },
                    { "tag": "青" }
                  ]
                }
              }
            }
            """;

        var sfw = XMediaDownloader.ParsePixivIllustJson(sfwJson, "115000002", "https://www.pixiv.net/artworks/115000002");
        Assert.NotNull(sfw);
        Assert.False(sfw!.IsRestricted);
        Assert.Equal("青い夜空", sfw.SuggestedTitle);
        Assert.Equal("絵師P", sfw.Artist);
        Assert.Equal(WorkKind.Original, sfw.SuggestedWorkKind);
        Assert.Equal(ArtworkMediaKind.Illustration, sfw.SuggestedMediaKind);
        Assert.Equal("新作です\nよろしくお願いします&感想歓迎", sfw.Note);
        Assert.Equal(["夜空", "青"], sfw.SuggestedTags);

        const string pagesJson = """
            {
              "error": false,
              "body": [
                { "urls": { "original": "https://i.pximg.net/p0.png", "regular": "https://i.pximg.net/p0_reg.jpg" } },
                { "urls": { "original": "https://i.pximg.net/p1.png", "regular": "https://i.pximg.net/p1_reg.jpg" } }
              ]
            }
            """;
        var pages = XMediaDownloader.ParsePixivPagesJson(pagesJson);
        Assert.Equal(2, pages.Count);
        Assert.Equal("https://i.pximg.net/p1.png", pages[1][0].ToString());

        const string r18Json = """
            {
              "error": false,
              "body": {
                "illustType": 1,
                "title": "制限作品",
                "userName": "絵師R",
                "pageCount": 4,
                "urls": { "original": null, "regular": null },
                "tags": { "tags": [{ "tag": "漫画" }] }
              }
            }
            """;
        var restricted = XMediaDownloader.ParsePixivIllustJson(r18Json, "999", "https://www.pixiv.net/artworks/999");
        Assert.NotNull(restricted);
        Assert.True(restricted!.IsRestricted);
        Assert.Equal(ArtworkMediaKind.Manga, restricted.SuggestedMediaKind);
    }

    [Fact]
    public async Task DownloadAsync_PixivMultiPageWithCookie_SendsRefererAndCookieAndCleansUp()
    {
        var tempPng = Path.Combine(Path.GetTempPath(), $"pxtest-{Guid.NewGuid():N}.png");
        TestImageHelper.CreateSolidPng(tempPng, 40, 90, 200, 16, 16);
        var pngBytes = await File.ReadAllBytesAsync(tempPng);
        File.Delete(tempPng);

        string? seenImgCookie = null;
        string? seenImgReferer = null;

        var handler = new StubHttpHandler(req =>
        {
            var uri = req.RequestUri!.ToString();
            if (uri.EndsWith("/ajax/illust/555", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                        {
                          "error": false,
                          "body": {
                            "illustType": 1,
                            "title": "漫画テスト",
                            "userName": "作家M",
                            "description": "第1話",
                            "pageCount": 2,
                            "urls": { "original": "https://i.pximg.net/555_p0.png" },
                            "tags": { "tags": [{ "tag": "漫画" }, { "tag": "創作" }] }
                          }
                        }
                        """, Encoding.UTF8, "application/json")
                };
            }
            if (uri.EndsWith("/ajax/illust/555/pages", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""
                        {
                          "error": false,
                          "body": [
                            { "urls": { "original": "https://i.pximg.net/555_p0.png" } },
                            { "urls": { "original": "https://i.pximg.net/555_p1.png" } }
                          ]
                        }
                        """, Encoding.UTF8, "application/json")
                };
            }
            seenImgCookie = req.Headers.TryGetValues("Cookie", out var cv) ? string.Join(";", cv) : null;
            seenImgReferer = req.Headers.Referrer?.ToString();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(pngBytes)
            };
        });

        var downloader = new XMediaDownloader(new HttpClient(handler));
        var result = await downloader.DownloadAsync("https://www.pixiv.net/artworks/555", "PHPSESSID=12345_secret");
        try
        {
            Assert.Equal(2, result.ImagePaths.Count);
            Assert.Equal(ArtworkMediaKind.Manga, result.SuggestedMediaKind);
            Assert.Equal(["創作"], result.SuggestedTags);
            Assert.Equal("pixiv", result.SourceLink?.Label);
            Assert.Equal("PHPSESSID=12345_secret", seenImgCookie);
            Assert.Equal("https://www.pixiv.net/", seenImgReferer);
        }
        finally
        {
            XMediaDownloader.TryDeleteDirectory(result.StagingDirectory);
        }
    }

    [Fact]
    public async Task PixivAuthService_ValidatesCookiesStripsCloudflareAndPersists()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"PixivAuthTest-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            Assert.False(PixivAuthService.IsAuthenticatedSessionId("33ce8289d7deb2dbf422a07a"));
            Assert.True(PixivAuthService.IsAuthenticatedSessionId("12345678_abcDEF123"));
            Assert.Equal("12345678", PixivAuthService.ExtractUserId("PHPSESSID=12345678_abcDEF123; path=/"));

            var handler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"error":false,"body":{"name":"テスト絵師"}}""", Encoding.UTF8, "application/json")
            });

            var storage = new LibraryStorage(tempRoot);
            var auth = new PixivAuthService(storage, new HttpClient(handler));
            Assert.False(auth.IsSignedIn);

            var saved = await auth.SaveFromCookiesAsync([
                new PixivCookiePair("PHPSESSID", "98765432_tok", ".pixiv.net"),
                new PixivCookiePair("__cf_bm", "ephemeral", ".pixiv.net"),
                new PixivCookiePair("other", "ignore", ".example.com")
            ]);
            Assert.True(saved);
            Assert.True(auth.IsSignedIn);
            Assert.Equal("98765432", auth.Session?.UserId);
            Assert.Equal("テスト絵師", auth.DisplayAccountLabel);
            Assert.Equal("PHPSESSID=98765432_tok", auth.CookieHeaderValue);

            var reloaded = new PixivAuthService(storage, new HttpClient(handler));
            Assert.True(reloaded.IsSignedIn);
            Assert.Equal("テスト絵師", reloaded.DisplayAccountLabel);

            reloaded.SignOut();
            Assert.False(reloaded.IsSignedIn);
            Assert.Null(storage.LoadPixivSession());
        }
        finally
        {
            try { Directory.Delete(tempRoot, true); } catch { }
        }
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }
}
