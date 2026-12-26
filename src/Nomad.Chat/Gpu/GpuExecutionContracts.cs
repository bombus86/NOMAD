namespace Nomad.Chat.Gpu;

/// <summary>Статуси результату виконання операції через єдиний інтерфейс GPU ENGINE (GPU-03).</summary>
public static class GpuExecutionStatuses
{
    /// <summary>Операція виконана на backend, обраному планом (без fallback).</summary>
    public const string Ok = "OK";
    /// <summary>GPU-шлях недоступний/не вдався; операція виконана на CPU через fallback.</summary>
    public const string FallbackOk = "FALLBACK_OK";
    /// <summary>Виконання відхилено планом (напр., cpuFallback=false, а GPU недоступний) — жодної спроби.</summary>
    public const string Rejected = "REJECTED";
    /// <summary>Виконання не вдалося (обробник відсутній/повернув помилку/виняток), fallback неможливий.</summary>
    public const string Failed = "FAILED";
}

/// <summary>Коди причин fallback (GPU → CPU) у планах і результатах GPU-03.</summary>
public static class GpuFallbackCodes
{
    public const string None = "NONE";
    /// <summary>gpuEngine.enabled=false — GPU ENGINE вимкнено конфігурацією.</summary>
    public const string Disabled = "DISABLED";
    /// <summary>Жоден GPU backend не здатен виконувати операцію (UNSUPPORTED/NO_DRIVER/NO_BACKEND/FAILED).</summary>
    public const string NoGpuBackend = "NO_GPU_BACKEND";
    /// <summary>Операція не підтримується обраним GPU backend.</summary>
    public const string OperationUnsupported = "OPERATION_UNSUPPORTED";
    /// <summary>Backend має статус EXPERIMENTAL, а gpuEngine.allowExperimental=false.</summary>
    public const string ExperimentalNotAllowed = "EXPERIMENTAL_NOT_ALLOWED";
    /// <summary>Перевірка backend ще не виконувалася в цій сесії (див. /gpu backends).</summary>
    public const string BackendCheckPending = "BACKEND_CHECK_PENDING";
    /// <summary>План вимагає GPU, але GPU-обробник виконання не зареєстрований (GPU-03: GPU-виконання не реалізовано).</summary>
    public const string GpuHandlerMissing = "GPU_HANDLER_MISSING";
    /// <summary>GPU-обробник повернув помилку або виняток.</summary>
    public const string GpuExecutionFailed = "GPU_EXECUTION_FAILED";
    /// <summary>Fallback заборонено конфігурацією (gpuEngine.cpuFallback=false).</summary>
    public const string CpuFallbackDisabled = "CPU_FALLBACK_DISABLED";
    /// <summary>gpuEngine.preferredBackend=CPU — GPU backend не вибирається.</summary>
    public const string PreferredCpu = "PREFERRED_CPU";
    /// <summary>Операція не підтримується на CPU backend NOMAD.</summary>
    public const string OperationNotOnCpu = "OPERATION_NOT_ON_CPU";
    /// <summary>AUTO: GPU-виконання не реалізовано (GPU-04+) і даних benchmark немає (GPU-05); обрано CPU (ТЗ §4.4).</summary>
    public const string AutoCpu = "AUTO_CPU";
}

/// <summary>Запит на виконання операції через єдиний інтерфейс GPU ENGINE (ТЗ §11.1–11.2).</summary>
public sealed record GpuExecutionRequest
{
    /// <summary>Тип операції (GpuOperations); типово LLM_INFERENCE.</summary>
    public string Operation { get; init; } = GpuOperations.LlmInference;
    /// <summary>Бажаний режим для цього запиту (CPU/CPU-GPU/GPU/AUTO); null — режим із конфігурації/сесії.</summary>
    public string? RequestedMode { get; init; }
    /// <summary>Параметри LLM Engine (ТЗ §11.2): ідентифікатор моделі, формат, квантизація, контекст.</summary>
    public string? ModelId { get; init; }
    public string? ModelFormat { get; init; }
    public string? Quantization { get; init; }
    public int? ContextSize { get; init; }
    /// <summary>Бажана кількість GPU-шарів (AUTO або ціле 0–999); null — gpuEngine.gpuLayers.</summary>
    public string? GpuLayers { get; init; }
    /// <summary>Оцінка потрібної пам'яті (байт), якщо відома; у GPU-03 не впливає на вибір (Memory Manager — GPU-04+).</summary>
    public ulong? EstimatedMemoryBytes { get; init; }
}

