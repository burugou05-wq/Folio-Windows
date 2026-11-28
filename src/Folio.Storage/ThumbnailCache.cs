using System.Collections.Concurrent;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Folio.Storage;

public sealed record DecodedBgraImage(int Width, int Height, byte[] Bgra8Pixels)
{
    public int ByteSize => Bgra8Pixels.Length;
}

/// <summary>
/// Thread-safe bounded LRU memory cache + deduplicated async WIC image decoder.
/// Decodes off the UI thread so large illustrations and multi-page works never stall scrolling.
/// </summary>
public sealed class ThumbnailCache
{
    public static ThumbnailCache Shared { get; } = new(maxCount: 400, maxTotalBytes: 96L * 1024 * 1024);

    private readonly int _maxCount;
    private readonly long _maxTotalBytes;
    private readonly object _lock = new();
    private readonly Dictionary<string, LinkedListNode<(string Key, DecodedBgraImage Image)>> _map = new(StringComparer.Ordinal);
    private readonly LinkedList<(string Key, DecodedBgraImage Image)> _lru = new();
    private readonly ConcurrentDictionary<string, Task<DecodedBgraImage?>> _inFlight = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _decodeGate = new(Math.Clamp(Environment.ProcessorCount / 2, 2, 6));
    private long _currentBytes;

    public ThumbnailCache(int maxCount = 400, long maxTotalBytes = 96L * 1024 * 1024)
    {
        _maxCount = maxCount;
        _maxTotalBytes = maxTotalBytes;
    }

    public int CachedCount
    {
        get { lock (_lock) return _map.Count; }
    }

    public long CurrentBytes
    {
        get { lock (_lock) return _currentBytes; }
    }

    public DecodedBgraImage? TryGetCached(string filePath, int maxPixelSize)
    {
        var key = MakeKey(filePath, maxPixelSize);
        lock (_lock)
        {
            if (_map.TryGetValue(key, out var node))
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
                return node.Value.Image;
            }
        }
        return null;
    }

    public async Task<DecodedBgraImage?> GetThumbnailAsync(
        string filePath,
        int maxPixelSize,
        CancellationToken ct = default)
    {
        var cached = TryGetCached(filePath, maxPixelSize);
        if (cached is not null) return cached;

        var key = MakeKey(filePath, maxPixelSize);
        var task = _inFlight.GetOrAdd(key, _ => DecodeAndCacheAsync(filePath, maxPixelSize, key));
        try
        {
            return await task.WaitAsync(ct);
        }
        finally
        {
            if (task.IsCompleted)
            {
                _inFlight.TryRemove(key, out _);
            }
        }
    }

    public static async Task<DecodedBgraImage?> DecodeFullImageAsync(
        string filePath,
        int maxEdgeLimit = 4096,
        CancellationToken ct = default)
    {
        return await DecodeWithWicAsync(filePath, maxEdgeLimit, ct);
    }

    public void Invalidate(string filePath)
    {
        lock (_lock)
        {
            var keysToRemove = _map.Keys
                .Where(k => k.StartsWith(filePath + "#", StringComparison.OrdinalIgnoreCase))
                .ToList();
            foreach (var k in keysToRemove)
            {
                if (_map.Remove(k, out var node))
                {
                    _lru.Remove(node);
                    _currentBytes -= node.Value.Image.ByteSize;
                }
            }
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _map.Clear();
            _lru.Clear();
            _currentBytes = 0;
        }
    }

    private async Task<DecodedBgraImage?> DecodeAndCacheAsync(string filePath, int maxPixelSize, string key)
    {
        await _decodeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var decoded = await DecodeWithWicAsync(filePath, maxPixelSize, CancellationToken.None).ConfigureAwait(false);
            if (decoded is not null)
            {
                Put(key, decoded);
            }
            return decoded;
        }
        finally
        {
            _decodeGate.Release();
        }
    }

    private void Put(string key, DecodedBgraImage image)
    {
        lock (_lock)
        {
            if (_map.TryGetValue(key, out var existing))
            {
                _lru.Remove(existing);
                _currentBytes -= existing.Value.Image.ByteSize;
                _map.Remove(key);
            }

            var node = new LinkedListNode<(string, DecodedBgraImage)>((key, image));
            _lru.AddFirst(node);
            _map[key] = node;
            _currentBytes += image.ByteSize;

            while ((_map.Count > _maxCount || _currentBytes > _maxTotalBytes) && _lru.Last is { } last)
            {
                _lru.RemoveLast();
                _map.Remove(last.Value.Key);
                _currentBytes -= last.Value.Image.ByteSize;
            }
        }
    }

    private static string MakeKey(string path, int maxPixelSize) => $"{path}#{maxPixelSize}";

    private static async Task<DecodedBgraImage?> DecodeWithWicAsync(
        string filePath,
        int maxPixelSize,
        CancellationToken ct)
    {
        if (!File.Exists(filePath)) return null;
        try
        {
            await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
            using var randomAccess = fs.AsRandomAccessStream();
            var decoder = await BitmapDecoder.CreateAsync(randomAccess).AsTask(ct).ConfigureAwait(false);

            uint origW = decoder.OrientedPixelWidth;
            uint origH = decoder.OrientedPixelHeight;
            if (origW == 0 || origH == 0) return null;

            uint targetW = origW;
            uint targetH = origH;
            if (maxPixelSize > 0 && (origW > maxPixelSize || origH > maxPixelSize))
            {
                double scale = Math.Min((double)maxPixelSize / origW, (double)maxPixelSize / origH);
                targetW = Math.Max(1u, (uint)Math.Round(origW * scale));
                targetH = Math.Max(1u, (uint)Math.Round(origH * scale));
            }

            // Note: BitmapTransform dimensions apply BEFORE EXIF rotation if unoriented,
            // so when orientation swaps axes (5..8) we scale unoriented dimensions accordingly.
            uint rawW = decoder.PixelWidth;
            uint rawH = decoder.PixelHeight;
            bool swapsAxes = rawW != origW;
            var transform = new BitmapTransform
            {
                ScaledWidth = swapsAxes ? targetH : targetW,
                ScaledHeight = swapsAxes ? targetW : targetH,
                InterpolationMode = BitmapInterpolationMode.Fant
            };

            var pixelProvider = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied,
                transform,
                ExifOrientationMode.RespectExifOrientation,
                ColorManagementMode.ColorManageToSRgb).AsTask(ct).ConfigureAwait(false);

            var pixels = pixelProvider.DetachPixelData();
            return new DecodedBgraImage((int)targetW, (int)targetH, pixels);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }
}
