using System.Diagnostics;
using System.Text.RegularExpressions;
using Nomad.Ai;
using Nomad.Chat.Documents;
using Nomad.Core;
using Nomad.Core.Configuration;
using Nomad.Core.Errors;
using Nomad.Core.Logging;

namespace Nomad.Chat.Translation;

/// <summary>
/// Фасад NOMAD TRANSLATION ENGINE (ADVANCED-01D): Language Detector, Translation Router, рушії
/// перекладу (локальна LLM через AI-LOCAL-01 + розширювані майбутні адаптери), мовні вподобання
/// з MEMORY-01 (лише APPROVED), переклад документів TXT/Markdown через наявний DocumentExtractor.
/// Реалізує наявний контракт ITranslator, тому Orchestrator/ChatService/API отримують його без змін.
/// </summary>
public sealed class TranslationService : ITranslator
{
    public const string ComponentId = "translation-engine";

    private static readonly string[] DirectionPairs = BuildDirectionPairs();

    private readonly NomadPaths _paths;
    private readonly NomadConfig _config;
    private readonly INomadLog _log;
    private readonly MemoryService? _memory;
    private readonly ChatStore? _store;
    private readonly List<ITranslationEngine> _engines = new();
    private readonly TranslationRouter _router;
    private volatile TranslationGlossary _glossary;

    public TranslationService(NomadPaths paths, NomadConfig config, ILlmProvider llm, INomadLog log,
        MemoryService? memory = null, ChatStore? store = null, IReadOnlyList<ITranslationEngine>? additionalEngines = null)
    {
        _paths = paths;
        _config = config;
        _log = log;
        _memory = memory;
        _store = store;
        _glossary = LoadGlossary();

        // Локальна LLM (AI-LOCAL-01) — перший доступний адаптер; спеціалізовані рушії можуть бути додані.
        _engines.Add(new LocalLlmTranslationEngine(llm, config.Translation, log));
        if (additionalEngines is not null)
        {
            foreach (var engine in additionalEngines)
                if (engine is not null && _engines.All(e => !string.Equals(e.Id, engine.Id, StringComparison.OrdinalIgnoreCase)))
                    _engines.Add(engine);
        }

        _router = new TranslationRouter(config.Translation, log, _engines, () => _glossary);
    }

    public TranslationRouter Router => _router;
    public TranslationGlossary Glossary => _glossary;
    public IReadOnlyList<ITranslationEngine> Engines => _engines;

    // ==================== ITranslator ====================

    public string Id => ComponentId;

    /// <summary>Модуль налаштовано (увімкнено); доступність машинного рушія відображається в Status.</summary>
    public bool IsConfigured => _config.Translation.Enabled;

    public string Status
    {
        get
        {
            try
            {
                if (!_config.Translation.Enabled) return TranslationStates.Disabled;
                var engines = GetEngines();
                if (engines.Any(e => e.Available)) return TranslationStates.Available;
                return TranslationStates.Limited;
            }
            catch
            {
                return TranslationStates.Error;
            }
        }
    }

    public string StatusDetail
    {
        get
        {
            var status = Status;
            var engineParts = _engines.Select(e =>
            {
                try { return $"{e.DisplayName}: {e.Status}"; }
                catch { return $"{e.Id}: ERROR"; }
            });
            var detector = "Language Detector: AVAILABLE (детермінований, uk/ru/en/und, без LLM і моделей)";
            var router = _config.Translation.Enabled
                ? "Translation Router: AVAILABLE"
                : "Translation Router: DISABLED";
            var head = status switch
            {
                TranslationStates.Disabled => "Translation Engine вимкнено (translation.enabled=false). Визначення мови та переклад недоступні.",
                TranslationStates.Available => "Translation Engine працює: доступний локальний рушій перекладу.",
                TranslationStates.Limited => "Translation Engine працює в обмеженому режимі (LIMITED): визначення мови, перевірка параметрів, " +
                                             "маршрутизація та переклад однаковою мовою працюють; машинний рушій перекладу недоступний, " +
                                             "тому переклад іншою мовою повертає TRANSLATION_ENGINE_UNAVAILABLE (вигаданий переклад не видається).",
                _ => "Translation Engine у стані ERROR: внутрішня помилка модуля перекладу."
            };
            return $"{head} {detector}; {router}; рушії: {string.Join("; ", engineParts)}. " +
                   "Хмарний переклад вимкнено (AllowCloud=false); зовнішні запити не виконуються.";
        }
    }

    public async Task<TranslationResult> TranslateAsync(TranslationRequest request, CancellationToken cancellationToken = default)
    {
        var outcome = await TranslateAsync(new TranslationInput(request.Text, request.FromLanguage, request.ToLanguage), cancellationToken)
            .ConfigureAwait(false);
        return new TranslationResult(
            outcome.Success,
            outcome.Status,
            outcome.Engine,
            outcome.TranslatedText,
            outcome.SourceLanguage,
            outcome.Message,
            outcome.TargetLanguage);
    }

