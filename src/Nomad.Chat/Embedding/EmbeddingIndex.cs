using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Data.Sqlite;
using Nomad.Core.Storage;

namespace Nomad.Chat;

public sealed record EmbeddingVectorRow(int ChunkIndex, string Content, float[] Vector);

public sealed record KnowledgeVectorMatch(
    string DocumentId, int ChunkIndex, string? Heading, string Content, string Title,
    string SourceType, string Origin, string? Language, string ImportedAt, string SourceName, double Similarity);

public sealed record MemoryVectorMatch(
    string MemoryId, int ChunkIndex, string Title, string Content, string Category,
    string Reliability, string UpdatedAt, string Source, double Similarity);

/// <summary>
/// Embedding Index (EMBEDDING-01 §6, §11): збереження векторів у спільній SQLite-базі NOMAD
/// (таблиці embedding_vectors / embedding_sources / embedding_meta, міграція v5), пошук найближчих
/// векторів (косинусна подібність), фільтрація за джерелом/типом, зв'язок із документами KB та пам'яттю.
/// Покоління (generation) дозволяє безпечно будувати новий індекс, не пошкоджуючи попередній.
/// Таблиці БД, WAL чи SHM ніколи не видаляються.
/// </summary>
public sealed class EmbeddingIndex
{
    private readonly NomadDatabase _db;

    public EmbeddingIndex(NomadDatabase db) => _db = db;

    // ==================== meta ====================

    public string? GetMeta(string key)
    {
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "SELECT value FROM embedding_meta WHERE key = $key;";
        cmd.Parameters.AddWithValue("$key", key);
        return cmd.ExecuteScalar() as string;
    }

    public void SetMeta(string key, string value)
    {
        using var cn = _db.OpenConnection();
        using var tx = cn.BeginTransaction();
        SetMeta(cn, tx, key, value);
        tx.Commit();
    }

