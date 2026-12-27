namespace Nomad.Ai;

/// <summary>
/// Коди причин fallback/відхилення для інтеграції EMBEDDING ENGINE ↔ GPU ENGINE (GPU-08).
/// Значення узгоджені з GpuFallbackCodes (Nomad.Chat.Gpu); Nomad.Ai не залежить від Nomad.Chat,
/// тому контракт інтерфейсу зберігається тут.
/// </summary>
public static class EmbeddingGpuFallbackCodes
{
    public const string None = "NONE";
    public const string Disabled = "DISABLED";
    public const string NoGpuBackend = "NO_GPU_BACKEND";
    public const string OperationUnsupported = "OPERATION_UNSUPPORTED";
    public const string ExperimentalNotAllowed = "EXPERIMENTAL_NOT_ALLOWED";
    public const string BackendCheckPending = "BACKEND_CHECK_PENDING";
    public const string GpuHandlerMissing = "GPU_HANDLER_MISSING";
    public const string GpuExecutionFailed = "GPU_EXECUTION_FAILED";
    public const string CpuFallbackDisabled = "CPU_FALLBACK_DISABLED";
    public const string PreferredCpu = "PREFERRED_CPU";
    public const string OperationNotOnCpu = "OPERATION_NOT_ON_CPU";
    public const string AutoCpu = "AUTO_CPU";
    /// <summary>GPU backend підтримується, але сумісний GPU-runtime llama.cpp для нього не знайдено.</summary>
    public const string GpuRuntimeNotCompatible = "GPU_RUNTIME_NOT_COMPATIBLE";
    /// <summary>Доступного бюджету пам'яті GPU/спільної RAM недостатньо навіть для одного шару.</summary>
    public const string InsufficientGpuMemory = "INSUFFICIENT_GPU_MEMORY";
    /// <summary>Кількість шарів моделі невідома (GGUF-заголовок не містить block_count) — автоматичний offload неможливий.</summary>
    public const string LayerCountUnknown = "LAYER_COUNT_UNKNOWN";
    /// <summary>gpuLayers=0 — GPU-шари не виділяються (явний CPU-only для моделі).</summary>
    public const string GpuLayersZero = "GPU_LAYERS_ZERO";
}

/// <summary>
/// Запит EMBEDDING ENGINE (embeddings, індексація бази знань і векторизація документів, запити семантичного пошуку)
/// до GPU ENGINE (ТЗ §11.3, GPU-08). Nomad.Ai не залежить від Nomad.Chat.
/// </summary>
public sealed record EmbeddingGpuOffloadRequest
{
    /// <summary>Тип операції (GpuOperations): типово EMBEDDINGS.</summary>
    public string Operation { get; init; } = "EMBEDDINGS";
    /// <summary>Призначення запиту для журналу: embeddings | indexing | search.</summary>
    public string Purpose { get; init; } = "embeddings";
    public string ModelId { get; init; } = "";
    public string ModelName { get; init; } = "";
    public string ModelPath { get; init; } = "";
    public string ModelFormat { get; init; } = "GGUF";
    public string Quantization { get; init; } = "UNKNOWN";
    public string Architecture { get; init; } = "UNKNOWN";
    /// <summary>Кількість блоків (шарів) моделі з GGUF-заголовка; null — UNKNOWN.</summary>
    public int? LayerCount { get; init; }
    /// <summary>Розмірність прихованого стану (n_embd) з GGUF-заголовка; для оцінки пам'яті.</summary>
    public int? EmbeddingLength { get; init; }
    public int ContextSize { get; init; }
    public long ModelSizeBytes { get; init; }
    /// <summary>Фактично вільна RAM (байт) для інтегрованих GPU зі спільною пам'яттю; null — невідомо.</summary>
    public ulong? AvailableRamBytes { get; init; }
    /// <summary>Шлях до embedding-runtime llama.cpp, який обрав EMBEDDING ENGINE (відносний або абсолютний).</summary>
    public string? RuntimePath { get; init; }
    /// <summary>Бажаний режим для цього запуску; null — режим із конфігурації GPU ENGINE.</summary>
    public string? RequestedMode { get; init; }
    /// <summary>Ручне перевизначення gpuLayers (AUTO або ціле 0–999); null — gpuEngine.gpuLayers.</summary>
    public string? GpuLayers { get; init; }
    /// <summary>Тип KV-cache (AUTO або f16/q8_0/q4_0…); null — gpuEngine.kvCacheType.</summary>
    public string? KvCacheType { get; init; }
    /// <summary>Примусово CPU (повернення на CPU після збою GPU-запуску embedding-рушія).</summary>
    public bool ForceCpu { get; init; }
    /// <summary>Причина примусового повернення на CPU (для журналу/діагностики).</summary>
    public string? FailureReason { get; init; }
}

