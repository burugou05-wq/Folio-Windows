using System.Runtime.InteropServices;
using System.Text.Json;
using Folio.Core.Models;
using Microsoft.Data.Sqlite;

namespace Folio.Storage;

public sealed class SqliteCacheStore
{
    private readonly string _dbPath;
    private readonly object _initLock = new();
    private bool _initialized;

    public SqliteCacheStore(string dbPath)
    {
        _dbPath = dbPath;
    }

    public void Initialize()
    {
        if (_initialized) return;
        lock (_initLock)
        {
            if (_initialized) return;
            var dir = Path.GetDirectoryName(_dbPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            using var conn = OpenConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                PRAGMA journal_mode=WAL;
                PRAGMA synchronous=NORMAL;
                CREATE TABLE IF NOT EXISTS visual_analysis (
                    artwork_id TEXT PRIMARY KEY,
                    labels_json TEXT NOT NULL,
                    color_tags_json TEXT NOT NULL,
                    avg_brightness REAL NOT NULL,
                    avg_saturation REAL NOT NULL,
                    feature_vector BLOB,
                    model_id TEXT NOT NULL,
                    analyzed_at TEXT NOT NULL
                );
                """;
            cmd.ExecuteNonQuery();
            _initialized = true;
        }
    }

    private SqliteConnection OpenConnection()
    {
        var conn = new SqliteConnection($"Data Source={_dbPath};Pooling=True");
        conn.Open();
        return conn;
    }

    public async Task<Dictionary<Guid, VisualAnalysis>> LoadAllVisualAnalysesAsync(CancellationToken ct = default)
    {
        Initialize();
        var map = new Dictionary<Guid, VisualAnalysis>();
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT artwork_id, labels_json, color_tags_json, avg_brightness, avg_saturation, feature_vector, model_id, analyzed_at
            FROM visual_analysis
            """;

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            if (!Guid.TryParse(reader.GetString(0), out var id)) continue;
            var labels = JsonSerializer.Deserialize<List<string>>(reader.GetString(1)) ?? [];
            var colorTags = JsonSerializer.Deserialize<List<string>>(reader.GetString(2)) ?? [];
            var brightness = reader.GetDouble(3);
            var saturation = reader.GetDouble(4);
            float[]? vector = null;
            if (!reader.IsDBNull(5))
            {
                var blob = (byte[])reader[5];
                if (blob.Length > 0 && blob.Length % sizeof(float) == 0)
                {
                    vector = new float[blob.Length / sizeof(float)];
                    MemoryMarshal.Cast<byte, float>(blob).CopyTo(vector);
                }
            }
            var modelId = reader.GetString(6);
            var analyzedAt = FolioDateCodec.TryParse(reader.GetString(7), out var dt) ? dt : DateTimeOffset.UtcNow;

            map[id] = new VisualAnalysis
            {
                Labels = labels,
                ColorTags = colorTags,
                AverageBrightness = brightness,
                AverageSaturation = saturation,
                FeatureVector = vector,
                ModelId = modelId,
                AnalyzedAt = analyzedAt
            };
        }
        return map;
    }

    public async Task UpsertVisualAnalysisAsync(Guid artworkId, VisualAnalysis analysis, CancellationToken ct = default)
    {
        Initialize();
        await using var conn = OpenConnection();
        await using var cmd = conn.CreateCommand();
        BindUpsert(cmd, artworkId, analysis);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task SyncVisualAnalysesAsync(IReadOnlyList<Artwork> artworks, CancellationToken ct = default)
    {
        Initialize();
        await using var conn = OpenConnection();
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);

        var validIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var art in artworks)
        {
            var idStr = art.Id.ToString("D").ToUpperInvariant();
            validIds.Add(idStr);
            if (art.VisualAnalysis is { } analysis)
            {
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                BindUpsert(cmd, art.Id, analysis);
                await cmd.ExecuteNonQueryAsync(ct);
            }
        }

        // Remove stale entries for deleted artworks
        var existingIds = new List<string>();
        await using (var sel = conn.CreateCommand())
        {
            sel.Transaction = tx;
            sel.CommandText = "SELECT artwork_id FROM visual_analysis";
            await using var r = await sel.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) existingIds.Add(r.GetString(0));
        }

        foreach (var existing in existingIds)
        {
            if (!validIds.Contains(existing))
            {
                await using var del = conn.CreateCommand();
                del.Transaction = tx;
                del.CommandText = "DELETE FROM visual_analysis WHERE artwork_id = $id";
                del.Parameters.AddWithValue("$id", existing);
                await del.ExecuteNonQueryAsync(ct);
            }
        }

        await tx.CommitAsync(ct);
    }

    private static void BindUpsert(SqliteCommand cmd, Guid artworkId, VisualAnalysis analysis)
    {
        cmd.CommandText = """
            INSERT INTO visual_analysis (
                artwork_id, labels_json, color_tags_json, avg_brightness, avg_saturation, feature_vector, model_id, analyzed_at
            ) VALUES (
                $id, $labels, $colors, $bright, $sat, $vec, $model, $at
            )
            ON CONFLICT(artwork_id) DO UPDATE SET
                labels_json = excluded.labels_json,
                color_tags_json = excluded.color_tags_json,
                avg_brightness = excluded.avg_brightness,
                avg_saturation = excluded.avg_saturation,
                feature_vector = excluded.feature_vector,
                model_id = excluded.model_id,
                analyzed_at = excluded.analyzed_at;
            """;

        cmd.Parameters.AddWithValue("$id", artworkId.ToString("D").ToUpperInvariant());
        cmd.Parameters.AddWithValue("$labels", JsonSerializer.Serialize(analysis.Labels));
        cmd.Parameters.AddWithValue("$colors", JsonSerializer.Serialize(analysis.ColorTags));
        cmd.Parameters.AddWithValue("$bright", analysis.AverageBrightness);
        cmd.Parameters.AddWithValue("$sat", analysis.AverageSaturation);
        if (analysis.FeatureVector is { Length: > 0 } vec)
        {
            var bytes = new byte[vec.Length * sizeof(float)];
            MemoryMarshal.Cast<float, byte>(vec).CopyTo(bytes);
            cmd.Parameters.AddWithValue("$vec", bytes);
        }
        else
        {
            cmd.Parameters.AddWithValue("$vec", DBNull.Value);
        }
        cmd.Parameters.AddWithValue("$model", analysis.ModelId);
        cmd.Parameters.AddWithValue("$at", FolioDateCodec.Format(analysis.AnalyzedAt));
    }
}
