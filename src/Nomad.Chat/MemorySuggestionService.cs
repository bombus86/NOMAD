using System.Security.Cryptography;
using System.Text;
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
/// NOMAD MEMORY SUGGESTIONS (ADVANCED-01C): автоматичне виявлення потенційно важливих фактів
/// у повідомленнях користувача та формування пропозицій DRAFT у спільній SQLite-базі.
/// Пропозиція ніколи не затверджується автоматично: APPROVED створює запис MEMORY-01 лише
/// за явним рішенням користувача. DRAFT/REJECTED не потрапляють до Memory Context.
/// </summary>
public sealed class MemorySuggestionService : IMemorySuggestionSink
{
    public const int MaxContentChars = 500;
    public const int MaxTitleChars = 120;
    public const int MaxReasonChars = 200;
    public const int MaxOldFactChars = 500;
    public const int MaxListLimit = 500;
    public const string LogSource = "memory_suggestions";

    private const string SelectColumns =
        "s.id, s.content, s.title, s.category, s.status, s.confidence, s.confidence_score, s.source_type, " +
        "s.source_message_id, s.conversation_id, s.duplicate_of, s.duplicate_kind, s.conflict_with, s.conflict_reason, " +
        "s.conflict_old_fact, s.decision_at, s.decision_reason, s.memory_id, s.created_at, s.updated_at, COALESCE(m.content, '')";

    private const string FromJoin = " FROM memory_suggestions s LEFT JOIN messages m ON m.id = s.source_message_id";

    private static readonly Regex TokenClean = new(@"[^\p{L}\p{N}\s]+", RegexOptions.Compiled);
    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex MeasureRegex = new(
        @"(?i)(\d+(?:[.,]\d+)?)\s*(гб|gb|мб|mb|тб|tb|ггц|ghz|мгц|mhz)\b|(\d+)\s*(ядер|ядра|ядер|cores?|потоків|threads?)\b",
        RegexOptions.Compiled);
    private static readonly Regex VersionRegex = new(
        @"(?i)(?<![\p{L}])(\.net|dotnet|windows|ubuntu|debian|fedora|linux|macos|postgres(?:ql)?|sqlite|mysql|python|node(?:\.?js)?|java|docker|php|rust|go)\s*(?:v(?:ersion)?\s*)?(\d+(?:\.\d+)*)\b",
        RegexOptions.Compiled);
    private static readonly Regex OtherDeviceRegex = new(
        @"(?i)\b(другий|друга|друге|інший|інша|інше|додатковий|ще\s+один|another|second|other|additional|другой|вторая|второй|ещё\s+один)\b.{0,40}\b(комп['’]?ютер\w*|пк|ноутбук\w*|пристрій|пристрої|сервер\w*|машин\w*|computer\w*|pc|laptop\w*|device\w*|server\w*|machine\w*)\b|\b(комп['’]?ютер\w*|пк|ноутбук\w*|пристрій|computer\w*|pc|laptop\w*|device\w*)\b.{0,30}\b(другий|інший|додатковий|another|second|other|другой|второй)\b",
        RegexOptions.Compiled);
    private static readonly Regex ConstraintLike = new(
        @"(?i)(\bповинн\w*\b|\bповинен\b|\bповинна\b|\bмає\s+(?:працювати|бути|використовуватися|підтримувати)\b|\bмають\s+(?:працювати|бути)\b|\bтільки\s+(?:на|через|в|у|з)\b|\bлише\s+(?:на|через|в|у|з)\b|\bне\s+можна\b|\bзаборонено\b|\bmust\b|\bonly\s+(?:on|through|via|in|with|use|run|work)\b|\bcannot\b|\bnot\s+allowed\b|\bдолжн\w*\b|\bдолжен\b|\bтолько\s+(?:на|через|в|у|с)\b|\bнельзя\b|\bзапрещено\b)",
        RegexOptions.Compiled);

