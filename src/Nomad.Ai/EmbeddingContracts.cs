using Nomad.Core.Errors;

namespace Nomad.Ai;

/// <summary>Режими пошуку NOMAD EMBEDDING ENGINE (EMBEDDING-01 §7).</summary>
public static class EmbeddingModes
{
    public const string Auto = "AUTO";
    public const string FtsOnly = "FTS_ONLY";
    public const string SemanticOnly = "SEMANTIC_ONLY";
    public const string Hybrid = "HYBRID";
    public static readonly string[] All = { Auto, FtsOnly, SemanticOnly, Hybrid };
    public static readonly string[] Configurable = { FtsOnly, SemanticOnly, Hybrid, Auto };

    public static string? Normalize(string? value)
    {
        var v = (value ?? "").Trim().ToUpperInvariant();
        return All.Contains(v) ? v : null;
    }
}

/// <summary>Стан embedding-провайдера. Не завищений: відображає реальний стан runtime, моделі та рушія.</summary>
public static class EmbeddingStatuses
{
    public const string Ready = "READY";
    public const string Loaded = "LOADED";
    public const string Loading = "LOADING";
    public const string Working = "WORKING";
    public const string Stopped = "STOPPED";
    public const string Error = "ERROR";
    public const string NotConfigured = "NOT CONFIGURED";
    public const string Disabled = "DISABLED";
}

public static class EmbeddingModelStatuses
{
    public const string Available = "AVAILABLE";
    public const string Incompatible = "INCOMPATIBLE";
    public const string Unreadable = "UNREADABLE";
    public const string Missing = "MISSING";
}

public enum EmbeddingKind
{
    Query,
    Document
}

/// <summary>Один текст для створення embedding. Для документів Title необов'язковий (шаблон моделі підставить "none").</summary>
public sealed record EmbeddingInput(string Text, string? Title = null);

/// <summary>Опис embedding-моделі (EMBEDDING-01 §3, §11). Невідомі поля — UNKNOWN, не вигадуються.</summary>
public sealed class EmbeddingModelInfo
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Version { get; init; } = "UNKNOWN";
    public string FileName { get; init; } = "";
    /// <summary>Шлях для показу (відносно кореня NOMAD або явний зовнішній).</summary>
    public string Path { get; init; } = "";
    public long SizeBytes { get; init; }
    public double SizeMb { get; init; }
    public string Architecture { get; init; } = "UNKNOWN";
    public string Quantization { get; init; } = "UNKNOWN";
    public string License { get; init; } = "UNKNOWN";
    public string Format { get; init; } = "GGUF";
    public int? ContextLength { get; init; }
    public int? LayerCount { get; init; }
    public int? HiddenSize { get; init; }
    /// <summary>Розмірність вихідного вектора (визначається пробним запитом під час запуску).</summary>
    public int? Dimension { get; init; }
    public string Normalization { get; init; } = "L2";
    public string Pooling { get; init; } = "mean";
    public string QueryTemplate { get; init; } = "task: search result | query: {content}";
    public string DocumentTemplate { get; init; } = "title: {title} | text: {content}";
    public string PromptVersion { get; init; } = "embeddinggemma-2-v1";
    public string Status { get; init; } = EmbeddingModelStatuses.Missing;
    public string Reason { get; init; } = "";
}

public sealed class EmbeddingProviderState
{
    public string Status { get; init; } = EmbeddingStatuses.NotConfigured;
    public string Detail { get; init; } = "";
    public string ProviderId { get; init; } = "none";
    public bool Configured { get; init; }
    public bool Running { get; init; }
    public int? ProcessId { get; init; }
    public string? Endpoint { get; init; }
    public int? Threads { get; init; }
    public int? ContextSize { get; init; }
    public EmbeddingModelInfo? Model { get; init; }
    public AiRuntimeInfo Runtime { get; init; } = new();
    public IReadOnlyList<string> ModelDirectories { get; init; } = Array.Empty<string>();
    public string? LastErrorCode { get; init; }
    public string? LastErrorMessage { get; init; }
    public string Notice { get; init; } = "";
    /// <summary>GPU-08: фактичний режим запуску embedding-рушія (CPU-only або GPU offload через GPU ENGINE) і причина fallback.</summary>
    public AiGpuLaunchInfo Gpu { get; init; } = new();
}

/// <summary>
/// Контракт embedding-провайдера: адаптер конкретної моделі та рушія.
/// Не залежить від NOMAD CHAT, генеративної LLM і конкретного векторного сховища;
/// інша модель/рушій підключаються новою реалізацією без зміни KB, Memory та чату.
/// </summary>
public interface IEmbeddingProvider
{
    string Id { get; }
    bool IsConfigured { get; }
    string Status { get; }
    string StatusDetail { get; }
    /// <summary>Розмірність вектора, відома після успішного запуску/проби; до запуску null.</summary>
    int? Dimension { get; }

    EmbeddingProviderState GetState();

    /// <summary>Запустити рушій (за потреби), перевірити модель і повернути актуальний опис моделі з розмірністю.</summary>
    Task<EmbeddingModelInfo> EnsureReadyAsync(CancellationToken cancellationToken = default);

    /// <summary>Створити вектори для пакета текстів (порядок відповідає порядку входів).</summary>
    Task<float[][]> EmbedAsync(IReadOnlyList<EmbeddingInput> inputs, EmbeddingKind kind, CancellationToken cancellationToken = default);

    void Stop();
}

/// <summary>Помилка NOMAD EMBEDDING ENGINE зі стабільним кодом і зрозумілим повідомленням.</summary>
public sealed class EmbeddingException : Exception
{
    public string Code { get; }
    public ErrorCategory Category { get; }
    public ErrorSeverity Severity { get; }
    public bool Recoverable { get; }

    public EmbeddingException(string code, string message, ErrorCategory category = ErrorCategory.Ai,
        ErrorSeverity severity = ErrorSeverity.Medium, bool recoverable = true, Exception? inner = null)
        : base(message, inner)
    {
        Code = code;
        Category = category;
        Severity = severity;
        Recoverable = recoverable;
    }

    public NomadException ToNomadException() =>
        NomadException.Create(Code, Category, Message, Severity, Recoverable, null, this);
}
