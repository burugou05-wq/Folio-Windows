using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Folio.Core.Interfaces;
using Folio.Core.Models;

namespace Folio.Sync;

public sealed class GoogleDriveException : Exception
{
    public int? StatusCode { get; }
    public bool IsUnauthorized => StatusCode == 401;

    public GoogleDriveException(string message, int? statusCode = null, Exception? inner = null)
        : base(message, inner)
    {
        StatusCode = statusCode;
    }
}

public sealed class GoogleDriveClient : IGoogleDriveTransport
{
    public const string FolderMimeType = "application/vnd.google-apps.folder";
    public const string RootFolderName = "Folio";
    public const string ArtworksFolderName = "Artworks";
    public const string TombstonesFolderName = "Tombstones";
    public const string ManifestFileName = "sync-manifest.json";

    private readonly Func<CancellationToken, Task<string>> _tokenProvider;
    private readonly HttpClient _http;

    public GoogleDriveClient(
        Func<CancellationToken, Task<string>> tokenProvider,
        HttpClient? httpClient = null)
    {
        _tokenProvider = tokenProvider;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
    }

    public async Task<DriveRootStructure> EnsureRootStructureAsync(
        string? cachedRootId,
        string? cachedArtworksId,
        string? cachedTombstonesId,
        CancellationToken ct = default)
    {
        var allFiles = await ListFolioFilesAsync(ct);
        var byId = allFiles.ToDictionary(f => f.Id, StringComparer.Ordinal);

        DriveFile rootFolder;
        if (!string.IsNullOrEmpty(cachedRootId) &&
            byId.TryGetValue(cachedRootId, out var cachedRoot) &&
            cachedRoot.IsFolder &&
            cachedRoot.Trashed != true)
        {
            rootFolder = cachedRoot;
        }
        else
        {
            rootFolder = allFiles.FirstOrDefault(f =>
                f.IsFolder && f.AppProperties?.GetValueOrDefault("folioKind") == "root")
                ?? allFiles.FirstOrDefault(f => f.IsFolder && f.Name == RootFolderName)
                ?? await CreateFolderAsync(
                    RootFolderName,
                    "root",
                    new Dictionary<string, string>
                    {
                        ["folioKind"] = "root",
                        ["folioSchema"] = PortableArtwork.CurrentSchemaVersion.ToString()
                    },
                    ct);
        }

        DriveFile artworksFolder;
        if (!string.IsNullOrEmpty(cachedArtworksId) &&
            byId.TryGetValue(cachedArtworksId, out var cachedArt) &&
            cachedArt.IsFolder &&
            cachedArt.Parents?.Contains(rootFolder.Id) == true)
        {
            artworksFolder = cachedArt;
        }
        else
        {
            artworksFolder = allFiles.FirstOrDefault(f =>
                f.IsFolder &&
                f.Parents?.Contains(rootFolder.Id) == true &&
                (f.AppProperties?.GetValueOrDefault("folioKind") == "artworksRoot" || f.Name == ArtworksFolderName))
                ?? await CreateFolderAsync(
                    ArtworksFolderName,
                    rootFolder.Id,
                    new Dictionary<string, string>
                    {
                        ["folioKind"] = "artworksRoot",
                        ["folioSchema"] = PortableArtwork.CurrentSchemaVersion.ToString()
                    },
                    ct);
        }

        DriveFile tombstonesFolder;
        if (!string.IsNullOrEmpty(cachedTombstonesId) &&
            byId.TryGetValue(cachedTombstonesId, out var cachedTomb) &&
            cachedTomb.IsFolder &&
            cachedTomb.Parents?.Contains(rootFolder.Id) == true)
        {
            tombstonesFolder = cachedTomb;
        }
        else
        {
            tombstonesFolder = allFiles.FirstOrDefault(f =>
                f.IsFolder &&
                f.Parents?.Contains(rootFolder.Id) == true &&
                (f.AppProperties?.GetValueOrDefault("folioKind") == "tombstonesRoot" || f.Name == TombstonesFolderName))
                ?? await CreateFolderAsync(
                    TombstonesFolderName,
                    rootFolder.Id,
                    new Dictionary<string, string>
                    {
                        ["folioKind"] = "tombstonesRoot",
                        ["folioSchema"] = PortableArtwork.CurrentSchemaVersion.ToString()
                    },
                    ct);
        }

        var manifestId = allFiles.FirstOrDefault(f =>
            !f.IsFolder &&
            f.Parents?.Contains(rootFolder.Id) == true &&
            (f.AppProperties?.GetValueOrDefault("folioKind") == "manifest" || f.Name == ManifestFileName))?.Id;

        if (manifestId is null)
        {
            var manifest = new SyncManifest { LastDevicePlatform = "windows" };
            var data = JsonSerializer.SerializeToUtf8Bytes(manifest, FolioDateCodec.SyncJsonOptions);
            var created = await UploadFileAsync(
                ManifestFileName,
                "application/json",
                rootFolder.Id,
                data,
                new Dictionary<string, string>
                {
                    ["folioKind"] = "manifest",
                    ["folioSchema"] = PortableArtwork.CurrentSchemaVersion.ToString()
                },
                null,
                ct);
            manifestId = created.Id;
        }

        return new DriveRootStructure(rootFolder.Id, artworksFolder.Id, tombstonesFolder.Id, manifestId);
    }

