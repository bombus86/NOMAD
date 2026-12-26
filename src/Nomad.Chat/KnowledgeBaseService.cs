using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Nomad.Ai;
using Nomad.Core;
using Nomad.Core.Configuration;
using Nomad.Core.Errors;
using Nomad.Core.Logging;
using Nomad.Core.Security;
using Nomad.Core.Storage;
using Nomad.Chat.Documents;

namespace Nomad.Chat;

/// <summary>
/// Локальна база знань NOMAD (FAQ / Wiki / довідка / користувацькі TXT, MD):
/// імпорт, зберігання в SQLite, пошук через FTS5 (з резервним LIKE), походження SYSTEM/USER/UNVERIFIED.
/// Вміст документів є даними, а не інструкціями (PromptGuard).
/// </summary>
public sealed class KnowledgeBaseService
{
    private const int MaxChunkChars = 900;
    private const int MaxChunksPerDocument = 4000;

    private static readonly string[] StopWords =
    {
        // Українські службові слова та типові формулювання запитань.
        "як", "що", "шо", "це", "цей", "ця", "ці", "таке", "така", "такий", "такі", "такого", "такої", "такому",
        "в", "у", "на", "з", "із", "зі", "до", "для", "про", "та", "і", "й", "але", "чи", "або", "від", "за", "по",
        "не", "ні", "так", "який", "яка", "яке", "які", "якого", "якої", "якому", "яку", "мені", "мене", "ти", "ви",
        "він", "вона", "воно", "вони", "будь", "ласка", "скажи", "скажіть", "підкажи", "підкажіть", "розкажи",
        "розкажіть", "поясни", "поясніть", "можна", "треба", "потрібно", "потрібен", "потрібна", "потрібні", "є",
        "бути", "чому", "де", "коли", "хто", "скільки", "тобі", "тебе", "свій", "свої", "мій", "мої", "моя", "моє",
        "цього", "цій", "тут", "там", "дуже", "ще", "вже", "зараз", "тільки", "навіть", "знаю", "знаєш", "може",
        "можеш", "можете", "якось", "щось", "хтось", "якийсь", "дай", "покажи", "знайди", "пошукай", "подивись",
        // Російські службові слова.
        "как", "что", "это", "этот", "эта", "эти", "такой", "такая", "такое", "такие", "такого", "с", "со", "из",
        "к", "и", "но", "или", "от", "нет", "да", "какой", "какая", "какое", "какие", "какого", "какую", "мне",
        "меня", "ты", "вы", "он", "она", "оно", "они", "подскажи", "расскажи", "объясни", "поясни", "нужно",
        "надо", "нужен", "нужна", "нужны", "есть", "быть", "почему", "зачем", "где", "когда", "кто", "сколько",
        "тебе", "тебя", "твой", "твои", "твоя", "твоё", "можно", "уже", "ещё", "еще", "очень", "тут", "там",
        "знаю", "знаешь", "может", "можешь", "можете", "покажи", "найди", "поищи", "расскажите", "скажите",
        // Англійські службові слова.
        "what", "is", "are", "the", "an", "of", "to", "in", "on", "for", "and", "or", "how", "do", "does", "can",
        "i", "you", "me", "my", "your", "please", "tell", "about", "with", "this", "that", "it", "be", "why",
        "where", "when", "who", "a", "am", "was", "were", "will", "would", "there", "their", "have", "has",
        "could", "should", "explain", "describe", "show", "find", "search", "know", "want", "need", "some", "any",
        "something", "anything", "give", "kindly", "we", "they", "he", "she", "his", "her", "its", "our", "these",
        "those", "at", "by", "from", "as", "but", "if", "then", "so", "not", "no", "yes"
    };

    private static readonly HashSet<string> StopWordSet = new(StopWords, StringComparer.OrdinalIgnoreCase);

    private static readonly JsonSerializerOptions MetaJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly NomadDatabase _db;
    private readonly NomadPaths _paths;
    private readonly INomadLog _log;
    private readonly ChatConfig _config;
    private readonly PromptGuard _guard = new();

    /// <summary>Події зміни документів для NOMAD EMBEDDING ENGINE (EMBEDDING-01); необов'язкові.</summary>
    public IEmbeddingEvents? EmbeddingEvents { get; set; }

    /// <summary>Семантичний/гібридний пошук (EMBEDDING-01); null — лише FTS5.</summary>
    public IKnowledgeSemanticSearch? SemanticSearch { get; set; }

    public KnowledgeBaseService(NomadDatabase db, NomadPaths paths, INomadLog log, ChatConfig config)
    {
        _db = db;
        _paths = paths;
        _log = log;
        _config = config;
    }

    private void NotifyDocumentChanged(string documentId)
    {
        try { EmbeddingEvents?.KnowledgeDocumentChanged(documentId); }
        catch (Exception ex) { _log.Warn("embedding", $"Не вдалося оновити векторний індекс для документа {documentId}: {ex.Message}"); }
    }

    private void NotifyDocumentDeleted(string documentId)
    {
        try { EmbeddingEvents?.KnowledgeDocumentDeleted(documentId); }
        catch (Exception ex) { _log.Warn("embedding", $"Не вдалося прибрати вектори документа {documentId}: {ex.Message}"); }
    }

    // ---------- built-in seeding ----------

    /// <summary>Ідемпотентно додає/оновлює вбудовані довідкові матеріали (SYSTEM).</summary>
    public void SeedBuiltIn()
    {
        var changed = 0;
        foreach (var doc in BuiltInKnowledge.Documents)
        {
            try
            {
                var checksum = Checksum(doc.Content);
                var existing = GetChecksum(doc.Id);
                if (existing == checksum) continue;
                if (existing is not null) DeleteDocumentInternal(doc.Id);
                InsertDocument(doc.Id, doc.Title, KnowledgeSourceTypes.Builtin, KnowledgeOrigins.System, doc.Language,
                    doc.Content, checksum, "{}", ChunkText(doc.Content), "builtin", 0);
                changed++;
                NotifyDocumentChanged(doc.Id);
            }
            catch (Exception ex)
            {
                _log.Warn("knowledge", $"Не вдалося оновити вбудований документ {doc.Id}: {ex.Message}");
            }
        }
        foreach (var entry in KnowledgePack.Entries)
        {
            try
            {
                var content = KnowledgePack.ReadContent(entry);
                var checksum = Checksum(content);
                var existing = GetChecksum(entry.Id);
                if (existing == checksum) continue;
                if (existing is not null)
                {
                    var current = GetDocument(entry.Id, includeContent: false);
                    if (current?.Origin != KnowledgeOrigins.System)
                    {
                        _log.Warn("knowledge", $"ID {entry.Id} зайнятий користувацьким матеріалом; оновлення пропущено.");
                        continue;
                    }
                    DeleteDocumentInternal(entry.Id);
                }
                InsertDocument(entry.Id, entry.Title, KnowledgeSourceTypes.Builtin, KnowledgeOrigins.System,
                    entry.Language, content, checksum, JsonSerializer.Serialize(entry),
                    entry.Kind == "FAQ" ? new List<(string? Heading, string Content)> { (entry.Title, content) } : ChunkText(content),
                    "knowledge/" + entry.Path);
                changed++;
                NotifyDocumentChanged(entry.Id);
            }
            catch (Exception ex)
            {
                _log.Warn("knowledge", $"Не вдалося завантажити {entry.Id}: {ex.Message}");
            }
        }
        if (changed > 0)
            _log.Info("knowledge", $"Вбудовані матеріали бази знань оновлено: {changed} документ(ів).");
    }

    // ---------- import / documents ----------

    /// <summary>Імпорт тексту з JSON-запиту (лише TXT/MD/без розширення).</summary>
    public ImportDocumentResult Import(string? filename, string? title, string content, string? language, string? origin)
    {
        var safeFilename = string.IsNullOrWhiteSpace(filename) ? "" : PathGuard.SanitizeFileName(filename);
        string format;
        if (safeFilename.Length == 0)
        {
            format = KnowledgeSourceTypes.Text;
        }
        else
        {
            var ext = Path.GetExtension(safeFilename).ToLowerInvariant();
            switch (ext)
            {
                case ".txt": format = KnowledgeSourceTypes.Txt; break;
                case ".md": case ".markdown": format = KnowledgeSourceTypes.Md; break;
                case "": format = KnowledgeSourceTypes.Text; break;
                case ".pdf": case ".docx": case ".rtf":
                    return Fail(NomadErrorCodes.KbUnsupportedFormat,
                        $"Формат '{ext}' потрібно завантажувати файлом (WEB, CLI /import або /api/knowledge/upload), а не текстом JSON.");
                default:
                    return Fail(NomadErrorCodes.KbUnsupportedFormat,
                        $"Формат файлу '{ext}' не підтримується. Дозволено: TXT, MD, PDF, DOCX, RTF.");
            }
        }
        return ImportCore(safeFilename, format, Encoding.UTF8.GetBytes(content ?? ""), title, language, origin,
            safeFilename.Length > 0 ? safeFilename : "text input", originalSize: 0);
    }

