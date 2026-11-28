using System.Security.Cryptography;

namespace Folio.AI;

public sealed record ModelFileSpec(
    string FileName,
    string DownloadUrl,
    long ExpectedBytes,
    string ExpectedSha256);

public sealed class ClipModelManager
{
    public const string ModelId = "clip-japanese-base-v2-onnx";
    public const string LicenseSummary = "Apache License 2.0 (Model: LY Corporation / ONNX Conversion: AUXOUT-TEAM) & MIT (Tokenizer: rinna)";

    public static IReadOnlyList<ModelFileSpec> RequiredFiles { get; } =
    [
        new(
            "vision_model_q4f16.onnx",
            "https://huggingface.co/AUXOUT-TEAM/clip-japanese-base-v2-onnx/resolve/main/onnx/vision_model_q4f16.onnx",
            47_651_034L,
            "ef224e6127d6b66e79eab7ec2b4245acfa9ca070f0c66dbb27e93732bf09a76f"),
        new(
            "text_model_q4f16.onnx",
            "https://huggingface.co/AUXOUT-TEAM/clip-japanese-base-v2-onnx/resolve/main/onnx/text_model_q4f16.onnx",
            94_564_770L,
            "653d6e3393d4c989cee268a5280fccd96dab1f6a93223e56bcb6cb9757503cb6"),
        new(
            "config.json",
            "https://huggingface.co/AUXOUT-TEAM/clip-japanese-base-v2-onnx/resolve/main/config.json",
            704L,
            "7c07e5ca8f43d043a4d994806098387c53e6ae0b130ede9e57e6dc4c4ec62493"),
        new(
            "spiece.model",
            "https://huggingface.co/line-corporation/clip-japanese-base-v2/resolve/main/spiece.model",
            805_634L,
            "b5cbdfa8aa7c54c8c5af85b78c309c54a5f2749a20468bf6f60eee007fe6fec1")
    ];

    public string ModelsDirectory { get; }

    public ClipModelManager(string? explicitDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitDirectory))
        {
            ModelsDirectory = explicitDirectory;
        }
        else
        {
            var bundled = Path.Combine(AppContext.BaseDirectory, "Models", ModelId);
            if (HasAllFiles(bundled))
            {
                ModelsDirectory = bundled;
            }
            else
            {
                var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                ModelsDirectory = Path.Combine(localAppData, "Folio", "Models", ModelId);
            }
        }
    }

    public string VisionModelPath => Path.Combine(ModelsDirectory, "vision_model_q4f16.onnx");
    public string TextModelPath => Path.Combine(ModelsDirectory, "text_model_q4f16.onnx");
    public string TokenizerModelPath => Path.Combine(ModelsDirectory, "spiece.model");
    public string ConfigPath => Path.Combine(ModelsDirectory, "config.json");

    public bool IsReady => HasAllFiles(ModelsDirectory);

    public static bool HasAllFiles(string directory)
    {
        if (!Directory.Exists(directory)) return false;
        foreach (var f in RequiredFiles)
        {
            var path = Path.Combine(directory, f.FileName);
            if (!File.Exists(path)) return false;
            var len = new FileInfo(path).Length;
            if (len != f.ExpectedBytes) return false;
        }
        return true;
    }

    public async Task<bool> VerifyChecksumsAsync(CancellationToken ct = default)
    {
        if (!HasAllFiles(ModelsDirectory)) return false;
        foreach (var spec in RequiredFiles)
        {
            var path = Path.Combine(ModelsDirectory, spec.FileName);
            await using var fs = File.OpenRead(path);
            var hash = await SHA256.HashDataAsync(fs, ct);
            var hex = Convert.ToHexStringLower(hash);
            if (!string.Equals(hex, spec.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }
        return true;
    }

    public async Task EnsureModelsDownloadedAsync(
        IProgress<(string Message, double Progress)>? progress = null,
        HttpClient? httpClient = null,
        CancellationToken ct = default)
    {
        if (IsReady) return;
        Directory.CreateDirectory(ModelsDirectory);

        using var ownedClient = httpClient is null ? new HttpClient { Timeout = TimeSpan.FromMinutes(10) } : null;
        var http = httpClient ?? ownedClient!;

        long totalBytes = RequiredFiles.Sum(f => f.ExpectedBytes);
        long completedBytes = 0;

        foreach (var spec in RequiredFiles)
        {
            var destPath = Path.Combine(ModelsDirectory, spec.FileName);
            if (File.Exists(destPath) && new FileInfo(destPath).Length == spec.ExpectedBytes)
            {
                await using var checkStream = File.OpenRead(destPath);
                var existingHash = Convert.ToHexStringLower(await SHA256.HashDataAsync(checkStream, ct));
                if (string.Equals(existingHash, spec.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    completedBytes += spec.ExpectedBytes;
                    continue;
                }
            }

            var tempPath = destPath + $".{Guid.NewGuid():N}.tmp";
            try
            {
                using var resp = await http.GetAsync(spec.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
                resp.EnsureSuccessStatusCode();

                await using (var src = await resp.Content.ReadAsStreamAsync(ct))
                await using (var dst = File.Create(tempPath))
                {
                    var buffer = new byte[81920];
                    int read;
                    while ((read = await src.ReadAsync(buffer, ct)) > 0)
                    {
                        await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                        completedBytes += read;
                        progress?.Report((
                            $"AI検索モデルを取得しています ({spec.FileName})...",
                            Math.Clamp((double)completedBytes / totalBytes, 0.0, 1.0)));
                    }
                }

                await using (var verifyStream = File.OpenRead(tempPath))
                {
                    var actualHash = Convert.ToHexStringLower(await SHA256.HashDataAsync(verifyStream, ct));
                    if (!string.Equals(actualHash, spec.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new InvalidOperationException(
                            $"モデル {spec.FileName} の SHA-256 検証に失敗しました。");
                    }
                }

                File.Move(tempPath, destPath, overwrite: true);
            }
            catch
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                throw;
            }
        }

        progress?.Report(("AI検索モデルの準備が完了しました", 1.0));
    }
}