    public async Task<IReadOnlyList<DriveFile>> ListFolioFilesAsync(CancellationToken ct = default)
    {
        var collected = new List<DriveFile>();
        string? pageToken = null;

        do
        {
            var url = "https://www.googleapis.com/drive/v3/files" +
                      "?q=" + Uri.EscapeDataString("trashed = false") +
                      "&fields=" + Uri.EscapeDataString("nextPageToken,files(id,name,mimeType,parents,modifiedTime,size,md5Checksum,appProperties,trashed)") +
                      "&pageSize=1000&spaces=drive";
            if (!string.IsNullOrEmpty(pageToken))
            {
                url += "&pageToken=" + Uri.EscapeDataString(pageToken);
            }

            var bytes = await AuthorizedRequestAsync(url, HttpMethod.Get, null, null, ct);
            var decoded = JsonSerializer.Deserialize<FileListResponse>(bytes, FolioDateCodec.SyncJsonOptions)
                ?? throw new GoogleDriveException("Google Drive からの応答を解析できませんでした。");
            collected.AddRange(decoded.Files);
            pageToken = decoded.NextPageToken;
        } while (!string.IsNullOrEmpty(pageToken));

        return collected;
    }

    public async Task<DriveFile> CreateFolderAsync(
        string name,
        string parentId,
        IReadOnlyDictionary<string, string> appProperties,
        CancellationToken ct = default)
    {
        var url = "https://www.googleapis.com/drive/v3/files?fields=" +
                  Uri.EscapeDataString("id,name,mimeType,parents,modifiedTime,size,md5Checksum,appProperties,trashed");
        var payload = new CreateMetadataPayload(name, FolderMimeType, [parentId], appProperties);
        var body = JsonSerializer.SerializeToUtf8Bytes(payload, FolioDateCodec.CompactJsonOptions);
        var bytes = await AuthorizedRequestAsync(url, HttpMethod.Post, "application/json; charset=utf-8", body, ct);
        return JsonSerializer.Deserialize<DriveFile>(bytes, FolioDateCodec.SyncJsonOptions)
            ?? throw new GoogleDriveException("Google Drive からの応答を解析できませんでした。");
    }

    public async Task<DriveFile> UploadFileAsync(
        string name,
        string mimeType,
        string parentId,
        byte[] data,
        IReadOnlyDictionary<string, string> appProperties,
        string? existingFileId,
        CancellationToken ct = default)
    {
        var boundary = $"FolioDriveBoundary-{Guid.NewGuid():N}";
        byte[] metadataJson;
        string url;
        HttpMethod method;

        const string fields = "id,name,mimeType,parents,modifiedTime,size,md5Checksum,appProperties,trashed";
        if (!string.IsNullOrEmpty(existingFileId))
        {
            var patch = new UpdateMetadataPayload(name, mimeType, appProperties);
            metadataJson = JsonSerializer.SerializeToUtf8Bytes(patch, FolioDateCodec.CompactJsonOptions);
            url = $"https://www.googleapis.com/upload/drive/v3/files/{Uri.EscapeDataString(existingFileId)}?uploadType=multipart&fields={Uri.EscapeDataString(fields)}";
            method = HttpMethod.Patch;
        }
        else
        {
            var create = new CreateMetadataPayload(name, mimeType, [parentId], appProperties);
            metadataJson = JsonSerializer.SerializeToUtf8Bytes(create, FolioDateCodec.CompactJsonOptions);
            url = $"https://www.googleapis.com/upload/drive/v3/files?uploadType=multipart&fields={Uri.EscapeDataString(fields)}";
            method = HttpMethod.Post;
        }

        using var ms = new MemoryStream(metadataJson.Length + data.Length + 256);
        ms.Write(Encoding.UTF8.GetBytes($"--{boundary}\r\nContent-Type: application/json; charset=UTF-8\r\n\r\n"));
        ms.Write(metadataJson);
        ms.Write(Encoding.UTF8.GetBytes($"\r\n--{boundary}\r\nContent-Type: {mimeType}\r\n\r\n"));
        ms.Write(data);
        ms.Write(Encoding.UTF8.GetBytes($"\r\n--{boundary}--\r\n"));

        var responseBytes = await AuthorizedRequestAsync(
            url,
            method,
            $"multipart/related; boundary={boundary}",
            ms.ToArray(),
            ct);

        return JsonSerializer.Deserialize<DriveFile>(responseBytes, FolioDateCodec.SyncJsonOptions)
            ?? throw new GoogleDriveException("Google Drive からの応答を解析できませんでした。");
    }

