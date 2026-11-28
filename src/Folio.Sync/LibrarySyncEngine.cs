using System.Text.Json;
using Folio.Core.Interfaces;
using Folio.Core.Models;

namespace Folio.Sync;

public sealed record SyncExecutionResult(
    List<Artwork> Artworks,
    SyncState SyncState,
    SyncSummary Summary,
    List<Guid> ArtworkIdsNeedingVisualIndex);

public sealed class LibrarySyncEngine
{
    private const double DateEqualityToleranceSeconds = 0.05;
    private readonly IGoogleDriveTransport _transport;

    public LibrarySyncEngine(IGoogleDriveTransport transport)
    {
        _transport = transport;
    }

    public async Task<SyncExecutionResult> SyncAsync(
        IReadOnlyList<Artwork> localArtworks,
        SyncState initialState,
        ILibraryStorage storage,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var state = new SyncState
        {
            DeviceId = initialState.DeviceId,
            RootFolderId = initialState.RootFolderId,
            ArtworksFolderId = initialState.ArtworksFolderId,
            TombstonesFolderId = initialState.TombstonesFolderId,
            LastSyncedAt = initialState.LastSyncedAt,
            SyncedArtworks = new Dictionary<string, SyncedArtworkRecord>(initialState.SyncedArtworks, StringComparer.OrdinalIgnoreCase),
            PendingDeletions = new Dictionary<string, DateTimeOffset>(initialState.PendingDeletions, StringComparer.OrdinalIgnoreCase)
        };

        int uploaded = 0;
        int downloaded = 0;
        int deletedLocally = 0;
        int deletedRemotely = 0;
        int skipped = 0;
        var needsVisualIndex = new List<Guid>();

        progress?.Report("Google Drive の Folio フォルダを確認しています...");
        var root = await _transport.EnsureRootStructureAsync(
            state.RootFolderId,
            state.ArtworksFolderId,
            state.TombstonesFolderId,
            ct);
        state.RootFolderId = root.RootFolderId;
        state.ArtworksFolderId = root.ArtworksFolderId;
        state.TombstonesFolderId = root.TombstonesFolderId;

        progress?.Report("リモートライブラリの一覧を取得しています...");
        var allFiles = await _transport.ListFolioFilesAsync(ct);
        var remoteIndex = BuildRemoteIndex(allFiles, root);

        var workingById = localArtworks.ToDictionary(a => a.Id);
        var localOrder = localArtworks.Select(a => a.Id).ToList();
        var newlyAddedIds = new List<Guid>();

        var allKnownIds = new HashSet<Guid>(workingById.Keys);
        allKnownIds.UnionWith(remoteIndex.ArtworkFolders.Keys);
        allKnownIds.UnionWith(remoteIndex.Tombstones.Keys);
        foreach (var key in state.PendingDeletions.Keys)
        {
            if (Guid.TryParse(key, out var parsed))
            {
                allKnownIds.Add(parsed);
            }
        }

        var sortedIds = allKnownIds
            .OrderBy(id => id.ToString("D").ToUpperInvariant(), StringComparer.Ordinal)
            .ToList();
        var total = Math.Max(sortedIds.Count, 1);

        for (int offset = 0; offset < sortedIds.Count; offset++)
        {
            ct.ThrowIfCancellationRequested();
            var artworkId = sortedIds[offset];
            var artworkIdStr = artworkId.ToString("D").ToUpperInvariant();

            workingById.TryGetValue(artworkId, out var local);
            remoteIndex.ArtworkFolders.TryGetValue(artworkId, out var remoteFolder);
            var remoteChildren = remoteFolder is not null && remoteIndex.ChildrenByParent.TryGetValue(remoteFolder.Id, out var ch)
                ? ch
                : [];
            var remoteMetaFile = remoteChildren.FirstOrDefault(f =>
                !f.IsFolder &&
                (f.AppProperties?.GetValueOrDefault("folioKind") == "artworkMeta" ||
                 string.Equals(f.Name, "artwork.json", StringComparison.OrdinalIgnoreCase)));
            remoteIndex.Tombstones.TryGetValue(artworkId, out var remoteTombstoneFile);
            var localDeletedAt = state.GetPendingDeletionDate(artworkId);

            DateTimeOffset? remoteUpdatedAt = null;
            if (remoteMetaFile is not null)
            {
                if (remoteMetaFile.AppProperties is not null &&
                    remoteMetaFile.AppProperties.TryGetValue("updatedAt", out var prop) &&
                    FolioDateCodec.TryParse(prop, out var parsed))
                {
                    remoteUpdatedAt = parsed;
                }
                else
                {
                    remoteUpdatedAt = remoteMetaFile.ModifiedTime;
                }
            }

            DateTimeOffset? remoteDeletedAt = null;
            if (remoteTombstoneFile is not null)
            {
                if (remoteTombstoneFile.AppProperties is not null &&
                    remoteTombstoneFile.AppProperties.TryGetValue("deletedAt", out var prop) &&
                    FolioDateCodec.TryParse(prop, out var parsed))
                {
                    remoteDeletedAt = parsed;
                }
                else
                {
                    try
                    {
                        var tombBytes = await _transport.DownloadDataAsync(remoteTombstoneFile.Id, ct);
                        var tomb = JsonSerializer.Deserialize<ArtworkTombstone>(tombBytes, FolioDateCodec.SyncJsonOptions);
                        remoteDeletedAt = tomb?.DeletedAt ?? remoteTombstoneFile.ModifiedTime ?? DateTimeOffset.MinValue;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch
                    {
                        remoteDeletedAt = remoteTombstoneFile.ModifiedTime ?? DateTimeOffset.MinValue;
                    }
                }
            }

            var previousRecord = state.GetRecord(artworkId);

            // 1. Evaluate deletions / tombstones first
            DateTimeOffset? effectiveDeletedAt = (localDeletedAt, remoteDeletedAt) switch
            {
                (DateTimeOffset a, DateTimeOffset b) => a >= b ? a : b,
                (DateTimeOffset a, null) => a,
                (null, DateTimeOffset b) => b,
                _ => null
            };

            if (effectiveDeletedAt is DateTimeOffset deletedAt)
            {
                var localEditedAfterDelete = local is not null && IsNewer(local.UpdatedAt, deletedAt);
                var remoteChangedSinceLastSync = previousRecord is not null
                    ? (remoteUpdatedAt is DateTimeOffset rUpd && IsNewer(rUpd, previousRecord.LastSyncedUpdatedAt))
                    : remoteUpdatedAt is not null;
                var remoteEditedAfterDelete = remoteChangedSinceLastSync &&
                    remoteUpdatedAt is DateTimeOffset rUpd2 && IsNewer(rUpd2, deletedAt);

                if (!localEditedAfterDelete && !remoteEditedAfterDelete)
                {
                    if (localDeletedAt is DateTimeOffset locDel)
                    {
                        progress?.Report($"削除を Drive に反映しています ({offset + 1}/{total})...");
                        if (remoteFolder is not null)
                        {
                            await _transport.TrashFileAsync(remoteFolder.Id, ct);
                        }
                        if (remoteTombstoneFile is null)
                        {
                            var tombstone = new ArtworkTombstone
                            {
                                ArtworkId = artworkId,
                                DeletedAt = locDel,
                                DeletedByDeviceId = state.DeviceId
                            };
                            var data = JsonSerializer.SerializeToUtf8Bytes(tombstone, FolioDateCodec.SyncJsonOptions);
                            await _transport.UploadFileAsync(
                                $"{artworkIdStr}.json",
                                "application/json",
                                root.TombstonesFolderId,
                                data,
                                new Dictionary<string, string>
                                {
                                    ["folioKind"] = "tombstone",
                                    ["artworkId"] = artworkIdStr,
                                    ["deletedAt"] = FolioDateCodec.Format(locDel),
                                    ["folioSchema"] = PortableArtwork.CurrentSchemaVersion.ToString()
                                },
                                null,
                                ct);
                        }
                        state.ClearPendingDeletion(artworkId);
                        state.RemoveRecord(artworkId);
                        deletedRemotely++;
                    }
                    else if (local is not null)
                    {
                        progress?.Report($"リモート削除をローカルに反映しています ({offset + 1}/{total})...");
                        workingById.Remove(artworkId);
                        storage.RemoveArtworkDirectory(artworkId);
                        state.RemoveRecord(artworkId);
                        deletedLocally++;
                    }
                    else
                    {
                        state.RemoveRecord(artworkId);
                        skipped++;
                    }
                    continue;
                }
                else
                {
                    // An edit occurred after deletion -> restore & clear stale pending deletion
                    state.ClearPendingDeletion(artworkId);
                }
            }

            // 2. Compare local vs remote
            if (local is not null && remoteFolder is not null && remoteMetaFile is not null)
            {
                PortableArtwork? prefetchedPortable = null;
                DateTimeOffset resolvedRemoteUpdatedAt;
                if (remoteUpdatedAt is DateTimeOffset knownUpd)
                {
                    resolvedRemoteUpdatedAt = knownUpd;
                }
                else
                {
                    var metaBytes = await _transport.DownloadDataAsync(remoteMetaFile.Id, ct);
                    prefetchedPortable = JsonSerializer.Deserialize<PortableArtwork>(metaBytes, FolioDateCodec.SyncJsonOptions)
                        ?? throw new InvalidDataException("artwork.json の解析に失敗しました。");
                    resolvedRemoteUpdatedAt = prefetchedPortable.UpdatedAt;
                }

                bool localChanged;
                bool remoteChanged;
                if (previousRecord is not null)
                {
                    localChanged = IsNewer(local.UpdatedAt, previousRecord.LastSyncedUpdatedAt);
                    remoteChanged = IsNewer(resolvedRemoteUpdatedAt, previousRecord.LastSyncedUpdatedAt);
                }
                else
                {
                    localChanged = true;
                    remoteChanged = true;
                }

                if (!localChanged && !remoteChanged)
                {
                    skipped++;
                }
                else if (localChanged && !remoteChanged)
                {
                    progress?.Report($"「{local.DisplayTitle}」をアップロードしています...");
                    var rec = await UploadArtworkAsync(local, remoteFolder, remoteChildren, root.ArtworksFolderId, storage, ct);
                    state.SetRecord(rec, artworkId);
                    uploaded++;
                }
                else if (!localChanged && remoteChanged)
                {
                    progress?.Report($"「{local.DisplayTitle}」の更新をダウンロードしています...");
                    var (downloadedArtwork, needsIndex) = await DownloadArtworkAsync(
                        artworkId, remoteFolder, remoteMetaFile, prefetchedPortable, remoteChildren, local, storage, ct);
                    workingById[artworkId] = downloadedArtwork;
                    if (needsIndex) needsVisualIndex.Add(artworkId);
                    state.SetRecord(new SyncedArtworkRecord
                    {
                        ArtworkId = artworkId,
                        LastSyncedUpdatedAt = downloadedArtwork.UpdatedAt,
                        DriveFolderId = remoteFolder.Id,
                        DriveMetadataFileId = remoteMetaFile.Id,
                        CoverPageId = downloadedArtwork.CoverPage?.Id
                    }, artworkId);
                    downloaded++;
                }
                else
                {
                    // Conflict: Last-Write-Wins; if timestamps are equal within tolerance, prefer remote per spec.
                    if (IsNewer(local.UpdatedAt, resolvedRemoteUpdatedAt))
                    {
                        progress?.Report($"「{local.DisplayTitle}」をアップロードしています...");
                        var rec = await UploadArtworkAsync(local, remoteFolder, remoteChildren, root.ArtworksFolderId, storage, ct);
                        state.SetRecord(rec, artworkId);
                        uploaded++;
                    }
                    else
                    {
                        progress?.Report($"「{local.DisplayTitle}」の更新をダウンロードしています...");
                        var (downloadedArtwork, needsIndex) = await DownloadArtworkAsync(
                            artworkId, remoteFolder, remoteMetaFile, prefetchedPortable, remoteChildren, local, storage, ct);
                        workingById[artworkId] = downloadedArtwork;
                        if (needsIndex) needsVisualIndex.Add(artworkId);
                        state.SetRecord(new SyncedArtworkRecord
                        {
                            ArtworkId = artworkId,
                            LastSyncedUpdatedAt = downloadedArtwork.UpdatedAt,
                            DriveFolderId = remoteFolder.Id,
                            DriveMetadataFileId = remoteMetaFile.Id,
                            CoverPageId = downloadedArtwork.CoverPage?.Id
                        }, artworkId);
                        downloaded++;
                    }
                }
            }
            else if (local is not null && remoteMetaFile is null)
            {
                if (previousRecord is not null &&
                    remoteFolder is null &&
                    !IsNewer(local.UpdatedAt, previousRecord.LastSyncedUpdatedAt))
                {
                    progress?.Report("Drive から削除された作品を整理しています...");
                    workingById.Remove(artworkId);
                    storage.RemoveArtworkDirectory(artworkId);
                    state.RemoveRecord(artworkId);
                    deletedLocally++;
                }
                else
                {
                    progress?.Report($"「{local.DisplayTitle}」をアップロードしています...");
                    var rec = await UploadArtworkAsync(local, remoteFolder, remoteChildren, root.ArtworksFolderId, storage, ct);
                    state.SetRecord(rec, artworkId);
                    uploaded++;
                }
            }
            else if (local is null && remoteFolder is not null && remoteMetaFile is not null)
            {
                progress?.Report($"新しい作品をダウンロードしています ({offset + 1}/{total})...");
                var (downloadedArtwork, needsIndex) = await DownloadArtworkAsync(
                    artworkId, remoteFolder, remoteMetaFile, null, remoteChildren, null, storage, ct);
                workingById[artworkId] = downloadedArtwork;
                newlyAddedIds.Add(artworkId);
                if (needsIndex) needsVisualIndex.Add(artworkId);
                state.SetRecord(new SyncedArtworkRecord
                {
                    ArtworkId = artworkId,
                    LastSyncedUpdatedAt = downloadedArtwork.UpdatedAt,
                    DriveFolderId = remoteFolder.Id,
                    DriveMetadataFileId = remoteMetaFile.Id,
                    CoverPageId = downloadedArtwork.CoverPage?.Id
                }, artworkId);
                downloaded++;
            }
            else
            {
                skipped++;
            }
        }

        var mergedArtworks = new List<Artwork>();
        var newSet = newlyAddedIds.ToHashSet();
        var sortedNew = newlyAddedIds
            .Select(id => workingById.GetValueOrDefault(id))
            .Where(a => a is not null)
            .Cast<Artwork>()
            .OrderByDescending(a => a.CreatedAt);
        mergedArtworks.AddRange(sortedNew);

        foreach (var id in localOrder)
        {
            if (!newSet.Contains(id) && workingById.TryGetValue(id, out var existing))
            {
                mergedArtworks.Add(existing);
            }
        }

        var completedAt = DateTimeOffset.UtcNow;
        state.LastSyncedAt = completedAt;
        var summary = new SyncSummary(uploaded, downloaded, deletedLocally, deletedRemotely, skipped, completedAt);

        return new SyncExecutionResult(mergedArtworks, state, summary, needsVisualIndex);
    }

    private sealed record RemoteIndex(
        Dictionary<Guid, DriveFile> ArtworkFolders,
        Dictionary<Guid, DriveFile> Tombstones,
        Dictionary<string, List<DriveFile>> ChildrenByParent);

    private static RemoteIndex BuildRemoteIndex(IReadOnlyList<DriveFile> files, DriveRootStructure root)
    {
        var artworkFolders = new Dictionary<Guid, DriveFile>();
        var tombstones = new Dictionary<Guid, DriveFile>();
        var childrenByParent = new Dictionary<string, List<DriveFile>>(StringComparer.Ordinal);

        foreach (var file in files)
        {
            if (file.Trashed == true) continue;
            if (file.Parents is not null)
            {
                foreach (var parentId in file.Parents)
                {
                    if (!childrenByParent.TryGetValue(parentId, out var list))
                    {
                        list = [];
                        childrenByParent[parentId] = list;
                    }
                    list.Add(file);
                }
            }

            if (file.IsFolder && file.Parents?.Contains(root.ArtworksFolderId) == true)
            {
                var rawId = file.AppProperties?.GetValueOrDefault("artworkId") ?? file.Name;
                if (Guid.TryParse(rawId, out var uuid))
                {
                    artworkFolders[uuid] = file;
                }
            }
            else if (!file.IsFolder && file.Parents?.Contains(root.TombstonesFolderId) == true)
            {
                var baseName = file.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                    ? file.Name[..^5]
                    : file.Name;
                var rawId = file.AppProperties?.GetValueOrDefault("artworkId") ?? baseName;
                if (Guid.TryParse(rawId, out var uuid))
                {
                    tombstones[uuid] = file;
                }
            }
        }

        return new RemoteIndex(artworkFolders, tombstones, childrenByParent);
    }

    private async Task<SyncedArtworkRecord> UploadArtworkAsync(
        Artwork artwork,
        DriveFile? existingFolder,
        IReadOnlyList<DriveFile> existingChildren,
        string artworksFolderId,
        ILibraryStorage storage,
        CancellationToken ct)
    {
        var artworkIdStr = artwork.Id.ToString("D").ToUpperInvariant();
        var folder = existingFolder ?? await _transport.CreateFolderAsync(
            artworkIdStr,
            artworksFolderId,
            new Dictionary<string, string>
            {
                ["folioKind"] = "artworkFolder",
                ["artworkId"] = artworkIdStr,
                ["folioSchema"] = PortableArtwork.CurrentSchemaVersion.ToString()
            },
            ct);

        var existingMeta = existingChildren.FirstOrDefault(f =>
            !f.IsFolder &&
            (f.AppProperties?.GetValueOrDefault("folioKind") == "artworkMeta" ||
             string.Equals(f.Name, "artwork.json", StringComparison.OrdinalIgnoreCase)));
        var existingPages = existingChildren.Where(f => !f.IsFolder && f.Id != existingMeta?.Id).ToList();

        var existingByPageId = new Dictionary<string, DriveFile>(StringComparer.OrdinalIgnoreCase);
        var existingByName = new Dictionary<string, DriveFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in existingPages)
        {
            if (file.AppProperties is not null && file.AppProperties.TryGetValue("pageId", out var pid))
            {
                existingByPageId[pid] = file;
            }
            existingByName[file.Name] = file;
        }

        var keptRemoteIds = new HashSet<string>(StringComparer.Ordinal);

        // Always upload all page image files BEFORE creating/updating artwork.json
        foreach (var page in artwork.Pages)
        {
            ct.ThrowIfCancellationRequested();
            var localPath = storage.GetFilePath(page);
            if (!File.Exists(localPath)) continue;

            var pageBytes = await File.ReadAllBytesAsync(localPath, ct);
            var fileName = RemoteFileName(page);
            var pageIdStr = page.Id.ToString("D").ToUpperInvariant();

            if (!existingByPageId.TryGetValue(pageIdStr, out var existingRemote))
            {
                existingByName.TryGetValue(fileName, out existingRemote);
            }

            if (existingRemote is not null && existingRemote.ParsedSize == pageBytes.LongLength)
            {
                keptRemoteIds.Add(existingRemote.Id);
                continue;
            }

            var uploaded = await _transport.UploadFileAsync(
                fileName,
                MimeTypeForFileName(fileName),
                folder.Id,
                pageBytes,
                new Dictionary<string, string>
                {
                    ["folioKind"] = "artworkPage",
                    ["artworkId"] = artworkIdStr,
                    ["pageId"] = pageIdStr
                },
                existingRemote?.Id,
                ct);
            keptRemoteIds.Add(uploaded.Id);
        }

        foreach (var staleRemote in existingPages)
        {
            if (!keptRemoteIds.Contains(staleRemote.Id))
            {
                await _transport.TrashFileAsync(staleRemote.Id, ct);
            }
        }

        var portable = PortableArtwork.FromArtwork(artwork);
        var metaBytes = JsonSerializer.SerializeToUtf8Bytes(portable, FolioDateCodec.SyncJsonOptions);
        var uploadedMeta = await _transport.UploadFileAsync(
            "artwork.json",
            "application/json",
            folder.Id,
            metaBytes,
            new Dictionary<string, string>
            {
                ["folioKind"] = "artworkMeta",
                ["artworkId"] = artworkIdStr,
                ["updatedAt"] = FolioDateCodec.Format(artwork.UpdatedAt),
                ["folioSchema"] = PortableArtwork.CurrentSchemaVersion.ToString()
            },
            existingMeta?.Id,
            ct);

        return new SyncedArtworkRecord
        {
            ArtworkId = artwork.Id,
            LastSyncedUpdatedAt = artwork.UpdatedAt,
            DriveFolderId = folder.Id,
            DriveMetadataFileId = uploadedMeta.Id,
            CoverPageId = artwork.CoverPage?.Id
        };
    }