/// <summary>Параметри запуску, які GPU ENGINE повертає модулю (ТЗ §11.2).</summary>
public sealed record GpuLaunchParameters
{
    public string Backend { get; init; } = GpuBackends.Cpu;
    public string Device { get; init; } = "CPU";
    /// <summary>"0" для CPU; для GPU — значення gpuEngine.gpuLayers або "AUTO".</summary>
    public string GpuLayers { get; init; } = "0";
    public string Mode { get; init; } = GpuModes.Cpu;
    public string Operation { get; init; } = GpuOperations.LlmInference;
    public IReadOnlyDictionary<string, string> Parameters { get; init; } = new Dictionary<string, string>();
}

/// <summary>План виконання операції: режим, backend, пристрій, параметри запуску, причина fallback, діагностика.</summary>
public sealed record GpuExecutionPlan
{
    public string Operation { get; init; } = GpuOperations.LlmInference;
    /// <summary>Режим із конфігурації (gpuEngine.mode).</summary>
    public string ConfiguredMode { get; init; } = GpuModes.Cpu;
    /// <summary>Запитаний режим (запит → сесійний → конфігурація).</summary>
    public string RequestedMode { get; init; } = GpuModes.Cpu;
    /// <summary>Фактичний режим плану: CPU / CPU-GPU / GPU; NONE — виконання відхилено (Runnable=false).</summary>
    public string EffectiveMode { get; init; } = GpuModes.Cpu;
    /// <summary>true — план можна виконувати (є обробник або CPU fallback дозволено).</summary>
    public bool Runnable { get; init; }
    public bool FallbackUsed { get; init; }
    public string FallbackReasonCode { get; init; } = GpuFallbackCodes.None;
    public string FallbackReason { get; init; } = "";
    public string SelectedBackend { get; init; } = GpuBackends.Cpu;
    public string SelectedDevice { get; init; } = "CPU";
    public GpuLaunchParameters Launch { get; init; } = new();
    public string AccelerationStatus { get; init; } = GpuAccelerationStatuses.NotImplemented;
    public IReadOnlyList<string> Diagnostics { get; init; } = Array.Empty<string>();
    public string CreatedAt { get; init; } = "";
}

/// <summary>Результат виконання операції через єдиний інтерфейс GPU ENGINE.</summary>
public sealed record GpuExecutionResult
{
    public string Status { get; init; } = GpuExecutionStatuses.Failed;
    public string BackendUsed { get; init; } = GpuBackends.None;
    public string ModeUsed { get; init; } = GpuModes.None;
    public GpuExecutionPlan Plan { get; init; } = new();
    public bool FallbackUsed { get; init; }
    public string FallbackReason { get; init; } = "";
    public string? Error { get; init; }
    public int Attempts { get; init; }
    /// <summary>Непрозорий результат обробника (напр., текст відповіді); для службових цілей.</summary>
    public string? Output { get; init; }
    /// <summary>Тривалість виконання (мс), виміряна GPU ENGINE.</summary>
    public long DurationMs { get; init; }
}

/// <summary>
/// Обробник виконання операції на конкретному backend. CPU-обробник надає модуль-викликач
/// (існуючий CPU-рушій NOMAD, без дублювання); GPU-обробник з'явиться на етапах GPU-04+.
/// </summary>
public interface IGpuExecutionHandler
{
    string Backend { get; }
    IReadOnlyList<string> Operations { get; }
    GpuExecutionResult Execute(GpuExecutionRequest request, GpuExecutionPlan plan);
}

/// <summary>Рішення Fallback Manager: чи дозволено повернення на CPU і чому.</summary>
public sealed record GpuFallbackDecision
{
    public bool FallbackToCpu { get; init; }
    public string ReasonCode { get; init; } = GpuFallbackCodes.None;
    public string Reason { get; init; } = "";
}

/// <summary>Результат явної зміни режиму GPU ENGINE (команда /gpu mode) з інтеграцією в конфігурацію.</summary>
public sealed record GpuModeChangeResult
{
    public bool Ok { get; init; }
    public string PreviousMode { get; init; } = "";
    public string Mode { get; init; } = "";
    /// <summary>true — режим збережено в config/nomad.local.json (gpuEngine.mode).</summary>
    public bool Persisted { get; init; }
    /// <summary>Відносний шлях збереження (config/nomad.local.json) або null.</summary>
    public string? PersistPath { get; init; }
    public string? PersistError { get; init; }
    public GpuExecutionPlan? Plan { get; init; }
    public string Error { get; init; } = "";
}
