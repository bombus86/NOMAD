using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Nomad.Core;
using Nomad.Core.Configuration;
using Nomad.Core.Errors;
using Nomad.Core.Logging;
using Nomad.Core.Security;
using Nomad.Core.Storage;

namespace Nomad.Chat;

/// <summary>
/// NOMAD MEMORY (MEMORY-01): довготривала пам'ять у спільній SQLite-базі.
/// Логічні складові в одному сервісі: Repository (SQL), Manager (життєвий цикл),
/// Search (FTS5 + переранжування), Context (обмежений релевантний контекст для CHAT/AI),
/// Provenance (джерело, sourceRef, достовірність), Identity (захищені SYSTEM-записи).
/// Чернетки (DRAFT) і відхилені (REJECTED) ніколи не потрапляють до Memory Context.
/// </summary>
public sealed class MemoryService : IMemoryContextProvider
{
    public const int MaxTitleChars = 120;
    public const int MaxContentChars = 2000;
    public const int MaxSourceChars = 60;
    public const int MaxRefChars = 300;
    public const int DefaultContextTokens = 600;
    public const int MaxContextTokens = 2000;
    public const int DefaultListLimit = 500;
    public const string UnitNote = "Умовні токени: (символи + 3) / 4 + 4 на запис; це не точний токенайзер.";

    private const string Columns =
        "id, category, content, created_at, updated_at, source, confidence, status, conversation_id, message_id, " +
        "decided_at, title, reliability, source_ref, project_ref, identity_key";

    private static readonly Regex TermSplit = new(@"[^\p{L}\p{N}]+", RegexOptions.Compiled);

    private readonly NomadDatabase _db;
    private readonly NomadPaths _paths;
    private readonly INomadLog _log;
    private readonly SecretRedactor _redactor;
    private readonly NomadConfig _config;

    public MemoryService(NomadDatabase db, NomadPaths paths, INomadLog log, SecretRedactor redactor, NomadConfig config)
    {
        _db = db;
        _paths = paths;
        _log = log;
        _redactor = redactor;
        _config = config;
    }

    public NomadConfig Config => _config;

    /// <summary>Події зміни записів для NOMAD EMBEDDING ENGINE (EMBEDDING-01); необов'язкові.</summary>
    public IEmbeddingEvents? EmbeddingEvents { get; set; }

    internal void NotifyMemoryChanged(string id)
    {
        try { EmbeddingEvents?.MemoryChanged(id); }
        catch (Exception ex) { _log.Warn("embedding", $"Не вдалося оновити вектори запису пам'яті {id}: {ex.Message}"); }
    }

    private void NotifyMemoryDeleted(string id)
    {
        try { EmbeddingEvents?.MemoryDeleted(id); }
        catch (Exception ex) { _log.Warn("embedding", $"Не вдалося прибрати вектори запису пам'яті {id}: {ex.Message}"); }
    }

    // ==================== identity ====================

