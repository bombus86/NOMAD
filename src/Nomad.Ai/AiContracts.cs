using Nomad.Core.Configuration;

namespace Nomad.Ai;

/// <summary>Користувацькі режими NOMAD AI за ТЗ 2.1. Fast/Deep/Vision не є користувацькими режимами.</summary>
public enum AiMode
{
    AUTO,
    BASIC,
    MANUAL
}

public static class AiModes
{
    public static AiMode Parse(string? value) => (value ?? "AUTO").Trim().ToUpperInvariant() switch
    {
        "BASIC" => AiMode.BASIC,
        "MANUAL" => AiMode.MANUAL,
        _ => AiMode.AUTO
    };
}

public sealed record AiComponentInfo(
    string Name,
    string Status,
    string Detail,
    string DefaultMode,
    string LlmStatus,
    string LlmDetail);

public interface IAiOrchestrator
{
    AiMode DefaultMode { get; }
    AiComponentInfo GetStatus();
}

/// <summary>
/// Контракт майбутнього LLM-провайдера (локальна модель або дозволений зовнішній провайдер).
/// У CORE-01 жоден провайдер не налаштований: чат працює на базовому механізмі відповідей.
/// </summary>
public sealed record LlmMessage(string Role, string Content);

public sealed record LlmRequest(
    IReadOnlyList<LlmMessage> Messages,
    string? SystemPrompt = null,
    int MaxOutputTokens = 512,
    double Temperature = 0.2);

public sealed record LlmResponse(
    string Text,
    string ProviderId,
    string? Model = null,
    int? PromptTokens = null,
    int? CompletionTokens = null);

public interface ILlmProvider
{
    string Id { get; }
    bool IsConfigured { get; }
    string Status { get; }
    string StatusDetail { get; }
    Task<LlmResponse?> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default);
}

/// <summary>Провайдер за замовчуванням: чесно повідомляє NOT CONFIGURED і не імітує відповіді моделі.</summary>
public sealed class NullLlmProvider : ILlmProvider
{
    public string Id => "none";
    public bool IsConfigured => false;
    public string Status => "NOT CONFIGURED";
    public string StatusDetail =>
        "LLM не налаштовано (NOT CONFIGURED): локальні моделі, менеджер моделей і зовнішні провайдери " +
        "не підключені. Інтерфейс ILlmProvider готовий для підключення у наступних ревізіях.";

    public Task<LlmResponse?> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult<LlmResponse?>(null);
}

/// <summary>Контракт майбутнього перекладача (локальний або зовнішній).</summary>
public sealed record TranslationRequest(string Text, string? FromLanguage, string ToLanguage);

public sealed record TranslationResult(
    bool Available,
    string Status,
    string ProviderId,
    string? TranslatedText,
    string DetectedLanguage,
    string Message,
    string? TargetLanguage = null);

public interface ITranslator
{
    string Id { get; }
    bool IsConfigured { get; }
    string Status { get; }
    string StatusDetail { get; }
    Task<TranslationResult> TranslateAsync(TranslationRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// Перекладач за замовчуванням: повертає NOT CONFIGURED з поясненням.
/// Словникова підстановка або евристика ніколи не видається за повноцінний переклад.
/// </summary>
public sealed class NotConfiguredTranslator : ITranslator
{
    public string Id => "none";
    public bool IsConfigured => false;
    public string Status => "NOT CONFIGURED";
    public string StatusDetail =>
        "Перекладач не налаштовано (NOT CONFIGURED). Для активації потрібно підключити локальний перекладач " +
        "або зовнішній провайдер через інтерфейс ITranslator; у CORE-01 переклад не входить.";

    public Task<TranslationResult> TranslateAsync(TranslationRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(new TranslationResult(
            false,
            Status,
            Id,
            null,
            string.IsNullOrWhiteSpace(request.FromLanguage) ? "unknown" : request.FromLanguage!,
            StatusDetail));
}

/// <summary>
/// NOMAD AI (AI-LOCAL-01): режими AUTO/BASIC/MANUAL, локальний LLM-провайдер llama.cpp (GGUF, CPU-only, офлайн),
/// каталог моделей і керування життєвим циклом runtime. Chat Core залежить лише від ILlmProvider,
/// тому інші runtime/формати моделей підключаються як додаткові провайдери без зміни NOMAD CHAT.
/// Переклад і зовнішні хмарні провайдери не входять у цю ревізію.
/// </summary>
public sealed class AiModule : IAiOrchestrator
{
    public const string ComponentName = "ai";
    public const string LlmComponentName = "llm";
    public const string TranslationComponentName = "translation";

    private readonly AiConfig _config;

    public AiModule(AiConfig config, LocalAiService localAi)
    {
        _config = config;
        LocalAi = localAi;
        LlmProviders = new ILlmProvider[] { localAi };
        Translator = new NotConfiguredTranslator();
    }

    public AiMode DefaultMode => LocalAi.Mode;
    public LocalAiService LocalAi { get; }
    public IReadOnlyList<ILlmProvider> LlmProviders { get; }
    public ILlmProvider LlmProvider => LocalAi;
    /// <summary>
    /// Перекладач NOMAD. За замовчуванням — NotConfiguredTranslator (чесне NOT CONFIGURED).
    /// Композиційний корінь підключає Translation Engine (ADVANCED-01D) через цю властивість.
    /// </summary>
    public ITranslator Translator { get; set; }

    public AiComponentInfo GetStatus() => new(
        ComponentName,
        LocalAi.ModuleStatus,
        LocalAi.ModuleDetail,
        LocalAi.Mode.ToString(),
        LocalAi.Status,
        LocalAi.StatusDetail);

    /// <summary>Коректна зупинка локального runtime під час завершення NOMAD.</summary>
    public void Shutdown() => LocalAi.Dispose();
}
