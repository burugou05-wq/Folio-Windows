using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace Folio.Core.Models;

public enum WorkKind
{
    Original,
    Derivative
}

public enum ArtworkMediaKind
{
    Illustration,
    Manga
}

public enum MediaKindFilter
{
    All,
    Illustration,
    Manga
}

public static class ArtworkMediaKindExtensions
{
    public static readonly IReadOnlySet<string> ReservedTagNames =
        new HashSet<string>(StringComparer.Ordinal) { "イラスト", "漫画" };

    public static string DisplayName(this ArtworkMediaKind kind) => kind switch
    {
        ArtworkMediaKind.Manga => "漫画",
        _ => "イラスト"
    };

    public static string TagName(this ArtworkMediaKind kind) => kind.DisplayName();

    public static string Title(this MediaKindFilter filter) => filter switch
    {
        MediaKindFilter.Illustration => "イラスト",
        MediaKindFilter.Manga => "漫画",
        _ => "すべて"
    };
}

public static class WorkKindExtensions
{
    public static string DisplayName(this WorkKind kind) => kind switch
    {
        WorkKind.Original => "オリジナル",
        WorkKind.Derivative => "二次創作",
        _ => "オリジナル"
    };

    public static string ToWireValue(this WorkKind kind) => kind switch
    {
        WorkKind.Original => "original",
        WorkKind.Derivative => "derivative",
        _ => "original"
    };
}

public sealed class WorkKindJsonConverter : JsonConverter<WorkKind>
{
    public override WorkKind Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var value = reader.GetString()?.Trim().ToLowerInvariant();
        return value switch
        {
            "derivative" => WorkKind.Derivative,
            _ => WorkKind.Original
        };
    }

    public override void Write(Utf8JsonWriter writer, WorkKind value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.ToWireValue());
    }
}

public sealed class UppercaseGuidJsonConverter : JsonConverter<Guid>
{
    public override Guid Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var raw = reader.GetString();
        if (Guid.TryParse(raw, out var parsed))
        {
            return parsed;
        }
        throw new JsonException($"Invalid UUID string: {raw}");
    }

    public override void Write(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value.ToString("D").ToUpperInvariant());
    }
}

public sealed class NullableUppercaseGuidJsonConverter : JsonConverter<Guid?>
{
    public override Guid? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }
        var raw = reader.GetString();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }
        return Guid.TryParse(raw, out var parsed) ? parsed : null;
    }

    public override void Write(Utf8JsonWriter writer, Guid? value, JsonSerializerOptions options)
    {
        if (value is Guid g)
        {
            writer.WriteStringValue(g.ToString("D").ToUpperInvariant());
        }
        else
        {
            writer.WriteNullValue();
        }
    }
}

public sealed class FolioIsoDateJsonConverter : JsonConverter<DateTimeOffset>
{
    public override DateTimeOffset Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var raw = reader.GetString();
        if (FolioDateCodec.TryParse(raw, out var dt))
        {
            return dt;
        }
        throw new JsonException($"Invalid ISO8601 date string: {raw}");
    }

    public override void Write(Utf8JsonWriter writer, DateTimeOffset value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(FolioDateCodec.Format(value));
    }
}

public sealed class NullableFolioIsoDateJsonConverter : JsonConverter<DateTimeOffset?>
{
    public override DateTimeOffset? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }
        var raw = reader.GetString();
        return FolioDateCodec.TryParse(raw, out var dt) ? dt : null;
    }

    public override void Write(Utf8JsonWriter writer, DateTimeOffset? value, JsonSerializerOptions options)
    {
        if (value is DateTimeOffset dt)
        {
            writer.WriteStringValue(FolioDateCodec.Format(dt));
        }
        else
        {
            writer.WriteNullValue();
        }
    }
}

public static class FolioDateCodec
{
    private static readonly string[] SupportedFormats =
    [
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFK",
        "yyyy-MM-dd'T'HH:mm:ssK",
        "yyyy-MM-dd'T'HH:mm:ss.fff'Z'",
        "yyyy-MM-dd'T'HH:mm:ss'Z'"
    ];

    public static string Format(DateTimeOffset value)
    {
        return value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
    }

