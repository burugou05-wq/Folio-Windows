using System.Text.Json;
using Folio.Core.Models;
using Xunit;

namespace Folio.Tests;

public class ArtworkModelsAndJsonTests
{
    [Fact]
    public void SourceLink_DetectsAllPlatformsAndSchemeFallback()
    {
        var pixiv = new SourceLink(Guid.NewGuid(), "https://www.pixiv.net/artworks/12345678");
        var x = new SourceLink(Guid.NewGuid(), "https://x.com/artist/status/999");
        var booth = new SourceLink(Guid.NewGuid(), "booth.pm/ja/items/100");
        var skeb = new SourceLink(Guid.NewGuid(), "https://skeb.jp/@user/works/1");
        var custom = new SourceLink(Guid.NewGuid(), "https://example.com/art", "個人サイト");

        Assert.Equal("pixiv", pixiv.PlatformName);
        Assert.Equal("X", x.PlatformName);
        Assert.Equal("BOOTH", booth.PlatformName);
        Assert.Equal("https", booth.Url?.Scheme);
        Assert.Equal("Skeb", skeb.PlatformName);
        Assert.Equal("個人サイト", custom.PlatformName);
    }

    [Fact]
    public void PortableArtwork_NormalizesPathsExcludesVisualAnalysisAndIgnoresUnknownFields()
    {
        var artId = Guid.Parse("550e8400-e29b-41d4-a716-446655440000");
        var pageId = Guid.Parse("22222222-2222-2222-2222-222222222222");

        var artwork = new Artwork
        {
            Id = artId,
            Title = "テスト作品",
            Artist = "絵師A",
            WorkKind = WorkKind.Derivative,
            SourceSeries = "テスト原作",
            Characters = ["キャラ1"],
            Tags = ["青", "夜空"],
            Pages =
            [
                new ArtworkPage(pageId, $"Artworks\\{artId:D}\\page.png", "page.png", 1920, 1080, 12345)
            ],
            VisualAnalysis = new VisualAnalysis
            {
                Labels = ["night"],
                ColorTags = ["青"],
                FeatureVector = [0.1f, 0.2f]
            }
        };

        var portable = PortableArtwork.FromArtwork(artwork);
        var json = JsonSerializer.Serialize(portable, FolioDateCodec.SyncJsonOptions);

        Assert.Equal($"Artworks/{artId.ToString("D")}/page.png", portable.Pages[0].RelativePath);
        Assert.DoesNotContain("featureVector", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("visualAnalysis", json, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("550E8400-E29B-41D4-A716-446655440000", json, StringComparison.Ordinal);

        // Decode with lowercase UUID, fractional + non-fractional ISO8601, and unknown fields
        const string crossPlatformJson = """
            {
              "schemaVersion": 1,
              "id": "550e8400-e29b-41d4-a716-446655440000",
              "title": "Mac互換作品",
              "artist": "@mac_artist",
              "workKind": "original",
              "sourceSeries": "",
              "characters": ["アリス"],
              "tags": ["風景"],
              "sourceLinks": [],
              "pages": [
                {
                  "id": "22222222-2222-2222-2222-222222222222",
                  "relativePath": "Artworks/550E8400-E29B-41D4-A716-446655440000/22222222-2222-2222-2222-222222222222.png",
                  "originalFileName": "img.png",
                  "pixelWidth": 800,
                  "pixelHeight": 600,
                  "fileSizeBytes": 42000
                }
              ],
              "note": "hello",
              "isFavorite": true,
              "createdAt": "2026-11-28T04:40:00Z",
              "updatedAt": "2026-11-28T04:45:00.123456Z",
              "futureUnknownField": { "nested": 123 }
            }
            """;

        var decoded = JsonSerializer.Deserialize<PortableArtwork>(crossPlatformJson, FolioDateCodec.SyncJsonOptions);
        Assert.NotNull(decoded);
        Assert.Equal(artId, decoded!.Id);
        Assert.Equal("Mac互換作品", decoded.Title);
        Assert.True(decoded.IsFavorite);
        Assert.Single(decoded.Characters);
        Assert.Equal(2026, decoded.UpdatedAt.UtcDateTime.Year);
    }

    [Fact]
    public void LegacyMacJsonWithoutCharactersField_DecodesCleanly()
    {
        const string legacyJson = """
            [
              {
                "id": "00000000-0000-0000-0000-000000000001",
                "title": "旧バージョン作品",
                "artist": "作者X",
                "workKind": "original",
                "sourceSeries": "",
                "tags": ["風景"],
                "sourceLinks": [],
                "pages": [],
                "note": "",
                "isFavorite": false,
                "createdAt": "2026-11-28T00:00:00Z",
                "updatedAt": "2026-11-28T00:00:00Z"
              }
            ]
            """;

        var list = JsonSerializer.Deserialize<List<Artwork>>(legacyJson, FolioDateCodec.SyncJsonOptions);
        Assert.NotNull(list);
        Assert.Single(list!);
        Assert.Empty(list[0].Characters);
    }

    [Fact]
    public void ArtworkMediaKind_DerivesFromReservedTagsAndHidesFromUserVisibleTags()
    {
        var baseArt = new Artwork
        {
            Title = "種別テスト",
            Tags = ["青", "風景"]
        };

        Assert.Equal(ArtworkMediaKind.Illustration, baseArt.MediaKind);
        Assert.Equal(["青", "風景"], baseArt.UserVisibleTags);

        var mangaArt = baseArt.WithMediaKind(ArtworkMediaKind.Manga);
        Assert.Equal(ArtworkMediaKind.Manga, mangaArt.MediaKind);
        Assert.Contains("漫画", mangaArt.Tags);
        Assert.DoesNotContain("イラスト", mangaArt.Tags);
        Assert.Equal(["青", "風景"], mangaArt.UserVisibleTags);

        var portable = PortableArtwork.FromArtwork(mangaArt);
        var json = JsonSerializer.Serialize(portable, FolioDateCodec.SyncJsonOptions);
        var roundTripped = JsonSerializer.Deserialize<PortableArtwork>(json, FolioDateCodec.SyncJsonOptions)!.ToArtwork();
        Assert.Equal(ArtworkMediaKind.Manga, roundTripped.MediaKind);
        Assert.Equal(["青", "風景"], roundTripped.UserVisibleTags);
    }
}
