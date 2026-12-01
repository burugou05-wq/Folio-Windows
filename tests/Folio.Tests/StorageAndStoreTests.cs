using System.Security.Cryptography;
using Folio.Core.Helpers;
using Folio.Core.Models;
using Folio.Core.Store;
using Folio.Storage;
using Xunit;

namespace Folio.Tests;

public static class TestImageHelper
{
    public static void CreateSolidPng(string path, byte r, byte g, byte b, int width = 64, int height = 64)
    {
        // Minimal valid 24-bit RGB PNG via System.IO / raw chunks with zlib deflate
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var ms = new MemoryStream();
        ms.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });

        void WriteChunk(string type, byte[] data)
        {
            var len = BitConverter.GetBytes(data.Length);
            if (BitConverter.IsLittleEndian) Array.Reverse(len);
            ms.Write(len);
            var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);
            ms.Write(typeBytes);
            ms.Write(data);
            var crcInput = new byte[4 + data.Length];
            Buffer.BlockCopy(typeBytes, 0, crcInput, 0, 4);
            Buffer.BlockCopy(data, 0, crcInput, 4, data.Length);
            var crc = Crc32(crcInput);
            var crcBytes = BitConverter.GetBytes(crc);
            if (BitConverter.IsLittleEndian) Array.Reverse(crcBytes);
            ms.Write(crcBytes);
        }

        var ihdr = new byte[13];
        var wb = BitConverter.GetBytes(width);
        var hb = BitConverter.GetBytes(height);
        if (BitConverter.IsLittleEndian) { Array.Reverse(wb); Array.Reverse(hb); }
        Buffer.BlockCopy(wb, 0, ihdr, 0, 4);
        Buffer.BlockCopy(hb, 0, ihdr, 4, 4);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 2; // RGB
        WriteChunk("IHDR", ihdr);

        using var rawRows = new MemoryStream();
        for (int y = 0; y < height; y++)
        {
            rawRows.WriteByte(0); // filter none
            for (int x = 0; x < width; x++)
            {
                rawRows.WriteByte(r);
                rawRows.WriteByte(g);
                rawRows.WriteByte(b);
            }
        }
        using var compressed = new MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(compressed, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
        {
            var arr = rawRows.ToArray();
            zlib.Write(arr, 0, arr.Length);
        }
        WriteChunk("IDAT", compressed.ToArray());
        WriteChunk("IEND", []);

        File.WriteAllBytes(path, ms.ToArray());
    }

    private static uint Crc32(byte[] data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int i = 0; i < 8; i++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
        }
        return ~crc;
    }
}

public class StorageAndStoreTests : IDisposable
{
    private readonly string _tempRoot;