    /// <summary>Імпорт файлу документа: TXT, MD, PDF, DOCX, RTF (STANDARD-01 §1).</summary>
    public ImportDocumentResult ImportFile(string? filename, byte[] bytes, string? title, string? language, string? origin,
        string? source = null)
    {
        var safeFilename = string.IsNullOrWhiteSpace(filename) ? "" : PathGuard.SanitizeFileName(filename);
        if (!DocumentFormats.TryDetect(safeFilename, out var format))
        {
            var ext = Path.GetExtension(safeFilename).ToLowerInvariant();
            return Fail(NomadErrorCodes.KbUnsupportedFormat,
                string.IsNullOrEmpty(ext)
                    ? "Не вказано ім'я файлу з розширенням. Дозволено: TXT, MD, PDF, DOCX, RTF."
                    : $"Формат файлу '{ext}' не підтримується. Дозволено: TXT, MD, PDF, DOCX, RTF.");
        }
        return ImportCore(safeFilename, format, bytes ?? Array.Empty<byte>(), title, language, origin,
            safeFilename.Length > 0 ? safeFilename : (string.IsNullOrWhiteSpace(source) ? "file" : source!),
            (bytes ?? Array.Empty<byte>()).Length);
    }

    private ImportDocumentResult ImportCore(string safeFilename, string format, byte[] bytes, string? title,
        string? language, string? origin, string sourceName, long originalSize)
    {
        var isText = format is KnowledgeSourceTypes.Txt or KnowledgeSourceTypes.Md or KnowledgeSourceTypes.Text;

        var normalizedOrigin = string.IsNullOrWhiteSpace(origin) ? KnowledgeOrigins.User : origin.Trim().ToUpperInvariant();
        if (normalizedOrigin == KnowledgeOrigins.System)
            return Fail(NomadErrorCodes.ValidationFailed, "Походження SYSTEM зарезервовано для вбудованих матеріалів NOMAD.");
        if (normalizedOrigin != KnowledgeOrigins.User && normalizedOrigin != KnowledgeOrigins.Unverified)
            return Fail(NomadErrorCodes.ValidationFailed, $"Недопустиме походження '{origin}'. Дозволено USER або UNVERIFIED.");

        if (bytes.Length == 0)
            return Fail(NomadErrorCodes.KbEmptyDocument, "Документ порожній: файл не містить тексту.");

        if (isText && bytes.Length > _config.MaxDocumentBytes)
            return Fail(NomadErrorCodes.KbDocumentTooLarge,
                $"Документ завеликий: {bytes.Length} байт. Максимум для текстових файлів — {_config.MaxDocumentBytes} байт.");
        if (!isText && bytes.Length > _config.MaxUploadBytes)
            return Fail(NomadErrorCodes.KbDocumentTooLarge,
                $"Файл завеликий: {bytes.Length} байт. Максимум — {_config.MaxUploadBytes} байт.");

        ExtractedDocument extracted;
        try
        {
            extracted = DocumentExtractor.Extract(format, bytes, safeFilename, _config.MaxExtractedChars);
        }
        catch (DocumentExtractionException ex)
        {
            return Fail(ex.Code, ex.Message);
        }

        var content = extracted.Text ?? "";
        if (string.IsNullOrWhiteSpace(content))
            return Fail(NomadErrorCodes.KbEmptyDocument, "Документ не містить придатного тексту.");

        // Захист від повторного імпорту: однаковий вміст (SHA-256 вилученого тексту) не створює дублікат.
        var checksum = Checksum(content);
        var duplicate = FindByChecksum(checksum);
        if (duplicate is not null)
        {
            _log.Info("knowledge", $"Повторний імпорт не створено: документ уже є в базі знань ({duplicate.Title}, {duplicate.Origin}, {duplicate.SourceType}).");
            return new ImportDocumentResult
            {
                Success = true,
                Duplicate = true,
                Document = duplicate,
                Message = $"Документ уже є в базі знань: {duplicate.Title} ({duplicate.Origin}, {duplicate.SourceType}) — дублікат не створено.",
                Warnings = duplicate.Warnings
            };
        }

        var safeTitle = (title ?? "").Trim();
        if (safeTitle.Length == 0) safeTitle = (extracted.Title ?? "").Trim();
        if (safeTitle.Length == 0)
            safeTitle = safeFilename.Length > 0 ? Path.GetFileNameWithoutExtension(safeFilename) : "";
        if (safeTitle.Length == 0) safeTitle = FirstHeading(content) ?? "Документ";
        if (safeTitle.Length > 200) safeTitle = safeTitle[..200];

        var lang = ChatLanguages.Normalize(language);
        if (lang == "") lang = LanguageDetector.Detect(content);

        var chunks = ChunkText(content);
        if (chunks.Count == 0)
            return Fail(NomadErrorCodes.KbEmptyDocument, "Документ не містить придатного тексту.");
        if (chunks.Count > MaxChunksPerDocument)
            return Fail(NomadErrorCodes.KbDocumentTooLarge,
                $"Документ занадто великий: {chunks.Count} фрагментів (максимум {MaxChunksPerDocument}).");

        var safety = _guard.Inspect(content);
        var warnings = new List<string>(extracted.Warnings ?? new List<string>());
        if (safety.Suspicious)
            warnings.Add("Документ містить фрагменти, схожі на інструкції (prompt injection); текст збережено як дані й не виконується.");

        var meta = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["filename"] = safeFilename,
            ["format"] = format,
            ["source"] = sourceName,
            ["originalSize"] = originalSize,
            ["pages"] = extracted.Pages > 0 ? extracted.Pages : null,
            ["macros"] = extracted.HasMacros,
            ["truncated"] = extracted.Truncated,
            ["warnings"] = warnings,
            ["promptSignals"] = safety.Signals,
            ["promptSuspicious"] = safety.Suspicious
        }, MetaJson);

        var id = "doc_" + Guid.NewGuid().ToString("N");
        InsertDocument(id, safeTitle, format, normalizedOrigin, lang, content, checksum, meta, chunks, sourceName, originalSize);
        NotifyDocumentChanged(id);

        _log.Info("knowledge", $"Імпортовано документ: {safeTitle} ({normalizedOrigin}, {format}, {content.Length} симв., фрагментів: {chunks.Count}).");
        if (safety.Suspicious)
            _log.Warn("knowledge", $"Документ '{safeTitle}' містить підозрілі інструкції ({string.Join("; ", safety.Signals)}); текст збережено як дані й не виконується.");

        var message = $"Документ додано: {safeTitle} · {normalizedOrigin} · {format} · фрагментів: {chunks.Count}.";
        if (extracted.HasMacros) message += " Макроси не виконувалися.";
        return new ImportDocumentResult
        {
            Success = true,
            Document = GetDocument(id, includeContent: false),
            Message = message,
            Warnings = warnings
        };
    }

    /// <summary>Пакетний імпорт: помилка одного файлу не перериває імпорт інших.</summary>
    public BatchImportResult ImportBatch(IReadOnlyList<(string Filename, byte[] Content)> files, string? language,
        string? origin, string? source = null)
    {
        var items = new List<BatchImportItem>();
        int imported = 0, duplicates = 0, failed = 0;
        foreach (var (filename, content) in files)
        {
            try
            {
                var result = ImportFile(filename, content, null, language, origin, source);
                if (!result.Success)
                {
                    failed++;
                    items.Add(new BatchImportItem
                    {
                        Filename = filename, Success = false, Message = result.Message, ErrorCode = result.ErrorCode
                    });
                    continue;
                }
                if (result.Duplicate) duplicates++; else imported++;
                items.Add(new BatchImportItem
                {
                    Filename = filename, Success = true, Duplicate = result.Duplicate,
                    DocumentId = result.Document?.Id, Title = result.Document?.Title,
                    Format = result.Document?.SourceType, Message = result.Message, Warnings = result.Warnings
                });
            }
            catch (Exception ex)
            {
                failed++;
                _log.Warn("knowledge", $"Помилка імпорту файлу '{filename}': {ex.Message}");
                items.Add(new BatchImportItem
                {
                    Filename = filename, Success = false, Message = $"Не вдалося імпортувати файл: {ex.Message}",
                    ErrorCode = NomadErrorCodes.InternalError
                });
            }
        }
        return new BatchImportResult
        {
            Total = files.Count, Imported = imported, Duplicates = duplicates, Failed = failed,
            Results = items,
            Message = $"Імпорт завершено: додано {imported}, дублікатів {duplicates}, помилок {failed} із {files.Count}."
        };
    }

    public IReadOnlyList<KnowledgeDocument> ListDocuments(string? origin = null, string? sourceType = null)
    {
        var where = new List<string>();
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        if (!string.IsNullOrWhiteSpace(origin))
        {
            where.Add("d.origin = $origin");
            cmd.Parameters.AddWithValue("$origin", origin.Trim().ToUpperInvariant());
        }
        if (!string.IsNullOrWhiteSpace(sourceType))
        {
            where.Add("d.source_type = $type");
            cmd.Parameters.AddWithValue("$type", sourceType.Trim().ToLowerInvariant());
        }
        var whereSql = where.Count > 0 ? "WHERE " + string.Join(" AND ", where) : "";
        cmd.CommandText = $"""
            SELECT d.id, d.title, d.source_type, d.origin, d.language, d.imported_at, d.updated_at,
                   d.size_bytes, d.char_count, d.checksum, d.status,
                   (SELECT COUNT(*) FROM kb_chunks c WHERE c.document_id = d.id) AS chunk_count,
                   d.source_name, d.original_size, d.meta
            FROM kb_documents d
            {whereSql}
            ORDER BY d.imported_at DESC, d.rowid DESC;
            """;
        var list = new List<KnowledgeDocument>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            list.Add(ReadDocument(reader));
        return list;
    }

    public KnowledgeDocument? GetDocument(string id, bool includeContent = true)
    {
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = """
            SELECT d.id, d.title, d.source_type, d.origin, d.language, d.imported_at, d.updated_at,
                   d.size_bytes, d.char_count, d.checksum, d.status,
                   (SELECT COUNT(*) FROM kb_chunks c WHERE c.document_id = d.id) AS chunk_count,
                   d.source_name, d.original_size, d.meta
            FROM kb_documents d WHERE d.id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", id);
        KnowledgeDocument doc;
        using (var reader = cmd.ExecuteReader())
        {
            if (!reader.Read()) return null;
            doc = ReadDocument(reader);
        }
        if (!includeContent) return doc;

        var sb = new StringBuilder();
        using (var chunks = cn.CreateCommand())
        {
            chunks.CommandText = "SELECT content FROM kb_chunks WHERE document_id = $id ORDER BY chunk_index ASC;";
            chunks.Parameters.AddWithValue("$id", id);
            using var cr = chunks.ExecuteReader();
            while (cr.Read())
            {
                if (sb.Length > 0) sb.Append("\n\n");
                sb.Append(cr.GetString(0));
            }
        }
        return new KnowledgeDocument
        {
            Id = doc.Id, Title = doc.Title, SourceType = doc.SourceType, Origin = doc.Origin, Language = doc.Language,
            ImportedAt = doc.ImportedAt, UpdatedAt = doc.UpdatedAt, SizeBytes = doc.SizeBytes,
            OriginalSizeBytes = doc.OriginalSizeBytes, SourceName = doc.SourceName, CharCount = doc.CharCount,
            ChunkCount = doc.ChunkCount, Checksum = doc.Checksum, Status = doc.Status, PageCount = doc.PageCount,
            PromptSuspicious = doc.PromptSuspicious, Warnings = doc.Warnings, Content = sb.ToString()
        };
    }

    private static KnowledgeDocument ReadDocument(SqliteDataReader reader)
    {
        var meta = reader.IsDBNull(14) ? "{}" : reader.GetString(14);
        var (pages, suspicious, warnings) = ParseMeta(meta);
        return new KnowledgeDocument
        {
            Id = reader.GetString(0), Title = reader.GetString(1), SourceType = reader.GetString(2),
            Origin = reader.GetString(3), Language = reader.IsDBNull(4) ? null : reader.GetString(4),
            ImportedAt = reader.GetString(5), UpdatedAt = reader.GetString(6),
            SizeBytes = reader.GetInt64(7), CharCount = reader.GetInt32(8), Checksum = reader.GetString(9),
            Status = reader.GetString(10), ChunkCount = reader.GetInt32(11),
            SourceName = reader.IsDBNull(12) ? "" : reader.GetString(12),
            OriginalSizeBytes = reader.IsDBNull(13) ? 0 : reader.GetInt64(13),
            PageCount = pages, PromptSuspicious = suspicious, Warnings = warnings
        };
    }

    private static (int? Pages, bool Suspicious, IReadOnlyList<string> Warnings) ParseMeta(string metaJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(metaJson) ? "{}" : metaJson);
            var root = doc.RootElement;
            int? pages = null;
            if (root.TryGetProperty("pages", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var pv))
                pages = pv;
            var suspicious = root.TryGetProperty("promptSuspicious", out var s) && s.ValueKind == JsonValueKind.True;
            var warnings = new List<string>();
            if (root.TryGetProperty("warnings", out var w) && w.ValueKind == JsonValueKind.Array)
                foreach (var item in w.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                        warnings.Add(item.GetString()!);
            return (pages, suspicious, warnings);
        }
        catch
        {
            return (null, false, Array.Empty<string>());
        }
    }

    /// <summary>Оновлення назви та/або тексту документа з переіндексацією (STANDARD-01 §2).</summary>
    public ImportDocumentResult UpdateDocument(string id, string? title, string? content, string? language)
    {
        var existing = GetDocument(id, includeContent: true);
        if (existing is null)
            return Fail(NomadErrorCodes.KbDocumentNotFound, $"Документ бази знань не знайдено: {id}.");
        if (existing.Origin == KnowledgeOrigins.System)
            return Fail(NomadErrorCodes.ValidationFailed, "Вбудовані системні документи не редагуються.");

        var newTitle = string.IsNullOrWhiteSpace(title) ? existing.Title : title.Trim();
        if (newTitle.Length > 200) newTitle = newTitle[..200];
        var newContent = content ?? existing.Content ?? "";
        if (string.IsNullOrWhiteSpace(newContent))
            return Fail(NomadErrorCodes.KbEmptyDocument, "Документ не може бути порожнім.");
        if (newContent.Length > _config.MaxExtractedChars)
            return Fail(NomadErrorCodes.KbDocumentTooLarge,
                $"Текст завеликий: {newContent.Length} символів (максимум {_config.MaxExtractedChars}).");

        var contentChanged = !string.Equals(newContent, existing.Content ?? "", StringComparison.Ordinal);
        var checksum = contentChanged ? Checksum(newContent) : existing.Checksum;
        if (contentChanged)
        {
            var other = FindByChecksum(checksum);
            if (other is not null && other.Id != id)
                return Fail(NomadErrorCodes.ValidationFailed,
                    $"Інший документ уже має такий самий вміст: {other.Title} ({other.Id}).");
        }

        var lang = ChatLanguages.Normalize(language);
        if (lang == "") lang = contentChanged ? LanguageDetector.Detect(newContent) : (existing.Language ?? "");
        if (lang == "") lang = LanguageDetector.Detect(newContent);

        var now = ChatStore.Now();
        List<(string? Heading, string Content)> chunks = contentChanged ? ChunkText(newContent) : new List<(string?, string)>();
        if (contentChanged && chunks.Count == 0)
            return Fail(NomadErrorCodes.KbEmptyDocument, "Документ не містить придатного тексту.");
        if (contentChanged && chunks.Count > MaxChunksPerDocument)
            return Fail(NomadErrorCodes.KbDocumentTooLarge,
                $"Документ занадто великий: {chunks.Count} фрагментів (максимум {MaxChunksPerDocument}).");

        var safety = contentChanged ? _guard.Inspect(newContent) : null;
        var meta = BuildUpdatedMeta(existing, safety, newContent);

        using var cn = _db.OpenConnection();
        using var tx = cn.BeginTransaction();
        if (contentChanged)
        {
            using (var fts = cn.CreateCommand())
            {
                fts.Transaction = tx;
                fts.CommandText = "DELETE FROM kb_fts WHERE rowid IN (SELECT id FROM kb_chunks WHERE document_id = $id);";
                fts.Parameters.AddWithValue("$id", id);
                fts.ExecuteNonQuery();
            }
            using (var delChunks = cn.CreateCommand())
            {
                delChunks.Transaction = tx;
                delChunks.CommandText = "DELETE FROM kb_chunks WHERE document_id = $id;";
                delChunks.Parameters.AddWithValue("$id", id);
                delChunks.ExecuteNonQuery();
            }
            using (var upd = cn.CreateCommand())
            {
                upd.Transaction = tx;
                upd.CommandText = """
                    UPDATE kb_documents
                    SET title = $title, language = $lang, updated_at = $now, size_bytes = $bytes, char_count = $chars,
                        checksum = $checksum, meta = $meta
                    WHERE id = $id;
                    """;
                upd.Parameters.AddWithValue("$title", newTitle);
                upd.Parameters.AddWithValue("$lang", lang);
                upd.Parameters.AddWithValue("$now", now);
                upd.Parameters.AddWithValue("$bytes", Encoding.UTF8.GetByteCount(newContent));
                upd.Parameters.AddWithValue("$chars", newContent.Length);
                upd.Parameters.AddWithValue("$checksum", checksum);
                upd.Parameters.AddWithValue("$meta", meta);
                upd.Parameters.AddWithValue("$id", id);
                upd.ExecuteNonQuery();
            }
            InsertChunks(cn, tx, id, newTitle, chunks);
        }
        else
        {
            using (var upd = cn.CreateCommand())
            {
                upd.Transaction = tx;
                upd.CommandText = "UPDATE kb_documents SET title = $title, updated_at = $now, meta = $meta WHERE id = $id;";
                upd.Parameters.AddWithValue("$title", newTitle);
                upd.Parameters.AddWithValue("$now", now);
                upd.Parameters.AddWithValue("$meta", meta);
                upd.Parameters.AddWithValue("$id", id);
                upd.ExecuteNonQuery();
            }
            using (var fts = cn.CreateCommand())
            {
                fts.Transaction = tx;
                fts.CommandText = "UPDATE kb_fts SET title = $title WHERE rowid IN (SELECT id FROM kb_chunks WHERE document_id = $id);";
                fts.Parameters.AddWithValue("$title", newTitle);
                fts.Parameters.AddWithValue("$id", id);
                fts.ExecuteNonQuery();
            }
        }
        tx.Commit();
        NotifyDocumentChanged(id);

        _log.Info("knowledge", $"Документ бази знань оновлено: {id} ({newTitle}; текст змінено: {(contentChanged ? "так" : "ні")}).");
        return new ImportDocumentResult
        {
            Success = true,
            Document = GetDocument(id, includeContent: false),
            Message = contentChanged
                ? $"Документ оновлено й переіндексовано: {newTitle}."
                : $"Документ оновлено: {newTitle}."
        };
    }

    private static string BuildUpdatedMeta(KnowledgeDocument existing, PromptSafety? safety, string content)
    {
        Dictionary<string, object?> meta = new();
        meta["filename"] = existing.SourceName;
        meta["format"] = existing.SourceType;
        meta["source"] = existing.SourceName;
        meta["originalSize"] = existing.OriginalSizeBytes;
        meta["pages"] = existing.PageCount;
        var warnings = new List<string>();
        if (safety is not null)
        {
            if (safety.Suspicious)
                warnings.Add("Документ містить фрагменти, схожі на інструкції (prompt injection); текст збережено як дані й не виконується.");
            meta["promptSignals"] = safety.Signals;
            meta["promptSuspicious"] = safety.Suspicious;
        }
        else
        {
            meta["promptSuspicious"] = existing.PromptSuspicious;
        }
        meta["warnings"] = warnings;
        return JsonSerializer.Serialize(meta, MetaJson);
    }

    public bool DeleteDocument(string id)
    {
        if (DeleteDocumentInternal(id))
        {
            _log.Info("knowledge", $"Документ бази знань видалено: {id}.");
            return true;
        }
        return false;
    }

    // ---------- search ----------

    /// <summary>
    /// Пошук у базі знань. Режим (EMBEDDING-01 §7): FTS_ONLY | SEMANTIC_ONLY | HYBRID | AUTO
    /// (AUTO = HYBRID, якщо embedding-провайдер і сумісний індекс доступні, інакше FTS_ONLY).
    /// За будь-якого збою семантичного каналу пошук повертається до FTS5; довіра до джерел не змінюється.
    /// </summary>
    public SearchResponse Search(string? query, int limit = 5, string? language = "uk", SearchOptions? options = null)
    {
        var lang = ChatLanguages.IsSupported(language) ? language! : ChatLanguages.Ukrainian;
        var q = (query ?? "").Trim();
        limit = Math.Clamp(limit, 1, 20);
        var origin = NormalizeOriginFilter(options?.Origin);
        var sourceType = NormalizeTypeFilter(options?.SourceType);
        var titleOnly = options?.TitleOnly ?? false;

        string? requested = null;
        if (!string.IsNullOrWhiteSpace(options?.Mode))
        {
            requested = EmbeddingModes.Normalize(options.Mode)
                        ?? throw NomadException.Create(NomadErrorCodes.EmbeddingInvalidMode, ErrorCategory.Validation,
                            $"Невідомий режим пошуку «{options.Mode}». Дозволено: {string.Join(", ", EmbeddingModes.All)}.", ErrorSeverity.Low, true);
        }

        if (q.Length == 0)
            return EmptyResponse(q, lang, origin, sourceType, titleOnly);

        var semantic = SemanticSearch;
        var mode = requested ?? EmbeddingModes.Auto;
        var effective = mode == EmbeddingModes.Auto
            ? (semantic is null ? EmbeddingModes.FtsOnly : semantic.ResolveSearchMode())
            : mode;

        // titleOnly — можливість FTS5 (пошук за назвою); для неї семантичний канал не застосовується.
        var titleOnlyFallback = titleOnly && effective != EmbeddingModes.FtsOnly;
        if (titleOnlyFallback) effective = EmbeddingModes.FtsOnly;

        if (effective == EmbeddingModes.FtsOnly)
        {
            var fts = SearchFtsCore(q, limit, lang, origin, sourceType, titleOnly);
            return titleOnlyFallback
                ? WithMode(fts, EmbeddingModes.FtsOnly, "titleOnly застосовується лише до повнотекстового пошуку FTS5; використано FTS5.")
                : fts;
        }

        var normOptions = new SearchOptions { Origin = origin, SourceType = sourceType, TitleOnly = titleOnly };
        if (semantic is null)
        {
            if (effective == EmbeddingModes.Hybrid)
                return WithMode(SearchFtsCore(q, limit, lang, origin, sourceType, titleOnly), EmbeddingModes.FtsOnly,
                    "Семантичний пошук недоступний: NOMAD EMBEDDING ENGINE не підключено; використано FTS5.");
            var msg = "Семантичний пошук недоступний: NOMAD EMBEDDING ENGINE не підключено. Використайте режим FTS_ONLY.";
            return EmptyResponse(q, lang, origin, sourceType, titleOnly, EmbeddingModes.SemanticOnly, msg, msg);
        }

        if (effective == EmbeddingModes.SemanticOnly)
        {
            try
            {
                var hits = semantic.SearchKnowledgeAsync(q, limit, normOptions, CancellationToken.None).GetAwaiter().GetResult();
                return BuildResponse(q, hits, lang, origin, sourceType, titleOnly, EmbeddingModes.SemanticOnly, null);
            }
            catch (NomadException ex)
            {
                _log.Warn("knowledge", $"Семантичний пошук недоступний [{ex.Error.Code}]: {ex.Error.Message}");
                return EmptyResponse(q, lang, origin, sourceType, titleOnly, EmbeddingModes.SemanticOnly, ex.Error.Message, ex.Error.Message);
            }
            catch (Exception ex)
            {
                _log.Warn("knowledge", $"Семантичний пошук недоступний: {ex.Message}");
                return EmptyResponse(q, lang, origin, sourceType, titleOnly, EmbeddingModes.SemanticOnly, ex.Message, ex.Message);
            }
        }

        // HYBRID: FTS5 + семантичний пошук + RRF-злиття без дублікатів; за збою — відкат на FTS5.
        var ftsResponse = SearchFtsCore(q, Math.Min(20, limit * 3), lang, origin, sourceType, titleOnly);
        IReadOnlyList<SearchHit> semanticHits;
        try
        {
            semanticHits = semantic.SearchKnowledgeAsync(q, Math.Min(20, limit * 2), normOptions, CancellationToken.None).GetAwaiter().GetResult();
        }
        catch (NomadException ex)
        {
            _log.Warn("knowledge", $"Семантичний канал недоступний, відкат на FTS5 [{ex.Error.Code}]: {ex.Error.Message}");
            return WithMode(SearchFtsCore(q, limit, lang, origin, sourceType, titleOnly), EmbeddingModes.FtsOnly,
                $"Семантичний пошук недоступний ({ex.Error.Message}); використано FTS5.");
        }
        catch (Exception ex)
        {
            _log.Warn("knowledge", $"Семантичний канал недоступний, відкат на FTS5: {ex.Message}");
            return WithMode(SearchFtsCore(q, limit, lang, origin, sourceType, titleOnly), EmbeddingModes.FtsOnly,
                $"Семантичний пошук недоступний ({ex.Message}); використано FTS5.");
        }
        var fused = HybridRanker.FuseKnowledge(ftsResponse.Results, semanticHits, semantic.Fusion, limit);
        return BuildResponse(q, fused, lang, origin, sourceType, titleOnly, EmbeddingModes.Hybrid, null);
    }

    /// <summary>Лише повнотекстовий пошук FTS5 (без семантичного каналу) — для уніфікованого гібридного пошуку.</summary>
    public SearchResponse SearchFtsOnly(string? query, int limit = 5, string? language = "uk", SearchOptions? options = null)
    {
        var lang = ChatLanguages.IsSupported(language) ? language! : ChatLanguages.Ukrainian;
        var q = (query ?? "").Trim();
        limit = Math.Clamp(limit, 1, 20);
        var origin = NormalizeOriginFilter(options?.Origin);
        var sourceType = NormalizeTypeFilter(options?.SourceType);
        var titleOnly = options?.TitleOnly ?? false;
        if (q.Length == 0) return EmptyResponse(q, lang, origin, sourceType, titleOnly);
        return SearchFtsCore(q, limit, lang, origin, sourceType, titleOnly);
    }

    private SearchResponse SearchFtsCore(string q, int limit, string lang, string? origin, string? sourceType, bool titleOnly)
    {
        var exact = KnowledgePack.FindQuestion(q, titleOnly);
        if (exact is not null && (origin is null || origin == KnowledgeOrigins.System) &&
            (sourceType is null || sourceType == KnowledgeSourceTypes.Builtin))
        {
            var doc = GetDocument(exact.Id, includeContent: true);
            if (doc?.Origin == KnowledgeOrigins.System && doc.Content is not null)
            {
                var hit = new SearchHit
                {
                    DocumentId = doc.Id, Title = doc.Title, Origin = doc.Origin, SourceType = doc.SourceType,
                    Language = doc.Language, ImportedAt = doc.ImportedAt, SourceName = doc.SourceName,
                    Snippet = exact.Kind == "FAQ" ? KnowledgePack.FaqAnswer(doc.Content) : BuildSnippet(doc.Content, new[] { q }),
                    Score = 1000, SearchType = "exact"
                };
                return BuildResponse(q, new[] { hit }, lang, origin, sourceType, titleOnly, EmbeddingModes.FtsOnly, null);
            }
        }
        var parsed = ParseQuery(q);
        if (parsed.Count == 0)
            return EmptyResponse(q, lang, origin, sourceType, titleOnly);

        var terms = BuildScoringTerms(parsed);
        if (terms.Count == 0)
            return EmptyResponse(q, lang, origin, sourceType, titleOnly);

        List<RawHit> candidates;
        var channel = "fts_and";
        if (titleOnly)
        {
            channel = "title";
            candidates = FetchTitle(parsed, limit * 4, origin, sourceType);
        }
        else
        {
            try
            {
                candidates = FetchFts(parsed, "AND", limit * 4, origin, sourceType);
                if (candidates.Count == 0)
                {
                    channel = "fts_or";
                    candidates = FetchFts(parsed, "OR", limit * 4, origin, sourceType);
                }
            }
            catch (Exception ex)
            {
                _log.Debug("knowledge", $"FTS5-пошук недоступний ({ex.Message}); використано резервний LIKE-пошук.");
                candidates = new List<RawHit>();
                channel = "like";
            }

            if (candidates.Count == 0)
            {
                channel = "like";
                candidates = FetchLike(parsed, limit * 8, origin, sourceType);
            }
        }

        var hits = Rerank(candidates, terms, channel, limit);
        return BuildResponse(q, hits, lang, origin, sourceType, titleOnly, EmbeddingModes.FtsOnly, null);
    }

    private static SearchResponse BuildResponse(string q, IReadOnlyList<SearchHit> hits, string lang, string? origin,
        string? sourceType, bool titleOnly, string mode, string? notice)
    {
        var response = new SearchResponse
        {
            Query = q, Count = hits.Count, Results = hits, MessageLanguage = lang,
            OriginFilter = origin, TypeFilter = sourceType, TitleOnly = titleOnly, SearchMode = mode, Notice = notice
        };
        return new SearchResponse
        {
            Query = q, Count = hits.Count, Results = hits, Message = ChatTexts.SearchText(response, lang), MessageLanguage = lang,
            OriginFilter = origin, TypeFilter = sourceType, TitleOnly = titleOnly, SearchMode = mode, Notice = notice
        };
    }

    private static SearchResponse WithMode(SearchResponse r, string mode, string? notice) => new()
    {
        Query = r.Query, Count = r.Count, Results = r.Results, Message = r.Message, MessageLanguage = r.MessageLanguage,
        OriginFilter = r.OriginFilter, TypeFilter = r.TypeFilter, TitleOnly = r.TitleOnly, SearchMode = mode, Notice = notice
    };

    private static string? NormalizeOriginFilter(string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin)) return null;
        var value = origin.Trim().ToUpperInvariant();
        if (value is "ALL" or "*") return null;
        if (!KnowledgeOrigins.All.Contains(value))
            throw NomadException.Create(NomadErrorCodes.ValidationFailed, ErrorCategory.Validation,
                $"origin: дозволено {string.Join("/", KnowledgeOrigins.All)} (отримано '{origin}').", ErrorSeverity.Low, true);
        return value;
    }

    private static string? NormalizeTypeFilter(string? sourceType)
    {
        if (string.IsNullOrWhiteSpace(sourceType)) return null;
        var value = sourceType.Trim().ToLowerInvariant();
        if (value is "all" or "*") return null;
        if (!KnowledgeSourceTypes.All.Contains(value))
            throw NomadException.Create(NomadErrorCodes.ValidationFailed, ErrorCategory.Validation,
                $"type: дозволено {string.Join("/", KnowledgeSourceTypes.All)} (отримано '{sourceType}').", ErrorSeverity.Low, true);
        return value;
    }

    private SearchResponse EmptyResponse(string query, string lang, string? origin, string? sourceType, bool titleOnly,
        string mode = EmbeddingModes.FtsOnly, string? notice = null, string? message = null)
    {
        var response = new SearchResponse
        {
            Query = query, Count = 0, MessageLanguage = lang,
            OriginFilter = origin, TypeFilter = sourceType, TitleOnly = titleOnly, SearchMode = mode, Notice = notice
        };
        return new SearchResponse
        {
            Query = query, Count = 0, Message = message ?? ChatTexts.SearchText(response, lang), MessageLanguage = lang,
            OriginFilter = origin, TypeFilter = sourceType, TitleOnly = titleOnly, SearchMode = mode, Notice = notice
        };
    }

    private sealed record QueryTerm(string Text, bool Phrase);

    private sealed record ScoringTerm(string Text, bool Phrase);

    private sealed record RawHit(
        string DocumentId, int ChunkIndex, string? Heading, string Content, string Title,
        string SourceType, string Origin, string? Language, string ImportedAt, string SourceName, double BaseScore);

    private static List<QueryTerm> ParseQuery(string query)
    {
        var folded = query.Replace('’', '\'');
        var result = new List<QueryTerm>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string text, bool phrase)
        {
            var t = text.Trim().Trim('\'', '-', '_');
            if (t.Length < 2) return;
            if (seen.Add((phrase ? "p:" : "w:") + t)) result.Add(new QueryTerm(t, phrase));
        }

        var i = 0;
        while (i < folded.Length)
        {
            var c = folded[i];
            if (c == '"')
            {
                var end = folded.IndexOf('"', i + 1);
                if (end > i + 1)
                {
                    var phrase = folded.Substring(i + 1, end - i - 1).Trim();
                    Add(phrase, true);
                    i = end + 1;
                    continue;
                }
                i++;
                continue;
            }
            if (char.IsLetterOrDigit(c) || c is '\'' or '-' or '_')
            {
                var start = i;
                while (i < folded.Length && (char.IsLetterOrDigit(folded[i]) || folded[i] is '\'' or '-' or '_')) i++;
                Add(folded.Substring(start, i - start), false);
                continue;
            }
            i++;
        }

        // Відкидаємо стоп-слова, якщо лишається хоч один значущий термін.
        var meaningful = result.Where(t => t.Phrase || !StopWordSet.Contains(t.Text)).ToList();
        return meaningful.Count > 0 ? meaningful : result;
    }

    private static string FtsQuote(string text) => "\"" + text.Replace("\"", "\"\"") + "\"";

    private static string BuildFtsQuery(List<QueryTerm> terms, string join)
    {
        var parts = terms.Select(t => t.Phrase
            ? FtsQuote(t.Text)
            : FtsQuote(t.Text) + (t.Text.Length >= 3 ? "*" : ""));
        return string.Join(" " + join + " ", parts);
    }

    private List<RawHit> FetchFts(List<QueryTerm> terms, string join, int fetchLimit, string? origin, string? sourceType)
    {
        var match = BuildFtsQuery(terms, join);
        var hits = new List<RawHit>();
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        var filters = "";
        if (origin is not null)
        {
            filters += " AND d.origin = $origin";
            cmd.Parameters.AddWithValue("$origin", origin);
        }
        if (sourceType is not null)
        {
            filters += " AND d.source_type = $type";
            cmd.Parameters.AddWithValue("$type", sourceType);
        }
        cmd.CommandText = $"""
            SELECT c.document_id, c.chunk_index, c.heading, c.content,
                   d.title, d.source_type, d.origin, d.language, d.imported_at, d.source_name,
                   bm25(kb_fts) AS rank
            FROM kb_fts
            JOIN kb_chunks c ON c.id = kb_fts.rowid
            JOIN kb_documents d ON d.id = c.document_id
            WHERE kb_fts MATCH $q{filters}
            ORDER BY rank ASC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$q", match);
        cmd.Parameters.AddWithValue("$limit", fetchLimit);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            hits.Add(new RawHit(
                reader.GetString(0), reader.GetInt32(1), reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7), reader.GetString(8), reader.GetString(9),
                Math.Max(0, -reader.GetDouble(10))));
        }
        return hits;
    }

    private List<RawHit> FetchLike(List<QueryTerm> terms, int fetchLimit, string? origin, string? sourceType)
    {
        var words = terms.SelectMany(t => t.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Where(w => w.Length >= 2)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .ToList();
        if (words.Count == 0) return new List<RawHit>();

        var hits = new List<RawHit>();
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        var likes = new List<string>();
        for (var i = 0; i < words.Count; i++)
        {
            var p = "$w" + i;
            likes.Add($"lower(c.content) LIKE {p} ESCAPE '\\' OR lower(d.title) LIKE {p} ESCAPE '\\'");
            cmd.Parameters.AddWithValue(p, "%" + EscapeLike(FoldForMatch(words[i])) + "%");
        }
        var filters = "";
        if (origin is not null)
        {
            filters += " AND d.origin = $origin";
            cmd.Parameters.AddWithValue("$origin", origin);
        }
        if (sourceType is not null)
        {
            filters += " AND d.source_type = $type";
            cmd.Parameters.AddWithValue("$type", sourceType);
        }
        cmd.CommandText = $"""
            SELECT c.document_id, c.chunk_index, c.heading, c.content,
                   d.title, d.source_type, d.origin, d.language, d.imported_at, d.source_name
            FROM kb_chunks c JOIN kb_documents d ON d.id = c.document_id
            WHERE ({string.Join(" OR ", likes)}){filters}
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", fetchLimit);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            hits.Add(new RawHit(
                reader.GetString(0), reader.GetInt32(1), reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7), reader.GetString(8), reader.GetString(9), 0));
        }
        return hits;
    }

    /// <summary>Пошук лише за назвою документа (без урахування вмісту).</summary>
    private List<RawHit> FetchTitle(List<QueryTerm> parsed, int fetchLimit, string? origin, string? sourceType)
    {
        var phrases = new List<string>();
        foreach (var term in parsed)
        {
            var folded = FoldForMatch(term.Text);
            if (folded.Length < 2) continue;
            if (!phrases.Contains(folded)) phrases.Add(folded);
        }
        if (phrases.Count == 0) return new List<RawHit>();

        var hits = new List<RawHit>();
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        var filters = "";
        if (origin is not null)
        {
            filters += " AND d.origin = $origin";
            cmd.Parameters.AddWithValue("$origin", origin);
        }
        if (sourceType is not null)
        {
            filters += " AND d.source_type = $type";
            cmd.Parameters.AddWithValue("$type", sourceType);
        }
        // Порівняння назв виконується у C# (char.ToLowerInvariant), бо вбудована SQLite lower()/LIKE
        // не враховує регістр кирилиці; документів у БЗ небагато, тож повний перегляд дешевий.
        cmd.CommandText = $"""
            SELECT d.id, d.title, d.source_type, d.origin, d.language, d.imported_at, d.source_name,
                   COALESCE((SELECT c.content FROM kb_chunks c WHERE c.document_id = d.id ORDER BY c.chunk_index LIMIT 1), '')
            FROM kb_documents d
            WHERE 1 = 1{filters}
            ORDER BY d.imported_at DESC, d.rowid DESC;
            """;
        using var reader = cmd.ExecuteReader();
        while (reader.Read() && hits.Count < fetchLimit)
        {
            var title = reader.GetString(1);
            var foldedTitle = FoldForMatch(title);
            if (!phrases.All(p => foldedTitle.Contains(p, StringComparison.Ordinal))) continue;
            hits.Add(new RawHit(
                reader.GetString(0), 0, null, reader.GetString(7), title, reader.GetString(2), reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetString(5), reader.GetString(6), 1.0));
        }
        return hits;
    }

    /// <summary>Терміни для ранжування: фраза цілком + значущі слова (без стоп-слів, якщо є значущі).</summary>
    private static List<ScoringTerm> BuildScoringTerms(List<QueryTerm> parsed)
    {
        var result = new List<ScoringTerm>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string text, bool phrase)
        {
            var t = FoldForMatch(text);
            if (t.Length < 2) return;
            if (phrase)
            {
                if (seen.Add("p:" + t)) result.Add(new ScoringTerm(t, true));
                return;
            }
            foreach (var w in t.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                if (w.Length >= 2 && seen.Add("w:" + w)) result.Add(new ScoringTerm(w, false));
        }

        var wordList = new List<string>();
        foreach (var term in parsed)
        {
            if (term.Phrase)
            {
                Add(term.Text, true);
                wordList.AddRange(term.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            }
            else
            {
                wordList.Add(term.Text);
            }
        }

        var meaningful = wordList.Select(FoldForMatch)
            .Where(w => w.Length >= 2 && !StopWordSet.Contains(w))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (meaningful.Count == 0)
            meaningful = wordList.Select(FoldForMatch).Where(w => w.Length >= 2)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var w in meaningful) Add(w, false);
        return result;
    }

    /// <summary>Нижній регістр, уніфікований апостроф і одинарні пробіли для порівняння тексту.</summary>
    private static string FoldForMatch(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var sb = new StringBuilder(value.Length);
        var pendingSpace = false;
        foreach (var raw in value)
        {
            var ch = raw == '’' ? '\'' : char.ToLowerInvariant(raw);
            if (char.IsWhiteSpace(ch))
            {
                pendingSpace = sb.Length > 0;
                continue;
            }
            if (pendingSpace) { sb.Append(' '); pendingSpace = false; }
            sb.Append(ch);
        }
        return sb.ToString();
    }

    private static string FoldPreservingLength(string text)
    {
        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
            chars[i] = chars[i] == '’' ? '\'' : char.ToLowerInvariant(chars[i]);
        return new string(chars);
    }

    /// <summary>Вага збігу терміна у тексті: 1 — ціле слово, 0.65 — початок довшого слова (для термінів від 4 літер).</summary>
    private static double MatchWeight(string foldedText, string term)
    {
        if (foldedText.Length == 0 || term.Length == 0) return 0;
        double best = 0;
        var scan = 0;
        while (scan <= foldedText.Length - term.Length)
        {
            var idx = foldedText.IndexOf(term, scan, StringComparison.Ordinal);
            if (idx < 0) break;
            var leftOk = idx == 0 || !char.IsLetterOrDigit(foldedText[idx - 1]);
            if (leftOk)
            {
                var end = idx + term.Length;
                var rightOk = end >= foldedText.Length || !char.IsLetterOrDigit(foldedText[end]);
                if (rightOk) return 1.0;
                if (term.Length >= 4) best = Math.Max(best, 0.65);
            }
            scan = idx + 1;
        }
        return best;
    }

    private static int CountTermStarts(string foldedText, string term)
    {
        if (foldedText.Length == 0 || term.Length == 0) return 0;
        var count = 0;
        var scan = 0;
        while (scan <= foldedText.Length - term.Length)
        {
            var idx = foldedText.IndexOf(term, scan, StringComparison.Ordinal);
            if (idx < 0) break;
            if (idx == 0 || !char.IsLetterOrDigit(foldedText[idx - 1])) count++;
            scan = idx + Math.Max(1, term.Length);
        }
        return count;
    }

    /// <summary>
    /// Переранжування кандидатів: покриття термінів, точна фраза, назва документа, заголовок,
    /// щільність згадок і невеликий бонус bm25. Для OR/LIKE відсікає випадкові однослівні збіги.
    /// </summary>
    private static List<SearchHit> Rerank(List<RawHit> candidates, List<ScoringTerm> terms, string channel, int limit)
    {
        var wordTerms = terms.Where(t => !t.Phrase).Select(t => t.Text)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var phraseTerms = terms.Where(t => t.Phrase).Select(t => t.Text)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var snippetTerms = terms.Select(t => t.Text).ToList();
        var strict = channel is "fts_or" or "like" or "title";
        var minCoverage = wordTerms.Count == 0 ? 1.0 : wordTerms.Count <= 2 ? 0.75 : 0.6;

        var scored = new List<(SearchHit Hit, double Score)>();
        foreach (var raw in candidates)
        {
            var content = FoldForMatch(raw.Content);
            var title = FoldForMatch(raw.Title);
            var heading = FoldForMatch(raw.Heading ?? "");

            double weightSum = 0, density = 0, titleHits = 0, headingHits = 0;
            var anyExact = false;
            foreach (var w in wordTerms)
            {
                var wc = MatchWeight(content, w);
                var wt = MatchWeight(title, w);
                var wh = MatchWeight(heading, w);
                var best = Math.Max(wc, Math.Max(wt, wh));
                if (best >= 1.0) anyExact = true;
                weightSum += best;
                density += Math.Min(3, CountTermStarts(content, w)) * 1.2;
                if (wt > 0) titleHits += wt;
                if (wh > 0) headingHits += wh;
            }
            var wordCoverage = wordTerms.Count == 0 ? 1.0 : weightSum / wordTerms.Count;

            var phraseHits = 0;
            foreach (var p in phraseTerms)
            {
                var inContent = content.Contains(p, StringComparison.Ordinal);
                var inTitle = title.Contains(p, StringComparison.Ordinal);
                var inHeading = heading.Contains(p, StringComparison.Ordinal);
                if (inContent || inTitle || inHeading)
                {
                    phraseHits++;
                    if (inTitle) titleHits += 1;
                    if (inContent) density += 2.0;
                }
            }

            // Фразовий запит без самої фрази або OR/LIKE-кандидат із неповним покриттям — не релевантний.
            if (phraseTerms.Count > 0 && phraseHits == 0) continue;
            if (strict && wordTerms.Count > 0 && wordCoverage < minCoverage) continue;
            if (wordTerms.Count > 0 && !anyExact && wordCoverage < 0.65) continue;

            var phraseRatio = phraseTerms.Count == 0 ? 0.0 : (double)phraseHits / phraseTerms.Count;
            double score = wordCoverage * 45.0
                           + phraseRatio * 30.0
                           + Math.Min(titleHits, wordTerms.Count + phraseTerms.Count) * 5.0
                           + Math.Min(headingHits, (double)wordTerms.Count) * 3.0
                           + Math.Min(density, 12.0)
                           + Math.Clamp(raw.BaseScore, 0, 25) * 0.3;

            var hit = new SearchHit
            {
                DocumentId = raw.DocumentId,
                ChunkIndex = raw.ChunkIndex,
                Heading = raw.Heading,
                Title = raw.Title,
                SourceType = raw.SourceType,
                Origin = raw.Origin,
                Language = raw.Language,
                ImportedAt = raw.ImportedAt,
                SourceName = raw.SourceName,
                Score = Math.Round(score, 4),
                Snippet = raw.Origin == KnowledgeOrigins.System && KnowledgePack.Find(raw.DocumentId)?.Kind == "FAQ"
                    ? KnowledgePack.FaqAnswer(raw.Content) : BuildSnippet(raw.Content, snippetTerms),
                SearchType = "fts"
            };
            scored.Add((hit, score));
        }

        return scored
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Hit.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Hit.ChunkIndex)
            .DistinctBy(x => KnowledgePack.Find(x.Hit.DocumentId) is not null
                ? x.Hit.DocumentId : $"{x.Hit.DocumentId}:{x.Hit.ChunkIndex}")
            .Take(limit)
            .Select(x => x.Hit)
            .ToList();
    }

    private static string EscapeLike(string value) =>
        value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

    private static int CountOccurrences(string text, string word)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(word, index, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            count++;
            index += word.Length;
        }
        return count;
    }

    /// <summary>Найкраще вікно ~280 символів: максимум різних термінів запиту, межі по словах, багато крапок на обрізі.</summary>
    private static string BuildSnippet(string content, IReadOnlyList<string> terms)
    {
        const int maxLen = 280;
        var text = content.Replace("\r", " ").Replace('\n', ' ').Trim();
        while (text.Contains("  ")) text = text.Replace("  ", " ");
        if (text.Length <= maxLen) return text;

        var folded = FoldPreservingLength(text);
        var distinctTerms = terms.Select(FoldForMatch).Where(t => t.Length >= 2)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (distinctTerms.Count == 0) return text[..maxLen].TrimEnd() + "…";

        var starts = new List<int>();
        foreach (var term in distinctTerms)
        {
            var scan = 0;
            while (scan <= folded.Length - term.Length)
            {
                var idx = folded.IndexOf(term, scan, StringComparison.Ordinal);
                if (idx < 0) break;
                if (idx == 0 || !char.IsLetterOrDigit(folded[idx - 1]) || !char.IsLetterOrDigit(term[0]))
                    starts.Add(idx);
                scan = idx + Math.Max(1, term.Length);
            }
        }
        if (starts.Count == 0) return text[..maxLen].TrimEnd() + "…";

        double bestScore = -1;
        var bestStart = 0;
        var seenStarts = new HashSet<int>();
        foreach (var hit in starts)
        {
            var start = Math.Max(0, hit - 80);
            if (start > 0)
            {
                var nextSpace = text.IndexOf(' ', start);
                if (nextSpace >= 0 && nextSpace < hit) start = nextSpace + 1;
            }
            if (!seenStarts.Add(start)) continue;
            var end = Math.Min(text.Length, start + maxLen);
            var window = folded.Substring(start, end - start);
            double score = 0;
            var occurrences = 0;
            foreach (var term in distinctTerms)
            {
                if (window.Contains(term, StringComparison.Ordinal))
                {
                    score += 10;
                    occurrences += CountOccurrences(window, term);
                }
            }
            score += Math.Min(occurrences, 8) * 0.5;
            if (score > bestScore)
            {
                bestScore = score;
                bestStart = start;
            }
        }

        var finalStart = bestStart;
        var finalEnd = Math.Min(text.Length, finalStart + maxLen);
        if (finalEnd < text.Length)
        {
            var lastSpace = text.LastIndexOf(' ', finalEnd - 1, Math.Min(finalEnd - finalStart, 40));
            if (lastSpace > finalStart + 120) finalEnd = lastSpace;
        }
        var snippet = text[finalStart..finalEnd].Trim();
        if (finalStart > 0) snippet = "…" + snippet;
        if (finalEnd < text.Length) snippet += "…";
        return snippet;
    }

    // ---------- storage helpers ----------

    private string? GetChecksum(string id)
    {
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "SELECT checksum FROM kb_documents WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        var value = cmd.ExecuteScalar();
        return value is null or DBNull ? null : Convert.ToString(value);
    }

    private KnowledgeDocument? FindByChecksum(string checksum)
    {
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "SELECT id FROM kb_documents WHERE checksum = $checksum ORDER BY imported_at ASC LIMIT 1;";
        cmd.Parameters.AddWithValue("$checksum", checksum);
        var id = cmd.ExecuteScalar() as string;
        return id is null ? null : GetDocument(id, includeContent: false);
    }

    private void InsertDocument(string id, string title, string sourceType, string origin, string? language,
        string content, string checksum, string meta, IReadOnlyList<(string? Heading, string Content)> chunks,
        string sourceName = "", long originalSize = 0)
    {
        var now = ChatStore.Now();
        var bytes = Encoding.UTF8.GetByteCount(content);
        using var cn = _db.OpenConnection();
        using var tx = cn.BeginTransaction();
        using (var doc = cn.CreateCommand())
        {
            doc.Transaction = tx;
            doc.CommandText = """
                INSERT INTO kb_documents(id, title, source_type, origin, language, imported_at, updated_at,
                                         size_bytes, char_count, checksum, status, meta, source_name, original_size)
                VALUES($id, $title, $st, $origin, $lang, $now, $now, $bytes, $chars, $checksum, 'READY', $meta, $source, $orig);
                """;
            doc.Parameters.AddWithValue("$id", id);
            doc.Parameters.AddWithValue("$title", title);
            doc.Parameters.AddWithValue("$st", sourceType);
            doc.Parameters.AddWithValue("$origin", origin);
            doc.Parameters.AddWithValue("$lang", (object?)language ?? DBNull.Value);
            doc.Parameters.AddWithValue("$now", now);
            doc.Parameters.AddWithValue("$bytes", bytes);
            doc.Parameters.AddWithValue("$chars", content.Length);
            doc.Parameters.AddWithValue("$checksum", checksum);
            doc.Parameters.AddWithValue("$meta", meta);
            doc.Parameters.AddWithValue("$source", sourceName ?? "");
            doc.Parameters.AddWithValue("$orig", originalSize);
            doc.ExecuteNonQuery();
        }

        InsertChunks(cn, tx, id, title, chunks);
        tx.Commit();
    }

    private static void InsertChunks(SqliteConnection cn, SqliteTransaction tx, string documentId, string title,
        IReadOnlyList<(string? Heading, string Content)> chunks)
    {
        var index = 0;
        foreach (var (heading, chunkContent) in chunks)
        {
            long chunkId;
            using (var cmd = cn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO kb_chunks(document_id, chunk_index, heading, content, char_count)
                    VALUES($doc, $idx, $heading, $content, $chars);
                    SELECT last_insert_rowid();
                    """;
                cmd.Parameters.AddWithValue("$doc", documentId);
                cmd.Parameters.AddWithValue("$idx", index++);
                cmd.Parameters.AddWithValue("$heading", (object?)heading ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$content", chunkContent);
                cmd.Parameters.AddWithValue("$chars", chunkContent.Length);
                chunkId = (long)(cmd.ExecuteScalar() ?? 0L);
            }

            using (var fts = cn.CreateCommand())
            {
                fts.Transaction = tx;
                fts.CommandText = "INSERT INTO kb_fts(rowid, title, content) VALUES($rowid, $title, $content);";
                fts.Parameters.AddWithValue("$rowid", chunkId);
                fts.Parameters.AddWithValue("$title", title);
                fts.Parameters.AddWithValue("$content", (heading is null ? "" : heading + "\n") + chunkContent);
                fts.ExecuteNonQuery();
            }
        }
    }

    private bool DeleteDocumentInternal(string id)
    {
        using var cn = _db.OpenConnection();
        using var tx = cn.BeginTransaction();
        using (var fts = cn.CreateCommand())
        {
            fts.Transaction = tx;
            fts.CommandText = "DELETE FROM kb_fts WHERE rowid IN (SELECT id FROM kb_chunks WHERE document_id = $id);";
            fts.Parameters.AddWithValue("$id", id);
            fts.ExecuteNonQuery();
        }
        int affected;
        using (var del = cn.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = "DELETE FROM kb_documents WHERE id = $id;";
            del.Parameters.AddWithValue("$id", id);
            affected = del.ExecuteNonQuery();
        }
        tx.Commit();
        if (affected > 0) NotifyDocumentDeleted(id);
        return affected > 0;
    }

    /// <summary>Перебудовує лише повнотекстовий індекс з наявних фрагментів.</summary>
    public int RebuildFullTextIndex()
    {
        using var cn = _db.OpenConnection();
        using var tx = cn.BeginTransaction();
        using var cmd = cn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM kb_fts;";
        cmd.ExecuteNonQuery();
        cmd.CommandText = """
            INSERT INTO kb_fts(rowid, title, content)
            SELECT c.id, d.title, COALESCE(c.heading || char(10), '') || c.content
            FROM kb_chunks c JOIN kb_documents d ON d.id = c.document_id;
            """;
        var count = cmd.ExecuteNonQuery();
        tx.Commit();
        _log.Info("knowledge", $"Повнотекстовий індекс перебудовано: {count} фрагментів.");
        return count;
    }

    // ---------- chunking ----------

    public static string Checksum(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    private static string? FirstHeading(string content)
    {
        foreach (var line in content.Replace("\r\n", "\n").Split('\n'))
        {
            var t = line.Trim();
            if (t.StartsWith('#'))
            {
                var h = t.TrimStart('#').Trim();
                if (h.Length > 0) return h.Length > 120 ? h[..120] : h;
            }
        }
        return null;
    }

    private static bool TryHeading(string trimmedLine, out string heading)
    {
        heading = "";
        if (trimmedLine.Length < 2 || trimmedLine[0] != '#') return false;
        var level = 0;
        while (level < trimmedLine.Length && trimmedLine[level] == '#') level++;
        if (level > 6 || level >= trimmedLine.Length || trimmedLine[level] != ' ') return false;
        heading = trimmedLine.TrimStart('#').Trim();
        return heading.Length > 0;
    }

    public static List<(string? Heading, string Content)> ChunkText(string content)
    {
        var chunks = new List<(string?, string)>();
        var text = content.Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (text.Length == 0) return chunks;

        string? heading = null;
        var buffer = new StringBuilder();

        void Flush()
        {
            var t = buffer.ToString().Trim();
            if (t.Length > 0) chunks.Add((heading, t));
            buffer.Clear();
        }

        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.TrimEnd();
            var trimmed = line.Trim();
            if (TryHeading(trimmed, out var newHeading))
            {
                Flush();
                heading = newHeading;
                buffer.AppendLine(trimmed);
                continue;
            }
            if (trimmed.Length == 0)
            {
                if (buffer.Length >= 600) Flush();
                else if (buffer.Length > 0) buffer.Append('\n');
                continue;
            }
            if (buffer.Length > 0 && buffer.Length + trimmed.Length + 1 > MaxChunkChars) Flush();
            if (trimmed.Length > MaxChunkChars)
            {
                Flush();
                foreach (var piece in SplitLong(trimmed))
                    chunks.Add((heading, piece));
                continue;
            }
            buffer.AppendLine(trimmed);
        }
        Flush();

        if (chunks.Count == 0) chunks.Add((null, text));
        return chunks;
    }

    private static IEnumerable<string> SplitLong(string line)
    {
        var pos = 0;
        while (pos < line.Length)
        {
            var len = Math.Min(MaxChunkChars, line.Length - pos);
            if (pos + len < line.Length)
            {
                var window = line.Substring(pos, len);
                var cut = window.LastIndexOfAny(new[] { '.', '!', '?', ';', ' ' });
                if (cut > len / 2) len = cut + 1;
            }
            var piece = line.Substring(pos, len).Trim();
            if (piece.Length > 0) yield return piece;
            pos += len;
        }
    }

    private ImportDocumentResult Fail(string code, string message) => new()
    {
        Success = false,
        Message = message,
        ErrorCode = code
    };
}
