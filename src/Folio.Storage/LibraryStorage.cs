using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Folio.Core.Helpers;
using Folio.Core.Interfaces;
using Folio.Core.Models;
using Folio.Core.Services;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Folio.Storage;

public sealed class LibraryStorage : ILibraryStorage
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".gif", ".heic", ".heif", ".tiff", ".tif", ".bmp", ".avif"
    };

    private readonly SqliteCacheStore _sqliteCache;

    public string RootDirectory { get; }
    public string ArtworksDirectory => Path.Combine(RootDirectory, "Artworks");
    public string MetadataPath => Path.Combine(RootDirectory, "library.json");
    public string SyncStatePath => Path.Combine(RootDirectory, "sync-state.json");
    public string SyncConfigPath => Path.Combine(RootDirectory, "sync-config.json");
    public string ProtectedTokensPath => Path.Combine(RootDirectory, "auth-tokens.dat");
    public string LegacyTokensPath => Path.Combine(RootDirectory, "auth-tokens.json");
    public string ProtectedPixivSessionPath => Path.Combine(RootDirectory, "pixiv-session.dat");
    public string CacheDbPath => Path.Combine(RootDirectory, "folio-cache.db");
    public string ThumbCacheDirectory => Path.Combine(RootDirectory, "ThumbCache");

    public LibraryStorage(string? rootDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(rootDirectory))
        {
            RootDirectory = rootDirectory;
        }
        else
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            RootDirectory = Path.Combine(localAppData, "Folio");
        }
        _sqliteCache = new SqliteCacheStore(CacheDbPath);
    }

    public SqliteCacheStore CacheStore => _sqliteCache;

    public void EnsureDirectories()
    {
        Directory.CreateDirectory(RootDirectory);
        Directory.CreateDirectory(ArtworksDirectory);
        Directory.CreateDirectory(ThumbCacheDirectory);
        _sqliteCache.Initialize();
    }

    public async Task<List<Artwork>> LoadArtworksAsync(CancellationToken ct = default)
    {
        EnsureDirectories();
        if (!File.Exists(MetadataPath))
        {
            return [];
        }

        var json = await File.ReadAllTextAsync(MetadataPath, Encoding.UTF8, ct);
        var artworks = JsonSerializer.Deserialize<List<Artwork>>(json, FolioDateCodec.SyncJsonOptions) ?? [];
        var analysisMap = await _sqliteCache.LoadAllVisualAnalysesAsync(ct);

        for (int i = 0; i < artworks.Count; i++)
        {
            if (analysisMap.TryGetValue(artworks[i].Id, out var analysis))
            {
                artworks[i] = artworks[i] with { VisualAnalysis = analysis };
            }
        }

        return artworks;
    }

    public async Task SaveArtworksAsync(IReadOnlyList<Artwork> artworks, CancellationToken ct = default)
    {
        EnsureDirectories();

        // Keep library.json free of platform-specific visual analysis blobs
        var json = JsonSerializer.Serialize(artworks, FolioDateCodec.SyncJsonOptions);
        await WriteAtomicTextAsync(MetadataPath, json, ct);

        await _sqliteCache.SyncVisualAnalysesAsync(artworks, ct);
    }

    public async Task SaveVisualAnalysisAsync(Guid artworkId, VisualAnalysis analysis, CancellationToken ct = default)
    {
        EnsureDirectories();
        await _sqliteCache.UpsertVisualAnalysisAsync(artworkId, analysis, ct);
    }

    public SyncState LoadSyncState()
    {
        EnsureDirectories();
        if (!File.Exists(SyncStatePath))
        {
            return new SyncState();
        }
        try
        {
            var json = File.ReadAllText(SyncStatePath, Encoding.UTF8);
            var state = JsonSerializer.Deserialize<SyncState>(json, FolioDateCodec.SyncJsonOptions) ?? new SyncState();
            state.SyncedArtworks = new Dictionary<string, SyncedArtworkRecord>(state.SyncedArtworks, StringComparer.OrdinalIgnoreCase);
            state.PendingDeletions = new Dictionary<string, DateTimeOffset>(state.PendingDeletions, StringComparer.OrdinalIgnoreCase);
            return state;
        }
        catch
        {
            return new SyncState();
        }
    }

    public async Task SaveSyncStateAsync(SyncState state, CancellationToken ct = default)
    {
        EnsureDirectories();
        var json = JsonSerializer.Serialize(state, FolioDateCodec.SyncJsonOptions);
        await WriteAtomicTextAsync(SyncStatePath, json, ct);
    }

    public static GoogleSyncConfig BundledDefaultSyncConfig()
    {
        var envId = Environment.GetEnvironmentVariable("FOLIO_GOOGLE_CLIENT_ID")?.Trim() ?? string.Empty;
        var envSecret = Environment.GetEnvironmentVariable("FOLIO_GOOGLE_CLIENT_SECRET")?.Trim() ?? string.Empty;
        if (!string.IsNullOrEmpty(envId))
        {
            return new GoogleSyncConfig { ClientId = envId, ClientSecret = envSecret, AutoSyncEnabled = true };
        }

        var bundledPath = Path.Combine(AppContext.BaseDirectory, "oauth-defaults.json");
        if (File.Exists(bundledPath))
        {
            try
            {
                var json = File.ReadAllText(bundledPath, Encoding.UTF8);
                var cfg = JsonSerializer.Deserialize<GoogleSyncConfig>(json, FolioDateCodec.SyncJsonOptions);
                if (cfg is not null && !string.IsNullOrWhiteSpace(cfg.ClientId))
                {
                    return cfg with
                    {
                        ClientId = cfg.ClientId.Trim(),
                        ClientSecret = cfg.ClientSecret.Trim()
                    };
                }
            }
            catch { /* ignore malformed optional file */ }
        }

        return new GoogleSyncConfig();
    }

    public GoogleSyncConfig LoadSyncConfig()
    {
        EnsureDirectories();
        var defaults = BundledDefaultSyncConfig();
        if (!File.Exists(SyncConfigPath))
        {
            return defaults;
        }
        try
        {
            var json = File.ReadAllText(SyncConfigPath, Encoding.UTF8);
            var decoded = JsonSerializer.Deserialize<GoogleSyncConfig>(json, FolioDateCodec.SyncJsonOptions);
            if (decoded is null) return defaults;

            if (!string.IsNullOrWhiteSpace(decoded.ClientId))
            {
                return decoded with
                {
                    ClientId = decoded.ClientId.Trim(),
                    ClientSecret = decoded.ClientSecret.Trim()
                };
            }
            return defaults with { AutoSyncEnabled = decoded.AutoSyncEnabled };
        }
        catch
        {
            return defaults;
        }
    }

    public async Task SaveSyncConfigAsync(GoogleSyncConfig config, CancellationToken ct = default)
    {
        EnsureDirectories();
        var json = JsonSerializer.Serialize(config, FolioDateCodec.SyncJsonOptions);
        await WriteAtomicTextAsync(SyncConfigPath, json, ct);
    }

    public GoogleAuthTokens? LoadAuthTokens()
    {
        EnsureDirectories();
        var protectedTokens = LoadProtectedJson<GoogleAuthTokens>(ProtectedTokensPath);
        if (protectedTokens is not null)
        {
            return protectedTokens;
        }

        // Migrate legacy plaintext file if ever present
        if (File.Exists(LegacyTokensPath))
        {
            try
            {
                var json = File.ReadAllText(LegacyTokensPath, Encoding.UTF8);
                var tokens = JsonSerializer.Deserialize<GoogleAuthTokens>(json, FolioDateCodec.SyncJsonOptions);
                if (tokens is not null)
                {
                    SaveAuthTokensAsync(tokens).GetAwaiter().GetResult();
                    File.Delete(LegacyTokensPath);
                }
                return tokens;
            }
            catch
            {
                return null;
            }
        }

        return null;
    }

    public async Task SaveAuthTokensAsync(GoogleAuthTokens tokens, CancellationToken ct = default)
    {
        EnsureDirectories();
        await SaveProtectedJsonAsync(ProtectedTokensPath, tokens, ct);
        if (File.Exists(LegacyTokensPath))
        {
            try { File.Delete(LegacyTokensPath); } catch { }
        }
    }

    public void ClearAuthTokens()
    {
        try { if (File.Exists(ProtectedTokensPath)) File.Delete(ProtectedTokensPath); } catch { }
        try { if (File.Exists(LegacyTokensPath)) File.Delete(LegacyTokensPath); } catch { }
    }

    public PixivSession? LoadPixivSession()
    {
        EnsureDirectories();
        return LoadProtectedJson<PixivSession>(ProtectedPixivSessionPath);
    }

    public Task SavePixivSessionAsync(PixivSession session, CancellationToken ct = default)
    {
        EnsureDirectories();
        return SaveProtectedJsonAsync(ProtectedPixivSessionPath, session, ct);
    }

    public void ClearPixivSession()
    {
        try { if (File.Exists(ProtectedPixivSessionPath)) File.Delete(ProtectedPixivSessionPath); } catch { }
    }

    private static T? LoadProtectedJson<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        try
        {
            var encrypted = File.ReadAllBytes(path);
            var plainBytes = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
            var json = Encoding.UTF8.GetString(plainBytes);
            return JsonSerializer.Deserialize<T>(json, FolioDateCodec.SyncJsonOptions);
        }
        catch
        {
            return null;
        }
    }

    private static async Task SaveProtectedJsonAsync<T>(string path, T value, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(value, FolioDateCodec.SyncJsonOptions);
        var plainBytes = Encoding.UTF8.GetBytes(json);
        var encrypted = ProtectedData.Protect(plainBytes, null, DataProtectionScope.CurrentUser);
        await WriteAtomicBytesAsync(path, encrypted, ct);
    }

    public async Task<ArtworkPage> ImportImageFileAsync(string sourcePath, Guid artworkId, CancellationToken ct = default)
    {
        EnsureDirectories();
        var artworkIdStr = artworkId.ToString("D").ToUpperInvariant();
        var artworkDir = Path.Combine(ArtworksDirectory, artworkIdStr);
        Directory.CreateDirectory(artworkDir);

        var pageId = Guid.NewGuid();
        var pageIdStr = pageId.ToString("D").ToUpperInvariant();
        var ext = Path.GetExtension(sourcePath).TrimStart('.').ToLowerInvariant();
        if (string.IsNullOrEmpty(ext)) ext = "png";

        var fileName = $"{pageIdStr}.{ext}";
        var destinationPath = Path.Combine(artworkDir, fileName);

        // Preserve original file bytes losslessly without recompression
        await using (var src = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true))
        await using (var dst = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        {
            await src.CopyToAsync(dst, ct);
        }

        var (width, height) = await ReadPixelDimensionsAsync(destinationPath);
        var fileSize = new FileInfo(destinationPath).Length;
        var relativePath = $"Artworks/{artworkIdStr}/{fileName}";

        return new ArtworkPage(
            pageId,
            relativePath,
            Path.GetFileName(sourcePath),
            width,
            height,
            fileSize);
    }

    public async Task<string> WriteSyncedPageDataAsync(byte[] data, Guid artworkId, ArtworkPage page, CancellationToken ct = default)
    {
        EnsureDirectories();
        var artworkIdStr = artworkId.ToString("D").ToUpperInvariant();
        var artworkDir = Path.Combine(ArtworksDirectory, artworkIdStr);
        Directory.CreateDirectory(artworkDir);

        var normalizedRel = page.RelativePath.Replace('\\', '/');
        var rawName = Path.GetFileName(normalizedRel);
        var ext = Path.GetExtension(rawName).TrimStart('.').ToLowerInvariant();
        var safeFileName = string.IsNullOrWhiteSpace(rawName)
            ? $"{page.Id.ToString("D").ToUpperInvariant()}.{(string.IsNullOrEmpty(ext) ? "png" : ext)}"
            : rawName;

        var destinationPath = Path.Combine(artworkDir, safeFileName);
        await WriteAtomicBytesAsync(destinationPath, data, ct);
        return destinationPath;
    }

    public string GetFilePath(ArtworkPage page)
    {
        var relative = page.RelativePath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        return Path.Combine(RootDirectory, relative);
    }

    public void RemovePageFile(ArtworkPage page)
    {
        var path = GetFilePath(page);
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    public void RemoveArtworkDirectory(Guid artworkId)
    {
        var dir = Path.Combine(ArtworksDirectory, artworkId.ToString("D").ToUpperInvariant());
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
    }

    public static bool IsSupportedImagePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || Directory.Exists(path)) return false;
        var ext = Path.GetExtension(path);
        return !string.IsNullOrEmpty(ext) && SupportedExtensions.Contains(ext);
    }

    public static List<string> ExpandImagePaths(IEnumerable<string> paths)
    {
        var result = new List<string>();
        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                var files = Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
                    .Where(p =>
                    {
                        var name = Path.GetFileName(p);
                        return !name.StartsWith('.') && IsSupportedImagePath(p);
                    })
                    .OrderBy(p => Path.GetFileName(p), NaturalStringComparer.Instance)
                    .ToList();
                result.AddRange(files);
            }
            else if (File.Exists(path) && IsSupportedImagePath(path))
            {
                result.Add(path);
            }
        }
        return result;
    }

    public static async Task<(int Width, int Height)> ReadPixelDimensionsAsync(string filePath)
    {
        try
        {
            await using var fs = File.OpenRead(filePath);
            using var randomAccess = fs.AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(randomAccess);
            return ((int)decoder.OrientedPixelWidth, (int)decoder.OrientedPixelHeight);
        }
        catch
        {
            return (0, 0);
        }
    }

    private static async Task WriteAtomicTextAsync(string path, string content, CancellationToken ct)
    {
        var temp = path + $".{Guid.NewGuid():N}.tmp";
        await File.WriteAllTextAsync(temp, content, Encoding.UTF8, ct);
        File.Move(temp, path, overwrite: true);
    }

    private static async Task WriteAtomicBytesAsync(string path, byte[] bytes, CancellationToken ct)
    {
        var temp = path + $".{Guid.NewGuid():N}.tmp";
        await File.WriteAllBytesAsync(temp, bytes, ct);
        File.Move(temp, path, overwrite: true);
    }
}
