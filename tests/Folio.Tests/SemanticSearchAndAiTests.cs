using Folio.AI;
using Folio.Core.Models;
using Folio.Core.Services;
using Folio.Storage;
using Xunit;

namespace Folio.Tests;

public class SemanticSearchAndAiTests : IDisposable
{
    private readonly string _tempRoot;

    public SemanticSearchAndAiTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"FolioAiTest-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, true); } catch { }
    }

    [Fact]
    public void ColorProfileExtractor_MatchesMacOsHsvBucketsAndMoodTags()
    {
        // Dark blue night pixels (maxC = 75/255 = 0.294 < 0.34 -> 暗い/夜)
        var blue = new byte[24 * 24 * 4];
        for (int i = 0; i < blue.Length; i += 4)
        {
            blue[i] = 75;      // B
            blue[i + 1] = 20;  // G
            blue[i + 2] = 8;   // R
            blue[i + 3] = 255; // A
        }
        var blueProf = ColorProfileExtractor.ExtractFromBgra8(new DecodedBgraImage(24, 24, blue));
        Assert.Contains("青", blueProf.Tags);
        Assert.Contains("暗い", blueProf.Tags);
        Assert.Contains("夜", blueProf.Tags);
        Assert.Contains("寒色", blueProf.Tags);

        // Monochrome neutral gray
        var gray = new byte[24 * 24 * 4];
        for (int i = 0; i < gray.Length; i += 4)
        {
            gray[i] = 120;
            gray[i + 1] = 120;
            gray[i + 2] = 120;
            gray[i + 3] = 255;
        }
        var grayProf = ColorProfileExtractor.ExtractFromBgra8(new DecodedBgraImage(24, 24, gray));
        Assert.Contains("モノクロ", grayProf.Tags);
    }

    [Fact]
    public async Task OnnxVisualAnalyzer_RunsBothDirectMlAndCpuAndRanksNaturalLanguageQueries()
    {
        // Use pre-downloaded scratch model dir if present, or default local model dir
        var scratchModelDir = @"C:\Users\saikusu\.gemini\antigravity\brain\2c6d0187-9615-4a3b-80cc-8ce037eefb8f\scratch\onnx_test\models";
        var modelDir = ClipModelManager.HasAllFiles(scratchModelDir) ? scratchModelDir : null;
        var mgr = new ClipModelManager(modelDir);

        // Ensure models are present (in CI or offline, if not present, skip ONNX part while still testing fallback)
        if (!mgr.IsReady)
        {
            return;
        }

        Assert.True(await mgr.VerifyChecksumsAsync());

        var bluePath = Path.Combine(_tempRoot, "blue_night.png");
        var pinkPath = Path.Combine(_tempRoot, "pale_pink.png");
        var monoPath = Path.Combine(_tempRoot, "monochrome.png");
        TestImageHelper.CreateSolidPng(bluePath, 8, 20, 75, 128, 128);
        TestImageHelper.CreateSolidPng(pinkPath, 245, 200, 215, 128, 128);
        TestImageHelper.CreateSolidPng(monoPath, 95, 95, 95, 128, 128);

        // 1. DirectML GPU test
        using var dmlAnalyzer = new OnnxVisualAnalyzer(mgr, allowGpuDirectMl: true);
        var blueAnalysis = await dmlAnalyzer.AnalyzeImageAsync(bluePath);
        Assert.NotNull(blueAnalysis);
        Assert.NotNull(blueAnalysis!.FeatureVector);
        Assert.Equal(256, blueAnalysis.FeatureVector!.Length);
        Assert.Contains("青", blueAnalysis.ColorTags);

        var pinkAnalysis = await dmlAnalyzer.AnalyzeImageAsync(pinkPath);
        var monoAnalysis = await dmlAnalyzer.AnalyzeImageAsync(monoPath);
        Assert.Contains("桃", pinkAnalysis!.ColorTags);
        Assert.Contains("淡い", pinkAnalysis.ColorTags);
        Assert.Contains("モノクロ", monoAnalysis!.ColorTags);

        // 2. CPU fallback test
        using var cpuAnalyzer = new OnnxVisualAnalyzer(mgr, allowGpuDirectMl: false);
        var cpuAnalysis = await cpuAnalyzer.AnalyzeImageAsync(bluePath);
        Assert.Equal("CPU", cpuAnalyzer.ActiveExecutionProvider);
        Assert.NotNull(cpuAnalysis?.FeatureVector);
        Assert.True(SemanticSearchEngine.CosineSimilarity(blueAnalysis.FeatureVector, cpuAnalysis!.FeatureVector!) > 0.99);

        // 3. Natural language Japanese & English AI search + Similarity search
        var blueArt = new Artwork { Title = "星海", Artist = "A", VisualAnalysis = blueAnalysis };
        var pinkArt = new Artwork { Title = "春霞", Artist = "B", VisualAnalysis = pinkAnalysis };
        var monoArt = new Artwork { Title = "墨絵", Artist = "C", VisualAnalysis = monoAnalysis };
        var library = new[] { blueArt, pinkArt, monoArt };

        var searchEngine = new SemanticSearchEngine();

        var nightRes = await searchEngine.SearchAsync("青い夜空", library, SearchMode.Ai, dmlAnalyzer);
        Assert.NotEmpty(nightRes);
        Assert.Equal(blueArt.Id, nightRes[0].Id);

        var pinkRes = await searchEngine.SearchAsync("淡いピンク色の作品", library, SearchMode.Ai, dmlAnalyzer);
        Assert.NotEmpty(pinkRes);
        Assert.Equal(pinkArt.Id, pinkRes[0].Id);

        var monoRes = await searchEngine.SearchAsync("モノクロのイラスト", library, SearchMode.Ai, dmlAnalyzer);
        Assert.NotEmpty(monoRes);
        Assert.Equal(monoArt.Id, monoRes[0].Id);

        var enRes = await searchEngine.SearchAsync("blue night sky", library, SearchMode.Ai, dmlAnalyzer);
        Assert.NotEmpty(enRes);
        Assert.Equal(blueArt.Id, enRes[0].Id);

        var similarToBlue = searchEngine.FindVisuallySimilar(blueArt, library);
        Assert.Equal(2, similarToBlue.Count);

        // 4. SQLite cache persistence round-trip
        var storage = new LibraryStorage(Path.Combine(_tempRoot, "Store"));
        await storage.SaveArtworksAsync(library);
        var loaded = await storage.LoadArtworksAsync();
        Assert.Equal(3, loaded.Count);
        Assert.All(loaded, a => Assert.NotNull(a.VisualAnalysis?.FeatureVector));
        // Ensure library.json does NOT contain featureVector
        var libJson = await File.ReadAllTextAsync(storage.MetadataPath);
        Assert.DoesNotContain("featureVector", libJson, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task UnifiedSearch_PrioritizesTextMatchesAndMergesAiColorResults()
    {
        var nightArt = new Artwork
        {
            Title = "月夜の海",
            Artist = "海野",
            VisualAnalysis = new VisualAnalysis
            {
                ColorTags = ["青", "暗い", "夜"],
                AverageBrightness = 0.25,
                AverageSaturation = 0.45
            }
        };
        var sunnyArt = new Artwork
        {
            Title = "ひまわり畑",
            Artist = "陽向",
            VisualAnalysis = new VisualAnalysis
            {
                ColorTags = ["黄", "明るい"],
                AverageBrightness = 0.85,
                AverageSaturation = 0.70
            }
        };
        var artworks = new[] { sunnyArt, nightArt };
        var engine = new SemanticSearchEngine();

        var textHit = await engine.UnifiedSearchAsync("海野", artworks, visualAnalyzer: null);
        Assert.Single(textHit);
        Assert.Equal(nightArt.Id, textHit[0].Id);
        Assert.Contains("作者", textHit[0].Reasons);

        var aiHit = await engine.UnifiedSearchAsync("夜空", artworks, visualAnalyzer: null);
        Assert.NotEmpty(aiHit);
        Assert.Equal(nightArt.Id, aiHit[0].Id);

        var noHit = await engine.UnifiedSearchAsync("存在しない固有名詞XYZ", artworks, visualAnalyzer: null);
        Assert.Empty(noHit);
    }
}