    /// <summary>Ідемпотентно створює/оновлює захищені SYSTEM-записи ідентичності NOMAD.</summary>
    public void SeedIdentity()
    {
        var now = ChatStore.Now();
        using var cn = _db.OpenConnection();
        using var tx = cn.BeginTransaction();
        var changed = 0;
        var touched = new List<string>();
        foreach (var seed in MemoryIdentity.Build())
        {
            var id = "idn_" + seed.Key.Replace('.', '_');
            using (var find = cn.CreateCommand())
            {
                find.Transaction = tx;
                find.CommandText = "SELECT id, title, content FROM memory_drafts WHERE identity_key = $key;";
                find.Parameters.AddWithValue("$key", seed.Key);
                using var reader = find.ExecuteReader();
                if (reader.Read())
                {
                    var existingId = reader.GetString(0);
                    var sameTitle = reader.GetString(1) == seed.Title;
                    var sameContent = reader.GetString(2) == seed.Content;
                    reader.Close();
                    if (!sameTitle || !sameContent)
                    {
                        using var upd = cn.CreateCommand();
                        upd.Transaction = tx;
                        upd.CommandText = "UPDATE memory_drafts SET title = $title, content = $content, updated_at = $now WHERE id = $id;";
                        upd.Parameters.AddWithValue("$title", seed.Title);
                        upd.Parameters.AddWithValue("$content", seed.Content);
                        upd.Parameters.AddWithValue("$now", now);
                        upd.Parameters.AddWithValue("$id", existingId);
                        upd.ExecuteNonQuery();
                        SyncFts(cn, tx, existingId, seed.Title, seed.Content, MemoryCategories.System);
                        changed++;
                        touched.Add(existingId);
                    }
                    continue;
                }
            }

            using (var ins = cn.CreateCommand())
            {
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO memory_drafts(id, category, content, created_at, updated_at, source, confidence, status,
                        conversation_id, message_id, decided_at, title, reliability, source_ref, project_ref, identity_key)
                    VALUES($id, 'SYSTEM', $content, $now, $now, $src, 1.0, 'APPROVED', NULL, NULL, $now, $title, 'CONFIRMED', NULL, NULL, $key);
                    """;
                ins.Parameters.AddWithValue("$id", id);
                ins.Parameters.AddWithValue("$content", seed.Content);
                ins.Parameters.AddWithValue("$now", now);
                ins.Parameters.AddWithValue("$src", MemoryIdentity.Source);
                ins.Parameters.AddWithValue("$title", seed.Title);
                ins.Parameters.AddWithValue("$key", seed.Key);
                ins.ExecuteNonQuery();
            }
            SyncFts(cn, tx, id, seed.Title, seed.Content, MemoryCategories.System);
            changed++;
            touched.Add(id);
        }
        tx.Commit();
        foreach (var id in touched) NotifyMemoryChanged(id);
        if (changed > 0)
            _log.Info("memory", $"Системна ідентичність NOMAD оновлена: записів {MemoryIdentity.Build().Count}, змінено {changed}.");
    }

    public IReadOnlyList<MemoryDraft> ListIdentity()
    {
        var list = new List<MemoryDraft>();
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = $"SELECT {Columns} FROM memory_drafts WHERE identity_key IS NOT NULL ORDER BY rowid;";
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) list.Add(Read(reader));
        return list;
    }

    // ==================== manager: create / update / status / delete ====================

    public MemoryDraft Create(string? category, string? content, string? title = null, string? source = null,
        string? reliability = null, double? confidence = null, string? sourceRef = null, string? projectRef = null,
        string? conversationId = null, string? messageId = null, bool approve = false)
    {
        var cat = (category ?? "").Trim().ToUpperInvariant();
        // SYSTEM зарезервовано для системної ідентичності NOMAD (SeedIdentity); звичайні записи — лише UserAssignable.
        if (cat == MemoryCategories.System || !MemoryCategories.UserAssignable.Contains(cat)) throw InvalidCategory(cat);
        var text = (content ?? "").Trim();
        if (text.Length == 0) throw Validation("content: текст запису пам'яті не може бути порожнім");
        if (text.Length > MaxContentChars) text = text[..MaxContentChars];
        EnsureSafe(text, title);

        var rel = string.IsNullOrWhiteSpace(reliability)
            ? (approve ? MemoryReliabilities.Confirmed : MemoryReliabilities.Unverified)
            : NormalizeReliability(reliability);
        // INFERRED ніколи не стає CONFIRMED автоматично; CONFIRMED можливий лише для APPROVED.
        if (rel == MemoryReliabilities.Confirmed && !approve)
            throw Validation("reliability: CONFIRMED можливе лише для підтвердженого запису (APPROVED)");
        var status = approve ? MemoryStatuses.Approved : MemoryStatuses.Draft;

        var t = NormalizeTitle(title, text);
        var src = string.IsNullOrWhiteSpace(source) ? "api" : source!.Trim();
        if (src.Length > MaxSourceChars) src = src[..MaxSourceChars];
        var sref = NormalizeRef(sourceRef);
        var pref = NormalizeRef(projectRef);
        var now = ChatStore.Now();
        var id = "mem_" + Guid.NewGuid().ToString("N");

        using (var cn = _db.OpenConnection())
        using (var tx = cn.BeginTransaction())
        {
            using (var cmd = cn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO memory_drafts(id, category, content, created_at, updated_at, source, confidence, status,
                        conversation_id, message_id, decided_at, title, reliability, source_ref, project_ref, identity_key)
                    VALUES($id, $cat, $content, $now, $now, $src, $conf, $status, $cid, $mid, $decided, $title, $rel, $sref, $pref, NULL);
                    """;
                cmd.Parameters.AddWithValue("$id", id);
                cmd.Parameters.AddWithValue("$cat", cat);
                cmd.Parameters.AddWithValue("$content", text);
                cmd.Parameters.AddWithValue("$now", now);
                cmd.Parameters.AddWithValue("$src", src);
                cmd.Parameters.AddWithValue("$conf", Math.Clamp(confidence ?? 0.5, 0.0, 1.0));
                cmd.Parameters.AddWithValue("$status", status);
                cmd.Parameters.AddWithValue("$cid", (object?)conversationId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$mid", (object?)messageId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$decided", approve ? (object)now : DBNull.Value);
                cmd.Parameters.AddWithValue("$title", t);
                cmd.Parameters.AddWithValue("$rel", rel);
                cmd.Parameters.AddWithValue("$sref", (object?)sref ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$pref", (object?)pref ?? DBNull.Value);
                cmd.ExecuteNonQuery();
            }
            SyncFts(cn, tx, id, t, text, cat);
            tx.Commit();
        }

        _log.Info("memory", $"Створено запис пам'яті {id} ({cat}, {status}, {rel}).");
        NotifyMemoryChanged(id);
        return Get(id);
    }

    /// <summary>
    /// Створення запису пам'яті в межах зовнішньої транзакції (ADVANCED-01C: атомарне затвердження пропозиції).
    /// Виконує ті самі перевірки, що й Create: категорія MEMORY-01, непорожній текст, заборона секретів і відмов.
    /// Після commit викликати NotifyMemoryChanged(id).
    /// </summary>
    internal MemoryDraft CreateInTransaction(SqliteConnection cn, SqliteTransaction tx, string category, string content,
        string title, string source, string sourceRef, string? conversationId, string? messageId, double confidence, bool approve)
    {
        var cat = (category ?? "").Trim().ToUpperInvariant();
        if (cat == MemoryCategories.System || !MemoryCategories.UserAssignable.Contains(cat)) throw InvalidCategory(cat);
        var text = (content ?? "").Trim();
        if (text.Length == 0) throw Validation("content: текст запису пам'яті не може бути порожнім");
        if (text.Length > MaxContentChars) text = text[..MaxContentChars];
        EnsureSafe(text, title);

        var rel = approve ? MemoryReliabilities.Confirmed : MemoryReliabilities.Unverified;
        var status = approve ? MemoryStatuses.Approved : MemoryStatuses.Draft;
        var t = NormalizeTitle(title, text);
        var src = string.IsNullOrWhiteSpace(source) ? "api" : source.Trim();
        if (src.Length > MaxSourceChars) src = src[..MaxSourceChars];
        var sref = NormalizeRef(sourceRef);
        var now = ChatStore.Now();
        var id = "mem_" + Guid.NewGuid().ToString("N");

        using (var cmd = cn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO memory_drafts(id, category, content, created_at, updated_at, source, confidence, status,
                    conversation_id, message_id, decided_at, title, reliability, source_ref, project_ref, identity_key)
                VALUES($id, $cat, $content, $now, $now, $src, $conf, $status, $cid, $mid, $decided, $title, $rel, $sref, NULL, NULL);
                """;
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$cat", cat);
            cmd.Parameters.AddWithValue("$content", text);
            cmd.Parameters.AddWithValue("$now", now);
            cmd.Parameters.AddWithValue("$src", src);
            cmd.Parameters.AddWithValue("$conf", Math.Clamp(confidence, 0.0, 1.0));
            cmd.Parameters.AddWithValue("$status", status);
            cmd.Parameters.AddWithValue("$cid", (object?)conversationId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$mid", (object?)messageId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$decided", approve ? (object)now : DBNull.Value);
            cmd.Parameters.AddWithValue("$title", t);
            cmd.Parameters.AddWithValue("$rel", rel);
            cmd.Parameters.AddWithValue("$sref", (object?)sref ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
        SyncFts(cn, tx, id, t, text, cat);

        using var read = cn.CreateCommand();
        read.Transaction = tx;
        read.CommandText = $"SELECT {Columns} FROM memory_drafts WHERE id = $id;";
        read.Parameters.AddWithValue("$id", id);
        using var reader = read.ExecuteReader();
        if (!reader.Read()) throw NotFound(id);
        return Read(reader);
    }

    public MemoryDraft Update(string id, string? title = null, string? content = null, string? category = null,
        string? reliability = null, string? sourceRef = null, string? projectRef = null)
    {
        var existing = Get(id);
        if (existing.Protected) throw Protected(id);

        var cat = existing.Category;
        if (category is not null)
        {
            cat = category.Trim().ToUpperInvariant();
            // Перетворити звичайний запис на системний (або створити SYSTEM через редагування) заборонено.
            if (cat == MemoryCategories.System || !MemoryCategories.UserAssignable.Contains(cat)) throw InvalidCategory(cat);
        }

        var text = existing.Content;
        if (content is not null)
        {
            text = content.Trim();
            if (text.Length == 0) throw Validation("content: текст запису пам'яті не може бути порожнім");
            if (text.Length > MaxContentChars) text = text[..MaxContentChars];
        }
        EnsureSafe(text, title);

        var t = title is null ? existing.Title : NormalizeTitle(title, text);
        if (string.IsNullOrWhiteSpace(t)) t = NormalizeTitle(null, text);

        var rel = existing.Reliability;
        if (reliability is not null)
        {
            rel = NormalizeReliability(reliability);
            if (rel == MemoryReliabilities.Confirmed && existing.Status != MemoryStatuses.Approved)
                throw Validation("reliability: CONFIRMED можливе лише для підтвердженого запису (APPROVED)");
        }

        var sref = sourceRef is null ? existing.SourceRef : NormalizeRef(sourceRef);
        var pref = projectRef is null ? existing.ProjectRef : NormalizeRef(projectRef);
        var now = ChatStore.Now();

        using (var cn = _db.OpenConnection())
        using (var tx = cn.BeginTransaction())
        {
            using (var cmd = cn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    UPDATE memory_drafts SET category = $cat, content = $content, title = $title, reliability = $rel,
                        source_ref = $sref, project_ref = $pref, updated_at = $now WHERE id = $id;
                    """;
                cmd.Parameters.AddWithValue("$cat", cat);
                cmd.Parameters.AddWithValue("$content", text);
                cmd.Parameters.AddWithValue("$title", t);
                cmd.Parameters.AddWithValue("$rel", rel);
                cmd.Parameters.AddWithValue("$sref", (object?)sref ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$pref", (object?)pref ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$now", now);
                cmd.Parameters.AddWithValue("$id", id);
                cmd.ExecuteNonQuery();
            }
            SyncFts(cn, tx, id, t, text, cat);
            tx.Commit();
        }

        _log.Info("memory", $"Оновлено запис пам'яті {id} ({cat}, {rel}).");
        NotifyMemoryChanged(id);
        return Get(id);
    }

