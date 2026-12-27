namespace Nomad.Ai;

/// <summary>
/// Коди причин fallback/відхилення для інтеграції LLM Engine ↔ GPU ENGINE (GPU-04).
/// Значення узгоджені з GpuFallbackCodes (Nomad.Chat.Gpu); Nomad.Ai не залежить від Nomad.Chat,
/// тому контракт інтерфейсу зберігається тут.
/// </summary>
public static class LlmGpuFallbackCodes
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
    /// <summary>GPU backend підтримується, але сумісний runtime llama.cpp (GGUF) для нього не знайдено.</summary>
    public const string GpuRuntimeNotCompatible = "GPU_RUNTIME_NOT_COMPATIBLE";
    /// <summary>Доступного бюджету пам'яті GPU/спільної RAM недостатньо навіть для одного шару.</summary>
    public const string InsufficientGpuMemory = "INSUFFICIENT_GPU_MEMORY";
    /// <summary>Кількість шарів моделі невідома (GGUF-заголовок не містить block_count) — автоматичний offload неможливий.</summary>
    public const string LayerCountUnknown = "LAYER_COUNT_UNKNOWN";
    /// <summary>gpuLayers=0 — GPU-шари не виділяються (явний CPU-only для моделі).</summary>
    public const string GpuLayersZero = "GPU_LAYERS_ZERO";
}

/// <summary>Запит LLM Engine до GPU ENGINE на параметри запуску моделі (ТЗ §11.2).</summary>
public sealed record LlmGpuOffloadRequest
{
    public string Operation { get; init; } = "LLM_INFERENCE";
    public string ModelId { get; init; } = "";
    public string ModelName { get; init; } = "";
    public string ModelPath { get; init; } = "";
    public string ModelFormat { get; init; } = "GGUF";
    public string Quantization { get; init; } = "UNKNOWN";
    public string Architecture { get; init; } = "UNKNOWN";
    /// <summary>Кількість блоків (шарів) моделі з GGUF-заголовка; null — UNKNOWN.</summary>
    public int? LayerCount { get; init; }
    /// <summary>Розмірність ембеддингів (n_embd) з GGUF-заголовка; для оцінки KV-cache.</summary>
    public int? EmbeddingLength { get; init; }
    public int ContextSize { get; init; }
    public long ModelSizeBytes { get; init; }
    public ulong? EstimatedMemoryBytes { get; init; }
    /// <summary>Фактично вільна RAM (байт) для інтегрованих GPU зі спільною пам'яттю; null — невідомо.</summary>
    public ulong? AvailableRamBytes { get; init; }
    /// <summary>Шлях до runtime, який обрав LLM Engine (відносний або абсолютний).</summary>
    public string? RuntimePath { get; init; }
    /// <summary>Бажаний режим для цієї моделі; null — режим із конфігурації GPU ENGINE.</summary>
    public string? RequestedMode { get; init; }
    /// <summary>Ручне перевизначення gpuLayers (AUTO або ціле 0–999); null — gpuEngine.gpuLayers.</summary>
    public string? GpuLayers { get; init; }
    /// <summary>Тип KV-cache (AUTO або f16/q8_0/q4_0…); null — gpuEngine.kvCacheType.</summary>
    public string? KvCacheType { get; init; }
    /// <summary>Примусово CPU (повернення на CPU після збою GPU-запуску/інференсу).</summary>
    public bool ForceCpu { get; init; }
    /// <summary>Причина примусового повернення на CPU (для журналу/діагностики).</summary>
    public string? FailureReason { get; init; }
}

/// <summary>
/// План запуску LLM, який GPU ENGINE повертає LLM Engine (ТЗ §11.2): backend, пристрій,
/// параметри запуску (gpuLayers, KV-cache, контекст), фактичний режим, причина fallback, діагностика.
/// </summary>
public sealed record LlmGpuLaunchPlan
{
    /// <summary>true — модель можна запускати; false — запуск відхилено (напр., cpuFallback=false і GPU недоступний).</summary>
    public bool Runnable { get; init; } = true;
    /// <summary>Фактичний режим: CPU / CPU-GPU / GPU / NONE (відхилено).</summary>
    public string Mode { get; init; } = "CPU";
    public string RequestedMode { get; init; } = "CPU";
    public string Backend { get; init; } = "CPU";
    /// <summary>Назва пристрою (для GPU — ім'я пристрою llama.cpp, напр. Vulkan0/CUDA0; для CPU — CPU).</summary>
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
    /// <summary>Абсолютний шлях до сумісного GPU-runtime llama.cpp; null — використати runtime LLM Engine.</summary>
    public string? RuntimePath { get; init; }
    public string AccelerationStatus { get; init; } = "NOT_IMPLEMENTED";
    public bool FallbackUsed { get; init; }
    public string FallbackReasonCode { get; init; } = LlmGpuFallbackCodes.None;
    public string FallbackReason { get; init; } = "";
    public string Error { get; init; } = "";
    public IReadOnlyDictionary<string, string> LaunchParameters { get; init; } = new Dictionary<string, string>();
    public IReadOnlyList<string> Diagnostics { get; init; } = Array.Empty<string>();
    public string CreatedAt { get; init; } = "";
}

/// <summary>Контракт GPU ENGINE для LLM Engine: планування запуску моделі з GPU offloading.</summary>
public interface ILlmGpuOffloadPlanner
{
    LlmGpuLaunchPlan PlanLlmLaunch(LlmGpuOffloadRequest request);
}

/// <summary>Стан фактичного GPU-запуску завантаженої моделі (для стану AI/API/WEB; без вигадок).</summary>
public sealed class AiGpuLaunchInfo
{
    public string Mode { get; init; } = "CPU";
    public string RequestedMode { get; init; } = "CPU";
    public string Backend { get; init; } = "CPU";
    public string Device { get; init; } = "CPU";
    public int GpuLayers { get; init; }
    public int? TotalLayers { get; init; }
    public string GpuLayersSetting { get; init; } = "0";
    public string KvCacheType { get; init; } = "AUTO";
    public string AccelerationStatus { get; init; } = "NOT_IMPLEMENTED";
    public bool FallbackUsed { get; init; }
    public string FallbackReasonCode { get; init; } = LlmGpuFallbackCodes.None;
    public string FallbackReason { get; init; } = "";

    public static AiGpuLaunchInfo Cpu() => new();

    public static AiGpuLaunchInfo FromPlan(LlmGpuLaunchPlan plan) => new()
    {
        Mode = plan.Mode, RequestedMode = plan.RequestedMode, Backend = plan.Backend, Device = plan.Device,
        GpuLayers = plan.GpuLayers, TotalLayers = plan.TotalLayers, GpuLayersSetting = plan.GpuLayersSetting,
        KvCacheType = plan.KvCacheType, AccelerationStatus = plan.AccelerationStatus, FallbackUsed = plan.FallbackUsed,
        FallbackReasonCode = plan.FallbackReasonCode, FallbackReason = plan.FallbackReason
    };
}

/// <summary>Опції запуску llama-server, отримані від GPU ENGINE (GPU-04). Типово — CPU-only (-ngl 0).</summary>
public sealed record LlamaLaunchOptions
{
    public int GpuLayers { get; init; }
    public string DeviceArgument { get; init; } = "";
    public string KvCacheType { get; init; } = "AUTO";

    public static readonly LlamaLaunchOptions CpuOnly = new();
}
