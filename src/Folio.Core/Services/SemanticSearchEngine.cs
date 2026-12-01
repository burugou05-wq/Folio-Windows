using System.Text.RegularExpressions;
using Folio.Core.Interfaces;
using Folio.Core.Models;

namespace Folio.Core.Services;

public sealed partial class SemanticSearchEngine
{
    private static readonly (string[] Ja, string[] En)[] ConceptBridge =
    [
        (["夜", "夜空", "夜景", "深夜", "星空", "月夜"], ["night", "nightsky", "starry", "moon", "dark", "sky", "outdoor", "夜", "暗い"]),
        (["空", "青空", "雲", "夕焼け", "夕暮れ"], ["sky", "cloud", "clouds", "sunset", "sunrise", "outdoor", "blue", "青", "水色"]),
        (["海", "水", "水中", "水面", "浜辺", "夏"], ["sea", "ocean", "water", "beach", "wave", "coast", "blue", "水色", "青"]),
        (["森", "木", "自然", "森林", "植物", "花", "桜"], ["forest", "tree", "trees", "plant", "flower", "blossom", "leaf", "nature", "green", "緑"]),
        (["街", "都市", "建物", "背景", "室内", "部屋"], ["city", "building", "architecture", "street", "room", "interior", "urban"]),
        (["人物", "女の子", "男の子", "キャラクター", "顔", "ポートレート", "立ち絵"], ["person", "portrait", "face", "human", "girl", "boy", "character", "people"]),
        (["猫", "ねこ", "動物", "犬", "鳥"], ["cat", "feline", "animal", "dog", "bird", "pet", "wildlife"]),
        (["食べ物", "料理", "スイーツ", "お菓子", "カフェ"], ["food", "dish", "dessert", "cake", "drink", "coffee", "fruit"]),
        (["モノクロ", "白黒", "線画", "ラフ", "スケッチ"], ["monochrome", "sketch", "drawing", "illustration", "art", "black", "white", "モノクロ"]),
        (["イラスト", "絵", "アート", "絵画"], ["illustration", "art", "painting", "drawing", "anime", "cartoon"]),
        (["赤", "紅", "炎", "朱"], ["red", "crimson", "fire", "flame", "赤", "暖色"]),
        (["青", "蒼", "藍", "紺", "青い"], ["blue", "azure", "indigo", "cyan", "青", "水色", "寒色"]),
        (["緑", "翠", "みどり"], ["green", "emerald", "forest", "緑"]),
        (["黄", "金", "光"], ["yellow", "gold", "bright", "light", "黄", "明るい"]),
        (["紫", "バイオレット"], ["purple", "violet", "lavender", "紫"]),
        (["ピンク", "桃", "桜色", "淡いピンク"], ["pink", "rose", "sakura", "桃", "淡い"]),
        (["暗い", "ダーク", "闇", "影", "暗い雰囲気"], ["dark", "shadow", "night", "暗い", "夜"]),
        (["明るい", "爽やか", "透明感"], ["bright", "light", "clear", "vivid", "明るい", "鮮やか", "水色", "淡い"]),
        (["淡い", "パステル", "優しい", "柔らか"], ["pastel", "soft", "pale", "淡い"]),
        (["ファンタジー", "魔法", "剣", "ファンタジー風"], ["fantasy", "magic", "sword", "costume", "castle", "dragon"]),
        (["sf", "メカ", "ロボット", "サイバー", "未来"], ["robot", "machine", "cyber", "futuristic", "technology", "vehicle"])
    ];

    [GeneratedRegex(@"[\s、。・,./]+")]
    private static partial Regex TokenSplitRegex();

    public IReadOnlyList<ArtworkSearchResult> Search(
        string query,
        IReadOnlyList<Artwork> artworks,
        SearchMode mode,
        float[]? queryEmbedding = null)
    {
        var trimmed = query.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return artworks.Select(a => new ArtworkSearchResult(a)).ToList();
        }

