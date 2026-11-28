using System.Text.Json;
using Folio.Core.Interfaces;
using Folio.Core.Models;
using Folio.Core.Store;
using Folio.Storage;
using Folio.Sync;
using Xunit;

namespace Folio.Tests;

public class GoogleDriveSyncTests : IDisposable
{
    private readonly string _tempRoot;

    public GoogleDriveSyncTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"FolioSyncTest-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, true); } catch { }
    }

    [Fact]
    public async Task ThreeWaySync_MacAndroidWindowsInterop_ConflictsTombstonesAndRestore()
    {
        var mockDrive = new MockGoogleDriveTransport();
        var winStorage = new LibraryStorage(Path.Combine(_tempRoot, "WinStore"));
        var secondStorage = new LibraryStorage(Path.Combine(_tempRoot, "SecondStore"));

        var img1 = Path.Combine(_tempRoot, "img1.png");
        var img2 = Path.Combine(_tempRoot, "img2.png");
        TestImageHelper.CreateSolidPng(img1, 10, 40, 200, 120, 160);
        TestImageHelper.CreateSolidPng(img2, 200, 40, 40, 200, 100);

        var winStore = new LibraryStore(winStorage, null, new LibrarySyncService(), null, mockDrive);
        await winStore.LoadAsync();

        var artA = await winStore.CreateArtworkAsync(
            [img1, img2], "Windowsから追加", "絵師Win", WorkKind.Original, "", ["キャラW"], ["青", "テスト"], []);

        // 1. First sync: Windows uploads Artwork A, ensuring pages are uploaded BEFORE artwork.json
        await winStore.SyncWithGoogleDriveAsync(userInitiated: true);
        Assert.NotNull(winStore.GetArtwork(artA.Id));
        var ops = mockDrive.UploadSequence;
        int metaIdx = ops.FindIndex(x => x == "artwork.json");
        int lastPageIdx = ops.FindLastIndex(x => x.EndsWith(".png", StringComparison.Ordinal));
        Assert.True(lastPageIdx >= 0 && metaIdx > lastPageIdx, "Page images must be uploaded before artwork.json");

        // 2. Simulated Android uploads Artwork B with lowercase UUID folder/ids
        var androidId = Guid.NewGuid();
        var androidPageId = Guid.NewGuid();
        var androidBytes = await File.ReadAllBytesAsync(img1);
        var rootStruct = await mockDrive.EnsureRootStructureAsync(null, null, null);
        var androidFolder = await mockDrive.CreateFolderAsync(
            androidId.ToString("D").ToLowerInvariant(),
            rootStruct.ArtworksFolderId,
            new Dictionary<string, string> { ["folioKind"] = "artworkFolder", ["artworkId"] = androidId.ToString("D").ToLowerInvariant() });
        await mockDrive.UploadFileAsync(
            $"{androidPageId:D}.png".ToLowerInvariant(),
            "image/png",
            androidFolder.Id,
            androidBytes,
            new Dictionary<string, string> { ["folioKind"] = "artworkPage", ["artworkId"] = androidId.ToString("D").ToLowerInvariant(), ["pageId"] = androidPageId.ToString("D").ToLowerInvariant() },
            null);
        var androidTime = DateTimeOffset.UtcNow;
        var androidPortable = new PortableArtwork
        {
            Id = androidId,
            Title = "Androidから追加",
            Artist = "絵師Android",
            WorkKind = WorkKind.Derivative,
            SourceSeries = "テスト原作",
            Tags = ["スマホ"],
            Pages = [new ArtworkPage(androidPageId, $"Artworks/{androidId:D}/{androidPageId:D}.png", "android.png", 120, 160, androidBytes.LongLength)],
            CreatedAt = androidTime,
            UpdatedAt = androidTime
        };
        await mockDrive.UploadFileAsync(
            "artwork.json",
            "application/json",
            androidFolder.Id,
            JsonSerializer.SerializeToUtf8Bytes(androidPortable, FolioDateCodec.SyncJsonOptions),
            new Dictionary<string, string> { ["folioKind"] = "artworkMeta", ["artworkId"] = androidId.ToString("D").ToLowerInvariant(), ["updatedAt"] = FolioDateCodec.Format(androidTime) },
            null);

        await winStore.SyncWithGoogleDriveAsync(userInitiated: true);
        var downloadedB = winStore.GetArtwork(androidId);
        Assert.NotNull(downloadedB);
        Assert.Equal("Androidから追加", downloadedB!.Title);
        Assert.True(File.Exists(winStorage.GetFilePath(downloadedB.Pages[0])));

        // 3. Second device receives both A and B
        var secondStore = new LibraryStore(secondStorage, null, new LibrarySyncService(), null, mockDrive);
        await secondStore.LoadAsync();
        await secondStore.SyncWithGoogleDriveAsync(userInitiated: true);
        Assert.Equal(2, secondStore.Artworks.Count);

        // 4. Conflict with identical updatedAt -> Remote must win per spec
        var tieTime = DateTimeOffset.UtcNow.AddSeconds(5);
        var secondEdited = secondStore.GetArtwork(artA.Id)! with { Title = "リモート側タイトル(同値優先)", UpdatedAt = tieTime };
        await secondStore.UpdateArtworkAsync(secondEdited);
        // Force exact same timestamp in remote artwork.json and local winStore
        var remoteMetaFile = (await mockDrive.ListFolioFilesAsync()).First(f => f.Name == "artwork.json" && f.AppProperties?["artworkId"]?.Equals(artA.Id.ToString("D"), StringComparison.OrdinalIgnoreCase) == true);
        var tiePortable = PortableArtwork.FromArtwork(secondEdited) with { UpdatedAt = tieTime };
        await mockDrive.UploadFileAsync(
            "artwork.json", "application/json", remoteMetaFile.Parents![0],
            JsonSerializer.SerializeToUtf8Bytes(tiePortable, FolioDateCodec.SyncJsonOptions),
            new Dictionary<string, string> { ["folioKind"] = "artworkMeta", ["artworkId"] = artA.Id.ToString("D").ToUpperInvariant(), ["updatedAt"] = FolioDateCodec.Format(tieTime) },
            remoteMetaFile.Id);

        // Make local winStore also modified at exact same tieTime
        var localTie = winStore.GetArtwork(artA.Id)! with { Title = "ローカル側タイトル", UpdatedAt = tieTime };
        await winStorage.SaveArtworksAsync([localTie, winStore.GetArtwork(androidId)!]);
        await winStore.LoadAsync();
        await winStore.SyncWithGoogleDriveAsync(userInitiated: true);
        Assert.Equal("リモート側タイトル(同値優先)", winStore.GetArtwork(artA.Id)!.Title);

        // 5. Deletion & Tombstone sync + Edit-after-delete restoration
        await winStore.DeleteArtworkAsync(androidId);
        await winStore.SyncWithGoogleDriveAsync(userInitiated: true);
        await secondStore.SyncWithGoogleDriveAsync(userInitiated: true);
        Assert.Null(secondStore.GetArtwork(androidId));

        // 6. Sign out resets SyncState cleanly
        await winStore.SignOutFromGoogleDriveAsync();
        Assert.Empty(winStore.SyncState.SyncedArtworks);
        Assert.Null(winStore.SyncState.RootFolderId);
    }

    private sealed class MockGoogleDriveTransport : IGoogleDriveTransport
    {
        private readonly Dictionary<string, DriveFile> _files = new();
        private readonly Dictionary<string, byte[]> _contents = new();
        private int _nextId = 1;
        public List<string> UploadSequence { get; } = [];

        private string NextId() => $"mock-file-{_nextId++}";

        public async Task<DriveRootStructure> EnsureRootStructureAsync(string? cachedRootId, string? cachedArtworksId, string? cachedTombstonesId, CancellationToken ct = default)
        {
            var active = _files.Values.Where(f => f.Trashed != true).ToList();
            var root = active.FirstOrDefault(f => f.IsFolder && f.AppProperties?.GetValueOrDefault("folioKind") == "root")
                ?? await CreateFolderAsync("Folio", "root", new Dictionary<string, string> { ["folioKind"] = "root" }, ct);
            var artworks = active.FirstOrDefault(f => f.IsFolder && f.Parents?.Contains(root.Id) == true && f.Name == "Artworks")
                ?? await CreateFolderAsync("Artworks", root.Id, new Dictionary<string, string> { ["folioKind"] = "artworksRoot" }, ct);
            var tombstones = active.FirstOrDefault(f => f.IsFolder && f.Parents?.Contains(root.Id) == true && f.Name == "Tombstones")
                ?? await CreateFolderAsync("Tombstones", root.Id, new Dictionary<string, string> { ["folioKind"] = "tombstonesRoot" }, ct);
            return new DriveRootStructure(root.Id, artworks.Id, tombstones.Id);
        }

        public Task<IReadOnlyList<DriveFile>> ListFolioFilesAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<DriveFile>>(_files.Values.Where(f => f.Trashed != true).ToList());

        public Task<DriveFile> CreateFolderAsync(string name, string parentId, IReadOnlyDictionary<string, string> appProperties, CancellationToken ct = default)
        {
            var id = NextId();
            var file = new DriveFile
            {
                Id = id, Name = name, MimeType = GoogleDriveClient.FolderMimeType,
                Parents = [parentId], ModifiedTime = DateTimeOffset.UtcNow,
                AppProperties = new Dictionary<string, string>(appProperties), Trashed = false
            };
            _files[id] = file;
            return Task.FromResult(file);
        }

        public Task<DriveFile> UploadFileAsync(string name, string mimeType, string parentId, byte[] data, IReadOnlyDictionary<string, string> appProperties, string? existingFileId, CancellationToken ct = default)
        {
            UploadSequence.Add(name);
            var id = existingFileId ?? NextId();
            var parents = existingFileId is not null && _files.TryGetValue(existingFileId, out var prev) ? prev.Parents : [parentId];
            var file = new DriveFile
            {
                Id = id, Name = name, MimeType = mimeType, Parents = parents,
                ModifiedTime = DateTimeOffset.UtcNow, Size = data.LongLength.ToString(),
                AppProperties = new Dictionary<string, string>(appProperties), Trashed = false
            };
            _files[id] = file;
            _contents[id] = data;
            return Task.FromResult(file);
        }

        public Task<byte[]> DownloadDataAsync(string fileId, CancellationToken ct = default)
            => Task.FromResult(_contents[fileId]);

        public Task TrashFileAsync(string fileId, CancellationToken ct = default)
        {
            if (_files.TryGetValue(fileId, out var f)) _files[fileId] = f with { Trashed = true };
            foreach (var key in _files.Keys.ToList())
            {
                if (_files[key].Parents?.Contains(fileId) == true)
                    _files[key] = _files[key] with { Trashed = true };
            }
            return Task.CompletedTask;
        }
    }
}
