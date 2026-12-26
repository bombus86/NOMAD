namespace Nomad.Chat.Translation;

/// <summary>Стан модуля перекладу (ADVANCED-01D §25) та стан окремих рушіїв.</summary>
public static class TranslationStates
{
    public const string Available = "AVAILABLE";
    public const string Limited = "LIMITED";
    public const string Unavailable = "UNAVAILABLE";
    public const string Disabled = "DISABLED";
    public const string Error = "ERROR";
}

/// <summary>Стабільні статуси результату операції перекладу (не залежать від локалізації).</summary>
public static class TranslationOutcomeStatuses
{
    public const string Success = "success";
    public const string EngineUnavailable = "TRANSLATION_ENGINE_UNAVAILABLE";
    public const string Disabled = "TRANSLATION_DISABLED";
    public const string EmptyText = "EMPTY_TEXT";
    public const string TextTooLong = "TEXT_TOO_LONG";
    public const string UnsupportedLanguage = "UNSUPPORTED_LANGUAGE";
    public const string UnsupportedDirection = "UNSUPPORTED_DIRECTION";
    public const string UnsupportedFormat = "UNSUPPORTED_FORMAT";
    public const string AmbiguousLanguage = "AMBIGUOUS_LANGUAGE";
    public const string ProtectedFragmentLost = "PROTECTED_FRAGMENT_LOST";
    public const string WrongOutputLanguage = "WRONG_OUTPUT_LANGUAGE";
    public const string Partial = "PARTIAL_TRANSLATION";
    public const string Timeout = "TIMEOUT";
    public const string Cancelled = "CANCELLED";
    public const string Busy = "BUSY";
    public const string Error = "TRANSLATION_ERROR";
}

public static class TranslationWarnings
{
    public const string SameLanguage = "same_language";
    public const string LanguageAmbiguous = "language_ambiguous";
    public const string LanguageMixed = "language_mixed";
    public const string CodeLikeText = "code_like_text";
    public const string GlossaryApplied = "glossary_applied";
    public const string Chunked = "chunked";
    public const string FragmentFailed = "fragment_failed";
    public const string FragmentNotAttempted = "fragment_not_attempted";
    public const string ProtectedFragmentLost = "protected_fragment_lost";
    public const string OutputLanguageMismatch = "output_language_mismatch";
    public const string TranslationUnchanged = "translation_unchanged";
    public const string EngineLimited = "engine_limited";
}

public static class TranslationConfidences
{
    public const string Low = "LOW";
    public const string Medium = "MEDIUM";
    public const string High = "HIGH";
}

public enum DetectionConfidence
{
    Low,
    Medium,
    High
}

/// <summary>
/// Результат евристичного визначення мови. Це не статистична ймовірність:
/// Confidence — якісний рівень впевненості (LOW/MEDIUM/HIGH), Ambiguous вказує на неоднозначність.
/// Language = "und" означає невизначену мову (недостатньо даних, код, числа, технічні терміни).
/// </summary>
public sealed record LanguageDetectionResult
{
    public string Language { get; init; } = "und";
    public DetectionConfidence Confidence { get; init; } = DetectionConfidence.Low;
    public bool Ambiguous { get; init; }
    public bool Mixed { get; init; }
    public bool IsCodeLike { get; init; }
    public IReadOnlyList<string> Alternatives { get; init; } = Array.Empty<string>();
    public string Reason { get; init; } = "";
    public double? Score { get; init; }

    public string ConfidenceName => Confidence switch
    {
        DetectionConfidence.High => TranslationConfidences.High,
        DetectionConfidence.Medium => TranslationConfidences.Medium,
        _ => TranslationConfidences.Low
    };

    public static LanguageDetectionResult Undetermined(string reason, bool codeLike = false, bool ambiguous = true,
        IReadOnlyList<string>? alternatives = null, DetectionConfidence confidence = DetectionConfidence.Low) => new()
    {
        Language = "und",
        Confidence = confidence,
        Ambiguous = ambiguous,
        Mixed = false,
        IsCodeLike = codeLike,
        Alternatives = alternatives ?? Array.Empty<string>(),
        Reason = reason
    };
}

/// <summary>
/// Запит до рушія. Correction (необов'язково) — підказка від Translation Router після невдалої
/// перевірки результату (втрачено захищений фрагмент або мова виводу не збігається з цільовою):
/// рушій виконує ще одну спробу з урахуванням виправлення.
/// </summary>
public sealed record TranslationEngineRequest(string Text, string SourceLanguage, string TargetLanguage, string? Correction = null);

public sealed record TranslationEngineResponse(
    bool Success,
    string? TranslatedText,
    string? ErrorCode,
    string? ErrorMessage,
    string EngineId);