        return mode switch
        {
            SearchMode.Unified => UnifiedSearch(trimmed, artworks, queryEmbedding),
            SearchMode.Text => TextSearch(trimmed, artworks),
            SearchMode.Ai => AiSearch(trimmed, artworks, queryEmbedding),
            _ => UnifiedSearch(trimmed, artworks, queryEmbedding)
        };
    }

    public async Task<IReadOnlyList<ArtworkSearchResult>> SearchAsync(
        string query,
        IReadOnlyList<Artwork> artworks,
        SearchMode mode,
        IVisualAnalyzer? visualAnalyzer,
        CancellationToken ct = default)
    {
        var trimmed = query.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return artworks.Select(a => new ArtworkSearchResult(a)).ToList();
        }

        if (mode == SearchMode.Text)
        {
            return TextSearch(trimmed, artworks);
        }

        float[]? queryEmbedding = null;
        if (visualAnalyzer is not null && visualAnalyzer.IsSemanticModelReady)
        {
            queryEmbedding = await visualAnalyzer.EncodeTextQueryAsync(trimmed, ct);
        }

        return mode == SearchMode.Ai
            ? AiSearch(trimmed, artworks, queryEmbedding)
            : UnifiedSearch(trimmed, artworks, queryEmbedding);
    }

    /// <summary>
    /// Unified search combining strict metadata matching (prioritized) and on-device AI/color/tone matching.
    /// </summary>
    public async Task<IReadOnlyList<ArtworkSearchResult>> UnifiedSearchAsync(
        string query,
        IReadOnlyList<Artwork> artworks,
        IVisualAnalyzer? visualAnalyzer,
        CancellationToken ct = default)
    {
        var trimmed = query.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return artworks.Select(a => new ArtworkSearchResult(a)).ToList();
        }

        float[]? queryEmbedding = null;
        if (visualAnalyzer is not null && visualAnalyzer.IsSemanticModelReady)
        {
            queryEmbedding = await visualAnalyzer.EncodeTextQueryAsync(trimmed, ct);
        }
        return UnifiedSearch(trimmed, artworks, queryEmbedding);
    }

    public IReadOnlyList<ArtworkSearchResult> UnifiedSearch(
        string query,
        IReadOnlyList<Artwork> artworks,
        float[]? queryEmbedding = null)
    {
        var trimmed = query.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return artworks.Select(a => new ArtworkSearchResult(a)).ToList();
        }

        var textResults = TextSearch(trimmed, artworks);
        var aiResults = AiSearch(trimmed, artworks, queryEmbedding);

        var aiById = aiResults.ToDictionary(r => r.Id);
        var seen = new HashSet<Guid>();
        var merged = new List<ArtworkSearchResult>();

        foreach (var textHit in textResults)
        {
            seen.Add(textHit.Id);
            aiById.TryGetValue(textHit.Id, out var aiHit);
            var combinedReasons = textHit.Reasons.ToList();
            if (aiHit is not null)
            {
                foreach (var reason in aiHit.Reasons)
                {
                    if (reason != "メタデータ一致" && !combinedReasons.Contains(reason, StringComparer.Ordinal))
                    {
                        combinedReasons.Add(reason);
                    }
                }
            }

            var combinedScore = 10.0 + textHit.Score * 2.0 + (aiHit?.Score ?? 0.0) * 0.5;
            merged.Add(new ArtworkSearchResult(textHit.Artwork, combinedScore, combinedReasons));
        }

        foreach (var aiHit in aiResults)
        {
            if (seen.Add(aiHit.Id))
            {
                merged.Add(aiHit);
            }
        }

        return merged.OrderByDescending(r => r.Score).ToList();
    }

    public IReadOnlyList<ArtworkSearchResult> FindVisuallySimilar(
        Artwork target,
        IReadOnlyList<Artwork> artworks,
        int limit = 24)
    {
        var targetAnalysis = target.VisualAnalysis;
        if (targetAnalysis is null)
        {
            return Array.Empty<ArtworkSearchResult>();
        }

        var targetVec = targetAnalysis.FeatureVector;
        var hasVector = targetVec is { Length: > 0 };

        var results = new List<ArtworkSearchResult>();
        foreach (var candidate in artworks)
        {
            if (candidate.Id == target.Id) continue;
            var cAnalysis = candidate.VisualAnalysis;
            if (cAnalysis is null) continue;

            double similarity;
            if (hasVector && cAnalysis.FeatureVector is { Length: > 0 } cVec && cVec.Length == targetVec!.Length)
            {
                similarity = CosineSimilarity(targetVec, cVec);
            }
            else
            {
                // Fallback when model weights have not been downloaded yet: compare color & tone profile
                var targetColors = targetAnalysis.ColorTags.ToHashSet(StringComparer.Ordinal);
                var candColors = cAnalysis.ColorTags.ToHashSet(StringComparer.Ordinal);
                var unionCount = targetColors.Union(candColors).Count();
                var jaccard = unionCount > 0 ? (double)targetColors.Intersect(candColors).Count() / unionCount : 0.0;
                var brightSim = 1.0 - Math.Abs(targetAnalysis.AverageBrightness - cAnalysis.AverageBrightness);
                var satSim = 1.0 - Math.Abs(targetAnalysis.AverageSaturation - cAnalysis.AverageSaturation);
                similarity = 0.55 * jaccard + 0.25 * brightSim + 0.20 * satSim;
            }

            var reasons = new List<string>();
            var sharedColors = targetAnalysis.ColorTags
                .Intersect(cAnalysis.ColorTags, StringComparer.Ordinal)
                .OrderBy(x => x, StringComparer.Ordinal)
                .Take(2)
                .ToList();
            if (sharedColors.Count > 0)
            {
                reasons.Add("色調: " + string.Join("・", sharedColors));
            }
            if (!string.IsNullOrWhiteSpace(candidate.Artist) &&
                string.Equals(candidate.Artist.Trim(), target.Artist.Trim(), StringComparison.Ordinal))
            {
                reasons.Add("同じ作者");
            }
            if (reasons.Count == 0)
            {
                reasons.Add("視覚特徴の類似");
            }

            results.Add(new ArtworkSearchResult(candidate, similarity, reasons));
        }

        return results
            .OrderByDescending(r => r.Score)
            .Take(limit)
            .ToList();
    }

    private static IReadOnlyList<ArtworkSearchResult> TextSearch(string query, IReadOnlyList<Artwork> artworks)
    {
        var terms = query.ToLowerInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (terms.Length == 0) return Array.Empty<ArtworkSearchResult>();

        var results = new List<ArtworkSearchResult>();
        foreach (var artwork in artworks)
        {
            var linksText = string.Join(" ", artwork.SourceLinks.Select(l => $"{l.PlatformName} {l.UrlString}")).ToLowerInvariant();
            (string Text, string Label, double Weight)[] fields =
            [
                (artwork.Title.ToLowerInvariant(), "タイトル", 3.0),
                (artwork.Artist.ToLowerInvariant(), "作者", 2.5),
                (artwork.SourceSeries.ToLowerInvariant(), "元作品", 2.5),
                (string.Join(" ", artwork.Characters).ToLowerInvariant(), "キャラクター", 2.4),
                (string.Join(" ", artwork.Tags).ToLowerInvariant(), "タグ", 2.2),
                (linksText, "リンク", 1.2),
                (artwork.Note.ToLowerInvariant(), "メモ", 1.0)
            ];

            var totalScore = 0.0;
            var matchedAll = true;
            var reasons = new SortedSet<string>(StringComparer.Ordinal);

            foreach (var term in terms)
            {
                var termBest = 0.0;
                foreach (var (text, label, weight) in fields)
                {
                    if (text.Contains(term, StringComparison.Ordinal))
                    {
                        var bonus = string.Equals(text, term, StringComparison.Ordinal) ? 1.4 : 1.0;
                        termBest = Math.Max(termBest, weight * bonus);
                        reasons.Add(label);
                    }
                }
                if (termBest <= 0.0)
                {
                    matchedAll = false;
                    break;
                }
                totalScore += termBest;
            }

            if (matchedAll)
            {
                results.Add(new ArtworkSearchResult(artwork, totalScore, reasons.ToList()));
            }
        }

        return results.OrderByDescending(r => r.Score).ToList();
    }

    private static IReadOnlyList<ArtworkSearchResult> AiSearch(
        string query,
        IReadOnlyList<Artwork> artworks,
        float[]? queryEmbedding)
    {
        var expanded = ExpandTokens(query);
        var hasQueryVector = queryEmbedding is { Length: > 0 };

        // Compute CLIP raw similarity distribution to normalize meaningfully across library items
        var clipSims = new Dictionary<Guid, double>();
        if (hasQueryVector)
        {
            foreach (var artwork in artworks)
            {
                var vec = artwork.VisualAnalysis?.FeatureVector;
                if (vec is { Length: > 0 } && vec.Length == queryEmbedding!.Length)
                {
                    clipSims[artwork.Id] = CosineSimilarity(queryEmbedding, vec);
                }
            }
        }

        var meanClip = clipSims.Count > 0 ? clipSims.Values.Average() : 0.0;
        var results = new List<ArtworkSearchResult>();

        foreach (var artwork in artworks)
        {
            var score = 0.0;
            var reasons = new List<string>();

            var metaLower = string.Join(" ", new[]
            {
                artwork.Title,
                artwork.Artist,
                artwork.SourceSeries,
                string.Join(" ", artwork.Characters),
                string.Join(" ", artwork.Tags),
                artwork.Note
            }.Where(s => !string.IsNullOrWhiteSpace(s))).ToLowerInvariant();

            var analysis = artwork.VisualAnalysis;
            var visualLabels = analysis?.Labels ?? [];
            var colorTags = analysis?.ColorTags ?? [];

            var directHits = 0;
            var visualHits = new List<string>();
            var colorHits = new List<string>();

            foreach (var (term, weight) in expanded)
            {
                if (!string.IsNullOrEmpty(metaLower) && metaLower.Contains(term, StringComparison.Ordinal))
                {
                    score += 1.6 * weight;
                    directHits++;
                }

                foreach (var label in visualLabels)
                {
                    var lowerLabel = label.ToLowerInvariant();
                    if (lowerLabel.Contains(term, StringComparison.Ordinal) ||
                        term.Contains(lowerLabel, StringComparison.Ordinal))
                    {
                        score += 1.4 * weight;
                        if (visualHits.Count < 2 && !visualHits.Contains(label, StringComparer.Ordinal))
                        {
                            visualHits.Add(label);
                        }
                    }
                }

                foreach (var color in colorTags)
                {
                    var lowerColor = color.ToLowerInvariant();
                    if (string.Equals(lowerColor, term, StringComparison.Ordinal) ||
                        lowerColor.Contains(term, StringComparison.Ordinal))
                    {
                        score += 1.5 * weight;
                        if (!colorHits.Contains(color, StringComparer.Ordinal))
                        {
                            colorHits.Add(color);
                        }
                    }
                }
            }

            // Tone & atmosphere heuristics from measured brightness/saturation
            if (analysis is not null)
            {
                var qLower = query.ToLowerInvariant();
                if ((qLower.Contains("暗", StringComparison.Ordinal) || qLower.Contains("ダーク", StringComparison.Ordinal) || qLower.Contains("夜", StringComparison.Ordinal)) &&
                    analysis.AverageBrightness < 0.42)
                {
                    score += 0.9 * (1.0 - analysis.AverageBrightness);
                }
                if ((qLower.Contains("明", StringComparison.Ordinal) || qLower.Contains("透明感", StringComparison.Ordinal)) &&
                    analysis.AverageBrightness > 0.62)
                {
                    score += 0.9 * analysis.AverageBrightness;
                }
                if ((qLower.Contains("淡い", StringComparison.Ordinal) || qLower.Contains("パステル", StringComparison.Ordinal)) &&
                    analysis.AverageSaturation < 0.35 && analysis.AverageBrightness > 0.55)
                {
                    score += 0.95;
                }
            }

            // Local CLIP vector similarity contribution (normalized relative to library mean)
            var clipMatched = false;
            if (clipSims.TryGetValue(artwork.Id, out var sim))
            {
                var relativeGain = sim - meanClip;
                if (relativeGain > 0.0 || sim >= 0.25)
                {
                    var clipBoost = Math.Max(0.0, (sim - 0.22) * 5.0) + Math.Max(0.0, relativeGain * 10.0);
                    score += clipBoost;
                    clipMatched = sim >= 0.25 || relativeGain >= 0.025;
                }
            }

            if (directHits > 0) reasons.Add("メタデータ一致");
            if (colorHits.Count > 0) reasons.Add("色調: " + string.Join("・", colorHits));
            if (visualHits.Count > 0) reasons.Add("画像認識: " + string.Join(", ", visualHits));
            if (clipMatched && reasons.Count == 0) reasons.Add("AI意味検索");

            if (score >= 0.55)
            {
                results.Add(new ArtworkSearchResult(artwork, score, reasons));
            }
        }

        return results.OrderByDescending(r => r.Score).ToList();
    }

    public static double CosineSimilarity(ReadOnlySpan<float> lhs, ReadOnlySpan<float> rhs)
    {
        if (lhs.Length == 0 || lhs.Length != rhs.Length) return 0.0;
        double dot = 0, normA = 0, normB = 0;
        for (int i = 0; i < lhs.Length; i++)
        {
            double a = lhs[i];
            double b = rhs[i];
            dot += a * b;
            normA += a * a;
            normB += b * b;
        }
        var denom = Math.Sqrt(normA) * Math.Sqrt(normB);
        return denom > 1e-8 ? Math.Clamp(dot / denom, -1.0, 1.0) : 0.0;
    }

    private static Dictionary<string, double> ExpandTokens(string query)
    {
        var weights = new Dictionary<string, double>(StringComparer.Ordinal);
        var lowerQuery = query.ToLowerInvariant();
        weights[lowerQuery] = 1.2;

        var tokens = TokenSplitRegex()
            .Split(lowerQuery)
            .Where(t => !string.IsNullOrEmpty(t))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        foreach (var token in tokens)
        {
            weights[token] = Math.Max(weights.GetValueOrDefault(token), 1.0);
        }

        foreach (var entry in ConceptBridge)
        {
            var matched = entry.Ja.Any(t =>
                lowerQuery.Contains(t.ToLowerInvariant(), StringComparison.Ordinal) ||
                tokens.Any(tok => tok.Contains(t.ToLowerInvariant(), StringComparison.Ordinal) ||
                                  t.ToLowerInvariant().Contains(tok, StringComparison.Ordinal)))
                || entry.En.Any(t =>
                lowerQuery.Contains(t.ToLowerInvariant(), StringComparison.Ordinal) ||
                tokens.Contains(t.ToLowerInvariant(), StringComparer.Ordinal));

            if (matched)
            {
                foreach (var term in entry.Ja.Concat(entry.En))
                {
                    var key = term.ToLowerInvariant();
                    // Give full weight when the concept term appears directly inside the Japanese/English query
                    double w = lowerQuery.Contains(key, StringComparison.Ordinal) ? 1.05 : 0.72;
                    weights[key] = Math.Max(weights.GetValueOrDefault(key), w);
                }
            }
        }

        return weights;
    }
}