    private static void SetMeta(SqliteConnection cn, SqliteTransaction tx, string key, string value)
    {
        using var cmd = cn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO embedding_meta(key, value, updated_at) VALUES($key, $value, $now)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value, updated_at = excluded.updated_at;
            """;
        cmd.Parameters.AddWithValue("$key", key);
        cmd.Parameters.AddWithValue("$value", value);
        cmd.Parameters.AddWithValue("$now", ChatStore.Now());
        cmd.ExecuteNonQuery();
    }

    private static void DeleteMeta(SqliteConnection cn, SqliteTransaction tx, string key)
    {
        using var cmd = cn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM embedding_meta WHERE key = $key;";
        cmd.Parameters.AddWithValue("$key", key);
        cmd.ExecuteNonQuery();
    }

    public string NewGenerationId() =>
        "gen_" + DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmss") + "_" + Guid.NewGuid().ToString("N")[..6];

    // ==================== sources / vectors ====================

    public (string Checksum, int Chunks)? GetSource(string generation, string sourceKind, string sourceId)
    {
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "SELECT checksum, chunks FROM embedding_sources WHERE generation = $g AND source_kind = $k AND source_id = $id;";
        cmd.Parameters.AddWithValue("$g", generation);
        cmd.Parameters.AddWithValue("$k", sourceKind);
        cmd.Parameters.AddWithValue("$id", sourceId);
        using var r = cmd.ExecuteReader();
        return r.Read() ? (r.GetString(0), r.GetInt32(1)) : null;
    }

    /// <summary>Атомарно замінює всі вектори джерела в поколінні (старі вектори джерела видаляються в тій самій транзакції).</summary>
    public void ReplaceSource(string generation, string sourceKind, string sourceId, string checksum, string configKey,
        string sourceType, string title, IReadOnlyList<EmbeddingVectorRow> rows, DateTimeOffset now)
    {
        var stamp = now.ToString("O");
        using var cn = _db.OpenConnection();
        using var tx = cn.BeginTransaction();
        using (var del = cn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM embedding_vectors WHERE generation = $g AND source_kind = $k AND source_id = $id;";
            del.Parameters.AddWithValue("$g", generation);
            del.Parameters.AddWithValue("$k", sourceKind);
            del.Parameters.AddWithValue("$id", sourceId);
            del.ExecuteNonQuery();
        }
        foreach (var row in rows)
        {
            using var ins = cn.CreateCommand();
            ins.Transaction = tx;
            ins.CommandText = """
                INSERT INTO embedding_vectors(generation, source_kind, source_id, chunk_index, source_type, title, content,
                                              vector, dimension, config_key, indexed_at)
                VALUES($g, $k, $id, $idx, $st, $title, $content, $vec, $dim, $cfg, $now);
                """;
            ins.Parameters.AddWithValue("$g", generation);
            ins.Parameters.AddWithValue("$k", sourceKind);
            ins.Parameters.AddWithValue("$id", sourceId);
            ins.Parameters.AddWithValue("$idx", row.ChunkIndex);
            ins.Parameters.AddWithValue("$st", sourceType);
            ins.Parameters.AddWithValue("$title", title);
            ins.Parameters.AddWithValue("$content", row.Content);
            ins.Parameters.AddWithValue("$vec", Pack(row.Vector));
            ins.Parameters.AddWithValue("$dim", row.Vector.Length);
            ins.Parameters.AddWithValue("$cfg", configKey);
            ins.Parameters.AddWithValue("$now", stamp);
            ins.ExecuteNonQuery();
        }
        using (var src = cn.CreateCommand())
        {
            src.Transaction = tx;
            src.CommandText = """
                INSERT INTO embedding_sources(generation, source_kind, source_id, checksum, chunks, indexed_at)
                VALUES($g, $k, $id, $checksum, $chunks, $now)
                ON CONFLICT(generation, source_kind, source_id) DO UPDATE SET
                    checksum = excluded.checksum, chunks = excluded.chunks, indexed_at = excluded.indexed_at;
                """;
            src.Parameters.AddWithValue("$g", generation);
            src.Parameters.AddWithValue("$k", sourceKind);
            src.Parameters.AddWithValue("$id", sourceId);
            src.Parameters.AddWithValue("$checksum", checksum);
            src.Parameters.AddWithValue("$chunks", rows.Count);
            src.Parameters.AddWithValue("$now", stamp);
            src.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>Видаляє всі вектори джерела в усіх поколіннях (видалення документа/запису пам'яті).</summary>
    public void DeleteSourceEveryGeneration(string sourceKind, string sourceId)
    {
        using var cn = _db.OpenConnection();
        using var tx = cn.BeginTransaction();
        using (var del = cn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM embedding_vectors WHERE source_kind = $k AND source_id = $id;";
            del.Parameters.AddWithValue("$k", sourceKind);
            del.Parameters.AddWithValue("$id", sourceId);
            del.ExecuteNonQuery();
        }
        using (var src = cn.CreateCommand())
        {
            src.Transaction = tx;
            src.CommandText = "DELETE FROM embedding_sources WHERE source_kind = $k AND source_id = $id;";
            src.Parameters.AddWithValue("$k", sourceKind);
            src.Parameters.AddWithValue("$id", sourceId);
            src.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public void DeleteSourceInGeneration(string generation, string sourceKind, string sourceId)
    {
        using var cn = _db.OpenConnection();
        using var tx = cn.BeginTransaction();
        using (var del = cn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM embedding_vectors WHERE generation = $g AND source_kind = $k AND source_id = $id;";
            del.Parameters.AddWithValue("$g", generation);
            del.Parameters.AddWithValue("$k", sourceKind);
            del.Parameters.AddWithValue("$id", sourceId);
            del.ExecuteNonQuery();
        }
        using (var src = cn.CreateCommand())
        {
            src.Transaction = tx;
            src.CommandText = "DELETE FROM embedding_sources WHERE generation = $g AND source_kind = $k AND source_id = $id;";
            src.Parameters.AddWithValue("$g", generation);
            src.Parameters.AddWithValue("$k", sourceKind);
            src.Parameters.AddWithValue("$id", sourceId);
            src.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public void DeleteGeneration(string generation)
    {
        using var cn = _db.OpenConnection();
        using var tx = cn.BeginTransaction();
        using (var v = cn.CreateCommand())
        {
            v.Transaction = tx;
            v.CommandText = "DELETE FROM embedding_vectors WHERE generation = $g;";
            v.Parameters.AddWithValue("$g", generation);
            v.ExecuteNonQuery();
        }
        using (var s = cn.CreateCommand())
        {
            s.Transaction = tx;
            s.CommandText = "DELETE FROM embedding_sources WHERE generation = $g;";
            s.Parameters.AddWithValue("$g", generation);
            s.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>Повне видалення векторного індексу (лише за явною командою користувача). FTS5 і документи не змінюються.</summary>
    public void DeleteAll()
    {
        using var cn = _db.OpenConnection();
        using var tx = cn.BeginTransaction();
        foreach (var sql in new[]
                 {
                     "DELETE FROM embedding_vectors;",
                     "DELETE FROM embedding_sources;",
                     "DELETE FROM embedding_meta;"
                 })
        {
            using var cmd = cn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public void SetBuilding(string generation, EmbeddingIndexDescriptor descriptor, string fullKey, string staticKey)
    {
        using var cn = _db.OpenConnection();
        using var tx = cn.BeginTransaction();
        SetMeta(cn, tx, EmbeddingMetaKeys.BuildingGeneration, generation);
        SetMeta(cn, tx, EmbeddingMetaKeys.BuildingDescriptor, descriptor.ToJson());
        SetMeta(cn, tx, EmbeddingMetaKeys.BuildingKey, fullKey);
        SetMeta(cn, tx, EmbeddingMetaKeys.BuildingStaticKey, staticKey);
        tx.Commit();
    }

    /// <summary>Атомарно активує нове покоління: прибирає старі покоління й фіксує метадані сумісності. Старий індекс доступний до цього моменту.</summary>
    public void ActivateGeneration(string generation, EmbeddingIndexDescriptor descriptor, string fullKey, string staticKey, DateTimeOffset now)
    {
        using var cn = _db.OpenConnection();
        using var tx = cn.BeginTransaction();
        using (var v = cn.CreateCommand())
        {
            v.Transaction = tx;
            v.CommandText = "DELETE FROM embedding_vectors WHERE generation <> $g;";
            v.Parameters.AddWithValue("$g", generation);
            v.ExecuteNonQuery();
        }
        using (var s = cn.CreateCommand())
        {
            s.Transaction = tx;
            s.CommandText = "DELETE FROM embedding_sources WHERE generation <> $g;";
            s.Parameters.AddWithValue("$g", generation);
            s.ExecuteNonQuery();
        }
        var stamp = now.ToString("O");
        SetMeta(cn, tx, EmbeddingMetaKeys.ActiveGeneration, generation);
        SetMeta(cn, tx, EmbeddingMetaKeys.ActiveDescriptor, descriptor.ToJson());
        SetMeta(cn, tx, EmbeddingMetaKeys.ActiveKey, fullKey);
        SetMeta(cn, tx, EmbeddingMetaKeys.ActiveStaticKey, staticKey);
        SetMeta(cn, tx, EmbeddingMetaKeys.ActiveDimension, descriptor.Dimension?.ToString() ?? "");
        SetMeta(cn, tx, EmbeddingMetaKeys.ActiveCreatedAt, stamp);
        SetMeta(cn, tx, EmbeddingMetaKeys.LastIndexedAt, stamp);
        foreach (var key in new[]
                 {
                     EmbeddingMetaKeys.BuildingGeneration, EmbeddingMetaKeys.BuildingDescriptor,
                     EmbeddingMetaKeys.BuildingKey, EmbeddingMetaKeys.BuildingStaticKey
                 })
            DeleteMeta(cn, tx, key);
        tx.Commit();
    }

    public void ClearBuilding()
    {
        using var cn = _db.OpenConnection();
        using var tx = cn.BeginTransaction();
        foreach (var key in new[]
                 {
                     EmbeddingMetaKeys.BuildingGeneration, EmbeddingMetaKeys.BuildingDescriptor,
                     EmbeddingMetaKeys.BuildingKey, EmbeddingMetaKeys.BuildingStaticKey
                 })
            DeleteMeta(cn, tx, key);
        tx.Commit();
    }

    public void TouchLastIndexed(DateTimeOffset now) => SetMeta(EmbeddingMetaKeys.LastIndexedAt, now.ToString("O"));

    /// <summary>Прибирає застарілі джерела (видалені документи KB, недопустимі записи пам'яті) з покоління.</summary>
    public (int Vectors, int Sources) CleanupStale(string generation)
    {
        using var cn = _db.OpenConnection();
        using var tx = cn.BeginTransaction();
        int vectors = 0, sources = 0;
        var statements = new[]
        {
            ("DELETE FROM embedding_vectors WHERE generation = $g AND source_kind = 'kb' AND source_id NOT IN (SELECT id FROM kb_documents);", true),
            ("DELETE FROM embedding_sources WHERE generation = $g AND source_kind = 'kb' AND source_id NOT IN (SELECT id FROM kb_documents);", false),
            ("DELETE FROM embedding_vectors WHERE generation = $g AND source_kind = 'memory' AND source_id NOT IN (SELECT id FROM memory_drafts WHERE status = 'APPROVED' AND reliability IN ('CONFIRMED','INFERRED'));", true),
            ("DELETE FROM embedding_sources WHERE generation = $g AND source_kind = 'memory' AND source_id NOT IN (SELECT id FROM memory_drafts WHERE status = 'APPROVED' AND reliability IN ('CONFIRMED','INFERRED'));", false)
        };
        foreach (var (sql, isVectors) in statements)
        {
            using var cmd = cn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("$g", generation);
            var n = cmd.ExecuteNonQuery();
            if (isVectors) vectors += n; else sources += n;
        }
        tx.Commit();
        return (vectors, sources);
    }

    public (int KbDocs, int KbFragments, int MemoryRecords, int MemoryFragments) GetCounts(string? generation)
    {
        if (string.IsNullOrEmpty(generation)) return (0, 0, 0, 0);
        using var cn = _db.OpenConnection();
        int docs = 0, frags = 0, mem = 0, memFrags = 0;
        using (var cmd = cn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT source_kind, COUNT(DISTINCT source_id), COUNT(*) FROM embedding_vectors
                WHERE generation = $g GROUP BY source_kind;
                """;
            cmd.Parameters.AddWithValue("$g", generation);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                if (r.GetString(0) == EmbeddingSourceKinds.Knowledge) { docs = r.GetInt32(1); frags = r.GetInt32(2); }
                else { mem = r.GetInt32(1); memFrags = r.GetInt32(2); }
            }
        }
        return (docs, frags, mem, memFrags);
    }

    public (int Documents, int EligibleMemory) GetTotals()
    {
        using var cn = _db.OpenConnection();
        int docs, mem;
        using (var cmd = cn.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM kb_documents;";
            docs = Convert.ToInt32(cmd.ExecuteScalar() ?? 0);
        }
        using (var cmd = cn.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM memory_drafts WHERE status = 'APPROVED' AND reliability IN ('CONFIRMED','INFERRED');";
            mem = Convert.ToInt32(cmd.ExecuteScalar() ?? 0);
        }
        return (docs, mem);
    }

    public HashSet<string> LoadRefusalHashes()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var cn = _db.OpenConnection();
            using var cmd = cn.CreateCommand();
            cmd.CommandText = "SELECT hash FROM memory_refusals;";
            using var r = cmd.ExecuteReader();
            while (r.Read()) set.Add(r.GetString(0));
        }
        catch
        {
            // Якщо таблиця відсутня/недоступна — жодних заборон не знайдено; пошук не падає.
        }
        return set;
    }

    // ==================== nearest vector search ====================

    /// <summary>Найближчі фрагменти бази знань за косинусною подібністю (вектори зберігаються L2-нормалізованими).</summary>
    public List<KnowledgeVectorMatch> SearchKnowledge(string generation, float[] query, string? origin, string? sourceType,
        double minSimilarity, int limit)
    {
        var results = new List<KnowledgeVectorMatch>();
        if (query.Length == 0 || limit <= 0) return results;
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        var sql = new StringBuilder("""
            SELECT v.source_id, v.chunk_index, c.heading, v.content, d.title, d.source_type, d.origin, d.language,
                   d.imported_at, d.source_name, v.vector
            FROM embedding_vectors v
            JOIN kb_documents d ON d.id = v.source_id
            LEFT JOIN kb_chunks c ON c.document_id = v.source_id AND c.chunk_index = v.chunk_index
            WHERE v.generation = $g AND v.source_kind = 'kb'
            """);
        cmd.Parameters.AddWithValue("$g", generation);
        if (!string.IsNullOrWhiteSpace(origin))
        {
            sql.Append(" AND d.origin = $origin");
            cmd.Parameters.AddWithValue("$origin", origin);
        }
        if (!string.IsNullOrWhiteSpace(sourceType))
        {
            sql.Append(" AND d.source_type = $type");
            cmd.Parameters.AddWithValue("$type", sourceType);
        }
        cmd.CommandText = sql.ToString();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var blob = (byte[])r.GetValue(10);
            var vec = Unpack(blob);
            if (vec.Length != query.Length) continue; // несумісна розмірність не змішується у пошуку
            var sim = Dot(query, vec);
            if (sim < minSimilarity) continue;
            results.Add(new KnowledgeVectorMatch(
                r.GetString(0), r.GetInt32(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetString(3), r.GetString(4),
                r.GetString(5), r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7), r.GetString(8), r.GetString(9), sim));
        }
        return results
            .OrderByDescending(m => m.Similarity)
            .ThenBy(m => m.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.ChunkIndex)
            .Take(limit)
            .ToList();
    }

    /// <summary>Найближчі записи довготривалої пам'яті: лише APPROVED + CONFIRMED/INFERRED (політика MEMORY-01 перевіряється в SQL).</summary>
    public List<MemoryVectorMatch> SearchMemory(string generation, float[] query, double minSimilarity, int limit,
        Func<string, bool>? acceptContent = null)
    {
        var results = new List<MemoryVectorMatch>();
        if (query.Length == 0 || limit <= 0) return results;
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = """
            SELECT v.source_id, v.chunk_index, m.title, m.content, m.category, m.reliability, m.updated_at, m.source, v.vector
            FROM embedding_vectors v
            JOIN memory_drafts m ON m.id = v.source_id
            WHERE v.generation = $g AND v.source_kind = 'memory'
              AND m.status = 'APPROVED' AND m.reliability IN ('CONFIRMED','INFERRED');
            """;
        cmd.Parameters.AddWithValue("$g", generation);
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var content = r.GetString(3);
            if (acceptContent is not null && !acceptContent(content)) continue;
            var blob = (byte[])r.GetValue(8);
            var vec = Unpack(blob);
            if (vec.Length != query.Length) continue;
            var sim = Dot(query, vec);
            if (sim < minSimilarity) continue;
            results.Add(new MemoryVectorMatch(
                r.GetString(0), r.GetInt32(1), r.GetString(2), content, r.GetString(4), r.GetString(5),
                r.GetString(6), r.GetString(7), sim));
        }
        return results
            .OrderByDescending(m => m.Similarity)
            .ThenBy(m => m.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.ChunkIndex)
            .Take(limit)
            .ToList();
    }

    private static double Dot(float[] a, float[] b)
    {
        double sum = 0;
        for (var i = 0; i < a.Length; i++) sum += (double)a[i] * b[i];
        return sum;
    }

    private static byte[] Pack(float[] vector) =>
        MemoryMarshal.AsBytes(vector.AsSpan()).ToArray();

    private static float[] Unpack(byte[] blob)
    {
        if (blob.Length == 0 || blob.Length % 4 != 0) return Array.Empty<float>();
        return MemoryMarshal.Cast<byte, float>(blob.AsSpan()).ToArray();
    }
}

public static class EmbeddingMetaKeys
{
    public const string ActiveGeneration = "active_generation";
    public const string ActiveDescriptor = "active_descriptor";
    public const string ActiveKey = "active_key";
    public const string ActiveStaticKey = "active_static_key";
    public const string ActiveDimension = "active_dimension";
    public const string ActiveCreatedAt = "active_created_at";
    public const string LastIndexedAt = "last_indexed_at";
    public const string BuildingGeneration = "building_generation";
    public const string BuildingDescriptor = "building_descriptor";
    public const string BuildingKey = "building_key";
    public const string BuildingStaticKey = "building_static_key";
}