    public static bool TryParse(string? input, out DateTimeOffset result)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            result = default;
            return false;
        }

        if (DateTimeOffset.TryParseExact(
            input.Trim(),
            SupportedFormats,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out result))
        {
            return true;
        }

        return DateTimeOffset.TryParse(
            input.Trim(),
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out result);
    }

    public static JsonSerializerOptions SyncJsonOptions { get; } = CreateOptions(writeIndented: true);
    public static JsonSerializerOptions CompactJsonOptions { get; } = CreateOptions(writeIndented: false);

    private static JsonSerializerOptions CreateOptions(bool writeIndented)
    {
        var opts = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = writeIndented,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
            Encoder = JavaScriptEncoder.Create(UnicodeRanges.All)
        };
        opts.Converters.Add(new WorkKindJsonConverter());
        opts.Converters.Add(new UppercaseGuidJsonConverter());
        opts.Converters.Add(new NullableUppercaseGuidJsonConverter());
        opts.Converters.Add(new FolioIsoDateJsonConverter());
        opts.Converters.Add(new NullableFolioIsoDateJsonConverter());
        return opts;
    }
}

public sealed record SourceLink
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string UrlString { get; init; } = string.Empty;
    public string? Label { get; init; }

    public SourceLink() { }

    [JsonConstructor]
    public SourceLink(Guid id, string urlString, string? label = null)
    {
        Id = id == Guid.Empty ? Guid.NewGuid() : id;
        UrlString = (urlString ?? string.Empty).Trim();
        Label = string.IsNullOrWhiteSpace(label) ? null : label.Trim();
    }

    [JsonIgnore]
    public Uri? Url
    {
        get
        {
            var trimmed = UrlString.Trim();
            if (string.IsNullOrEmpty(trimmed)) return null;
            var candidate = trimmed.Contains("://", StringComparison.Ordinal) ? trimmed : $"https://{trimmed}";
            return Uri.TryCreate(candidate, UriKind.Absolute, out var uri) ? uri : null;
        }
    }

    [JsonIgnore]
    public string PlatformName
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Label))
            {
                return Label.Trim();
            }
            var host = Url?.Host.ToLowerInvariant();
            if (string.IsNullOrEmpty(host))
            {
                return "リンク";
            }
            var cleanHost = host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
            if (cleanHost.Contains("pixiv.net", StringComparison.Ordinal)) return "pixiv";
            if (cleanHost == "x.com" || cleanHost.Contains("twitter.com", StringComparison.Ordinal)) return "X";
            if (cleanHost.Contains("bsky.app", StringComparison.Ordinal)) return "Bluesky";
            if (cleanHost.Contains("fanbox.cc", StringComparison.Ordinal)) return "FANBOX";
            if (cleanHost.Contains("fantia.jp", StringComparison.Ordinal)) return "Fantia";
            if (cleanHost.Contains("skeb.jp", StringComparison.Ordinal)) return "Skeb";
            if (cleanHost.Contains("booth.pm", StringComparison.Ordinal)) return "BOOTH";
            if (cleanHost.Contains("artstation.com", StringComparison.Ordinal)) return "ArtStation";
            if (cleanHost.Contains("misskey", StringComparison.Ordinal)) return "Misskey";
            if (cleanHost.Contains("deviantart.com", StringComparison.Ordinal)) return "DeviantArt";
            return cleanHost;
        }
    }
}

public sealed record ArtworkPage
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string RelativePath { get; init; } = string.Empty;
    public string OriginalFileName { get; init; } = string.Empty;
    public int PixelWidth { get; init; }
    public int PixelHeight { get; init; }
    public long FileSizeBytes { get; init; }

    public ArtworkPage() { }

    [JsonConstructor]
    public ArtworkPage(
        Guid id,
        string relativePath,
        string originalFileName,
        int pixelWidth = 0,
        int pixelHeight = 0,
        long fileSizeBytes = 0)
    {
        Id = id == Guid.Empty ? Guid.NewGuid() : id;
        RelativePath = (relativePath ?? string.Empty).Replace('\\', '/');
        OriginalFileName = originalFileName ?? string.Empty;
        PixelWidth = pixelWidth;
        PixelHeight = pixelHeight;
        FileSizeBytes = fileSizeBytes;
    }
}

public sealed record VisualAnalysis
{
    public List<string> Labels { get; init; } = [];
    public List<string> ColorTags { get; init; } = [];
    public double AverageBrightness { get; init; } = 0.5;
    public double AverageSaturation { get; init; } = 0.5;
    public float[]? FeatureVector { get; init; }
    public string ModelId { get; init; } = "clip-japanese-base-v2-onnx";
    public DateTimeOffset AnalyzedAt { get; init; } = DateTimeOffset.UtcNow;
}