    private async Task<(Artwork Artwork, bool NeedsIndex)> DownloadArtworkAsync(
        Guid artworkId,
        DriveFile folder,
        DriveFile metaFile,
        PortableArtwork? prefetchedPortable,
        IReadOnlyList<DriveFile> children,
        Artwork? existingLocal,
        ILibraryStorage storage,
        CancellationToken ct)
    {
        PortableArtwork portable;
        if (prefetchedPortable is not null)
        {
            portable = prefetchedPortable;
        }
        else
        {
            var metaBytes = await _transport.DownloadDataAsync(metaFile.Id, ct);
            portable = JsonSerializer.Deserialize<PortableArtwork>(metaBytes, FolioDateCodec.SyncJsonOptions)
                ?? throw new InvalidDataException("artwork.json の解析に失敗しました。");
        }

        var pageFiles = children.Where(f => !f.IsFolder && f.Id != metaFile.Id).ToList();
        var byPageId = new Dictionary<string, DriveFile>(StringComparer.OrdinalIgnoreCase);
        var byName = new Dictionary<string, DriveFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in pageFiles)
        {
            if (file.AppProperties is not null && file.AppProperties.TryGetValue("pageId", out var pid))
            {
                byPageId[pid] = file;
            }
            byName[file.Name] = file;
        }

