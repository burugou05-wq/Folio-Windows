using System.Runtime.InteropServices.WindowsRuntime;
using Folio.Storage;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Folio.Windows.Helpers;

public static class BitmapLoader
{
    public static async Task<WriteableBitmap?> LoadThumbnailBitmapAsync(
        string filePath,
        int maxPixelSize,
        CancellationToken ct = default)
    {
        var decoded = await ThumbnailCache.Shared.GetThumbnailAsync(filePath, maxPixelSize, ct);
        if (decoded is null || ct.IsCancellationRequested) return null;
        return ToWriteableBitmap(decoded);
    }

    public static async Task<WriteableBitmap?> LoadFullBitmapAsync(
        string filePath,
        int maxEdgeLimit = 4096,
        CancellationToken ct = default)
    {
        var decoded = await ThumbnailCache.DecodeFullImageAsync(filePath, maxEdgeLimit, ct);
        if (decoded is null || ct.IsCancellationRequested) return null;
        return ToWriteableBitmap(decoded);
    }

    private static WriteableBitmap ToWriteableBitmap(DecodedBgraImage decoded)
    {
        var wb = new WriteableBitmap(decoded.Width, decoded.Height);
        using var stream = wb.PixelBuffer.AsStream();
        stream.Write(decoded.Bgra8Pixels, 0, decoded.Bgra8Pixels.Length);
        wb.Invalidate();
        return wb;
    }
}
