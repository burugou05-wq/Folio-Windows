using Folio.Storage;

namespace Folio.AI;

public sealed record ColorProfile(
    List<string> Tags,
    double Brightness,
    double Saturation);

/// <summary>
/// Exact parity with macOS VisualIndexer.extractColorProfile HSV bucketing and Japanese color/tone tags.
/// </summary>
public static class ColorProfileExtractor
{
    public static ColorProfile ExtractFromBgra8(DecodedBgraImage image)
    {
        if (image.Width <= 0 || image.Height <= 0 || image.Bgra8Pixels.Length < image.Width * image.Height * 4)
        {
            return new ColorProfile([], 0.5, 0.5);
        }

        const int sampleSize = 24;
        double totalBrightness = 0;
        double totalSaturation = 0;
        int count = 0;

        var hueBuckets = new Dictionary<string, int>(StringComparer.Ordinal);
        int neutralDark = 0;
        int neutralMid = 0;
        int neutralLight = 0;

        for (int sy = 0; sy < sampleSize; sy++)
        {
            int srcY = Math.Min(image.Height - 1, (int)((sy + 0.5) * image.Height / sampleSize));
            for (int sx = 0; sx < sampleSize; sx++)
            {
                int srcX = Math.Min(image.Width - 1, (int)((sx + 0.5) * image.Width / sampleSize));
                int offset = (srcY * image.Width + srcX) * 4;

                double b = image.Bgra8Pixels[offset] / 255.0;
                double g = image.Bgra8Pixels[offset + 1] / 255.0;
                double r = image.Bgra8Pixels[offset + 2] / 255.0;
                double a = image.Bgra8Pixels[offset + 3] / 255.0;

                if (a < 0.15) continue;

                // Un-premultiply if alpha < 1
                if (a > 0 && a < 1.0)
                {
                    r = Math.Min(1.0, r / a);
                    g = Math.Min(1.0, g / a);
                    b = Math.Min(1.0, b / a);
                }

                double maxC = Math.Max(r, Math.Max(g, b));
                double minC = Math.Min(r, Math.Min(g, b));
                double delta = maxC - minC;

                double brightness = maxC;
                double saturation = maxC > 0 ? delta / maxC : 0;

                totalBrightness += brightness;
                totalSaturation += saturation;
                count++;

                if (saturation < 0.14)
                {
                    if (brightness < 0.25) neutralDark++;
                    else if (brightness > 0.80) neutralLight++;
                    else neutralMid++;
                }
                else if (delta > 0)
                {
                    double hue;
                    if (maxC == r)
                        hue = ((g - b) / delta) % 6.0;
                    else if (maxC == g)
                        hue = (b - r) / delta + 2.0;
                    else
                        hue = (r - g) / delta + 4.0;

                    hue *= 60.0;
                    if (hue < 0) hue += 360.0;

                    var colorName = BucketName(hue);
                    hueBuckets[colorName] = hueBuckets.GetValueOrDefault(colorName) + 1;
                }
            }
        }

        if (count == 0)
        {
            return new ColorProfile([], 0.5, 0.5);
        }

        double avgBrightness = totalBrightness / count;
        double avgSaturation = totalSaturation / count;
        var tags = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void AddTag(string tag)
        {
            if (seen.Add(tag)) tags.Add(tag);
        }

        foreach (var (name, hits) in hueBuckets.OrderByDescending(kv => kv.Value).Take(2))
        {
            if ((double)hits / count >= 0.10)
            {
                AddTag(name);
            }
        }

        double neutralRatio = (double)(neutralDark + neutralMid + neutralLight) / count;
        if (avgSaturation < 0.15 && neutralRatio > 0.72)
        {
            AddTag("モノクロ");
        }
        if (avgBrightness < 0.34)
        {
            AddTag("暗い");
            AddTag("夜");
        }
        else if (avgBrightness > 0.75)
        {
            AddTag("明るい");
        }

        if (avgSaturation > 0.55)
        {
            AddTag("鮮やか");
        }
        else if (avgSaturation < 0.25)
        {
            AddTag("淡い");
        }

        int warmCount = hueBuckets.GetValueOrDefault("赤") +
                        hueBuckets.GetValueOrDefault("橙") +
                        hueBuckets.GetValueOrDefault("黄") +
                        hueBuckets.GetValueOrDefault("桃");
        int coolCount = hueBuckets.GetValueOrDefault("青") +
                        hueBuckets.GetValueOrDefault("水色") +
                        hueBuckets.GetValueOrDefault("紫");

        if (warmCount > coolCount * 2 && (double)warmCount / count > 0.18)
        {
            AddTag("暖色");
        }
        else if (coolCount > warmCount * 2 && (double)coolCount / count > 0.18)
        {
            AddTag("寒色");
        }

        return new ColorProfile(tags, avgBrightness, avgSaturation);
    }

    private static string BucketName(double hue) => hue switch
    {
        < 18.0 or >= 342.0 => "赤",
        < 44.0 => "橙",
        < 72.0 => "黄",
        < 162.0 => "緑",
        < 202.0 => "水色",
        < 255.0 => "青",
        < 300.0 => "紫",
        _ => "桃"
    };
}