        var artworkIdStr = artworkId.ToString("D").ToUpperInvariant();
        var keptLocalNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var normalizedPages = new List<ArtworkPage>();

        foreach (var rawPage in portable.Pages)
        {
            ct.ThrowIfCancellationRequested();
            var fileName = RemoteFileName(rawPage);
            var page = rawPage with { RelativePath = $"Artworks/{artworkIdStr}/{fileName}" };
            keptLocalNames.Add(fileName);

            var localPath = storage.GetFilePath(page);
            bool needsDownload;
            if (File.Exists(localPath))
            {
                var localSize = new FileInfo(localPath).Length;
                needsDownload = page.FileSizeBytes > 0 && localSize != page.FileSizeBytes;
            }
            else
            {
                needsDownload = true;
            }

            if (needsDownload)
            {
                var pageIdStr = page.Id.ToString("D").ToUpperInvariant();
                if (!byPageId.TryGetValue(pageIdStr, out var remotePage))
                {
                    byName.TryGetValue(fileName, out remotePage);
                }
                if (remotePage is not null)
                {
                    var bytes = await _transport.DownloadDataAsync(remotePage.Id, ct);
                    await storage.WriteSyncedPageDataAsync(bytes, artworkId, page, ct);
                    if (page.FileSizeBytes == 0)
                    {
                        page = page with { FileSizeBytes = bytes.LongLength };
                    }
                }
            }

            normalizedPages.Add(page);
        }