    // ==================== основний API ====================

    public async Task<TranslationOutcome> TranslateAsync(TranslationInput input, CancellationToken cancellationToken = default)
    {
        var resolvedBy = "explicit";
        var target = input.TargetLanguage;
        if (string.IsNullOrWhiteSpace(target))
        {
            target = ResolveTargetLanguage(null, input.ConversationId, input.UseChatPreferences, out resolvedBy);
        }
        else
        {
            var norm = TranslationRouter.NormalizeLanguage(target);
            if (norm.Length > 0) target = norm;
        }

        var outcome = await _router.TranslateAsync(input with { TargetLanguage = target }, cancellationToken).ConfigureAwait(false);
        return outcome with { ResolvedBy = string.IsNullOrWhiteSpace(input.TargetLanguage) ? resolvedBy : "explicit" };
    }

    /// <summary>
    /// Визначає цільову мову за пріоритетом §11.1:
    /// явна команда → налаштування поточного чату → підтверджені вподобання MEMORY-01 → глобальна конфігурація → uk.
    /// </summary>
    public string ResolveTargetLanguage(string? explicitTarget, string? conversationId, bool useChatPreferences, out string resolvedBy)
    {
        var explicitNorm = TranslationRouter.NormalizeLanguage(explicitTarget);
        if (!string.IsNullOrWhiteSpace(explicitTarget) && explicitNorm.Length > 0)
        {
            resolvedBy = "explicit";
            return explicitNorm;
        }

        if (useChatPreferences)
        {
            // 2. Налаштування поточного чату (мова відповідей, явно задана користувачем).
            if (_store is not null)
            {
                try
                {
                    var settings = _store.GetSettings(_config);
                    if (ChatLanguages.IsSupported(settings.ResponseLanguage))
                    {
                        resolvedBy = "chat";
                        return settings.ResponseLanguage;
                    }
                }
                catch
                {
                    // Пошкоджені налаштування чату не повинні ламати переклад — переходимо до наступного рівня.
                }
            }

            // 3. Підтверджені мовні вподобання MEMORY-01 (лише APPROVED; DRAFT/REJECTED ігноруються).
            var preference = GetApprovedLanguagePreference();
            if (preference.Length > 0)
            {
                resolvedBy = "memory";
                return preference;
            }
        }

        // 4. Глобальні налаштування NOMAD.
        var configured = ChatLanguages.Normalize(_config.Translation.DefaultTargetLanguage);
        if (configured.Length > 0)
        {
            resolvedBy = "config";
            return configured;
        }

        // 5. Значення за замовчуванням.
        resolvedBy = "default";
        return ChatLanguages.Ukrainian;
    }

    /// <summary>Повертає мову з підтверджених (APPROVED) записів MEMORY-01 категорії PREFERENCE або "" якщо немає.</summary>
    public string GetApprovedLanguagePreference()
    {
        if (_memory is null) return "";
        try
        {
            var list = _memory.List(status: MemoryStatuses.Approved, category: MemoryCategories.Preference, includeIdentity: false, limit: 200);
            foreach (var record in list)
            {
                if (record.Status != MemoryStatuses.Approved) continue;
                if (TryParseLanguagePreference(record.Content, out var lang)) return lang;
                if (TryParseLanguagePreference(record.Title, out lang)) return lang;
            }
        }
        catch
        {
            // Помилка читання пам'яті не блокує переклад: використовуються налаштування нижчого пріоритету.
        }
        return "";
    }

