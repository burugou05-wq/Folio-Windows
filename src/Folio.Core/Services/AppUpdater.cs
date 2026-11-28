using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Folio.Core.Services;

public sealed record GitHubReleaseInfo(
    string TagName,
    string Version,
    Uri ReleaseUrl,
    Uri? PackageDownloadUrl,
    string? PackageFileName,
    long? PackageSizeBytes,
    Uri? ChecksumsDownloadUrl,
    string? ExpectedSha256,
    string ReleaseNotes);

public enum UpdateStatusKind
{
    Idle,
    Checking,
    UpToDate,
    Available,
    Downloading,
    Verifying,
    Installing,
    Error
}

public sealed record UpdateStatus(
    UpdateStatusKind Kind,
    string? CurrentVersion = null,
    GitHubReleaseInfo? Release = null,
    double DownloadProgress = 0,
    string? ErrorMessage = null);

public sealed class AppUpdater
{
    public const string DefaultLatestReleaseApiUrl = "https://api.github.com/repos/burugou05-wq/Folio-Windows/releases/latest";

    private readonly HttpClient _http;
    private readonly string _latestReleaseApiUrl;

    public string CurrentVersion { get; }
    public Architecture TargetArchitecture { get; }

    public AppUpdater(
        string? currentVersion = null,
        Architecture? targetArchitecture = null,
        string? latestReleaseApiUrl = null,
        HttpClient? httpClient = null)
    {
        CurrentVersion = string.IsNullOrWhiteSpace(currentVersion)
            ? (typeof(AppUpdater).Assembly.GetName().Version?.ToString(3) ?? "1.0.0")
            : currentVersion.Trim();
        TargetArchitecture = targetArchitecture ?? RuntimeInformation.ProcessArchitecture;
        _latestReleaseApiUrl = latestReleaseApiUrl ?? DefaultLatestReleaseApiUrl;
        _http = httpClient ?? CreateHttpClient(CurrentVersion);
    }