        var artworkDir = Path.Combine(storage.ArtworksDirectory, artworkIdStr);
        if (Directory.Exists(artworkDir))
        {
            foreach (var file in Directory.EnumerateFiles(artworkDir))
            {
                if (!keptLocalNames.Contains(Path.GetFileName(file)))
                {
                    try { File.Delete(file); } catch { }
                }
            }
        }

        var sameCover = existingLocal?.CoverPage?.Id == normalizedPages.FirstOrDefault()?.Id;
        var preservedAnalysis = sameCover ? existingLocal?.VisualAnalysis : null;
        var result = portable.ToArtwork(preservingVisualAnalysis: preservedAnalysis) with
        {
            Pages = normalizedPages
        };
        var needsIndex = result.VisualAnalysis is null && result.CoverPage is not null;
        return (result, needsIndex);
    }

    private static bool IsNewer(DateTimeOffset lhs, DateTimeOffset rhs)
    {
        return (lhs - rhs).TotalSeconds > DateEqualityToleranceSeconds;
    }

    private static string RemoteFileName(ArtworkPage page)
    {
        var normalized = page.RelativePath.Replace('\\', '/');
        var last = Path.GetFileName(normalized);
        if (!string.IsNullOrEmpty(last)) return last;
        var ext = Path.GetExtension(page.OriginalFileName).TrimStart('.').ToLowerInvariant();
        return $"{page.Id.ToString("D").ToUpperInvariant()}.{(string.IsNullOrEmpty(ext) ? "png" : ext)}";
    }

    private static string MimeTypeForFileName(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".webp" => "image/webp",
        ".gif" => "image/gif",
        ".heic" => "image/heic",
        ".heif" => "image/heif",
        ".tiff" or ".tif" => "image/tiff",
        ".bmp" => "image/bmp",
        _ => "application/octet-stream"
    };
}
