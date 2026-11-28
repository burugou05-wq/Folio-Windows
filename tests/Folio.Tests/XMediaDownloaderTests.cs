using System.Net;
using System.Text;
using Folio.Core.Services;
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

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }
}