public sealed record Artwork
{
    public Guid Id { get; init; } = Guid.NewGuid();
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

    [JsonIgnore]
    public VisualAnalysis? VisualAnalysis { get; init; }

    [JsonIgnore]
    public ArtworkPage? CoverPage => Pages.Count > 0 ? Pages[0] : null;

    [JsonIgnore]
    public int PageCount => Pages.Count;

    [JsonIgnore]
    public string DisplayTitle
    {
        get
        {
            var trimmed = Title.Trim();
            return string.IsNullOrEmpty(trimmed) ? "無題" : trimmed;
        }
    }

    [JsonIgnore]
    public string DisplayArtist
    {
        get
        {
            var trimmed = Artist.Trim();
            return string.IsNullOrEmpty(trimmed) ? "作者未設定" : trimmed;
        }
    }

    /// <summary>
    /// Derives media kind from reserved compatibility tags ("漫画" -> Manga, otherwise Illustration).
    /// </summary>
    [JsonIgnore]
    public ArtworkMediaKind MediaKind =>
        Tags.Contains("漫画", StringComparer.Ordinal) ? ArtworkMediaKind.Manga : ArtworkMediaKind.Illustration;

    /// <summary>
    /// Tags excluding reserved media-kind compatibility tags for clean UI display.
    /// </summary>
    [JsonIgnore]
    public IReadOnlyList<string> UserVisibleTags =>
        Tags.Where(t => !ArtworkMediaKindExtensions.ReservedTagNames.Contains(t)).ToList();

    public Artwork WithMediaKind(ArtworkMediaKind kind)
    {
        var filtered = Tags
            .Where(t => !ArtworkMediaKindExtensions.ReservedTagNames.Contains(t))
            .ToList();
        filtered.Add(kind.TagName());
        return this with { Tags = filtered };
    }
}

public enum SidebarFilterKind
{
    All,
    Favorites,
    Original,
    Derivative,
    MultiPage,
    Tag,
    Character,
    Artist,
    Series
}

public readonly record struct SidebarFilter(SidebarFilterKind Kind, string Value = "")
{
    public static SidebarFilter All => new(SidebarFilterKind.All);
    public static SidebarFilter Favorites => new(SidebarFilterKind.Favorites);
    public static SidebarFilter Original => new(SidebarFilterKind.Original);
    public static SidebarFilter Derivative => new(SidebarFilterKind.Derivative);
    public static SidebarFilter MultiPage => new(SidebarFilterKind.MultiPage);
    public static SidebarFilter Tag(string name) => new(SidebarFilterKind.Tag, name);
    public static SidebarFilter Character(string name) => new(SidebarFilterKind.Character, name);
    public static SidebarFilter Artist(string name) => new(SidebarFilterKind.Artist, name);
    public static SidebarFilter Series(string name) => new(SidebarFilterKind.Series, name);

    public string Title => Kind switch
    {
        SidebarFilterKind.All => "すべての作品",
        SidebarFilterKind.Favorites => "お気に入り",
        SidebarFilterKind.Original => "オリジナル",
        SidebarFilterKind.Derivative => "二次創作",
        SidebarFilterKind.MultiPage => "複数ページ作品",
        SidebarFilterKind.Tag => $"タグ: {Value}",
        SidebarFilterKind.Character => $"キャラクター: {Value}",
        SidebarFilterKind.Artist => $"作者: {Value}",
        SidebarFilterKind.Series => $"元作品: {Value}",
        _ => "すべての作品"
    };
}

public enum SearchMode
{
    Unified,
    Text,
    Ai
}

public enum SortOrder
{
    Newest,
    Oldest,
    TitleAscending,
    ArtistAscending
}

public static class SortOrderExtensions
{
    public static string Title(this SortOrder order) => order switch
    {
        SortOrder.Newest => "新しい順",
        SortOrder.Oldest => "古い順",
        SortOrder.TitleAscending => "タイトル順",
        SortOrder.ArtistAscending => "作者順",
        _ => "新しい順"
    };
}

public enum ViewerLayoutMode
{
    VerticalScroll,
    SinglePage
}

public sealed record ArtworkSearchResult(
    Artwork Artwork,
    double Score = 1.0,
    IReadOnlyList<string>? MatchReasons = null)
{
    public Guid Id => Artwork.Id;
    public IReadOnlyList<string> Reasons => MatchReasons ?? Array.Empty<string>();
}
