using System.Collections.Concurrent;
using Folio.Core.Interfaces;
using Folio.Core.Models;
using Folio.Core.Services;
using Folio.Storage;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Microsoft.ML.Tokenizers;

namespace Folio.AI;

public sealed class OnnxVisualAnalyzer : IVisualAnalyzer, IDisposable
{
    private const int ImageSize = 224;
    private const int MaxTextLength = 77;
    private const long ClsTokenId = 4;

    private static readonly float[] ClipMean = [0.48145466f, 0.4578275f, 0.40821073f];
    private static readonly float[] ClipStd = [0.26862954f, 0.26130258f, 0.27577711f];

    private static readonly (string Label, string Prompt)[] ZeroShotConcepts =
    [
        ("夜空", "青い夜空や星空のイラスト"),
        ("青空", "青空と白い雲のイラスト"),
        ("夕焼け", "夕焼けや夕暮れの空"),
        ("海", "海や水辺のイラスト"),
        ("森", "森や自然や木の風景"),
        ("花", "花や桜のイラスト"),
        ("街並み", "都市や街並みや建物の背景"),
        ("室内", "部屋や室内のイラスト"),
        ("人物", "キャラクターや人物のイラスト"),
        ("少女", "女の子のイラスト"),
        ("少年", "男の子のイラスト"),
        ("猫", "猫のイラスト"),
        ("動物", "動物や鳥のイラスト"),
        ("スイーツ", "食べ物やスイーツやカフェ"),
        ("モノクロ", "モノクロ白黒のイラストや線画"),
        ("透明感", "透明感のある爽やかなイラスト"),
        ("淡い雰囲気", "淡いパステルカラーの優しいイラスト"),
        ("暗い雰囲気", "暗く落ち着いたダークな雰囲気のイラスト"),
        ("ファンタジー", "魔法や剣のあるファンタジーイラスト"),
        ("サイバー", "サイバーやメカやSFのイラスト")
    ];

    private readonly ClipModelManager _modelManager;
    private readonly bool _allowGpuDirectMl;
    private readonly object _initLock = new();
    private readonly SemaphoreSlim _visionGate = new(1, 1);
    private readonly SemaphoreSlim _textGate = new(1, 1);
    private readonly ConcurrentDictionary<string, float[]> _queryCache = new(StringComparer.Ordinal);

    private InferenceSession? _visionSession;
    private InferenceSession? _textSession;
    private SentencePieceTokenizer? _tokenizer;
    private List<(string Label, float[] Embedding)>? _conceptEmbeddings;
    private bool _disposed;

    public string ActiveExecutionProvider { get; private set; } = "未初期化";

    public OnnxVisualAnalyzer(ClipModelManager? modelManager = null, bool allowGpuDirectMl = true)
    {
        _modelManager = modelManager ?? new ClipModelManager();
        _allowGpuDirectMl = allowGpuDirectMl;
    }

    public ClipModelManager ModelManager => _modelManager;
    public bool IsSemanticModelReady => _modelManager.IsReady;

