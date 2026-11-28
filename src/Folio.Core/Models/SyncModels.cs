using System.Text.Json.Serialization;

namespace Folio.Core.Models;

/// <summary>
/// Platform-independent artwork payload shared via Google Drive (Artworks/&lt;id&gt;/artwork.json).
/// Excludes platform-specific visual analysis caches.
/// </summary>
public sealed record PortableArtwork
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;
    public Guid Id { get; init; }
    public string Title { get; init; } = string.Empty;
    public string Artist { get; init; } = string.Empty;
    public WorkKind WorkKind { get; init; } = WorkKind.Original;
    public string SourceSeries { get; init; } = string.Empty;
    public List<string> Characters { get; init; } = [];
    public List<string> Tags { get; init; } = [];
    public List<SourceLink> SourceLinks { get; init; } = [];
    public List<ArtworkPage> Pages { get; init; } = [];
    public string Note { get; init; } = string.Empty;
    public bool IsFavorite { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.UtcNow;

    public static PortableArtwork FromArtwork(Artwork artwork, int schemaVersion = CurrentSchemaVersion)
    {
        return new PortableArtwork
        {
            SchemaVersion = schemaVersion,
            Id = artwork.Id,
            Title = artwork.Title,
            Artist = artwork.Artist,
            WorkKind = artwork.WorkKind,
            SourceSeries = artwork.SourceSeries,
            Characters = artwork.Characters.ToList(),
            Tags = artwork.Tags.ToList(),
            SourceLinks = artwork.SourceLinks.ToList(),
            Pages = artwork.Pages.Select(p => p with
            {
                RelativePath = p.RelativePath.Replace('\\', '/')
            }).ToList(),
            Note = artwork.Note,
            IsFavorite = artwork.IsFavorite,
            CreatedAt = artwork.CreatedAt,
            UpdatedAt = artwork.UpdatedAt
        };
    }

    public Artwork ToArtwork(VisualAnalysis? preservingVisualAnalysis = null)
    {
        return new Artwork
        {
            Id = Id,
            Title = Title ?? string.Empty,
            Artist = Artist ?? string.Empty,
            WorkKind = WorkKind,
            SourceSeries = SourceSeries ?? string.Empty,
            Characters = Characters?.ToList() ?? [],
            Tags = Tags?.ToList() ?? [],
            SourceLinks = SourceLinks?.ToList() ?? [],
            Pages = (Pages ?? []).Select(p => p with
            {
                RelativePath = p.RelativePath.Replace('\\', '/')
            }).ToList(),
            Note = Note ?? string.Empty,
            IsFavorite = IsFavorite,
            CreatedAt = CreatedAt,
            UpdatedAt = UpdatedAt,
            VisualAnalysis = preservingVisualAnalysis
        };
    }
}

public sealed record SyncManifest
{
    public int SchemaVersion { get; init; } = PortableArtwork.CurrentSchemaVersion;
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.UtcNow;
    public string LastDevicePlatform { get; init; } = "windows";
}

public sealed record ArtworkTombstone
{
    public int SchemaVersion { get; init; } = PortableArtwork.CurrentSchemaVersion;
    public Guid ArtworkId { get; init; }
    public DateTimeOffset DeletedAt { get; init; } = DateTimeOffset.UtcNow;
    public string DeletedByDeviceId { get; init; } = string.Empty;
}

public sealed record SyncedArtworkRecord
{
    public Guid ArtworkId { get; init; }
    public DateTimeOffset LastSyncedUpdatedAt { get; init; }
    public string? DriveFolderId { get; init; }
    public string? DriveMetadataFileId { get; init; }
    public Guid? CoverPageId { get; init; }
}

public sealed class SyncState
{
    public string DeviceId { get; set; } = Guid.NewGuid().ToString("D").ToUpperInvariant();
    public string? RootFolderId { get; set; }
    public string? ArtworksFolderId { get; set; }
    public string? TombstonesFolderId { get; set; }
    public DateTimeOffset? LastSyncedAt { get; set; }
    public Dictionary<string, SyncedArtworkRecord> SyncedArtworks { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, DateTimeOffset> PendingDeletions { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public SyncedArtworkRecord? GetRecord(Guid artworkId)
    {
        var key = artworkId.ToString("D").ToUpperInvariant();
        if (SyncedArtworks.TryGetValue(key, out var rec)) return rec;
        foreach (var kv in SyncedArtworks)
        {
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase)) return kv.Value;
        }
        return null;
    }

    public void SetRecord(SyncedArtworkRecord record, Guid artworkId)
    {
        var key = artworkId.ToString("D").ToUpperInvariant();
        RemoveKeysCaseInsensitive(SyncedArtworks, key);
        SyncedArtworks[key] = record;
    }