    private static HttpClient CreateHttpClient(string version)
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"Folio-Windows/{version}");
        return client;
    }

    public async Task<(bool IsUpdateAvailable, GitHubReleaseInfo? Release, string? Error)> CheckForUpdatesAsync(
        CancellationToken ct = default)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, _latestReleaseApiUrl);
            req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
            using var resp = await _http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
            {
                return (false, null, $"GitHub Releases から最新情報を取得できませんでした (HTTP {(int)resp.StatusCode})。");
            }

            var json = await resp.Content.ReadAsStringAsync(ct);
            var release = ParseLatestReleaseJson(json, TargetArchitecture);
            if (release is null)
            {
                return (false, null, "リリース情報の解析に失敗しました。");
            }

            return (IsVersionNewer(release.Version, CurrentVersion), release, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (false, null, ex.Message);
        }
    }

    public async Task<string> DownloadAndVerifyPackageAsync(
        GitHubReleaseInfo release,
        IProgress<double>? progress = null,
        CancellationToken ct = default)
    {
        if (release.PackageDownloadUrl is null || string.IsNullOrEmpty(release.PackageFileName))
        {
            throw new InvalidOperationException("Windows 向けの更新パッケージが見つかりませんでした。");
        }

        string? expectedHash = release.ExpectedSha256;
        if (string.IsNullOrWhiteSpace(expectedHash) && release.ChecksumsDownloadUrl is not null)
        {
            try
            {
                var checksumText = await _http.GetStringAsync(release.ChecksumsDownloadUrl, ct);
                expectedHash = ParseSha256ForFile(checksumText, release.PackageFileName);
            }
            catch (OperationCanceledException) { throw; }
            catch { /* handled below */ }
        }

        var tempDir = Path.Combine(Path.GetTempPath(), $"FolioUpdate-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var targetFile = Path.Combine(tempDir, release.PackageFileName);

        try
        {
            using var resp = await _http.GetAsync(release.PackageDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? release.PackageSizeBytes ?? -1L;

            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var dst = File.Create(targetFile))
            {
                var buffer = new byte[81920];
                long readTotal = 0;
                int read;
                while ((read = await src.ReadAsync(buffer, ct)) > 0)
                {
                    await dst.WriteAsync(buffer.AsMemory(0, read), ct);
                    readTotal += read;
                    if (total > 0)
                    {
                        progress?.Report(Math.Clamp((double)readTotal / total, 0.0, 1.0));
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(expectedHash))
            {
                var actualHash = await ComputeSha256HexAsync(targetFile, ct);
                if (!string.Equals(actualHash, expectedHash.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException(
                        $"更新パッケージの SHA-256 検証に失敗しました（期待値: {expectedHash}, 実測値: {actualHash}）。");
                }
            }

            return targetFile;
        }
        catch
        {
            XMediaDownloader.TryDeleteDirectory(tempDir);
            throw;
        }
    }

    public static GitHubReleaseInfo? ParseLatestReleaseJson(
        string json,
        Architecture architecture = Architecture.X64)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            if (root.TryGetProperty("draft", out var draftProp) && draftProp.ValueKind == JsonValueKind.True) return null;
            if (root.TryGetProperty("prerelease", out var preProp) && preProp.ValueKind == JsonValueKind.True) return null;

            if (!root.TryGetProperty("tag_name", out var tagProp) || tagProp.ValueKind != JsonValueKind.String) return null;
            if (!root.TryGetProperty("html_url", out var htmlProp) || htmlProp.ValueKind != JsonValueKind.String) return null;

            var tagName = tagProp.GetString()!;
            if (!Uri.TryCreate(htmlProp.GetString(), UriKind.Absolute, out var releaseUrl)) return null;

            var cleanVersion = tagName.Trim();
            if (cleanVersion.StartsWith('v') || cleanVersion.StartsWith('V'))
            {
                cleanVersion = cleanVersion[1..];
            }

            var archToken = architecture == Architecture.Arm64 ? "arm64" : "x64";
            var otherArchToken = architecture == Architecture.Arm64 ? "x64" : "arm64";

            Uri? bestPkgUrl = null;
            string? bestPkgName = null;
            long? bestPkgSize = null;
            int bestScore = int.MinValue;
            Uri? checksumsUrl = null;

            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
                        ? n.GetString() ?? string.Empty
                        : string.Empty;
                    var lower = name.ToLowerInvariant();
                    var dlStr = asset.TryGetProperty("browser_download_url", out var d) && d.ValueKind == JsonValueKind.String
                        ? d.GetString()
                        : null;
                    if (!Uri.TryCreate(dlStr, UriKind.Absolute, out var dlUri)) continue;

                    if (lower is "sha256sums.txt" or "checksums.txt" || lower.EndsWith(".sha256", StringComparison.Ordinal))
                    {
                        checksumsUrl ??= dlUri;
                        continue;
                    }

                    // Explicitly reject macOS/Android artifacts
                    if (lower.EndsWith(".dmg", StringComparison.Ordinal) ||
                        lower.EndsWith(".pkg", StringComparison.Ordinal) ||
                        lower.EndsWith(".apk", StringComparison.Ordinal) ||
                        lower.EndsWith(".aab", StringComparison.Ordinal) ||
                        lower.Contains("macos", StringComparison.Ordinal) ||
                        lower.Contains("darwin", StringComparison.Ordinal) ||
                        lower.Contains("x86_64", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    // Only accept Windows installer/archive formats
                    bool isExe = lower.EndsWith(".exe", StringComparison.Ordinal);
                    bool isZip = lower.EndsWith(".zip", StringComparison.Ordinal);
                    bool isMsix = lower.EndsWith(".msix", StringComparison.Ordinal);
                    if (!isExe && !isZip && !isMsix) continue;

                    if (lower.Contains(otherArchToken, StringComparison.Ordinal)) continue;

                    int score = 0;
                    if (lower.Contains(archToken, StringComparison.Ordinal)) score += 100;
                    if (lower.Contains("win", StringComparison.Ordinal)) score += 20;
                    // Prefer portable zip for clean self-update replacement, then exe setup, then msix
                    if (isZip) score += 15;
                    else if (isExe) score += 10;
                    else if (isMsix) score += 5;

                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestPkgUrl = dlUri;
                        bestPkgName = name;
                        bestPkgSize = asset.TryGetProperty("size", out var sz) && sz.TryGetInt64(out var sVal)
                            ? sVal
                            : null;
                    }
                }
            }

            var body = root.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.String
                ? b.GetString()?.Trim() ?? string.Empty
                : string.Empty;

            return new GitHubReleaseInfo(
                tagName,
                cleanVersion,
                releaseUrl,
                bestPkgUrl,
                bestPkgName,
                bestPkgSize,
                checksumsUrl,
                bestPkgName is not null ? ParseSha256ForFile(body, bestPkgName) : null,
                body);
        }
        catch
        {
            return null;
        }
    }

    public static string? ParseSha256ForFile(string text, string fileName)
    {
        if (string.IsNullOrWhiteSpace(text) || string.IsNullOrWhiteSpace(fileName)) return null;
        foreach (var rawLine in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            if (!line.Contains(fileName, StringComparison.OrdinalIgnoreCase)) continue;
            var parts = line.Split([' ', '\t', '*'], StringSplitOptions.RemoveEmptyEntries);
            foreach (var part in parts)
            {
                if (part.Length == 64 && part.All(Uri.IsHexDigit))
                {
                    return part.ToLowerInvariant();
                }
            }
        }
        return null;
    }

    public static async Task<string> ComputeSha256HexAsync(string filePath, CancellationToken ct = default)
    {
        await using var stream = File.OpenRead(filePath);
        var hash = await SHA256.HashDataAsync(stream, ct);
        return Convert.ToHexStringLower(hash);
    }

    public static bool IsVersionNewer(string candidate, string current)
    {
        var a = ParseVersionComponents(candidate);
        var b = ParseVersionComponents(current);
        var count = Math.Max(a.Count, b.Count);
        for (int i = 0; i < count; i++)
        {
            var av = i < a.Count ? a[i] : 0;
            var bv = i < b.Count ? b[i] : 0;
            if (av != bv) return av > bv;
        }
        return false;
    }

    private static List<int> ParseVersionComponents(string version)
    {
        var cleaned = version.Trim();
        if (cleaned.StartsWith('v') || cleaned.StartsWith('V'))
        {
            cleaned = cleaned[1..];
        }
        return cleaned
            .Split('.', StringSplitOptions.RemoveEmptyEntries)
            .Select(part =>
            {
                var digits = new string(part.TakeWhile(char.IsDigit).ToArray());
                return int.TryParse(digits, out var val) ? val : 0;
            })
            .ToList();
    }
}