    public Task<byte[]> DownloadDataAsync(string fileId, CancellationToken ct = default)
    {
        var url = $"https://www.googleapis.com/drive/v3/files/{Uri.EscapeDataString(fileId)}?alt=media";
        return AuthorizedRequestAsync(url, HttpMethod.Get, null, null, ct);
    }

    public async Task TrashFileAsync(string fileId, CancellationToken ct = default)
    {
        var url = $"https://www.googleapis.com/drive/v3/files/{Uri.EscapeDataString(fileId)}";
        var body = "{\"trashed\":true}"u8.ToArray();
        await AuthorizedRequestAsync(url, HttpMethod.Patch, "application/json; charset=utf-8", body, ct);
    }

    private sealed record FileListResponse(
        [property: JsonPropertyName("nextPageToken")] string? NextPageToken,
        [property: JsonPropertyName("files")] List<DriveFile> Files);

    private sealed record CreateMetadataPayload(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("mimeType")] string MimeType,
        [property: JsonPropertyName("parents")] IReadOnlyList<string> Parents,
        [property: JsonPropertyName("appProperties")] IReadOnlyDictionary<string, string> AppProperties);

    private sealed record UpdateMetadataPayload(
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("mimeType")] string MimeType,
        [property: JsonPropertyName("appProperties")] IReadOnlyDictionary<string, string> AppProperties);

    private sealed record DriveErrorEnvelope(
        [property: JsonPropertyName("error")] DriveErrorDetail? Error);

    private sealed record DriveErrorDetail(
        [property: JsonPropertyName("message")] string? Message);

    private async Task<byte[]> AuthorizedRequestAsync(
        string url,
        HttpMethod method,
        string? contentType,
        byte[]? body,
        CancellationToken ct)
    {
        var token = await _tokenProvider(ct);
        using var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            var content = new ByteArrayContent(body);
            if (!string.IsNullOrEmpty(contentType))
            {
                content.Headers.TryAddWithoutValidation("Content-Type", contentType);
            }
            req.Content = content;
        }

        using var resp = await _http.SendAsync(req, ct);
        var respBytes = await resp.Content.ReadAsByteArrayAsync(ct);

        if (resp.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new GoogleDriveException("Google Drive の認証が期限切れか無効です。再サインインしてください。", 401);
        }

        if (!resp.IsSuccessStatusCode)
        {
            string? msg = null;
            try
            {
                msg = JsonSerializer.Deserialize<DriveErrorEnvelope>(respBytes, FolioDateCodec.SyncJsonOptions)?.Error?.Message;
            }
            catch { }
            msg ??= Encoding.UTF8.GetString(respBytes);
            var lower = msg.ToLowerInvariant();
            if (lower.Contains("storagequotaexceeded", StringComparison.Ordinal))
            {
                throw new GoogleDriveException("Google ドライブの空き容量が不足しています。", (int)resp.StatusCode);
            }
            if ((int)resp.StatusCode == 429 || lower.Contains("ratelimitexceeded", StringComparison.Ordinal))
            {
                throw new GoogleDriveException("Google Drive へのアクセスが集中しています。少し待ってから再試行してください。", (int)resp.StatusCode);
            }
            throw new GoogleDriveException($"Google Drive との通信エラー (HTTP {(int)resp.StatusCode}): {msg}", (int)resp.StatusCode);
        }

        return respBytes;
    }
}