    public void RemoveRecord(Guid artworkId)
    {
        RemoveKeysCaseInsensitive(SyncedArtworks, artworkId.ToString("D"));
    }

    public DateTimeOffset? GetPendingDeletionDate(Guid artworkId)
    {
        var key = artworkId.ToString("D").ToUpperInvariant();
        if (PendingDeletions.TryGetValue(key, out var dt)) return dt;
        foreach (var kv in PendingDeletions)
        {
            if (string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase)) return kv.Value;
        }
        return null;
    }

    public void MarkPendingDeletion(Guid artworkId, DateTimeOffset? at = null)
    {
        var key = artworkId.ToString("D").ToUpperInvariant();
        RemoveKeysCaseInsensitive(PendingDeletions, key);
        PendingDeletions[key] = at ?? DateTimeOffset.UtcNow;
    }

    public void ClearPendingDeletion(Guid artworkId)
    {
        RemoveKeysCaseInsensitive(PendingDeletions, artworkId.ToString("D"));
    }

    private static void RemoveKeysCaseInsensitive<T>(Dictionary<string, T> dict, string targetKey)
    {
        var toRemove = dict.Keys.Where(k => string.Equals(k, targetKey, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var k in toRemove)
        {
            dict.Remove(k);
        }
    }
}

public sealed record GoogleAuthTokens
{
    public string AccessToken { get; init; } = string.Empty;
    public string? RefreshToken { get; init; }
    public DateTimeOffset ExpiresAt { get; init; }
    public string TokenType { get; init; } = "Bearer";
    public string? Scope { get; init; }
    public string? UserEmail { get; init; }
    public string? UserName { get; init; }

    [JsonIgnore]
    public bool IsAccessTokenExpired => DateTimeOffset.UtcNow.AddSeconds(60) >= ExpiresAt;
}

public sealed record GoogleSyncConfig
{
    public string ClientId { get; init; } = string.Empty;
    public string ClientSecret { get; init; } = string.Empty;
    public bool AutoSyncEnabled { get; init; } = true;

    [JsonIgnore]
    public bool IsConfigured => !string.IsNullOrWhiteSpace(ClientId);
}

public sealed record SyncSummary(
    int UploadedCount = 0,
    int DownloadedCount = 0,
    int DeletedLocallyCount = 0,
    int DeletedRemotelyCount = 0,
    int SkippedCount = 0,
    DateTimeOffset? CompletedAt = null)
{
    public DateTimeOffset CompletedTimestamp { get; init; } = CompletedAt ?? DateTimeOffset.UtcNow;

    public string SummaryText
    {
        get
        {
            var parts = new List<string>();
            if (UploadedCount > 0) parts.Add($"アップロード {UploadedCount}件");
            if (DownloadedCount > 0) parts.Add($"ダウンロード {DownloadedCount}件");
            if (DeletedLocallyCount > 0) parts.Add($"ローカル削除 {DeletedLocallyCount}件");
            if (DeletedRemotelyCount > 0) parts.Add($"Drive削除 {DeletedRemotelyCount}件");
            return parts.Count == 0
                ? "変更はありませんでした（最新です）"
                : string.Join(" / ", parts);
        }
    }
}

public enum SyncStatusKind
{
    Idle,
    Authenticating,
    Syncing,
    Succeeded,
    Error
}

public sealed record SyncStatus(
    SyncStatusKind Kind,
    string? Message = null,
    SyncSummary? Summary = null)
{
    public static SyncStatus Idle => new(SyncStatusKind.Idle);
    public static SyncStatus Authenticating => new(SyncStatusKind.Authenticating);
    public static SyncStatus Syncing(string message) => new(SyncStatusKind.Syncing, Message: message);
    public static SyncStatus Succeeded(SyncSummary summary) => new(SyncStatusKind.Succeeded, Summary: summary);
    public static SyncStatus Error(string message) => new(SyncStatusKind.Error, Message: message);
}

public sealed record DriveFile
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string MimeType { get; init; } = string.Empty;
    public List<string>? Parents { get; init; }
    public DateTimeOffset? ModifiedTime { get; init; }
    public string? Size { get; init; }
    public string? Md5Checksum { get; init; }
    public Dictionary<string, string>? AppProperties { get; init; }
    public bool? Trashed { get; init; }

    [JsonIgnore]
    public bool IsFolder => string.Equals(MimeType, "application/vnd.google-apps.folder", StringComparison.Ordinal);

    [JsonIgnore]
    public long? ParsedSize => long.TryParse(Size, out var v) ? v : null;
}

public sealed record DriveRootStructure(
    string RootFolderId,
    string ArtworksFolderId,
    string TombstonesFolderId,
    string? ManifestFileId = null);