/// <summary>
/// План запуску embedding-рушія llama.cpp (--embedding), який GPU ENGINE повертає EMBEDDING ENGINE (ТЗ §11.3):
/// backend, пристрій, gpuLayers, KV-cache, runtime, фактичний режим, причина fallback, діагностика.
/// </summary>
public sealed record EmbeddingGpuLaunchPlan
{
    /// <summary>true — рушій можна запускати; false — запуск відхилено (напр., cpuFallback=false і GPU недоступний).</summary>
    public bool Runnable { get; init; } = true;
    /// <summary>Фактичний режим: CPU / CPU-GPU / GPU / NONE (відхилено).</summary>
    public string Mode { get; init; } = "CPU";
    public string RequestedMode { get; init; } = "CPU";
    public string Backend { get; init; } = "CPU";
    /// <summary>Назва пристрою (для GPU — ім'я пристрою API; для CPU — CPU).</summary>
    public string Device { get; init; } = "CPU";
    /// <summary>Значення аргументу llama.cpp -dev; порожнє для CPU.</summary>
    public string DeviceArgument { get; init; } = "";
    /// <summary>Фактично застосована кількість шарів на GPU (0 — CPU-only).</summary>
    public int GpuLayers { get; init; }
    /// <summary>Запитане налаштування gpuLayers (AUTO або число) до розрахунку.</summary>
    public string GpuLayersSetting { get; init; } = "0";
    public int? TotalLayers { get; init; }
    /// <summary>AUTO (типово runtime) або тип KV-cache (f16, q8_0, q4_0…).</summary>
    public string KvCacheType { get; init; } = "AUTO";
    /// <summary>Абсолютний шлях до сумісного GPU-runtime llama.cpp; null — використати runtime EMBEDDING ENGINE.</summary>
    public string? RuntimePath { get; init; }
    public string AccelerationStatus { get; init; } = "NOT_IMPLEMENTED";
    public bool FallbackUsed { get; init; }
    public string FallbackReasonCode { get; init; } = EmbeddingGpuFallbackCodes.None;
    public string FallbackReason { get; init; } = "";
    public string Error { get; init; } = "";
    public IReadOnlyDictionary<string, string> LaunchParameters { get; init; } = new Dictionary<string, string>();
    public IReadOnlyList<string> Diagnostics { get; init; } = Array.Empty<string>();
    public string CreatedAt { get; init; } = "";
}

/// <summary>Контракт GPU ENGINE для EMBEDDING ENGINE: планування запуску embedding-рушія з GPU offload (GPU-08).</summary>
public interface IEmbeddingGpuPlanner
{
    EmbeddingGpuLaunchPlan PlanEmbeddingLaunch(EmbeddingGpuOffloadRequest request);
}

/// <summary>Опції запуску embedding llama-server, отримані від GPU ENGINE (GPU-08). Типово — CPU-only (-ngl 0).</summary>
public sealed record EmbeddingLaunchOptions
{
    public int GpuLayers { get; init; }
    public string DeviceArgument { get; init; } = "";
    public string KvCacheType { get; init; } = "AUTO";

    public static readonly EmbeddingLaunchOptions CpuOnly = new();
}