    private static readonly Regex PreferenceCue = new(
        @"віддає\s+перевагу|надає\s+перевагу|перевагу|предпочитает|предпочитаю|prefers?|preference|бажає|хочет|wants?|відповід|ответ|repl(?:y|ies)|переклад|перевод|translat",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex TranslationClauseRegex = new(
        @"(?:переклад\w*|перевод\w*|translations?)[\s\S]{0,40}?(?<lang>українськ\w*|украинск\w*|ukrainian|російськ\w*|русск\w*|russian|англійськ\w*|английск\w*|english)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Розпізнає мовне вподобання у тексті підтвердженого запису пам'яті (канонічні фрази uk/ru/en).</summary>
    public static bool TryParseLanguagePreference(string? content, out string language)
    {
        language = "";
        var text = (content ?? "").Trim().ToLowerInvariant();
        if (text.Length == 0 || !PreferenceCue.IsMatch(text)) return false;

        var clause = TranslationClauseRegex.Match(text);
        if (clause.Success)
        {
            var lang = LanguageFromName(clause.Groups["lang"].Value);
            if (lang.Length > 0) { language = lang; return true; }
        }

        var hits = new List<string>();
        if (Regex.IsMatch(text, @"українськ|украинск|ukrainian|\buk\b|\bua\b")) hits.Add(ChatLanguages.Ukrainian);
        if (Regex.IsMatch(text, @"російськ|русск|russian|\bru\b")) hits.Add(ChatLanguages.Russian);
        if (Regex.IsMatch(text, @"англійськ|английск|english|\ben\b")) hits.Add(ChatLanguages.English);
        if (hits.Count == 1)
        {
            language = hits[0];
            return true;
        }
        return false;
    }

    private static string LanguageFromName(string value)
    {
        var v = value.ToLowerInvariant();
        if (v.StartsWith("українськ") || v.StartsWith("украинск") || v.StartsWith("ukrainian")) return ChatLanguages.Ukrainian;
        if (v.StartsWith("російськ") || v.StartsWith("русск") || v.StartsWith("russian")) return ChatLanguages.Russian;
        if (v.StartsWith("англійськ") || v.StartsWith("английск") || v.StartsWith("english")) return ChatLanguages.English;
        return "";
    }

    // ==================== діагностика та довідка ====================

    public LanguageDetectionResult Detect(string? text) => TranslationLanguageDetector.Detect(text);

    public IReadOnlyList<TranslationLanguageInfo> GetLanguages()
    {
        var list = new List<TranslationLanguageInfo>
        {
            new(ChatLanguages.Auto, "Auto-detect", "Авто", true, false, true),
            new(ChatLanguages.Ukrainian, "Ukrainian", "Українська", true, true, false),
            new(ChatLanguages.Russian, "Russian", "Русский", true, true, false),
            new(ChatLanguages.English, "English", "English", true, true, false)
        };
        return list;
    }

    public IReadOnlyList<TranslationDirectionInfo> GetDirections() =>
        DirectionPairs.Select(p => new TranslationDirectionInfo(p[..2], p[^2..])).ToList();

    public IReadOnlyList<TranslationEngineInfo> GetEngines()
    {
        var list = new List<TranslationEngineInfo>();
        foreach (var engine in _engines)
        {
            string status, detail;
            try { status = engine.Status; }
            catch { status = TranslationStates.Error; }
            try { detail = engine.StatusDetail; }
            catch { detail = "Стан рушія недоступний."; }
            var enabled = _config.Translation.Enabled &&
                          (engine.Id != LocalLlmTranslationEngine.EngineId ||
                           (_config.Translation.UseLocalLlm && !string.Equals(_config.Translation.DefaultEngine, "none", StringComparison.OrdinalIgnoreCase)));
            list.Add(new TranslationEngineInfo(
                engine.Id,
                engine.DisplayName,
                engine.Kind,
                status,
                detail,
                status == TranslationStates.Available && _config.Translation.Enabled,
                engine.IsLocal,
                enabled,
                engine.SupportedLanguages,
                engine.SupportedDirections));
        }
        return list;
    }

    public TranslationStatusInfo GetStatus()
    {
        var t = _config.Translation;
        var engines = GetEngines();
        var status = Status;
        return new TranslationStatusInfo
        {
            Status = status,
            Detail = StatusDetail,
            Enabled = t.Enabled,
            AllowCloud = t.AllowCloud,
            DefaultSourceLanguage = t.DefaultSourceLanguage,
            DefaultTargetLanguage = t.DefaultTargetLanguage,
            DefaultEngine = t.DefaultEngine,
            DetectorStatus = TranslationStates.Available,
            DetectorDetail = "Language Detector: детермінована евристика (характерні літери, словникові маркери, частотність слів); " +
                             "мови uk/ru/en, стан und для неоднозначних/коротких/технічних повідомлень, виявлення змішаного тексту, " +
                             "виключення коду/JSON/XML/YAML/команд/шляхів/URL/IP/журналів. Працює без LLM і моделей.",
            RouterStatus = t.Enabled ? TranslationStates.Available : TranslationStates.Disabled,
            RouterDetail = $"Translation Router: валідація параметрів, визначення мови (auto), вибір сумісного рушія, захист фрагментів " +
                           $"(код, команди, шляхи, URL, IP, числа, ідентифікатори, терміни словника), поділ великих текстів " +
                           $"(фрагмент ≤ {t.ChunkCharacters} симв.), тайм-аут {t.TimeoutSeconds} с, скасування, " +
                           $"ліміт одночасних перекладів {t.MaxConcurrentRequests}.",
            MaxInputCharacters = t.MaxInputCharacters,
            MaxConcurrentRequests = t.MaxConcurrentRequests,
            TimeoutSeconds = t.TimeoutSeconds,
            ChunkCharacters = t.ChunkCharacters,
            MaxDocumentCharacters = t.MaxDocumentCharacters,
            PreserveCode = t.PreserveCode,
            PreserveFormatting = t.PreserveFormatting,
            GlossaryPath = t.GlossaryPath,
            GlossaryEntries = _glossary.Count,
            Engines = engines
        };
    }

    public void ReloadGlossary()
    {
        _glossary = LoadGlossary();
        _log.Info("translation", $"Термінологічний словник перезавантажено: записів {_glossary.Count}.");
    }

    private TranslationGlossary LoadGlossary()
    {
        var relative = _config.Translation.GlossaryPath;
        if (string.IsNullOrWhiteSpace(relative)) return TranslationGlossary.Empty;
        string fullPath;
        try { fullPath = _paths.Resolve(relative); }
        catch { return TranslationGlossary.Empty; }
        return TranslationGlossary.Load(fullPath, _log);
    }

    // ==================== переклад документів ====================

    /// <summary>
    /// Переклад текстового документа (звичайний текст, TXT, Markdown). Використовує наявний
    /// DocumentExtractor NOMAD; PDF/DOCX/RTF на цьому етапі не підтримуються. Оригінал не змінюється,
    /// файли не записуються: результат повертається як текст.
    /// </summary>
    public async Task<DocumentTranslationResult> TranslateDocumentAsync(byte[] bytes, string? format, string? fileName,
        string? sourceLanguage = null, string? targetLanguage = null, string? conversationId = null,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        DocumentTranslationResult Fail(string status, string message, string fmt = "") => new()
        {
            Success = false,
            Status = status,
            TranslatedText = null,
            TargetLanguage = targetLanguage ?? "",
            Engine = "none",
            Format = fmt,
            Message = message,
            DurationMs = sw.ElapsedMilliseconds
        };

        if (!_config.Translation.Enabled)
            return Fail(TranslationOutcomeStatuses.Disabled, "Модуль перекладу вимкнено в конфігурації (translation.enabled=false).");

        var fmt = NormalizeDocumentFormat(format, fileName);
        if (fmt.Length == 0)
            return Fail(TranslationOutcomeStatuses.UnsupportedFormat,
                "Непідтримуваний формат документа. На цьому етапі підтримуються звичайний текст, TXT і Markdown (PDF, DOCX, RTF — пізніше).");

        ExtractedDocument extracted;
        try
        {
            extracted = DocumentExtractor.Extract(fmt, bytes ?? Array.Empty<byte>(), fileName, _config.Translation.MaxDocumentCharacters);
        }
        catch (DocumentExtractionException ex)
        {
            return Fail(ex.Code, ex.Message, fmt);
        }
        catch (NomadException ex)
        {
            return Fail(ex.Error.Code, ex.Error.Message, fmt);
        }
        catch (Exception ex)
        {
            _log.Warn("translation", $"Помилка читання документа для перекладу ({ex.GetType().Name}).");
            return Fail(TranslationOutcomeStatuses.Error, "Не вдалося прочитати текст документа.", fmt);
        }

        if (string.IsNullOrWhiteSpace(extracted.Text))
            return Fail(TranslationOutcomeStatuses.EmptyText, "Документ не містить тексту для перекладу.", fmt);

        var outcome = await TranslateAsync(new TranslationInput(extracted.Text, sourceLanguage, targetLanguage, ConversationId: conversationId),
            cancellationToken).ConfigureAwait(false);

        var warnings = new List<string>(extracted.Warnings);
        warnings.AddRange(outcome.Warnings);
        return new DocumentTranslationResult
        {
            Success = outcome.Success,
            Status = outcome.Status,
            TranslatedText = outcome.TranslatedText,
            SourceLanguage = outcome.SourceLanguage,
            TargetLanguage = outcome.TargetLanguage,
            Engine = outcome.Engine,
            Format = extracted.Format.Length > 0 ? extracted.Format : fmt,
            Title = extracted.Title,
            Pages = extracted.Pages,
            Warnings = warnings,
            Message = outcome.Message,
            DurationMs = sw.ElapsedMilliseconds
        };
    }

    public static string NormalizeDocumentFormat(string? format, string? fileName)
    {
        var f = (format ?? "").Trim().ToLowerInvariant();
        if (f.Length == 0 && DocumentFormats.TryDetect(fileName, out var detected)) f = detected;
        return f switch
        {
            "text" or "plain" or "txt" => DocumentFormats.Txt,
            "md" or "markdown" => DocumentFormats.Md,
            _ => ""
        };
    }

    private static string[] BuildDirectionPairs()
    {
        var list = new List<string>();
        foreach (var from in ChatLanguages.All)
            foreach (var to in ChatLanguages.All)
                if (from != to) list.Add($"{from}->{to}");
        return list.ToArray();
    }
}
