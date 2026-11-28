using System.Diagnostics;
using Folio.Core.Models;
using Folio.Core.Services;
using Folio.Storage;
using Xunit;

namespace Folio.Tests;

public class ScalePerformanceTests : IDisposable
{
    private readonly string _tempRoot;

    public ScalePerformanceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"FolioScaleTest-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, true); } catch { }
    }

    [Theory]
    [InlineData(100)]
    [InlineData(1000)]
    [InlineData(10000)]
    public async Task LibraryScale_SaveLoadAndSearchRemainFast(int count)
    {
        var storage = new LibraryStorage(Path.Combine(_tempRoot, $"Scale_{count}"));
        var artworks = new List<Artwork>(count);
        var vec = new float[256];
        vec[0] = 1.0f;

        for (int i = 0; i < count; i++)
        {
            artworks.Add(new Artwork
            {
                Id = Guid.NewGuid(),
                Title = $"イラスト作品_{i:D5}",
                Artist = $"絵師_{i % 50}",
                WorkKind = i % 2 == 0 ? WorkKind.Original : WorkKind.Derivative,
                SourceSeries = i % 2 == 0 ? "" : $"原作_{i % 20}",
                Tags = [$"タグ_{i % 30}", i % 5 == 0 ? "夜空" : "青空"],
                Pages = [new ArtworkPage(Guid.NewGuid(), $"Artworks/dummy/{i}.png", $"{i}.png", 1920, 1080, 102400)],
                VisualAnalysis = new VisualAnalysis
                {
                    Labels = [i % 5 == 0 ? "夜空" : "青空"],
                    ColorTags = [i % 5 == 0 ? "青" : "水色"],
                    FeatureVector = vec
                }
            });
        }

        var swSave = Stopwatch.StartNew();
        await storage.SaveArtworksAsync(artworks);
        swSave.Stop();

        var swLoad = Stopwatch.StartNew();
        var loaded = await storage.LoadArtworksAsync();
        swLoad.Stop();
        Assert.Equal(count, loaded.Count);

        var engine = new SemanticSearchEngine();
        var swText = Stopwatch.StartNew();
        var textHits = engine.Search("夜空 絵師_10", loaded, SearchMode.Text);
        swText.Stop();
        Assert.NotEmpty(textHits);

        var swAi = Stopwatch.StartNew();
        var aiHits = engine.Search("夜空", loaded, SearchMode.Ai, vec);
        swAi.Stop();
        Assert.NotEmpty(aiHits);

        // Reasonable upper bounds even on 10,000 items
        Assert.True(swLoad.ElapsedMilliseconds < 15000, $"Load {count} took {swLoad.ElapsedMilliseconds}ms");
        Assert.True(swText.ElapsedMilliseconds < 2000, $"Text search {count} took {swText.ElapsedMilliseconds}ms");
        Assert.True(swAi.ElapsedMilliseconds < 3000, $"AI search {count} took {swAi.ElapsedMilliseconds}ms");
    }
}