/// <summary>
/// Спільний контракт рушія перекладу (ADVANCED-01D §7.1). Рушій не завантажує моделі самостійно:
/// локальна LLM використовує наявний AI-LOCAL-01 (ILlmProvider), майбутні спеціалізовані рушії
/// (MarianMT/NLLB/M2M100 тощо) підключаються як додаткові реалізації цього інтерфейсу.
/// </summary>
public interface ITranslationEngine
{
    string Id { get; }
    string DisplayName { get; }
    /// <summary>local-llm | specialized | future</summary>
    string Kind { get; }
    /// <summary>AVAILABLE | UNAVAILABLE | DISABLED | ERROR</summary>
    string Status { get; }
    string StatusDetail { get; }
    bool IsLocal { get; }
    IReadOnlyList<string> SupportedLanguages { get; }
    IReadOnlyList<string> SupportedDirections { get; }
    bool Supports(string sourceLanguage, string targetLanguage);
    /// <summary>
    /// Чи перевіряє Translation Router мову виводу й захищені фрагменти результату рушія
    /// (з однією повторною спробою та коригуванням). Для машинних рушіїв (локальна LLM) — true;
    /// тестові/детерміновані рушії можуть лишати false.
    /// </summary>
    bool RequiresResultVerification => false;
    Task<TranslationEngineResponse> TranslateAsync(TranslationEngineRequest request, CancellationToken cancellationToken = default);
}

public sealed record TranslationInput(
    string? Text,
    string? SourceLanguage = null,
    string? TargetLanguage = null,
    string? Engine = null,
    string? ConversationId = null,
    bool UseChatPreferences = true);

public sealed record TranslationFragmentFailure(int Index, int Total, string Reason);

public sealed record TranslationOutcome
{
    public bool Success { get; init; }
    public string Status { get; init; } = "";
    public string? TranslatedText { get; init; }
    public string SourceLanguage { get; init; } = "und";
    public string TargetLanguage { get; init; } = "";
    public string Engine { get; init; } = "none";
    public string Message { get; init; } = "";
    public LanguageDetectionResult? Detection { get; init; }
    public bool SameLanguage { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    public IReadOnlyList<TranslationFragmentFailure> FailedFragments { get; init; } = Array.Empty<TranslationFragmentFailure>();
    public long DurationMs { get; init; }
    public int Chunks { get; init; }
    /// <summary>Звідки взято цільову мову: explicit | chat | memory | config | default.</summary>
    public string? ResolvedBy { get; init; }
}

public sealed record TranslationLanguageInfo(
    string Code,
    string Name,
    string NativeName,
    bool SupportsSource,
    bool SupportsTarget,
    bool AutoDetect);

public sealed record TranslationDirectionInfo(string Source, string Target);

public sealed record TranslationEngineInfo(
    string Id,
    string Name,
    string Kind,
    string Status,
    string Detail,
    bool Available,
    bool Local,
    bool Enabled,
    IReadOnlyList<string> Languages,
    IReadOnlyList<string> Directions);

public sealed record TranslationStatusInfo
{
    public string Status { get; init; } = TranslationStates.Disabled;
    public string Detail { get; init; } = "";
    public bool Enabled { get; init; }
    public bool AllowCloud { get; init; }
    public string DefaultSourceLanguage { get; init; } = "auto";
    public string DefaultTargetLanguage { get; init; } = "uk";
    public string DefaultEngine { get; init; } = "auto";
    public string DetectorStatus { get; init; } = TranslationStates.Available;
    public string DetectorDetail { get; init; } = "";
    public string RouterStatus { get; init; } = TranslationStates.Available;
    public string RouterDetail { get; init; } = "";
    public int MaxInputCharacters { get; init; }
    public int MaxConcurrentRequests { get; init; }
    public int TimeoutSeconds { get; init; }
    public int ChunkCharacters { get; init; }
    public int MaxDocumentCharacters { get; init; }
    public bool PreserveCode { get; init; }
    public bool PreserveFormatting { get; init; }
    public string GlossaryPath { get; init; } = "";
    public int GlossaryEntries { get; init; }
    public IReadOnlyList<TranslationEngineInfo> Engines { get; init; } = Array.Empty<TranslationEngineInfo>();
}

public sealed record DocumentTranslationResult
{
    public bool Success { get; init; }
    public string Status { get; init; } = "";
    public string? TranslatedText { get; init; }
    public string SourceLanguage { get; init; } = "und";
    public string TargetLanguage { get; init; } = "";
    public string Engine { get; init; } = "none";
    public string Format { get; init; } = "";
    public string? Title { get; init; }
    public int Pages { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    public string Message { get; init; } = "";
    public long DurationMs { get; init; }
}