    private static readonly Regex LangLook = new(
        @"(?i)(українськ\w*|украинск\w*|по-українськи|ukrainian|\buk\b|російськ\w*|русск\w*|по-русски|russian|\bru\b|англійськ\w*|английск\w*|english|\ben\b)",
        RegexOptions.Compiled);

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        // uk / ru
        "я", "мене", "мені", "мій", "моя", "моє", "мої", "моєму", "моїй", "моїм", "моїх", "моєї", "мою", "мого",
        "у", "в", "на", "з", "із", "зі", "і", "й", "та", "а", "але", "або", "чи", "що", "щоб", "як", "так", "ні", "не",
        "це", "цей", "ця", "ці", "той", "ті", "він", "вона", "воно", "вони", "його", "її", "їх", "свій", "своя", "своє",
        "свої", "для", "про", "по", "до", "від", "під", "над", "при", "без", "через", "після", "перед", "між", "також",
        "теж", "дуже", "більше", "менше", "понад", "зараз", "тепер", "завжди", "ніколи", "часто", "іноді", "вже", "ще",
        "тільки", "лише", "саме", "просто", "тут", "там", "де", "коли", "чому", "якщо", "тому", "отже", "от", "ось",
        "бути", "був", "була", "було", "були", "є", "маю", "маєш", "має", "маємо", "мають", "мати", "можу", "можеш",
        "може", "можемо", "можуть", "хочу", "хочеш", "хоче", "хочемо", "хочуть", "люблю", "любить", "любимо", "люблять",
        "знаю", "знає", "знаємо", "знають", "вмію", "вміє", "вміють", "працюю", "працює", "працюємо", "працюють",
        "використовую", "використовує", "використовуємо", "використовують", "користувач", "користувача", "користувачу",
        "користувачем", "користувачі", "користувачів", "встановлена", "встановлено", "встановлений", "встановив",
        "встановила", "працювати", "використовувати", "робити", "писати", "формувати", "відповідати", "говорити",
        "спілкуватися", "давати", "показувати", "надсилати", "повертати", "зберігати", "тримати", "робить", "пише",
        "формує", "відповідає", "говорить", "дає", "показує", "надсилає", "повертає", "зберігає", "тримає", "повинні",
        "повинен", "повинна", "мусить", "треба", "потрібно", "можна", "заборонено", "обов'язково", "усі", "всі", "весь",
        "вся", "все", "кожен", "кожна", "наш", "наша", "наше", "наші", "цей", "цього", "цьому", "який", "яка", "яке",
        "які", "котрий", "якого", "якій", "яку", "яким", "яких", "свого", "своєї", "свою", "своїх", "щось", "хтось",
        "десь", "колись", "тощо", "віддаю", "віддає", "перевагу", "надаю", "надає", "подобається", "подобаються",
        "відповідай", "відповідати", "відповідям", "відповіді", "відповідь", "відповідями", "говори", "спілкуйся", "пиши",
        "формуй", "роби", "давай", "показуй", "надсилай", "повертай", "зберігай", "тримай", "будь", "ласка", "прошу",
        "пользователь", "пользователя", "пользователю", "пользователем", "пользователи", "пользователей", "использует",
        "использую", "использовать", "используют", "установлена", "установлено", "установлен", "работает", "работаю",
        "работать", "предпочитает", "предпочитаю", "нравится", "нравятся", "отвечай", "отвечать", "ответы", "ответ",
        "говори", "общайся", "общаться", "пиши", "писать", "делай", "делать", "форматируй", "форматировать",
        "возвращай", "давай", "показывай", "сохраняй", "должны", "должен", "должна", "должно", "нужно", "нельзя",
        "только", "лишь", "всегда", "никогда", "сейчас", "теперь", "очень", "более", "больше", "меньше", "также",
        "тоже", "уже", "ещё", "еще", "это", "этот", "эта", "эти", "тот", "та", "те", "он", "она", "оно", "они", "его",
        "ее", "их", "свой", "своя", "свое", "свои", "для", "про", "по", "до", "от", "под", "над", "при", "без", "через",
        "после", "перед", "между", "или", "но", "как", "что", "чтобы", "если", "потому", "есть", "был", "была", "было",
        "были", "быть", "могу", "может", "можешь", "можем", "могут", "хочу", "хочет", "хочешь", "хотим", "хотят",
        "люблю", "любит", "любим", "любят", "знаю", "знает", "знаем", "знают", "умею", "умеет", "умеют", "владею",
        "владеет", "работает", "работают", "разрабатывает", "создает", "планирует", "интересуется", "увлекается",
        "занимается", "пользуется", "живет", "учится", "изучает", "решил", "решила", "выбрал", "выбрала", "зовут",
        "называется", "называют", "пожалуйста", "прошу",
        // en
        "i", "me", "my", "mine", "myself", "you", "your", "we", "our", "he", "she", "it", "they", "them", "his", "her",
        "its", "their", "this", "that", "these", "those", "a", "an", "the", "and", "or", "but", "if", "then", "so", "as",
        "of", "in", "on", "at", "to", "for", "from", "by", "with", "without", "about", "into", "over", "under", "between",
        "through", "during", "before", "after", "above", "below", "up", "down", "out", "off", "again", "further", "once",
        "here", "there", "when", "where", "why", "how", "all", "any", "both", "each", "few", "more", "most", "other",
        "some", "such", "no", "nor", "not", "only", "own", "same", "than", "too", "very", "can", "will", "just", "should",
        "now", "also", "always", "never", "often", "sometimes", "usually", "really", "mostly", "currently", "actually",
        "basically", "still", "already", "yet", "ever", "is", "am", "are", "was", "were", "be", "been", "being", "have",
        "has", "had", "having", "do", "does", "did", "doing", "use", "uses", "used", "using", "get", "gets", "got",
        "make", "makes", "made", "work", "works", "working", "like", "likes", "love", "loves", "prefer", "prefers", "want",
        "wants", "need", "needs", "know", "knows", "think", "thinks", "feel", "feels", "live", "lives", "learn", "learns",
        "study", "studies", "play", "plays", "read", "reads", "write", "writes", "speak", "speaks", "develop", "develops",
        "build", "builds", "create", "creates", "installed", "install", "user", "users", "user's", "always", "never",
        "answer", "answers", "reply", "replies", "respond", "responds", "talk", "talks", "communicate", "please",
        "computer's", "machine", "machines", "device", "devices", "main", "primary", "current", "currently", "new", "old",
        "own", "my", "still", "just", "very", "quite", "pretty", "good", "best"
    };

    private static readonly Dictionary<string, string> Canon = new(StringComparer.OrdinalIgnoreCase)
    {
        ["озу"] = "ram", ["оперативної"] = "ram", ["оперативна"] = "ram", ["оперативний"] = "ram", ["оперативною"] = "ram",
        ["оперативній"] = "ram", ["оперативну"] = "ram", ["оперативки"] = "ram", ["оперативка"] = "ram", ["оперативной"] = "ram",
        ["оперативная"] = "ram", ["оперативную"] = "ram", ["оперативную"] = "ram", ["памяти"] = "ram", ["память"] = "ram",
        ["пам'яті"] = "ram", ["пам'ять"] = "ram", ["ram"] = "ram",
        ["комп'ютер"] = "computer", ["комп'ютері"] = "computer", ["комп'ютера"] = "computer", ["комп'ютером"] = "computer",
        ["комп'ютери"] = "computer", ["комп'ютерів"] = "computer", ["компьютер"] = "computer", ["компьютере"] = "computer",
        ["компьютера"] = "computer", ["computer"] = "computer", ["pc"] = "computer", ["пк"] = "computer", ["ноутбук"] = "computer",
        ["ноутбуці"] = "computer", ["ноутбука"] = "computer", ["laptop"] = "computer",
        ["процесор"] = "cpu", ["процесора"] = "cpu", ["процесорі"] = "cpu", ["процессор"] = "cpu", ["процессора"] = "cpu",
        ["cpu"] = "cpu", ["відеокарта"] = "gpu", ["відеокарти"] = "gpu", ["відеокарту"] = "gpu", ["видеокарта"] = "gpu",
        ["gpu"] = "gpu", ["ssd"] = "disk", ["hdd"] = "disk", ["nvme"] = "disk", ["накопичувач"] = "disk",
        ["проєкт"] = "project", ["проєкту"] = "project", ["проєкті"] = "project", ["проєкти"] = "project", ["проект"] = "project",
        ["проекта"] = "project", ["проекте"] = "project", ["проекты"] = "project", ["project"] = "project", ["projects"] = "project",
        ["postgresql"] = "postgres", ["postgres"] = "postgres", ["dotnet"] = "dotnet", ["net"] = "dotnet",
        ["гб"] = "gb", ["gb"] = "gb", ["мб"] = "mb", ["mb"] = "mb", ["тб"] = "tb", ["tb"] = "tb", ["ггц"] = "ghz", ["ghz"] = "ghz",
        ["мгц"] = "mhz", ["mhz"] = "mhz",
        ["українською"] = "lang_uk", ["українська"] = "lang_uk", ["українську"] = "lang_uk", ["українській"] = "lang_uk",
        ["украинский"] = "lang_uk", ["украинском"] = "lang_uk", ["ukrainian"] = "lang_uk", ["uk"] = "lang_uk",
        ["російською"] = "lang_ru", ["російська"] = "lang_ru", ["русский"] = "lang_ru", ["русском"] = "lang_ru",
        ["russian"] = "lang_ru", ["ru"] = "lang_ru", ["англійською"] = "lang_en", ["англійська"] = "lang_en",
        ["английский"] = "lang_en", ["английском"] = "lang_en", ["english"] = "lang_en", ["en"] = "lang_en",
        ["відповідям"] = "reply", ["відповіді"] = "reply", ["відповідями"] = "reply", ["ответы"] = "reply",
        ["replies"] = "reply", ["reply"] = "reply", ["answers"] = "reply", ["answer"] = "reply",
        ["мовою"] = "language", ["мова"] = "language", ["мову"] = "language", ["языке"] = "language", ["язык"] = "language",
        ["language"] = "language"
    };

    private static readonly HashSet<string> UnitTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "gb", "mb", "tb", "ghz", "mhz", "cores", "core", "threads", "thread"
    };

    private readonly NomadDatabase _db;
    private readonly INomadLog _log;
    private readonly SecretRedactor _redactor;
    private readonly NomadConfig _config;
    private readonly MemoryService _memory;

    public MemorySuggestionService(NomadDatabase db, INomadLog log, SecretRedactor redactor, NomadConfig config, MemoryService memory)
    {
        _db = db;
        _log = log;
        _redactor = redactor;
        _config = config;
        _memory = memory;
    }

    public NomadConfig Config => _config;

    /// <summary>Необов'язковий EMBEDDING-01 для семантичної перевірки дублікатів (лише коли UseEmbeddings=true).</summary>
    public EmbeddingService? Embedding { get; set; }

    private MemorySuggestionsConfig Cfg => _config.MemorySuggestions;

    private sealed record DuplicateHit(string TargetKind, string TargetId, string TargetStatus, string Kind, string Content);
    private sealed record ConflictHit(string OldId, string OldContent, string Reason);

    // ==================== detection (Orchestrator / chat hook) ====================

    /// <summary>
    /// Проаналізувати повідомлення користувача та створити DRAFT-пропозиції за потреби.
    /// Ніколи не створює підтверджену пам'ять і не змінює наявні записи.
    /// </summary>
    public MemorySuggestionOutcome DetectAndPropose(string? messageText, string? conversationId, string? messageId)
    {
        if (!Cfg.Enabled)
            return new MemorySuggestionOutcome { Enabled = false, SkipReason = "disabled" };

        var text = messageText ?? "";
        Log("detect_start", "Запуск детектора пропозицій пам'яті.", new Dictionary<string, string>
        {
            ["messageId"] = messageId ?? "",
            ["length"] = text.Length.ToString()
        });

        if (string.IsNullOrWhiteSpace(text))
        {
            Log("detect_skip", "Порожнє повідомлення: пропозицій немає.", new Dictionary<string, string> { ["reason"] = "empty" });
            return new MemorySuggestionOutcome { SkipReason = "empty" };
        }

        var detection = MemoryFactDetector.Detect(text);
        if (detection.PrivacyBlocked)
        {
            Log("privacy_refusal", "Пропозицію не створено: виявлено конфіденційні дані (вміст не журналюється).", new Dictionary<string, string>
            {
                ["reason"] = detection.PrivacyReason ?? "privacy"
            });
            return new MemorySuggestionOutcome { PrivacyBlocked = true, PrivacyReason = detection.PrivacyReason, SkipReason = "privacy" };
        }

        if (detection.Facts.Count == 0)
        {
            Log("detect_skip", "Корисного факту не виявлено.", new Dictionary<string, string> { ["reason"] = detection.SkipReason ?? "no_fact" });
            return new MemorySuggestionOutcome { SkipReason = detection.SkipReason ?? "no_fact" };
        }

        var created = new List<MemorySuggestionRecord>();
        var notes = new List<string>();
        MemorySuggestionRecord? duplicateOfExisting = null;

        foreach (var fact in detection.Facts)
        {
            if (fact.Confidence == MemoryConfidenceLevels.Low)
            {
                Log("low_confidence_skipped", "Пропозицію не створено: низька впевненість детектора (LOW).", new Dictionary<string, string>
                {
                    ["category"] = fact.Category,
                    ["reason"] = fact.Reason
                });
                notes.Add("low_confidence");
                continue;
            }

            var outcome = TryCreateFromFact(fact, text, conversationId, messageId);
            if (outcome.Created is not null) created.Add(outcome.Created);
            if (outcome.Duplicate is not null && outcome.Duplicate.TargetKind == "suggestion")
            {
                try { duplicateOfExisting = Get(outcome.Duplicate.TargetId); } catch { /* ціль могла зникнути */ }
            }
            if (outcome.Note is not null) notes.Add(outcome.Note);
        }

        Log("detect_done", "Аналіз повідомлення завершено.", new Dictionary<string, string>
        {
            ["created"] = created.Count.ToString(),
            ["notes"] = notes.Count.ToString(),
            ["language"] = detection.Language
        });
        return new MemorySuggestionOutcome
        {
            Created = created,
            DuplicateOfExisting = duplicateOfExisting,
            Notes = notes,
            SkipReason = created.Count == 0 ? (notes.Count > 0 ? notes[0] : "skipped") : null
        };
    }

    private (MemorySuggestionRecord? Created, DuplicateHit? Duplicate, string? Note) TryCreateFromFact(
        DetectedFact fact, string sourceText, string? conversationId, string? messageId)
    {
        var content = fact.Content.Trim();
        if (content.Length == 0) return (null, null, "empty");

        // Конфіденційність — до запису в БД.
        var privacy = MemoryFactDetector.PrivacyReason(content);
        if (privacy is not null || _redactor.Redact(content) != content)
        {
            Log("privacy_refusal", "Пропозицію відхилено політикою конфіденційності.", new Dictionary<string, string>
            {
                ["reason"] = privacy ?? "secret_pattern",
                ["category"] = fact.Category
            });
            return (null, null, "privacy");
        }

        // Заборона категорії має вищий пріоритет за детектор.
        if (Cfg.RespectMemoryRefusals && IsCategoryRefused(fact.Category))
        {
            Log("category_refused", "Пропозицію не створено: категорія заборонена користувачем.", new Dictionary<string, string>
            {
                ["category"] = fact.Category
            });
            return (null, null, "category_refused");
        }

        // Відмова від конкретного факту (MEMORY-01 memory_refusals) — перевіряємо кілька форм тексту.
        if (Cfg.RespectMemoryRefusals && IsFactRefused(content, fact.SourceSentence, sourceText))
        {
            Log("refused_skipped", "Пропозицію не створено: користувач заборонив запам'ятовувати цю інформацію.", new Dictionary<string, string>
            {
                ["category"] = fact.Category
            });
            return (null, null, "refused");
        }

        // Дублікати.
        if (Cfg.DetectDuplicates)
        {
            var dup = FindDuplicate(content, null, null);
            if (dup is not null)
            {
                Log("duplicate_detected", "Виявлено дублікат: нову пропозицію не створено.", new Dictionary<string, string>
                {
                    ["targetKind"] = dup.TargetKind,
                    ["targetId"] = dup.TargetId,
                    ["targetStatus"] = dup.TargetStatus,
                    ["kind"] = dup.Kind,
                    ["category"] = fact.Category
                });
                return (null, dup, $"duplicate:{dup.TargetKind}:{dup.Kind}");
            }
        }

        // Суперечності (лише фіксуємо в пропозиції; підтверджені записи не змінюємо).
        ConflictHit? conflict = null;
        if (Cfg.DetectConflicts)
        {
            conflict = FindConflict(content, fact.Category, null);
            if (conflict is not null)
            {
                Log("conflict_detected", "Виявлено можливу суперечність із підтвердженою пам'яттю.", new Dictionary<string, string>
                {
                    ["conflictWith"] = conflict.OldId,
                    ["reason"] = conflict.Reason,
                    ["category"] = fact.Category
                });
            }
        }

        var created = InsertSuggestion(content, fact.Category, fact.Confidence, fact.Score, MemorySuggestionSources.UserMessage,
            conversationId, messageId, null, null, conflict, fact.Reason);
        if (created is null) return (null, null, "duplicate");
        return (created, null, null);
    }

    private MemorySuggestionRecord? InsertSuggestion(string content, string category, string confidence, double score,
        string sourceType, string? conversationId, string? messageId, DuplicateHit? duplicate, string? duplicateReason,
        ConflictHit? conflict, string reason)
    {
        var now = ChatStore.Now();
        var id = "sug_" + Guid.NewGuid().ToString("N")[..12];
        var title = DeriveTitle(content);
        var normalized = NormalizeForCompare(content);
        var hash = Hash(normalized);
        try
        {
            using var cn = _db.OpenConnection();
            using var cmd = cn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO memory_suggestions(id, content, title, category, status, confidence, confidence_score, source_type,
                    source_message_id, conversation_id, content_hash, duplicate_of, duplicate_kind, conflict_with, conflict_reason,
                    conflict_old_fact, decision_at, decision_reason, memory_id, refusal_cleared, created_at, updated_at)
                VALUES($id, $content, $title, $cat, 'DRAFT', $conf, $score, $src, $mid, $cid, $hash, $dupo, $dupk, $cw, $cr, $cof,
                    NULL, NULL, NULL, 0, $now, $now);
                """;
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$content", content);
            cmd.Parameters.AddWithValue("$title", title);
            cmd.Parameters.AddWithValue("$cat", category);
            cmd.Parameters.AddWithValue("$conf", confidence);
            cmd.Parameters.AddWithValue("$score", Math.Clamp(score, 0.0, 1.0));
            cmd.Parameters.AddWithValue("$src", sourceType);
            cmd.Parameters.AddWithValue("$mid", (object?)messageId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$cid", (object?)conversationId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$hash", hash);
            cmd.Parameters.AddWithValue("$dupo", (object?)duplicate?.TargetId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$dupk", (object?)(duplicate is null ? null : $"{duplicate.TargetKind}:{duplicate.Kind}") ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$cw", (object?)conflict?.OldId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$cr", (object?)(conflict is null ? null : Truncate(conflict.Reason, MaxReasonChars)) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$cof", (object?)(conflict is null ? null : Truncate(conflict.OldContent, MaxOldFactChars)) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$now", now);
            cmd.ExecuteNonQuery();
        }
        catch (SqliteException ex) when (ex.Message.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase))
        {
            Log("duplicate_detected", "Пропозицію не створено: активна пропозиція з таким текстом уже існує.", new Dictionary<string, string>
            {
                ["kind"] = "unique_constraint",
                ["category"] = category
            });
            return null;
        }

        Log("suggestion_created", "Створено пропозицію пам'яті DRAFT.", new Dictionary<string, string>
        {
            ["suggestionId"] = id,
            ["category"] = category,
            ["confidence"] = confidence,
            ["conflict"] = conflict is null ? "false" : "true",
            ["reason"] = reason
        });
        return Get(id);
    }

    // ==================== IMemorySuggestionSink (Orchestrator) ====================

    /// <summary>
    /// Приймає нормалізовану Orchestrator пропозицію та створює DRAFT. Ніколи не затверджує пам'ять;
    /// перевіряє конфіденційність, відмови, дублікати й суперечності.
    /// </summary>
    public Task<MemorySuggestionResult> SubmitAsync(MemorySuggestion suggestion, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Cfg.Enabled)
            return Task.FromResult(new MemorySuggestionResult(false, "DISABLED", "Memory Suggestions вимкнено в конфігурації."));

        var content = (suggestion.Content ?? "").Trim();
        if (content.Length == 0)
            return Task.FromResult(new MemorySuggestionResult(false, "VALIDATION_FAILED", "Порожня пропозиція пам'яті не приймається."));
        if (content.Length > MaxContentChars) content = content[..MaxContentChars];

        var privacy = MemoryFactDetector.PrivacyReason(content);
        if (privacy is not null || _redactor.Redact(content) != content)
        {
            Log("privacy_refusal", "Пропозицію Orchestrator відхилено політикою конфіденційності.", new Dictionary<string, string>
            {
                ["reason"] = privacy ?? "secret_pattern"
            });
            return Task.FromResult(new MemorySuggestionResult(false, "PRIVACY_REFUSED", "Пропозиція містить дані, схожі на секрет, і не збережена."));
        }

        var category = MemorySuggestionCategories.IsKnown(suggestion.Category)
            ? suggestion.Category.Trim().ToUpperInvariant()
            : MemorySuggestionCategories.FromMemoryCategory(suggestion.Category);

        if (Cfg.RespectMemoryRefusals && IsCategoryRefused(category))
        {
            Log("category_refused", "Пропозицію Orchestrator не створено: категорія заборонена.", new Dictionary<string, string> { ["category"] = category });
            return Task.FromResult(new MemorySuggestionResult(false, "CATEGORY_REFUSED", $"Категорія {category} заборонена користувачем."));
        }
        if (Cfg.RespectMemoryRefusals && _memory.IsRefused(content))
        {
            Log("refused_skipped", "Пропозицію Orchestrator не створено: факт заборонено користувачем.", new Dictionary<string, string> { ["category"] = category });
            return Task.FromResult(new MemorySuggestionResult(false, "REFUSED", "Користувач заборонив запам'ятовувати цю інформацію."));
        }

        try
        {
            if (Cfg.DetectDuplicates)
            {
                var dup = FindDuplicate(content, null, null);
                if (dup is not null)
                {
                    Log("duplicate_detected", "Пропозицію Orchestrator не створено: дублікат.", new Dictionary<string, string>
                    {
                        ["targetKind"] = dup.TargetKind, ["targetId"] = dup.TargetId, ["targetStatus"] = dup.TargetStatus, ["kind"] = dup.Kind
                    });
                    return Task.FromResult(new MemorySuggestionResult(false, "DUPLICATE", $"Схожа пропозиція вже існує: {dup.TargetId} ({dup.Kind})."));
                }
            }

            ConflictHit? conflict = null;
            if (Cfg.DetectConflicts)
            {
                conflict = FindConflict(content, category, null);
                if (conflict is not null)
                {
                    Log("conflict_detected", "Виявлено можливу суперечність (Orchestrator).", new Dictionary<string, string>
                    {
                        ["conflictWith"] = conflict.OldId, ["reason"] = conflict.Reason, ["category"] = category
                    });
                }
            }

            var created = InsertSuggestion(content, category, MemoryConfidenceLevels.Medium, 0.7, MemorySuggestionSources.Orchestrator,
                null, null, null, null, conflict, "orchestrator_submit");
            if (created is null)
                return Task.FromResult(new MemorySuggestionResult(false, "DUPLICATE", "Пропозиція вже існує (DRAFT)."));
            return Task.FromResult(new MemorySuggestionResult(true, "DRAFT",
                $"Пропозицію {created.Id} створено (DRAFT, очікує рішення користувача)."));
        }
        catch (Exception ex)
        {
            LogError("submit_error", ex);
            return Task.FromResult(new MemorySuggestionResult(false, "ERROR", "Не вдалося зберегти пропозицію; чат продовжує роботу."));
        }
    }

    // ==================== queries ====================

    public MemorySuggestionListResponse List(string? status = null, bool conflictsOnly = false, int limit = 200)
    {
        string? st = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            st = status.Trim().ToUpperInvariant();
            if (!MemorySuggestionStatuses.All.Contains(st)) throw InvalidStatus(st);
        }

        var where = new List<string>();
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        if (st is not null)
        {
            where.Add("s.status = $status");
            cmd.Parameters.AddWithValue("$status", st);
        }
        if (conflictsOnly)
            where.Add("s.conflict_with IS NOT NULL AND s.status = 'DRAFT'");
        var whereSql = where.Count > 0 ? " WHERE " + string.Join(" AND ", where) : "";
        cmd.CommandText = $"SELECT {SelectColumns}{FromJoin}{whereSql} ORDER BY s.created_at DESC, s.rowid DESC LIMIT $limit;";
        cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, MaxListLimit));
        var items = new List<MemorySuggestionRecord>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) items.Add(Read(reader));

        return new MemorySuggestionListResponse
        {
            Suggestions = items,
            Count = items.Count,
            Draft = items.Count(i => i.Status == MemorySuggestionStatuses.Draft),
            Conflicts = items.Count(i => i.Status == MemorySuggestionStatuses.Draft && i.ConflictWith is not null),
            Message = items.Count == 0 ? "Пропозицій пам'яті немає." : ""
        };
    }

    public MemorySuggestionRecord Get(string id)
    {
        var key = (id ?? "").Trim();
        if (key.Length == 0) throw Invalid("id: ідентифікатор пропозиції не може бути порожнім.");
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = $"SELECT {SelectColumns}{FromJoin} WHERE s.id = $id;";
        cmd.Parameters.AddWithValue("$id", key);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) throw NotFound(key);
        return Read(reader);
    }

    public string? ResolveSuggestionId(string? input)
    {
        var q = (input ?? "").Trim();
        if (q.Length == 0) return null;
        using var cn = _db.OpenConnection();
        using (var exact = cn.CreateCommand())
        {
            exact.CommandText = "SELECT id FROM memory_suggestions WHERE id = $id LIMIT 1;";
            exact.Parameters.AddWithValue("$id", q);
            if (exact.ExecuteScalar() is string found) return found;
        }
        using (var prefix = cn.CreateCommand())
        {
            prefix.CommandText = "SELECT id FROM memory_suggestions WHERE id LIKE $p ESCAPE '\\' ORDER BY created_at DESC LIMIT 2;";
            prefix.Parameters.AddWithValue("$p", q.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%");
            var matches = new List<string>();
            using var reader = prefix.ExecuteReader();
            while (reader.Read()) matches.Add(reader.GetString(0));
            return matches.Count == 1 ? matches[0] : null;
        }
    }

    public MemorySuggestionSummary GetSummary()
    {
        int total, draft, approved, rejected, conflicts;
        using (var cn = _db.OpenConnection())
        using (var cmd = cn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT COUNT(*),
                       COALESCE(SUM(CASE WHEN status = 'DRAFT' THEN 1 ELSE 0 END), 0),
                       COALESCE(SUM(CASE WHEN status = 'APPROVED' THEN 1 ELSE 0 END), 0),
                       COALESCE(SUM(CASE WHEN status = 'REJECTED' THEN 1 ELSE 0 END), 0),
                       COALESCE(SUM(CASE WHEN status = 'DRAFT' AND conflict_with IS NOT NULL THEN 1 ELSE 0 END), 0)
                FROM memory_suggestions;
                """;
            using var reader = cmd.ExecuteReader();
            reader.Read();
            total = reader.GetInt32(0);
            draft = reader.GetInt32(1);
            approved = reader.GetInt32(2);
            rejected = reader.GetInt32(3);
            conflicts = reader.GetInt32(4);
        }
        return new MemorySuggestionSummary(
            Cfg.Enabled ? "READY" : "DISABLED",
            total, draft, approved, rejected, conflicts,
            ListRefusedCategories());
    }

    // ==================== user decisions ====================

    public MemorySuggestionRecord Edit(string id, string? content = null, string? category = null, string? title = null)
    {
        var existing = Get(id);
        if (existing.Status != MemorySuggestionStatuses.Draft)
            throw AlreadyDecided(existing, "Редагувати можна лише пропозицію в статусі DRAFT.");
        if (content is null && category is null && title is null)
            throw Invalid("Потрібно вказати content або category для редагування пропозиції.");

        var newContent = existing.Content;
        if (content is not null)
        {
            newContent = content.Trim();
            if (newContent.Length == 0) throw Invalid("content: текст пропозиції не може бути порожнім.");
            if (newContent.Length > MaxContentChars) throw Invalid($"content: максимум {MaxContentChars} символів.");
            var privacy = MemoryFactDetector.PrivacyReason(newContent);
            if (privacy is not null || _redactor.Redact(newContent) != newContent)
            {
                Log("privacy_refusal", "Редагування відхилено політикою конфіденційності.", new Dictionary<string, string>
                {
                    ["suggestionId"] = existing.Id, ["reason"] = privacy ?? "secret_pattern"
                });
                throw NomadException.Create(NomadErrorCodes.MemorySecretRejected, ErrorCategory.Security,
                    "Пропозиція містить дані, схожі на секрет (пароль, токен, ключ). Секрети не зберігаються.",
                    ErrorSeverity.Low, true);
            }
            if (Cfg.RespectMemoryRefusals && _memory.IsRefused(newContent))
                throw NomadException.Create(NomadErrorCodes.MemoryRefused, ErrorCategory.Memory,
                    "Користувач просив не запам'ятовувати цю інформацію — пропозицію не змінено.",
                    ErrorSeverity.Low, true);
        }

        var newCategory = existing.Category;
        if (category is not null)
        {
            newCategory = category.Trim().ToUpperInvariant();
            if (!MemorySuggestionCategories.IsKnown(newCategory))
                throw Invalid($"category: дозволено {string.Join(", ", MemorySuggestionCategories.All)}.");
        }

        var newTitle = existing.Title;
        if (title is not null)
        {
            newTitle = title.Trim();
            if (newTitle.Length == 0) newTitle = DeriveTitle(newContent);
            if (newTitle.Length > MaxTitleChars) newTitle = Truncate(newTitle, MaxTitleChars);
        }
        else if (content is not null)
        {
            newTitle = DeriveTitle(newContent);
        }

        // Перерахувати прапорці дубліката/суперечності для відредагованого тексту.
        DuplicateHit? dup = null;
        if (Cfg.DetectDuplicates) dup = FindDuplicate(newContent, existing.Id, null);
        ConflictHit? conflict = null;
        if (Cfg.DetectConflicts) conflict = FindConflict(newContent, newCategory, null);

        var now = ChatStore.Now();
        try
        {
            using var cn = _db.OpenConnection();
            using var cmd = cn.CreateCommand();
            cmd.CommandText = """
                UPDATE memory_suggestions SET content = $content, title = $title, category = $cat, content_hash = $hash,
                    duplicate_of = $dupo, duplicate_kind = $dupk, conflict_with = $cw, conflict_reason = $cr,
                    conflict_old_fact = $cof, updated_at = $now
                WHERE id = $id AND status = 'DRAFT';
                """;
            cmd.Parameters.AddWithValue("$content", newContent);
            cmd.Parameters.AddWithValue("$title", newTitle);
            cmd.Parameters.AddWithValue("$cat", newCategory);
            cmd.Parameters.AddWithValue("$hash", Hash(NormalizeForCompare(newContent)));
            cmd.Parameters.AddWithValue("$dupo", (object?)dup?.TargetId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$dupk", (object?)(dup is null ? null : $"{dup.TargetKind}:{dup.Kind}") ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$cw", (object?)conflict?.OldId ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$cr", (object?)(conflict is null ? null : Truncate(conflict.Reason, MaxReasonChars)) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$cof", (object?)(conflict is null ? null : Truncate(conflict.OldContent, MaxOldFactChars)) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$now", now);
            cmd.Parameters.AddWithValue("$id", existing.Id);
            if (cmd.ExecuteNonQuery() == 0)
            {
                var latest = Get(existing.Id);
                throw AlreadyDecided(latest, "Пропозицію вже вирішено; редагування неможливе.");
            }
        }
        catch (SqliteException ex) when (ex.Message.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase))
        {
            throw NomadException.Create(NomadErrorCodes.MemorySuggestionDuplicate, ErrorCategory.Memory,
                "Активна пропозиція з таким самим текстом уже існує (DRAFT).",
                ErrorSeverity.Low, true);
        }

        Log("suggestion_edited", "Пропозицію пам'яті відредаговано (статус DRAFT збережено).", new Dictionary<string, string>
        {
            ["suggestionId"] = existing.Id,
            ["category"] = newCategory,
            ["duplicate"] = dup is null ? "false" : "true",
            ["conflict"] = conflict is null ? "false" : "true"
        });
        return Get(existing.Id);
    }

    public MemorySuggestionRecord Reject(string id, string? reason = null)
    {
        var existing = Get(id);
        if (existing.Status == MemorySuggestionStatuses.Rejected)
        {
            Log("suggestion_reject_repeat", "Повторне відхилення пропозиції: статус уже REJECTED.", new Dictionary<string, string>
            {
                ["suggestionId"] = existing.Id
            });
            return existing;
        }
        if (existing.Status == MemorySuggestionStatuses.Approved)
            throw AlreadyDecided(existing, "Пропозицію вже затверджено; відхилити її не можна.");

        var note = string.IsNullOrWhiteSpace(reason) ? "user_rejected" : Truncate(reason.Trim(), MaxReasonChars);
        var now = ChatStore.Now();
        using (var cn = _db.OpenConnection())
        using (var cmd = cn.CreateCommand())
        {
            cmd.CommandText = """
                UPDATE memory_suggestions SET status = 'REJECTED', decision_at = $now, decision_reason = $reason, updated_at = $now
                WHERE id = $id AND status = 'DRAFT';
                """;
            cmd.Parameters.AddWithValue("$now", now);
            cmd.Parameters.AddWithValue("$reason", note);
            cmd.Parameters.AddWithValue("$id", existing.Id);
            if (cmd.ExecuteNonQuery() == 0)
            {
                var latest = Get(existing.Id);
                if (latest.Status == MemorySuggestionStatuses.Rejected) return latest;
                throw AlreadyDecided(latest, "Пропозицію вже вирішено.");
            }
        }

        if (Cfg.RespectMemoryRefusals) _memory.RecordRefusal(existing.Content);
        Log("suggestion_rejected", "Пропозицію пам'яті відхилено користувачем; пам'ять не створено.", new Dictionary<string, string>
        {
            ["suggestionId"] = existing.Id,
            ["category"] = existing.Category,
            ["reason"] = note
        });
        return Get(existing.Id);
    }

    public MemorySuggestionRecord Approve(string id, string? conflictAction = null, string? reason = null)
    {
        var existing = Get(id);
        if (existing.Status != MemorySuggestionStatuses.Draft)
            throw AlreadyDecided(existing, existing.Status == MemorySuggestionStatuses.Approved
                ? "Пропозицію вже затверджено; повторне створення запису пам'яті заборонено."
                : "Пропозицію вже відхилено; затвердити її не можна.");

        var action = (conflictAction ?? "").Trim().ToLowerInvariant();
        if (existing.ConflictWith is not null)
        {
            if (action.Length == 0)
                throw NomadException.Create(NomadErrorCodes.MemorySuggestionConflictActionRequired, ErrorCategory.Memory,
                    $"Пропозиція має можливу суперечність із записом {existing.ConflictWith}. " +
                    $"Вкажіть дію: {string.Join(", ", MemoryConflictActions.All)} (залишити старий, замінити, зберегти обидва).",
                    ErrorSeverity.Low, true);
            if (!MemoryConflictActions.All.Contains(action))
                throw Invalid($"conflictAction: дозволено {string.Join("/", MemoryConflictActions.All)} (отримано '{conflictAction}').");
            if (action == MemoryConflictActions.KeepOld)
            {
                var rejected = RejectInternal(existing, string.IsNullOrWhiteSpace(reason) ? "keep_old" : reason.Trim(), "suggestion_kept_old");
                return rejected;
            }
        }
        else if (action.Length > 0)
        {
            throw Invalid("conflictAction не потрібен: пропозиція не має позначеної суперечності.");
        }

        // Політика конфіденційності та відмов — до створення запису пам'яті.
        var privacy = MemoryFactDetector.PrivacyReason(existing.Content);
        if (privacy is not null || _redactor.Redact(existing.Content) != existing.Content)
        {
            Log("privacy_refusal", "Затвердження відхилено політикою конфіденційності.", new Dictionary<string, string>
            {
                ["suggestionId"] = existing.Id, ["reason"] = privacy ?? "secret_pattern"
            });
            throw NomadException.Create(NomadErrorCodes.MemorySecretRejected, ErrorCategory.Security,
                "Пропозиція містить дані, схожі на секрет (пароль, токен, ключ). Секрети не зберігаються в пам'яті.",
                ErrorSeverity.Low, true);
        }
        if (Cfg.RespectMemoryRefusals && _memory.IsRefused(existing.Content))
        {
            Log("refused_skipped", "Затвердження відхилено: користувач заборонив запам'ятовувати цю інформацію.", new Dictionary<string, string>
            {
                ["suggestionId"] = existing.Id
            });
            throw NomadException.Create(NomadErrorCodes.MemoryRefused, ErrorCategory.Memory,
                "Користувач просив не запам'ятовувати цю інформацію — запис не створено.",
                ErrorSeverity.Low, true);
        }

        // Захист від дубліката підтвердженої пам'яті (крім старого запису, який явно замінюється).
        if (Cfg.DetectDuplicates)
        {
            var excludeMemoryId = action == MemoryConflictActions.Replace ? existing.ConflictWith : null;
            var dup = FindDuplicate(existing.Content, existing.Id, excludeMemoryId);
            if (dup is not null && dup.TargetKind == "memory")
            {
                Log("duplicate_detected", "Затвердження відхилено: факт уже є в підтвердженій пам'яті.", new Dictionary<string, string>
                {
                    ["suggestionId"] = existing.Id, ["targetId"] = dup.TargetId, ["kind"] = dup.Kind
                });
                throw NomadException.Create(NomadErrorCodes.MemorySuggestionDuplicate, ErrorCategory.Memory,
                    $"Такий факт уже є в підтвердженій пам'яті ({dup.TargetId}); новий запис не створено.",
                    ErrorSeverity.Low, true);
            }
        }

        var memoryCategory = MemorySuggestionCategories.ToMemoryCategory(existing.Category);
        var title = string.IsNullOrWhiteSpace(existing.Title) ? DeriveTitle(existing.Content) : existing.Title;
        var note = string.IsNullOrWhiteSpace(reason) ? null : Truncate(reason.Trim(), MaxReasonChars);
        var now = ChatStore.Now();
        MemoryDraft memory;
        string? replacedOldId = null;

        using (var cn = _db.OpenConnection())
        using (var tx = cn.BeginTransaction())
        {
            // Атомарне захоплення: лише DRAFT може перейти в APPROVED (захист від подвійного підтвердження).
            using (var claim = cn.CreateCommand())
            {
                claim.Transaction = tx;
                claim.CommandText = """
                    UPDATE memory_suggestions SET status = 'APPROVED', decision_at = $now, decision_reason = $reason, updated_at = $now
                    WHERE id = $id AND status = 'DRAFT';
                    """;
                claim.Parameters.AddWithValue("$now", now);
                claim.Parameters.AddWithValue("$reason", (object?)note ?? DBNull.Value);
                claim.Parameters.AddWithValue("$id", existing.Id);
                if (claim.ExecuteNonQuery() != 1)
                {
                    tx.Rollback();
                    throw AlreadyDecided(Get(existing.Id), "Пропозицію вже вирішено (одночасне або повторне затвердження).");
                }
            }

            if (action == MemoryConflictActions.Replace)
            {
                var oldId = existing.ConflictWith!;
                string? oldStatus = null;
                using (var find = cn.CreateCommand())
                {
                    find.Transaction = tx;
                    find.CommandText = "SELECT status FROM memory_drafts WHERE id = $id;";
                    find.Parameters.AddWithValue("$id", oldId);
                    oldStatus = find.ExecuteScalar() as string;
                }
                if (oldStatus != MemoryStatuses.Approved)
                {
                    tx.Rollback();
                    throw NomadException.Create(NomadErrorCodes.MemorySuggestionConflictTargetMissing, ErrorCategory.Memory,
                        $"Старий запис пам'яті {oldId} не знайдено або він уже не APPROVED; заміна неможлива. Виберіть keep_both або відредагуйте пропозицію.",
                        ErrorSeverity.Low, true);
                }
                using (var updOld = cn.CreateCommand())
                {
                    updOld.Transaction = tx;
                    updOld.CommandText = "UPDATE memory_drafts SET status = 'REJECTED', decided_at = $now, updated_at = $now WHERE id = $id AND status = 'APPROVED';";
                    updOld.Parameters.AddWithValue("$now", now);
                    updOld.Parameters.AddWithValue("$id", oldId);
                    if (updOld.ExecuteNonQuery() != 1)
                    {
                        tx.Rollback();
                        throw NomadException.Create(NomadErrorCodes.MemorySuggestionConflictTargetMissing, ErrorCategory.Memory,
                            $"Старий запис пам'яті {oldId} змінився під час заміни; заміна скасована.",
                            ErrorSeverity.Low, true);
                    }
                }
                replacedOldId = oldId;
            }

            // Створення запису MEMORY-01 у тій самій транзакції: або обидві зміни, або жодної.
            memory = _memory.CreateInTransaction(cn, tx, memoryCategory, existing.Content, title, "memory_suggestion",
                existing.Id, existing.ConversationId, existing.SourceMessageId, existing.ConfidenceScore, approve: true);

            using (var link = cn.CreateCommand())
            {
                link.Transaction = tx;
                link.CommandText = "UPDATE memory_suggestions SET memory_id = $mid, updated_at = $now WHERE id = $id;";
                link.Parameters.AddWithValue("$mid", memory.Id);
                link.Parameters.AddWithValue("$now", now);
                link.Parameters.AddWithValue("$id", existing.Id);
                link.ExecuteNonQuery();
            }
            tx.Commit();
        }

        _memory.NotifyMemoryChanged(memory.Id);
        if (replacedOldId is not null) _memory.NotifyMemoryChanged(replacedOldId);
        Log("suggestion_approved", "Пропозицію затверджено користувачем; створено запис пам'яті APPROVED.", new Dictionary<string, string>
        {
            ["suggestionId"] = existing.Id,
            ["memoryId"] = memory.Id,
            ["category"] = existing.Category,
            ["memoryCategory"] = memoryCategory,
            ["action"] = action.Length > 0 ? action : "approve",
            ["replacedMemoryId"] = replacedOldId ?? ""
        });
        return Get(existing.Id);
    }

    private MemorySuggestionRecord RejectInternal(MemorySuggestionRecord existing, string reason, string logAction)
    {
        var note = Truncate(reason, MaxReasonChars);
        var now = ChatStore.Now();
        using (var cn = _db.OpenConnection())
        using (var cmd = cn.CreateCommand())
        {
            cmd.CommandText = """
                UPDATE memory_suggestions SET status = 'REJECTED', decision_at = $now, decision_reason = $reason, updated_at = $now
                WHERE id = $id AND status = 'DRAFT';
                """;
            cmd.Parameters.AddWithValue("$now", now);
            cmd.Parameters.AddWithValue("$reason", note);
            cmd.Parameters.AddWithValue("$id", existing.Id);
            if (cmd.ExecuteNonQuery() == 0)
            {
                var latest = Get(existing.Id);
                if (latest.Status == MemorySuggestionStatuses.Rejected) return latest;
                throw AlreadyDecided(latest, "Пропозицію вже вирішено.");
            }
        }
        if (Cfg.RespectMemoryRefusals) _memory.RecordRefusal(existing.Content);
        Log(logAction, "Пропозицію відхилено: старий факт залишено без змін.", new Dictionary<string, string>
        {
            ["suggestionId"] = existing.Id,
            ["category"] = existing.Category,
            ["reason"] = note
        });
        return Get(existing.Id);
    }

    // ==================== refusals ====================

    public bool IsCategoryRefused(string? category)
    {
        var c = (category ?? "").Trim().ToUpperInvariant();
        if (c.Length == 0) return false;
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM memory_category_refusals WHERE category = $c LIMIT 1;";
        cmd.Parameters.AddWithValue("$c", c);
        return cmd.ExecuteScalar() is not null;
    }

    public bool RefuseCategory(string category)
    {
        var c = (category ?? "").Trim().ToUpperInvariant();
        if (!MemorySuggestionCategories.IsKnown(c))
            throw Invalid($"category: дозволено {string.Join(", ", MemorySuggestionCategories.All)}.");
        using (var cn = _db.OpenConnection())
        using (var cmd = cn.CreateCommand())
        {
            cmd.CommandText = "INSERT OR IGNORE INTO memory_category_refusals(category, created_at) VALUES($c, $now);";
            cmd.Parameters.AddWithValue("$c", c);
            cmd.Parameters.AddWithValue("$now", ChatStore.Now());
            cmd.ExecuteNonQuery();
        }
        Log("category_refused", "Користувач заборонив пропозиції цієї категорії.", new Dictionary<string, string> { ["category"] = c });
        return true;
    }

    public bool AllowCategory(string category)
    {
        var c = (category ?? "").Trim().ToUpperInvariant();
        if (!MemorySuggestionCategories.IsKnown(c))
            throw Invalid($"category: дозволено {string.Join(", ", MemorySuggestionCategories.All)}.");
        int removed;
        using (var cn = _db.OpenConnection())
        using (var cmd = cn.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM memory_category_refusals WHERE category = $c;";
            cmd.Parameters.AddWithValue("$c", c);
            removed = cmd.ExecuteNonQuery();
        }
        Log("category_allowed", "Користувач знову дозволив пропозиції категорії.", new Dictionary<string, string>
        {
            ["category"] = c, ["removed"] = removed > 0 ? "true" : "false"
        });
        return removed > 0;
    }

    public IReadOnlyList<string> ListRefusedCategories()
    {
        var list = new List<string>();
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = "SELECT category FROM memory_category_refusals ORDER BY category;";
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) list.Add(reader.GetString(0));
        return list;
    }

    /// <summary>Явно дозволити повторну пропозицію відхиленого факту (знімає хеш відмови MEMORY-01).</summary>
    public MemorySuggestionRecord AllowSuggestion(string id)
    {
        var existing = Get(id);
        if (existing.Status != MemorySuggestionStatuses.Rejected)
            throw Invalid($"Дозволити повторну пропозицію можна лише для відхиленої (REJECTED) пропозиції (поточна: {existing.Status}).");
        if (Cfg.RespectMemoryRefusals) _memory.RemoveRefusal(existing.Content);
        using (var cn = _db.OpenConnection())
        using (var cmd = cn.CreateCommand())
        {
            cmd.CommandText = "UPDATE memory_suggestions SET refusal_cleared = 1, decision_reason = 'user_allowed', updated_at = $now WHERE id = $id;";
            cmd.Parameters.AddWithValue("$now", ChatStore.Now());
            cmd.Parameters.AddWithValue("$id", existing.Id);
            cmd.ExecuteNonQuery();
        }
        Log("refusal_cleared", "Користувач явно дозволив повторну пропозицію відхиленого факту.", new Dictionary<string, string>
        {
            ["suggestionId"] = existing.Id
        });
        return Get(existing.Id);
    }

    private bool IsFactRefused(string content, string sourceSentence, string sourceText)
    {
        return _memory.IsRefused(content)
               || _memory.IsRefused(sourceSentence)
               || _memory.IsRefused(sourceText)
               || _memory.IsRefused(NormalizeForCompare(content));
    }

    // ==================== duplicates / conflicts ====================

    private DuplicateHit? FindDuplicate(string content, string? excludeSuggestionId, string? excludeMemoryId)
    {
        var normalized = NormalizeForCompare(content);
        if (normalized.Length == 0) return null;
        var terms = KeyTerms(content);

        // 1. Підтверджена пам'ять (APPROVED).
        foreach (var m in _memory.List(MemoryStatuses.Approved, null, null, includeIdentity: false, limit: 2000))
        {
            if (excludeMemoryId is not null && m.Id == excludeMemoryId) continue;
            if (m.Protected) continue;
            if (IsDuplicateText(content, normalized, terms, m.Content, out var kind))
                return new DuplicateHit("memory", m.Id, MemoryStatuses.Approved, kind, m.Content);
        }

        // 2. Активні DRAFT і 3. попередні REJECTED (якщо відмову не знято явно).
        var suggestions = new List<(string Id, string Content, string Status)>();
        using (var cn = _db.OpenConnection())
        using (var cmd = cn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT id, content, status FROM memory_suggestions
                WHERE status = 'DRAFT' OR (status = 'REJECTED' AND refusal_cleared = 0)
                ORDER BY created_at DESC, rowid DESC LIMIT 1000;
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var id = reader.GetString(0);
                if (excludeSuggestionId is not null && id == excludeSuggestionId) continue;
                suggestions.Add((id, reader.GetString(1), reader.GetString(2)));
            }
        }
        foreach (var s in suggestions.Where(s => s.Status == MemorySuggestionStatuses.Draft))
        {
            if (IsDuplicateText(content, normalized, terms, s.Content, out var kind))
                return new DuplicateHit("suggestion", s.Id, MemorySuggestionStatuses.Draft, kind, s.Content);
        }
        foreach (var s in suggestions.Where(s => s.Status == MemorySuggestionStatuses.Rejected))
        {
            if (IsDuplicateText(content, normalized, terms, s.Content, out var kind))
                return new DuplicateHit("suggestion", s.Id, MemorySuggestionStatuses.Rejected, kind, s.Content);
        }

        // 4. Необов'язкова семантична перевірка через EMBEDDING-01 (лише UseEmbeddings=true).
        return FindSemanticDuplicate(content);
    }

    private static bool IsDuplicateText(string content, string normalized, HashSet<string> terms, string otherContent, out string kind)
    {
        kind = "";
        if (string.IsNullOrWhiteSpace(otherContent)) return false;
        if (NormalizeForCompare(otherContent) == normalized) { kind = "exact"; return true; }
        // Якщо значення (число/версія) відрізняється — це не дублікат, а потенційна суперечність.
        if (HasDistinctValue(content, otherContent)) return false;
        var otherTerms = KeyTerms(otherContent);
        if (terms.Count == 0 || otherTerms.Count == 0) return false;
        if (terms.SetEquals(otherTerms)) { kind = "normalized"; return true; }
        var inter = terms.Count(otherTerms.Contains);
        if (inter == 0) return false;
        var min = Math.Min(terms.Count, otherTerms.Count);
        var overlap = (double)inter / min;
        if (overlap >= 0.75) { kind = "paraphrase"; return true; }
        return false;
    }

    private DuplicateHit? FindSemanticDuplicate(string content)
    {
        if (!Cfg.UseEmbeddings || Embedding is null) return null;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1200));
            var response = Embedding.SearchAsync(new EmbeddingSearchRequest
            {
                Query = content,
                Limit = 5,
                Mode = "SEMANTIC_ONLY",
                IncludeMemory = true,
                IncludeKnowledge = false
            }, cts.Token).GetAwaiter().GetResult();
            foreach (var hit in response.Results)
            {
                if (string.IsNullOrWhiteSpace(hit.MemoryId)) continue;
                if (hit.SemanticScore is >= 0.82)
                    return new DuplicateHit("memory", hit.MemoryId!, MemoryStatuses.Approved, "semantic", hit.Snippet ?? "");
            }
        }
        catch (Exception ex)
        {
            Log("embedding_unavailable", "Семантична перевірка дублікатів недоступна; використано детерміновану перевірку.", new Dictionary<string, string>
            {
                ["error"] = ex.GetType().Name
            });
        }
        return null;
    }

    private ConflictHit? FindConflict(string content, string category, string? excludeMemoryId)
    {
        ConflictHit? best = null;
        double bestScore = 0;
        foreach (var old in _memory.List(MemoryStatuses.Approved, null, null, includeIdentity: false, limit: 2000))
        {
            if (old.Protected) continue;
            if (excludeMemoryId is not null && old.Id == excludeMemoryId) continue;
            var hit = DetectConflict(content, category, old);
            if (hit is null) continue;
            var score = SubjectOverlap(content, old.Content);
            if (best is null || score > bestScore)
            {
                best = hit;
                bestScore = score;
            }
        }
        return best;
    }

    private static ConflictHit? DetectConflict(string content, string category, MemoryDraft old)
    {
        var oldText = old.Content;

        // 1. Мовні вподобання.
        var newLang = LanguageTarget(content);
        var oldLang = LanguageTarget(oldText);
        if (newLang is not null && oldLang is not null && newLang != oldLang && LooksLikeLanguagePreference(content) && LooksLikeLanguagePreference(oldText))
        {
            return new ConflictHit(old.Id, oldText,
                $"Зміна мовного вподобання: {LangLabel(oldLang)} → {LangLabel(newLang)}");
        }

        // 2. Числові характеристики (RAM, обсяг диска, частота, ядра тощо).
        var newMeasures = ExtractMeasurements(content);
        var oldMeasures = ExtractMeasurements(oldText);
        foreach (var nm in newMeasures)
        {
            foreach (var om in oldMeasures)
            {
                if (!string.Equals(nm.Kind, om.Kind, StringComparison.OrdinalIgnoreCase)) continue;
                if (Math.Abs(nm.Value - om.Value) < 0.0001) continue;
                if (!SameSubject(content, oldText)) continue;
                if (OtherDeviceRegex.IsMatch(content) || OtherDeviceRegex.IsMatch(oldText))
                {
                    return new ConflictHit(old.Id, oldText,
                        $"Можливо, йдеться про інший пристрій ({om.Raw} → {nm.Raw}) — потрібне уточнення; старий факт не перезаписується автоматично");
                }
                return new ConflictHit(old.Id, oldText, $"Зміна характеристики: {om.Raw} → {nm.Raw}");
            }
        }

        // 3. Версії продуктів / вимоги проєкту.
        var newVersions = ExtractVersions(content);
        var oldVersions = ExtractVersions(oldText);
        foreach (var nv in newVersions)
        {
            foreach (var ov in oldVersions)
            {
                if (!string.Equals(nv.Product, ov.Product, StringComparison.OrdinalIgnoreCase)) continue;
                if (nv.Version == ov.Version) continue;
                if (!SameSubject(content, oldText)) continue;
                if (string.Equals(nv.Product, "dotnet", StringComparison.OrdinalIgnoreCase))
                    return new ConflictHit(old.Id, oldText, $"Зміна вимоги проєкту: .NET {ov.Version} → .NET {nv.Version}");
                return new ConflictHit(old.Id, oldText, $"Зміна версії {nv.Product}: {ov.Version} → {nv.Version}");
            }
        }

        // 4. Постійні обмеження (наприклад, CPU-only ↔ GPU, офлайн ↔ мережа).
        if (ConstraintLike.IsMatch(oldText) && SameSubject(content, oldText))
        {
            var oldCpu = HasCpuOnly(oldText);
            var oldGpu = HasGpu(oldText);
            var newCpu = HasCpuOnly(content);
            var newGpu = HasGpu(content);
            if (oldCpu && newGpu && !newCpu)
                return new ConflictHit(old.Id, oldText, "Зміна вимоги проєкту: CPU-only → GPU");
            if (oldGpu && newCpu && !newGpu)
                return new ConflictHit(old.Id, oldText, "Зміна вимоги проєкту: GPU → CPU-only");
            var oldOffline = Regex.IsMatch(oldText, @"(?i)\b(офлайн|offline|без\s+мережі|без\s+сети|without\s+network)\b");
            var oldOnline = Regex.IsMatch(oldText, @"(?i)\b(онлайн|online|з\s+мережею|с\s+сетью|with\s+network|network\s+access)\b");
            var newOffline = Regex.IsMatch(content, @"(?i)\b(офлайн|offline|без\s+мережі|без\s+сети|without\s+network)\b");
            var newOnline = Regex.IsMatch(content, @"(?i)\b(онлайн|online|з\s+мережею|с\s+сетью|with\s+network|network\s+access)\b");
            if (oldOffline && newOnline && !newOffline)
                return new ConflictHit(old.Id, oldText, "Зміна вимоги проєкту: офлайн → з мережею");
            if (oldOnline && newOffline && !newOnline)
                return new ConflictHit(old.Id, oldText, "Зміна вимоги проєкту: з мережею → офлайн");
        }

        return null;
    }

    private static bool HasDistinctValue(string a, string b)
    {
        var am = ExtractMeasurements(a);
        var bm = ExtractMeasurements(b);
        foreach (var x in am)
            foreach (var y in bm)
                if (string.Equals(x.Kind, y.Kind, StringComparison.OrdinalIgnoreCase) &&
                    Math.Abs(x.Value - y.Value) >= 0.0001 && SameSubject(a, b))
                    return true;
        var av = ExtractVersions(a);
        var bv = ExtractVersions(b);
        foreach (var x in av)
            foreach (var y in bv)
                if (string.Equals(x.Product, y.Product, StringComparison.OrdinalIgnoreCase) &&
                    x.Version != y.Version && SameSubject(a, b))
                    return true;
        return false;
    }

    private static bool HasCpuOnly(string text) =>
        Regex.IsMatch(text, @"(?i)\bcpu\b|cpu-only|тільки\s+на\s+cpu|только\s+на\s+cpu|only\s+(?:on\s+)?cpu|лише\s+на\s+cpu");

    private static bool HasGpu(string text) =>
        Regex.IsMatch(text, @"(?i)\bgpu\b|відеокарт\w*|видеокарт\w*|nvidia|radeon|geforce");

    private static bool LooksLikeLanguagePreference(string text) =>
        LangLook.IsMatch(text) &&
        Regex.IsMatch(text, @"(?i)(відповід\w*|repl\w*|answer\w*|ответ\w*|speak\w*|talk\w*|говор\w*|спілку\w*|обща\w*|language|мов\w*|язык\w*|переваг\w*|prefer\w*|предпочита\w*|завжди|always|всегда)");

    private static string? LanguageTarget(string text)
    {
        if (!LangLook.IsMatch(text)) return null;
        var l = text.ToLowerInvariant();
        if (Regex.IsMatch(l, "українськ|украинск|по-українськи|ukrainian|\\buk\\b")) return "uk";
        if (Regex.IsMatch(l, "російськ|русск|по-русски|russian|\\bru\\b")) return "ru";
        if (Regex.IsMatch(l, "англійськ|английск|english|\\ben\\b")) return "en";
        return null;
    }

    private static string LangLabel(string code) => code switch
    {
        "uk" => "українська",
        "ru" => "російська",
        _ => "англійська"
    };

    private static List<(string Kind, double Value, string Raw)> ExtractMeasurements(string text)
    {
        var list = new List<(string Kind, double Value, string Raw)>();
        foreach (Match m in MeasureRegex.Matches(text ?? ""))
        {
            if (m.Groups[1].Success)
            {
                var raw = m.Value.Trim();
                var numText = m.Groups[1].Value.Replace(',', '.');
                if (!double.TryParse(numText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var num)) continue;
                var unit = m.Groups[2].Value.ToLowerInvariant();
                var (kind, value) = unit switch
                {
                    "гб" or "gb" => ("gb", num),
                    "мб" or "mb" => ("gb", num / 1024.0),
                    "тб" or "tb" => ("gb", num * 1024.0),
                    "ггц" or "ghz" => ("ghz", num),
                    "мгц" or "mhz" => ("ghz", num / 1000.0),
                    _ => ("", num)
                };
                if (kind.Length > 0) list.Add((kind, value, raw));
            }
            else if (m.Groups[3].Success)
            {
                var raw = m.Value.Trim();
                if (int.TryParse(m.Groups[3].Value, out var cores))
                    list.Add(("cores", cores, raw));
            }
        }
        return list;
    }

    private static List<(string Product, string Version)> ExtractVersions(string text)
    {
        var list = new List<(string Product, string Version)>();
        foreach (Match m in VersionRegex.Matches(text ?? ""))
        {
            var product = m.Groups[1].Value.ToLowerInvariant() switch
            {
                ".net" or "dotnet" => "dotnet",
                "postgresql" or "postgres" => "postgres",
                "node.js" or "nodejs" or "node" => "node",
                var p => p
            };
            list.Add((product, m.Groups[2].Value));
        }
        return list;
    }

    private static bool SameSubject(string a, string b)
    {
        var ta = KeyTerms(a);
        var tb = KeyTerms(b);
        if (ta.Count == 0 || tb.Count == 0) return false;
        var shared = ta.Where(tb.Contains).Where(t => !UnitTokens.Contains(t)).ToList();
        if (shared.Count == 0) return false;
        var nonComputerA = ta.Any(t => t != "computer" && !UnitTokens.Contains(t));
        var nonComputerB = tb.Any(t => t != "computer" && !UnitTokens.Contains(t));
        if (shared.Any(t => t != "computer")) return true;
        // Спільний лише "computer": приймаємо, якщо в обох текстах немає інших предметних слів (напр., лише ядра).
        return !nonComputerA && !nonComputerB;
    }

    private static double SubjectOverlap(string a, string b)
    {
        var ta = KeyTerms(a);
        var tb = KeyTerms(b);
        if (ta.Count == 0 || tb.Count == 0) return 0;
        var inter = ta.Count(tb.Contains);
        return (double)inter / Math.Min(ta.Count, tb.Count);
    }

    // ==================== text helpers ====================

    public static string NormalizeForCompare(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        var s = (text ?? "").Trim().ToLowerInvariant();
        s = TokenClean.Replace(s, " ");
        s = Spaces.Replace(s, " ").Trim();
        return s;
    }

    private static HashSet<string> KeyTerms(string? text)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var normalized = NormalizeForCompare(text);
        if (normalized.Length == 0) return result;
        foreach (var raw in normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (raw.Length < 2) continue;
            if (raw.All(char.IsDigit)) continue;
            if (StopWords.Contains(raw)) continue;
            var token = Canon.TryGetValue(raw, out var mapped) ? mapped : raw;
            if (StopWords.Contains(token)) continue;
            result.Add(token);
        }
        return result;
    }

    private static string Hash(string normalized) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized))).ToLowerInvariant();

    private static string DeriveTitle(string content)
    {
        var s = Regex.Replace((content ?? "").Trim(), @"\s+", " ");
        if (s.Length <= 80) return s;
        return s[..80].TrimEnd() + "…";
    }

    private static string Truncate(string? value, int max)
    {
        var v = (value ?? "").Trim();
        if (v.Length <= max) return v;
        return v[..(max - 1)].TrimEnd() + "…";
    }

    // ==================== row mapping / logging / errors ====================

    private static MemorySuggestionRecord Read(SqliteDataReader r) => new()
    {
        Id = r.GetString(0),
        Content = r.GetString(1),
        Title = r.GetString(2),
        Category = r.GetString(3),
        Status = r.GetString(4),
        Confidence = r.GetString(5),
        ConfidenceScore = r.GetDouble(6),
        SourceType = r.GetString(7),
        SourceMessageId = r.IsDBNull(8) ? null : r.GetString(8),
        ConversationId = r.IsDBNull(9) ? null : r.GetString(9),
        DuplicateOf = r.IsDBNull(10) ? null : r.GetString(10),
        DuplicateKind = r.IsDBNull(11) ? null : r.GetString(11),
        ConflictWith = r.IsDBNull(12) ? null : r.GetString(12),
        ConflictReason = r.IsDBNull(13) ? null : r.GetString(13),
        ConflictOldFact = r.IsDBNull(14) ? null : r.GetString(14),
        DecisionAt = r.IsDBNull(15) ? null : r.GetString(15),
        DecisionReason = r.IsDBNull(16) ? null : r.GetString(16),
        MemoryId = r.IsDBNull(17) ? null : r.GetString(17),
        CreatedAt = r.GetString(18),
        UpdatedAt = r.GetString(19),
        SourceText = r.IsDBNull(20) ? "" : r.GetString(20)
    };

    private void Log(string action, string message, Dictionary<string, string> meta)
    {
        try
        {
            var data = new Dictionary<string, string>(meta) { ["action"] = action, ["component"] = LogSource };
            _log.Info(LogSource, message, data);
        }
        catch
        {
            // журнал не має ламати обробку повідомлення
        }
    }

    private void LogError(string action, Exception ex)
    {
        try
        {
            _log.Warn(LogSource, $"Помилка Memory Suggestions ({action}): {ex.GetType().Name}. Чат продовжує роботу.",
                new Dictionary<string, string> { ["action"] = action, ["error"] = ex.GetType().Name });
        }
        catch { /* ignore */ }
    }

    private static NomadException Invalid(string message) =>
        NomadException.Create(NomadErrorCodes.MemorySuggestionInvalid, ErrorCategory.Validation, message, ErrorSeverity.Low, true);

    private static NomadException InvalidStatus(string status) =>
        NomadException.Create(NomadErrorCodes.MemorySuggestionInvalidStatus, ErrorCategory.Validation,
            $"Недопустимий статус пропозиції «{status}». Дозволено: {string.Join(", ", MemorySuggestionStatuses.All)}.",
            ErrorSeverity.Low, true,
            new Dictionary<string, string> { ["status"] = status });

    private static NomadException NotFound(string id) =>
        NomadException.Create(NomadErrorCodes.MemorySuggestionNotFound, ErrorCategory.NotFound,
            $"Пропозицію пам'яті не знайдено: {id}.", ErrorSeverity.Low, true,
            new Dictionary<string, string> { ["suggestionId"] = id });

    private static NomadException AlreadyDecided(MemorySuggestionRecord existing, string message) =>
        NomadException.Create(NomadErrorCodes.MemorySuggestionAlreadyDecided, ErrorCategory.Memory,
            $"{message} (id: {existing.Id}, статус: {existing.Status}" +
            (existing.MemoryId is null ? ")" : $", запис пам'яті: {existing.MemoryId})"),
            ErrorSeverity.Low, true,
            new Dictionary<string, string>
            {
                ["suggestionId"] = existing.Id,
                ["status"] = existing.Status,
                ["memoryId"] = existing.MemoryId ?? ""
            });
}