    public MemoryDraft SetStatus(string id, string? status)
    {
        var st = (status ?? "").Trim().ToUpperInvariant();
        if (!MemoryStatuses.All.Contains(st)) throw Validation($"status: дозволено {string.Join("/", MemoryStatuses.All)}");
        var existing = Get(id);
        if (existing.Protected) throw Protected(id);

        var rel = existing.Reliability;
        if (st == MemoryStatuses.Approved)
        {
            // Явне підтвердження користувача: UNVERIFIED → CONFIRMED, але INFERRED залишається INFERRED.
            if (rel == MemoryReliabilities.Unverified) rel = MemoryReliabilities.Confirmed;
        }
        else if (st == MemoryStatuses.Draft)
        {
            if (rel == MemoryReliabilities.Confirmed) rel = MemoryReliabilities.Unverified;
        }

        var now = ChatStore.Now();
        var decided = st == MemoryStatuses.Draft ? (string?)null : now;
        using (var cn = _db.OpenConnection())
        using (var cmd = cn.CreateCommand())
        {
            cmd.CommandText = "UPDATE memory_drafts SET status = $status, reliability = $rel, decided_at = $decided, updated_at = $now WHERE id = $id;";
            cmd.Parameters.AddWithValue("$status", st);
            cmd.Parameters.AddWithValue("$rel", rel);
            cmd.Parameters.AddWithValue("$decided", (object?)decided ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$now", now);
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
        _log.Info("memory", $"Запис пам'яті {id} переведено в статус {st} (достовірність {rel}).");
        NotifyMemoryChanged(id);
        return Get(id);
    }

    public void Delete(string id)
    {
        var existing = Get(id);
        if (existing.Protected) throw Protected(id);
        using (var cn = _db.OpenConnection())
        using (var tx = cn.BeginTransaction())
        {
            using (var cmd = cn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM memory_drafts WHERE id = $id;";
                cmd.Parameters.AddWithValue("$id", id);
                if (cmd.ExecuteNonQuery() == 0)
                    throw NotFound(id);
            }
            DeleteFts(cn, tx, id);
            tx.Commit();
        }
        _log.Info("memory", $"Запис пам'яті {id} видалено.");
        NotifyMemoryDeleted(id);
    }

    public MemoryDraft Get(string id)
    {
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = $"SELECT {Columns} FROM memory_drafts WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) throw NotFound(id);
        return Read(reader);
    }

    public bool Exists(string id)
    {
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM memory_drafts WHERE id = $id LIMIT 1;";
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteScalar() is not null;
    }

    // ==================== list / filter ====================

    public IReadOnlyList<MemoryDraft> List(string? status = null, string? category = null, string? reliability = null,
        bool includeIdentity = false, int limit = DefaultListLimit)
    {
        var where = new List<string>();
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();

        if (!string.IsNullOrWhiteSpace(status))
        {
            var s = status!.Trim().ToUpperInvariant();
            if (!MemoryStatuses.All.Contains(s)) throw Validation($"status: дозволено {string.Join("/", MemoryStatuses.All)}");
            where.Add("status = $status");
            cmd.Parameters.AddWithValue("$status", s);
        }
        if (!string.IsNullOrWhiteSpace(category))
        {
            var c = category!.Trim().ToUpperInvariant();
            if (!MemoryCategories.All.Contains(c)) throw InvalidCategory(c);
            where.Add("category = $category");
            cmd.Parameters.AddWithValue("$category", c);
        }
        if (!string.IsNullOrWhiteSpace(reliability))
        {
            var r = NormalizeReliability(reliability);
            where.Add("reliability = $rel");
            cmd.Parameters.AddWithValue("$rel", r);
        }
        if (!includeIdentity) where.Add("identity_key IS NULL");

        var whereSql = where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "";
        cmd.CommandText = $"SELECT {Columns} FROM memory_drafts{whereSql} ORDER BY created_at DESC, rowid DESC LIMIT $limit;";
        cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 2000));
        var list = new List<MemoryDraft>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) list.Add(Read(reader));
        return list;
    }

    // ==================== search ====================

    public MemorySearchResponse Search(string? query, string? status = null, string? category = null, string? reliability = null,
        bool includeIdentity = false, int limit = 10, string lang = "uk")
    {
        var q = (query ?? "").Trim();
        var lim = Math.Clamp(limit, 1, 50);
        if (q.Length == 0)
        {
            var all = List(status, category, reliability, includeIdentity, lim);
            return new MemorySearchResponse { Query = "", Count = all.Count, Results = all };
        }

        var terms = Terms(q);
        var ids = FtsIds(q, terms);
        if (ids.Count == 0) ids = LikeIds(terms);

        var candidates = new List<MemoryDraft>();
        foreach (var id in ids)
        {
            MemoryDraft rec;
            try { rec = Get(id); } catch (NomadException) { continue; }
            if (rec.Protected && !includeIdentity) continue;
            if (!Matches(rec, status, category, reliability)) continue;
            candidates.Add(rec);
        }

        // Додатковий LIKE-прохід для повноти (короткі/рідкісні терміни, одруківки не виправляються).
        if (candidates.Count == 0)
        {
            foreach (var rec in List(status, category, reliability, includeIdentity, 2000))
            {
                if (ContainsAny(rec, terms)) candidates.Add(rec);
            }
        }

        var scored = candidates
            .Select(r => r with { Score = Math.Round(Score(r, q, terms), 4) })
            .Where(r => r.Score >= 0.25)
            .OrderByDescending(r => r.Score)
            .ThenByDescending(r => r.UpdatedAt, StringComparer.Ordinal)
            .Take(lim)
            .ToList();

        return new MemorySearchResponse
        {
            Query = q,
            Count = scored.Count,
            Results = scored,
            Message = scored.Count == 0 ? ChatTexts.MemorySearchEmpty(lang) : "",
            MessageLanguage = lang
        };
    }

    private List<string> FtsIds(string query, List<string> terms)
    {
        if (terms.Count == 0) return new List<string>();
        var ids = FtsMatch(AndQuery(terms));
        if (ids.Count == 0 && terms.Count > 1) ids = FtsMatch(OrQuery(terms));
        return ids;
    }

    private List<string> FtsMatch(string match)
    {
        var ids = new List<string>();
        try
        {
            using var cn = _db.OpenConnection();
            using var cmd = cn.CreateCommand();
            cmd.CommandText = "SELECT record_id FROM memory_fts WHERE memory_fts MATCH $q LIMIT 200;";
            cmd.Parameters.AddWithValue("$q", match);
            using var reader = cmd.ExecuteReader();
            while (reader.Read()) ids.Add(reader.GetString(0));
        }
        catch (SqliteException ex)
        {
            _log.Warn("memory", $"FTS5-запит пам'яті не виконано ({ex.Message}); використано LIKE-пошук.");
        }
        return ids;
    }

    private List<string> LikeIds(List<string> terms)
    {
        var ids = new List<string>();
        if (terms.Count == 0) return ids;
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        var parts = new List<string>();
        for (var i = 0; i < terms.Count; i++)
        {
            parts.Add($"(content LIKE $t{i} ESCAPE '\\' OR title LIKE $t{i} ESCAPE '\\')");
            cmd.Parameters.AddWithValue($"$t{i}", "%" + EscapeLike(terms[i]) + "%");
        }
        cmd.CommandText = $"SELECT id FROM memory_drafts WHERE {string.Join(" OR ", parts)} ORDER BY updated_at DESC LIMIT 200;";
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) ids.Add(reader.GetString(0));
        return ids;
    }

    private static bool ContainsAny(MemoryDraft r, List<string> terms) =>
        terms.Any(t => r.Content.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                       r.Title.Contains(t, StringComparison.OrdinalIgnoreCase));

    private static double Score(MemoryDraft r, string query, List<string> terms)
    {
        if (terms.Count == 0) return 0;
        var hay = (r.Title + "\n" + r.Content).ToLowerInvariant();
        var titleLow = r.Title.ToLowerInvariant();
        var matched = terms.Count(t => hay.Contains(t));
        var coverage = (double)matched / terms.Count;
        var titleHits = terms.Count(t => titleLow.Contains(t));
        var titleBonus = titleHits == 0 ? 0 : titleHits == terms.Count ? 0.22 : 0.12;
        var phraseBonus = query.Length >= 3 && hay.Contains(query.ToLowerInvariant()) ? 0.18 : 0;
        var relBonus = r.Reliability == MemoryReliabilities.Confirmed ? 0.10 : r.Reliability == MemoryReliabilities.Inferred ? 0.04 : 0;
        var statusBonus = r.Status == MemoryStatuses.Approved ? 0.05 : 0;
        return coverage * 0.55 + titleBonus + phraseBonus + relBonus + statusBonus;
    }

    private static bool Matches(MemoryDraft r, string? status, string? category, string? reliability)
    {
        if (!string.IsNullOrWhiteSpace(status) && !string.Equals(r.Status, status.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.IsNullOrWhiteSpace(category) && !string.Equals(r.Category, category.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.IsNullOrWhiteSpace(reliability) && !string.Equals(r.Reliability, reliability.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    private static List<string> Terms(string query) =>
        TermSplit.Split(query.ToLowerInvariant())
            .Where(t => t.Length >= 2)
            .Distinct()
            .Take(12)
            .ToList();

    private static string AndQuery(List<string> terms) => string.Join(" AND ", terms.Select(t => "\"" + t.Replace("\"", "") + "\""));
    private static string OrQuery(List<string> terms) => string.Join(" OR ", terms.Select(t => "\"" + t.Replace("\"", "") + "\""));

    private static string EscapeLike(string term) =>
        term.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    // ==================== context ====================

    /// <summary>
    /// Релевантний контекст пам'яті для CHAT і майбутньої AI-підсистеми.
    /// Тільки APPROVED; DRAFT і REJECTED виключені; CONFIRMED має пріоритет; розмір обмежений.
    /// Системна ідентичність не змішується з користувацькими спогадами (див. ListIdentity / identity-запити).
    /// </summary>
    public MemoryContextResult BuildContext(string? query, int? maxTokens = null, string[]? categories = null)
    {
        var budget = Math.Clamp(maxTokens ?? DefaultContextTokens, 64, MaxContextTokens);
        var cats = (categories ?? Array.Empty<string>())
            .Select(c => c.Trim().ToUpperInvariant())
            .Where(c => MemoryCategories.All.Contains(c))
            .ToArray();

        var q = (query ?? "").Trim();
        List<MemoryDraft> pool;
        if (q.Length > 0)
        {
            var terms = Terms(q);
            var ids = terms.Count == 0 ? new List<string>() : FtsIds(q, terms);
            if (ids.Count == 0 && terms.Count > 0) ids = LikeIds(terms);
            pool = new List<MemoryDraft>();
            foreach (var id in ids)
            {
                MemoryDraft rec;
                try { rec = Get(id); } catch (NomadException) { continue; }
                if (rec.Status != MemoryStatuses.Approved || rec.Protected) continue;
                // Довірений контекст: DRAFT, REJECTED і UNVERIFIED ніколи не потрапляють у контекст.
                if (rec.Reliability == MemoryReliabilities.Unverified) continue;
                if (cats.Length > 0 && !cats.Contains(rec.Category)) continue;
                if (rec.Score is null) rec = rec with { Score = Math.Round(Score(rec, q, terms), 4) };
                if ((rec.Score ?? 0) >= 0.25) pool.Add(rec);
            }
            pool = pool.OrderByDescending(r => r.Reliability == MemoryReliabilities.Confirmed)
                .ThenByDescending(r => r.Score ?? 0)
                .ThenByDescending(r => r.UpdatedAt, StringComparer.Ordinal)
                .Take(40).ToList();
        }
        else
        {
            pool = List(MemoryStatuses.Approved, null, null, includeIdentity: false, limit: 200)
                .Where(r => r.Reliability != MemoryReliabilities.Unverified)
                .Where(r => cats.Length == 0 || cats.Contains(r.Category))
                .OrderByDescending(r => r.Reliability == MemoryReliabilities.Confirmed)
                .ThenByDescending(r => r.UpdatedAt, StringComparer.Ordinal)
                .ToList();
        }

        var items = new List<MemoryContextItem>();
        var used = 0;
        var truncated = false;
        foreach (var r in pool)
        {
            var title = EffectiveTitle(r);
            var content = r.Content;
            var tokens = Estimate(title, content);
            if (used + tokens > budget)
            {
                // Один запис ще може поміститися частково — обрізаємо текст до бюджету.
                if (items.Count == 0)
                {
                    var maxChars = Math.Max(40, (budget - 4) * 4 - title.Length);
                    if (content.Length > maxChars)
                    {
                        content = content[..maxChars].TrimEnd() + "…";
                        tokens = Estimate(title, content);
                        if (tokens <= budget)
                        {
                            items.Add(ToContextItem(r, title, content, tokens));
                            used += tokens;
                        }
                    }
                    truncated = true;
                }
                else
                {
                    truncated = true;
                }
                continue;
            }
            items.Add(ToContextItem(r, title, content, tokens));
            used += tokens;
        }

        return new MemoryContextResult
        {
            Items = items,
            EstimatedTokens = used,
            MaxTokens = budget,
            Candidates = pool.Count,
            Truncated = truncated,
            UnitNote = UnitNote
        };
    }

    private static MemoryContextItem ToContextItem(MemoryDraft r, string title, string content, int tokens) => new()
    {
        Id = r.Id,
        Category = r.Category,
        Title = title,
        Content = content,
        Reliability = r.Reliability,
        Source = r.Source,
        SourceRef = r.SourceRef,
        Score = r.Score ?? 0,
        EstimatedTokens = tokens
    };

    private static int Estimate(string title, string content) => (title.Length + content.Length + 3) / 4 + 4;

    // ==================== export / refusals / stats ====================

    public MemoryExport Export(bool includeIdentity = false)
    {
        var records = List(null, null, null, includeIdentity, 5000);
        return new MemoryExport
        {
            ExportedAt = ChatStore.Now(),
            Version = NomadInfo.Version,
            Revision = NomadInfo.Revision,
            Count = records.Count,
            Records = records
        };
    }

    /// <summary>Записати експорт пам'яті користувача (без системної ідентичності) у data/exports.</summary>
    public (int Count, string Path) ExportToFile()
    {
        var export = Export(includeIdentity: false);
        var dir = Path.Combine(_paths.DataDir, "exports");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"memory-export-{DateTime.Now:yyyyMMdd-HHmmss}.json");
        var json = JsonSerializer.Serialize(export, new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        File.WriteAllText(path, json, new UTF8Encoding(false));
        _log.Info("memory", $"Експорт пам'яті: {export.Count} записів → {_paths.Display(path)}.");
        return (export.Count, _paths.Display(path));
    }

    /// <summary>Зафіксувати заборону запам'ятовувати текст (зберігається лише SHA-256, не сам текст).</summary>
    public bool RecordRefusal(string? text)
    {
        var normalized = NormalizeForHash(text);
        if (normalized.Length == 0) return false;
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "INSERT OR IGNORE INTO memory_refusals(hash, created_at) VALUES($hash, $now);";
        cmd.Parameters.AddWithValue("$hash", Hash(normalized));
        cmd.Parameters.AddWithValue("$now", ChatStore.Now());
        var added = cmd.ExecuteNonQuery() > 0;
        if (added) _log.Info("memory", "Зафіксовано заборону запам'ятовувати (збережено лише хеш).");
        return added;
    }

    /// <summary>Зняти заборону запам'ятовувати текст (явний дозвіл користувача; зберігається лише хеш).</summary>
    public bool RemoveRefusal(string? text)
    {
        var normalized = NormalizeForHash(text);
        if (normalized.Length == 0) return false;
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "DELETE FROM memory_refusals WHERE hash = $hash;";
        cmd.Parameters.AddWithValue("$hash", Hash(normalized));
        var removed = cmd.ExecuteNonQuery() > 0;
        if (removed) _log.Info("memory", "Заборону запам'ятовувати знято за явним дозволом користувача (хеш видалено).");
        return removed;
    }

    public bool IsRefused(string? text)
    {
        var normalized = NormalizeForHash(text);
        if (normalized.Length == 0) return false;
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM memory_refusals WHERE hash = $hash LIMIT 1;";
        cmd.Parameters.AddWithValue("$hash", Hash(normalized));
        return cmd.ExecuteScalar() is not null;
    }

    public MemoryStats Stats()
    {
        var list = List(null, null, null, includeIdentity: true, limit: 5000);
        int refusals;
        using (var cn = _db.OpenConnection())
        using (var cmd = cn.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM memory_refusals;";
            refusals = Convert.ToInt32(cmd.ExecuteScalar() ?? 0);
        }
        return new MemoryStats
        {
            Total = list.Count,
            Drafts = list.Count(r => r.Status == MemoryStatuses.Draft),
            Approved = list.Count(r => r.Status == MemoryStatuses.Approved),
            Rejected = list.Count(r => r.Status == MemoryStatuses.Rejected),
            Confirmed = list.Count(r => r.Reliability == MemoryReliabilities.Confirmed),
            Inferred = list.Count(r => r.Reliability == MemoryReliabilities.Inferred),
            Unverified = list.Count(r => r.Reliability == MemoryReliabilities.Unverified),
            Identity = list.Count(r => r.Protected),
            Refusals = refusals
        };
    }

    // ==================== helpers ====================

    public static string EffectiveTitle(MemoryDraft r) =>
        string.IsNullOrWhiteSpace(r.Title) ? ChatTexts.Truncate(r.Content, 60) : r.Title;

    private void EnsureSafe(string content, string? title)
    {
        if (_redactor.Redact(content) != content || (!string.IsNullOrWhiteSpace(title) && _redactor.Redact(title) != title))
            throw NomadException.Create(NomadErrorCodes.MemorySecretRejected, ErrorCategory.Security,
                "Запис містить схожі на секрет дані (пароль, токен, ключ). Секрети не зберігаються в пам'яті.",
                ErrorSeverity.Low, true);
        if (IsRefused(content))
            throw NomadException.Create(NomadErrorCodes.MemoryRefused, ErrorCategory.Memory,
                "Користувач просив не запам'ятовувати цю інформацію — запис не створено.",
                ErrorSeverity.Low, true);
    }

    private static string NormalizeTitle(string? title, string content)
    {
        var t = (title ?? "").Trim();
        if (t.Length == 0)
        {
            var firstLine = content.Replace("\r", " ").Replace('\n', ' ').Trim();
            t = firstLine.Length <= 80 ? firstLine : firstLine[..80].TrimEnd() + "…";
        }
        if (t.Length > MaxTitleChars) t = t[..MaxTitleChars].TrimEnd() + "…";
        return t;
    }

    private static string? NormalizeRef(string? value)
    {
        var v = (value ?? "").Trim();
        if (v.Length == 0) return null;
        return v.Length > MaxRefChars ? v[..MaxRefChars] : v;
    }

    private static string NormalizeReliability(string? value)
    {
        var r = (value ?? "").Trim().ToUpperInvariant();
        if (!MemoryReliabilities.All.Contains(r))
            throw Validation($"reliability: дозволено {string.Join("/", MemoryReliabilities.All)}");
        return r;
    }

    private static string NormalizeForHash(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        return Regex.Replace(text.Trim().ToLowerInvariant(), @"\s+", " ");
    }

    private static string Hash(string normalized) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized))).ToLowerInvariant();

    private static void SyncFts(SqliteConnection cn, SqliteTransaction tx, string id, string title, string content, string category)
    {
        using (var del = cn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM memory_fts WHERE record_id = $id;";
            del.Parameters.AddWithValue("$id", id);
            del.ExecuteNonQuery();
        }
        using (var ins = cn.CreateCommand())
        {
            ins.Transaction = tx;
            ins.CommandText = "INSERT INTO memory_fts(record_id, title, content, category) VALUES($id, $title, $content, $cat);";
            ins.Parameters.AddWithValue("$id", id);
            ins.Parameters.AddWithValue("$title", title);
            ins.Parameters.AddWithValue("$content", content);
            ins.Parameters.AddWithValue("$cat", category);
            ins.ExecuteNonQuery();
        }
    }

    private static void DeleteFts(SqliteConnection cn, SqliteTransaction tx, string id)
    {
        using var del = cn.CreateCommand();
        del.Transaction = tx;
        del.CommandText = "DELETE FROM memory_fts WHERE record_id = $id;";
        del.Parameters.AddWithValue("$id", id);
        del.ExecuteNonQuery();
    }

    private static MemoryDraft Read(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        Category = r.GetString(1),
        Content = r.GetString(2),
        CreatedAt = r.GetString(3),
        UpdatedAt = r.GetString(4),
        Source = r.GetString(5),
        Confidence = r.GetDouble(6),
        Status = r.GetString(7),
        ConversationId = r.IsDBNull(8) ? null : r.GetString(8),
        MessageId = r.IsDBNull(9) ? null : r.GetString(9),
        DecidedAt = r.IsDBNull(10) ? null : r.GetString(10),
        Title = r.GetString(11),
        Reliability = r.GetString(12),
        SourceRef = r.IsDBNull(13) ? null : r.GetString(13),
        ProjectRef = r.IsDBNull(14) ? null : r.GetString(14),
        Protected = !r.IsDBNull(15),
        ConfirmedAt = r.GetString(7) == MemoryStatuses.Approved && !r.IsDBNull(10) ? r.GetString(10) : null
    };

    private static NomadException Validation(string message) =>
        NomadException.Create(NomadErrorCodes.ValidationFailed, ErrorCategory.Validation, message, ErrorSeverity.Low, true);

    private static NomadException InvalidCategory(string category) =>
        NomadException.Create(NomadErrorCodes.MemoryInvalidCategory, ErrorCategory.Validation,
            $"Недопустима категорія «{category}». Дозволено: {string.Join(", ", MemoryCategories.UserAssignable)}.",
            ErrorSeverity.Low, true,
            new Dictionary<string, string> { ["category"] = category });

    private static NomadException NotFound(string id) =>
        NomadException.Create(NomadErrorCodes.MemoryNotFound, ErrorCategory.NotFound,
            $"Запис пам'яті не знайдено: {id}.", ErrorSeverity.Low, true,
            new Dictionary<string, string> { ["memoryId"] = id });

    private static NomadException Protected(string id) =>
        NomadException.Create(NomadErrorCodes.MemoryProtected, ErrorCategory.Memory,
            $"Запис {id} є системною ідентичністю NOMAD і захищений від зміни чи видалення користувачем.",
            ErrorSeverity.Low, true,
            new Dictionary<string, string> { ["memoryId"] = id });
}