    public StorageAndStoreTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"FolioTest-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempRoot)) Directory.Delete(_tempRoot, true); } catch { }
    }

    [Fact]
    public async Task MultiPageArtworkLifecycle_PreservesOriginalBytesAndNavigationHistory()
    {
        var inputDir = Path.Combine(_tempRoot, "Input");
        var img1 = Path.Combine(inputDir, "p1.png");
        var img2 = Path.Combine(inputDir, "p2.png");
        TestImageHelper.CreateSolidPng(img1, 25, 76, 230, 120, 160);
        TestImageHelper.CreateSolidPng(img2, 230, 50, 50, 200, 100);
        var origHash1 = SHA256.HashData(File.ReadAllBytes(img1));

        var storage = new LibraryStorage(Path.Combine(_tempRoot, "Store"));
        var store = new LibraryStore(storage);
        await store.LoadAsync();

        var artwork = await store.CreateArtworkAsync(
            [img1, img2],
            "蒼の境界",
            "テスト作者",
            WorkKind.Derivative,
            "東方Project",
            ["霊夢", "霊夢"],
            ["青", "風景", "青"],
            [new SourceLink(Guid.NewGuid(), "https://www.pixiv.net/artworks/12345")],
            "テストメモ");

        Assert.Equal(2, artwork.PageCount);
        Assert.Equal(120, artwork.Pages[0].PixelWidth);
        Assert.Equal(160, artwork.Pages[0].PixelHeight);
        Assert.Equal(200, artwork.Pages[1].PixelWidth);
        Assert.Equal(["霊夢"], artwork.Characters);
        Assert.Equal(["青", "風景"], artwork.UserVisibleTags);
        Assert.Equal(ArtworkMediaKind.Illustration, artwork.MediaKind);
        Assert.Contains("イラスト", artwork.Tags);

        // Byte-for-byte original preservation check
        var storedPath1 = storage.GetFilePath(artwork.Pages[0]);
        Assert.Equal(origHash1, SHA256.HashData(File.ReadAllBytes(storedPath1)));

        // Reorder cover page and reload from disk
        await store.SetCoverPageAsync(artwork.Id, artwork.Pages[1].Id);

        var reloadedStore = new LibraryStore(storage);
        await reloadedStore.LoadAsync();
        var reloaded = reloadedStore.GetArtwork(artwork.Id);
        Assert.NotNull(reloaded);
        Assert.Equal(200, reloaded!.Pages[0].PixelWidth);
        Assert.Equal(120, reloaded.Pages[1].PixelWidth);

        // Remove page (1 remaining, cannot remove last page)
        await reloadedStore.RemovePageAsync(artwork.Id, reloaded.Pages[1].Id);
        Assert.Equal(1, reloadedStore.GetArtwork(artwork.Id)!.PageCount);
        await reloadedStore.RemovePageAsync(artwork.Id, reloadedStore.GetArtwork(artwork.Id)!.Pages[0].Id);
        Assert.Equal(1, reloadedStore.GetArtwork(artwork.Id)!.PageCount);

        // Back / Forward navigation + deleted artwork skipping
        var a2 = await reloadedStore.CreateArtworkAsync([img2], "作品2", "作者B", WorkKind.Original, "", [], ["海"], []);
        reloadedStore.OpenArtwork(artwork.Id);
        reloadedStore.NavigateToFilter(SidebarFilter.Tag("海"));
        reloadedStore.OpenArtwork(a2.Id);

        Assert.True(reloadedStore.GoBack());
        Assert.Null(reloadedStore.SelectedArtworkId);
        Assert.Equal(SidebarFilter.Tag("海"), reloadedStore.SelectedFilter);

        Assert.True(reloadedStore.GoBack());
        Assert.Equal(artwork.Id, reloadedStore.SelectedArtworkId);

        Assert.True(reloadedStore.GoForward());
        Assert.Equal(SidebarFilter.Tag("海"), reloadedStore.SelectedFilter);

        await reloadedStore.DeleteArtworkAsync(artwork.Id);
        reloadedStore.GoBack();
        Assert.NotEqual(artwork.Id, reloadedStore.SelectedArtworkId);
    }

    [Fact]
    public async Task DpapiTokenStorage_RoundTripsAndClearsCleanly()
    {
        var storage = new LibraryStorage(Path.Combine(_tempRoot, "TokenStore"));
        var tokens = new GoogleAuthTokens
        {
            AccessToken = "access-secret-123",
            RefreshToken = "refresh-secret-456",
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(1),
            UserEmail = "user@example.com",
            UserName = "Test User"
        };

        await storage.SaveAuthTokensAsync(tokens);
        Assert.True(File.Exists(storage.ProtectedTokensPath));
        // Encrypted on disk, plaintext token must not appear in file
        var rawFile = File.ReadAllText(storage.ProtectedTokensPath);
        Assert.DoesNotContain("access-secret-123", rawFile, StringComparison.Ordinal);

        var loaded = storage.LoadAuthTokens();
        Assert.NotNull(loaded);
        Assert.Equal("access-secret-123", loaded!.AccessToken);
        Assert.Equal("refresh-secret-456", loaded.RefreshToken);

        storage.ClearAuthTokens();
        Assert.Null(storage.LoadAuthTokens());
    }

    [Fact]
    public void NaturalStringComparer_AndExpandImagePaths_SortNumerically()
    {
        var folder = Path.Combine(_tempRoot, "MangaChapter");
        Directory.CreateDirectory(folder);
        var p10 = Path.Combine(folder, "page10.png");
        var p2 = Path.Combine(folder, "page2.png");
        var p1 = Path.Combine(folder, "page1.png");
        TestImageHelper.CreateSolidPng(p10, 10, 10, 10, 8, 8);
        TestImageHelper.CreateSolidPng(p2, 10, 10, 10, 8, 8);
        TestImageHelper.CreateSolidPng(p1, 10, 10, 10, 8, 8);

        var expanded = LibraryStorage.ExpandImagePaths([folder]);
        Assert.Equal(["page1.png", "page2.png", "page10.png"], expanded.Select(Path.GetFileName).ToList());
    }

    [Fact]
    public async Task MediaKindFilter_AndReservedTagConversion_WorkInLibraryStore()
    {
        var img = Path.Combine(_tempRoot, "art.png");
        TestImageHelper.CreateSolidPng(img, 50, 120, 200, 16, 16);

        var storage = new LibraryStorage(Path.Combine(_tempRoot, "MediaStore"));
        var store = new LibraryStore(storage);
        await store.LoadAsync();

        var illust = await store.CreateArtworkAsync(
            [img], "イラスト作品", "作者A", WorkKind.Original, ArtworkMediaKind.Illustration, "", [], ["風景"], []);
        var manga = await store.CreateArtworkAsync(
            [img], "漫画作品", "作者B", WorkKind.Original, ArtworkMediaKind.Manga, "", [], ["4コマ"], []);

        store.SelectedMediaKindFilter = MediaKindFilter.Manga;
        var mangaOnly = await store.GetFilteredResultsAsync();
        Assert.Single(mangaOnly);
        Assert.Equal(manga.Id, mangaOnly[0].Id);

        store.SelectedMediaKindFilter = MediaKindFilter.Illustration;
        var illustOnly = await store.GetFilteredResultsAsync();
        Assert.Single(illustOnly);
        Assert.Equal(illust.Id, illustOnly[0].Id);

        // Reserved tag input ("漫画") should switch MediaKind cleanly and hide from AllTags
        await store.AddTagAsync("漫画", illust.Id);
        Assert.Equal(ArtworkMediaKind.Manga, store.GetArtwork(illust.Id)!.MediaKind);
        Assert.DoesNotContain(store.AllTags, t => t.Name is "イラスト" or "漫画");
    }
}