    private bool EnsureSessionsLoaded()
    {
        if (!_modelManager.IsReady || _disposed) return false;
        if (_visionSession is not null && _textSession is not null && _tokenizer is not null)
        {
            return true;
        }

        lock (_initLock)
        {
            if (!_modelManager.IsReady || _disposed) return false;
            if (_visionSession is not null && _textSession is not null && _tokenizer is not null)
            {
                return true;
            }

            using (var spStream = File.OpenRead(_modelManager.TokenizerModelPath))
            {
                _tokenizer = SentencePieceTokenizer.Create(spStream);
            }

            if (_allowGpuDirectMl)
            {
                try
                {
                    var dmlOpts = new SessionOptions
                    {
                        GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                        EnableMemoryPattern = false // recommended for DirectML EP
                    };
                    dmlOpts.AppendExecutionProvider_DML(0);

                    _visionSession = new InferenceSession(_modelManager.VisionModelPath, dmlOpts);
                    _textSession = new InferenceSession(_modelManager.TextModelPath, dmlOpts);
                    ActiveExecutionProvider = "DirectML (GPU)";
                    return true;
                }
                catch
                {
                    _visionSession?.Dispose();
                    _textSession?.Dispose();
                    _visionSession = null;
                    _textSession = null;
                }
            }

            // CPU fallback
            var cpuOpts = new SessionOptions
            {
                GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 2, 1, 8)
            };
            _visionSession = new InferenceSession(_modelManager.VisionModelPath, cpuOpts);
            _textSession = new InferenceSession(_modelManager.TextModelPath, cpuOpts);
            ActiveExecutionProvider = "CPU";
            return true;
        }
    }

    public async Task<VisualAnalysis?> AnalyzeImageAsync(string filePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return null;
        }

        // Decode at 512px max for accurate color profile + resize to 224x224 for CLIP
        var decoded = await ThumbnailCache.Shared.GetThumbnailAsync(filePath, 512, ct).ConfigureAwait(false);
        if (decoded is null)
        {
            return null;
        }

        var colorProfile = ColorProfileExtractor.ExtractFromBgra8(decoded);
        float[]? vector = null;
        var labels = new List<string>();

        if (EnsureSessionsLoaded())
        {
            try
            {
                vector = await EncodeImageInternalAsync(decoded, ct).ConfigureAwait(false);
                if (vector is not null)
                {
                    await EnsureConceptEmbeddingsAsync(ct).ConfigureAwait(false);
                    if (_conceptEmbeddings is not null)
                    {
                        labels = _conceptEmbeddings
                            .Select(c => (c.Label, Sim: SemanticSearchEngine.CosineSimilarity(vector, c.Embedding)))
                            .Where(x => x.Sim >= 0.21)
                            .OrderByDescending(x => x.Sim)
                            .Take(6)
                            .Select(x => x.Label)
                            .ToList();
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Keep color profile even if a corrupted image or transient runtime issue hits ONNX
            }
        }

        return new VisualAnalysis
        {
            Labels = labels,
            ColorTags = colorProfile.Tags,
            AverageBrightness = colorProfile.Brightness,
            AverageSaturation = colorProfile.Saturation,
            FeatureVector = vector,
            ModelId = ClipModelManager.ModelId,
            AnalyzedAt = DateTimeOffset.UtcNow
        };
    }

    public async Task<float[]?> EncodeTextQueryAsync(string query, CancellationToken ct = default)
    {
        var normalized = query.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(normalized)) return null;
        if (_queryCache.TryGetValue(normalized, out var cached)) return cached;
        if (!EnsureSessionsLoaded()) return null;

        await _textGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_queryCache.TryGetValue(normalized, out cached)) return cached;

            var vec = await Task.Run(() => RunTextInference(normalized), ct).ConfigureAwait(false);
            if (_queryCache.Count > 256) _queryCache.Clear();
            _queryCache[normalized] = vec;
            return vec;
        }
        finally
        {
            _textGate.Release();
        }
    }

    private async Task EnsureConceptEmbeddingsAsync(CancellationToken ct)
    {
        if (_conceptEmbeddings is not null) return;
        var list = new List<(string, float[])>(ZeroShotConcepts.Length);
        foreach (var (label, prompt) in ZeroShotConcepts)
        {
            ct.ThrowIfCancellationRequested();
            var emb = await EncodeTextQueryAsync(prompt, ct).ConfigureAwait(false);
            if (emb is not null)
            {
                list.Add((label, emb));
            }
        }
        _conceptEmbeddings = list;
    }

    private async Task<float[]?> EncodeImageInternalAsync(DecodedBgraImage decoded, CancellationToken ct)
    {
        await _visionGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => RunVisionInference(decoded), ct).ConfigureAwait(false);
        }
        finally
        {
            _visionGate.Release();
        }
    }

    private float[] RunVisionInference(DecodedBgraImage src)
    {
        var session = _visionSession!;
        var inputName = session.InputMetadata.Keys.First();
        var tensor = new DenseTensor<float>([1, 3, ImageSize, ImageSize]);

        // Bilinear sample onto 224x224 square with letterbox-preserving aspect ratio on neutral gray pad
        double scale = Math.Min((double)ImageSize / src.Width, (double)ImageSize / src.Height);
        int drawW = Math.Max(1, (int)Math.Round(src.Width * scale));
        int drawH = Math.Max(1, (int)Math.Round(src.Height * scale));
        int padX = (ImageSize - drawW) / 2;
        int padY = (ImageSize - drawH) / 2;

        float padR = (0.5f - ClipMean[0]) / ClipStd[0];
        float padG = (0.5f - ClipMean[1]) / ClipStd[1];
        float padB = (0.5f - ClipMean[2]) / ClipStd[2];

        for (int y = 0; y < ImageSize; y++)
        {
            for (int x = 0; x < ImageSize; x++)
            {
                if (x < padX || x >= padX + drawW || y < padY || y >= padY + drawH)
                {
                    tensor[0, 0, y, x] = padR;
                    tensor[0, 1, y, x] = padG;
                    tensor[0, 2, y, x] = padB;
                    continue;
                }

                int sx = Math.Clamp((int)((x - padX + 0.5) * src.Width / drawW), 0, src.Width - 1);
                int sy = Math.Clamp((int)((y - padY + 0.5) * src.Height / drawH), 0, src.Height - 1);
                int offset = (sy * src.Width + sx) * 4;

                float a = src.Bgra8Pixels[offset + 3] / 255f;
                float b = src.Bgra8Pixels[offset] / 255f;
                float g = src.Bgra8Pixels[offset + 1] / 255f;
                float r = src.Bgra8Pixels[offset + 2] / 255f;

                if (a < 1f)
                {
                    // Composite premultiplied BGRA over white background for clean illustration edges
                    r = Math.Clamp(r + (1f - a), 0f, 1f);
                    g = Math.Clamp(g + (1f - a), 0f, 1f);
                    b = Math.Clamp(b + (1f - a), 0f, 1f);
                }

                tensor[0, 0, y, x] = (r - ClipMean[0]) / ClipStd[0];
                tensor[0, 1, y, x] = (g - ClipMean[1]) / ClipStd[1];
                tensor[0, 2, y, x] = (b - ClipMean[2]) / ClipStd[2];
            }
        }

        using var results = session.Run([NamedOnnxValue.CreateFromTensor(inputName, tensor)]);
        var raw = results.First().AsEnumerable<float>().ToArray();
        return L2Normalize(raw);
    }

    private float[] RunTextInference(string lowerText)
    {
        var session = _textSession!;
        var tokenizer = _tokenizer!;

        var ids = tokenizer.EncodeToIds(lowerText, addBeginningOfSentence: false, addEndOfSentence: false);
        var seq = new List<long>(MaxTextLength) { ClsTokenId };
        foreach (var id in ids.Take(MaxTextLength - 1))
        {
            seq.Add(id);
        }

        int len = seq.Count;
        var inputIds = new DenseTensor<long>([1, len]);
        var attentionMask = new DenseTensor<long>([1, len]);
        var positionIds = new DenseTensor<long>([1, len]);
        for (int i = 0; i < len; i++)
        {
            inputIds[0, i] = seq[i];
            attentionMask[0, i] = 1;
            positionIds[0, i] = i;
        }

        var inputs = new List<NamedOnnxValue>(3);
        foreach (var key in session.InputMetadata.Keys)
        {
            if (key.Contains("input", StringComparison.OrdinalIgnoreCase))
                inputs.Add(NamedOnnxValue.CreateFromTensor(key, inputIds));
            else if (key.Contains("attention", StringComparison.OrdinalIgnoreCase))
                inputs.Add(NamedOnnxValue.CreateFromTensor(key, attentionMask));
            else if (key.Contains("position", StringComparison.OrdinalIgnoreCase))
                inputs.Add(NamedOnnxValue.CreateFromTensor(key, positionIds));
        }

        using var results = session.Run(inputs);
        var raw = results.First().AsEnumerable<float>().ToArray();
        return L2Normalize(raw);
    }

    private static float[] L2Normalize(float[] vec)
    {
        double sumSq = 0;
        for (int i = 0; i < vec.Length; i++) sumSq += vec[i] * (double)vec[i];
        float norm = (float)Math.Sqrt(sumSq);
        if (norm < 1e-8f) return vec;
        var normalized = new float[vec.Length];
        for (int i = 0; i < vec.Length; i++) normalized[i] = vec[i] / norm;
        return normalized;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _visionSession?.Dispose();
        _textSession?.Dispose();
        _visionGate.Dispose();
        _textGate.Dispose();
    }
}
