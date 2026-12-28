using System.Text.Json.Serialization;

namespace Nomad.Chat.Gpu;

/// <summary>Статуси виявлення обладнання (GPU-01).</summary>
public static class GpuDetectionStatuses
{
    /// <summary>Виявлено щонайменше один графічний адаптер.</summary>
    public const string Detected = "DETECTED";
    /// <summary>ОС відповіла, але графічних адаптерів не знайдено.</summary>
    public const string NoGpu = "NO_GPU";
    /// <summary>Платформа не підтримується реалізацією GPU-01 (не Windows).</summary>
    public const string NotSupported = "NOT_SUPPORTED";
    /// <summary>Помилка читання даних обладнання (не блокує NOMAD).</summary>
    public const string Failed = "FAILED";
    public const string Unknown = "UNKNOWN";
}

/// <summary>Режими обчислення NOMAD GPU ENGINE (ТЗ §4). Типово — CPU.</summary>
public static class GpuModes
{
    public const string Cpu = "CPU";
    public const string CpuGpu = "CPU-GPU";
    public const string Gpu = "GPU";
    public const string Auto = "AUTO";
    /// <summary>Не режим, а стан плану: виконання відхилено (Runnable=false), жодного backend не обрано.</summary>
    public const string None = "NONE";
    public static readonly string[] All = { Cpu, CpuGpu, Gpu, Auto };
}

/// <summary>Обчислювальні backend (ТЗ §6).</summary>
public static class GpuBackends
{
    public const string Auto = "AUTO";
    public const string Cpu = "CPU";
    public const string OpenCl = "OPENCL";
    public const string Vulkan = "VULKAN";
    public const string Cuda = "CUDA";
    public const string Sycl = "SYCL";
    /// <summary>Не backend, а стан плану: backend не обрано (виконання відхилено).</summary>
    public const string None = "NONE";
    public static readonly string[] All = { Auto, Cpu, OpenCl, Vulkan, Cuda, Sycl };
}

/// <summary>Тип GPU (ТЗ §5.2). Визначається лише за вендором/назвою; за недостатності даних — UNKNOWN.</summary>
public static class GpuDeviceTypes
{
    public const string Integrated = "INTEGRATED";
    public const string Discrete = "DISCRETE";
    public const string Unknown = "UNKNOWN";
}

/// <summary>Статуси матриці сумісності (ТЗ §6.6). У GPU-01 використовується лише UNKNOWN для обчислювальних можливостей.</summary>
public static class GpuSupportStatuses
{
    public const string Supported = "SUPPORTED";
    public const string Partial = "PARTIAL";
    public const string Experimental = "EXPERIMENTAL";
    public const string Unsupported = "UNSUPPORTED";
    public const string NoDriver = "NO_DRIVER";
    public const string NoBackend = "NO_BACKEND";
    public const string Unknown = "UNKNOWN";
    public const string Failed = "FAILED";
}

/// <summary>Наявність файлу бібліотеки API (факт файлової системи, НЕ перевірка сумісності).</summary>
public static class GpuLibraryStatuses
{
    public const string Present = "PRESENT";
    public const string Absent = "ABSENT";
    public const string Unknown = "UNKNOWN";
}

/// <summary>
/// Стан прискорення GPU. GPU-01–03: NOT_IMPLEMENTED (лише виявлення, перевірка backend, режими/план).
/// GPU-04: PARTIAL — реалізовано LLM GPU offloading через сумісний runtime llama.cpp (потребує GPU backend
/// і сумісний GPU-runtime; інші GPU-операції — GPU-08/09); IMPLEMENTED — план LLM реально обрав GPU offload.
/// </summary>
public static class GpuAccelerationStatuses
{
    public const string NotImplemented = "NOT_IMPLEMENTED";
    public const string Partial = "PARTIAL";
    public const string Implemented = "IMPLEMENTED";
}

/// <summary>
/// Сирі дані адаптера, прочитані з ОС без інтерпретації. Невідомі поля — null
/// (характеристики обладнання ніколи не вигадуються, ТЗ §5.2).
/// </summary>
public sealed record GpuRawAdapter
{
    public string? Name { get; init; }
    public string? VendorName { get; init; }
    public string? DriverVersion { get; init; }
    public string? DriverDate { get; init; }
    /// <summary>Ідентифікатор пристрою, напр. pci\ven_8086&amp;dev_0412&amp;subsys_04121849.</summary>
    public string? PnpId { get; init; }
    /// <summary>Обсяг пам'яті, заявлений драйвером (байт), або null, якщо ОС його не повідомляє.</summary>
    public ulong? ReportedMemoryBytes { get; init; }
    /// <summary>Джерело значення пам'яті (напр. HardwareInformation.qwMemorySize).</summary>
    public string? MemorySource { get; init; }
    /// <summary>Звідки прочитано запис (для діагностики).</summary>
    public string? SourceKey { get; init; }
}

/// <summary>Нормалізована інформація про один графічний пристрій (ТЗ §5.2).</summary>
public sealed record GpuDeviceInfo
{
    public int Index { get; init; }
    public string Name { get; init; } = GpuDetectionStatuses.Unknown;
    public string Vendor { get; init; } = GpuDetectionStatuses.Unknown;
    /// <summary>PCI Vendor ID у hex без префікса (напр. "8086") або UNKNOWN.</summary>
    public string VendorId { get; init; } = GpuDetectionStatuses.Unknown;
    /// <summary>PCI Device ID у hex без префікса (напр. "0412") або UNKNOWN.</summary>
    public string DeviceId { get; init; } = GpuDetectionStatuses.Unknown;
    /// <summary>"вендор:пристрій" (напр. "8086:0412") або UNKNOWN.</summary>
    public string PciId => VendorId == GpuDetectionStatuses.Unknown || DeviceId == GpuDetectionStatuses.Unknown
        ? GpuDetectionStatuses.Unknown
        : VendorId + ":" + DeviceId;
    /// <summary>Архітектура/сімейство за локальною таблицею відомих PCI ID; інакше UNKNOWN.</summary>
    public string Architecture { get; init; } = GpuDetectionStatuses.Unknown;
    /// <summary>Звідки взято архітектуру: "pci-id-table" або "UNKNOWN".</summary>
    public string ArchitectureSource { get; init; } = GpuDetectionStatuses.Unknown;
    public string DriverVersion { get; init; } = GpuDetectionStatuses.Unknown;
    public string DriverDate { get; init; } = GpuDetectionStatuses.Unknown;
    /// <summary>Обсяг пам'яті, заявлений драйвером (байт); null — невідомо (не 0 і не вигадане значення).</summary>
    public ulong? ReportedMemoryBytes { get; init; }
    /// <summary>"REPORTED" — є значення драйвера; "UNKNOWN" — ОС його не повідомляє.</summary>
    public string MemoryStatus { get; init; } = GpuDetectionStatuses.Unknown;
    public string MemorySource { get; init; } = GpuDetectionStatuses.Unknown;
    /// <summary>INTEGRATED / DISCRETE / UNKNOWN (евристика за вендором і назвою; джерело — TypeSource).</summary>
    public string Type { get; init; } = GpuDeviceTypes.Unknown;
    public string TypeSource { get; init; } = GpuDetectionStatuses.Unknown;
    /// <summary>Доступність обчислювальних можливостей. У GPU-01 завжди UNKNOWN (перевірка — GPU-02+).</summary>
    public string ComputeStatus { get; init; } = GpuSupportStatuses.Unknown;
    public string Source { get; init; } = GpuDetectionStatuses.Unknown;
    public string? Note { get; init; }
}

/// <summary>Наявність файлу бібліотеки обчислювального API (інформаційно; не є перевіркою сумісності).</summary>
public sealed record GpuApiLibraryInfo
{
    public string Api { get; init; } = "";
    public string Library { get; init; } = "";
    public string Status { get; init; } = GpuLibraryStatuses.Unknown;
    public string? Evidence { get; init; }
}

/// <summary>Звіт про обладнання GPU (результат виявлення; лише факти, без вигаданих характеристик).</summary>
public sealed record GpuHardwareReport
{
    public string GeneratedAt { get; init; } = "";
    public string Platform { get; init; } = "";
    public string DetectionStatus { get; init; } = GpuDetectionStatuses.Unknown;
    public string DetectionDetail { get; init; } = "";
    public string Source { get; init; } = GpuDetectionStatuses.Unknown;
    public IReadOnlyList<GpuDeviceInfo> Devices { get; init; } = Array.Empty<GpuDeviceInfo>();
    public IReadOnlyList<GpuApiLibraryInfo> ApiLibraries { get; init; } = Array.Empty<GpuApiLibraryInfo>();
    /// <summary>У GPU-01 прискорення GPU не реалізовано: обчислення завжди на CPU.</summary>
    public bool AccelerationImplemented { get; init; }
    public string AccelerationStatus { get; init; } = GpuAccelerationStatuses.NotImplemented;
    public long DetectionDurationMs { get; init; }
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();
}

/// <summary>Стан NOMAD GPU ENGINE (конфігурація + фактичне виявлення).</summary>
public sealed record GpuEngineStatus
{
    public bool Enabled { get; init; }
    /// <summary>Режим із конфігурації (запит власника).</summary>
    public string ConfiguredMode { get; init; } = GpuModes.Cpu;
    /// <summary>Фактичний режим обчислення. У GPU-01–GPU-03 прискорення не реалізовано: CPU (або NONE, якщо план відхилено).</summary>
    public string EffectiveMode { get; init; } = GpuModes.Cpu;
    /// <summary>GPU-03: код причини, чому фактичний режим відрізняється від запитаного (GpuFallbackCodes).</summary>
    public string EffectiveModeReasonCode { get; init; } = GpuFallbackCodes.None;
    /// <summary>GPU-03: пояснення фактичного режиму (причина fallback/відхилення).</summary>
    public string EffectiveModeReason { get; init; } = "";
    /// <summary>GPU-03: зареєстровані обробники виконання (backend), напр. "CPU".</summary>
    public string GpuHandlers { get; init; } = "";
    public bool AccelerationImplemented { get; init; }
    public string AccelerationStatus { get; init; } = GpuAccelerationStatuses.NotImplemented;
    public bool CpuFallback { get; init; } = true;
    /// <summary>Запитаний backend із конфігурації (gpuEngine.preferredBackend).</summary>
    public string PreferredBackend { get; init; } = GpuBackends.Auto;
    /// <summary>Вибраний Backend Manager backend. У GPU-02 завжди CPU (GPU-виконання не реалізовано).</summary>
    public string SelectedBackend { get; init; } = GpuBackends.Cpu;
    /// <summary>Стислий підсумок статусів backend: "CPU=SUPPORTED, OPENCL=…, …".</summary>
    public string BackendSummary { get; init; } = "";
    /// <summary>GPU-04: стислий стан LLM GPU offloading (сумісні GPU-runtime та причини fallback).</summary>
    public string LlmOffloadSummary { get; init; } = "";
    /// <summary>GPU-05: стислий стан останнього benchmark (рекомендований режим, tok/s, актуальність профілю).</summary>
    public string BenchmarkSummary { get; init; } = "";
    /// <summary>GPU-05: рекомендований benchmark режим (CPU / CPU-GPU) або порожньо, якщо benchmark не виконувався.</summary>
    public string RecommendedMode { get; init; } = "";
    /// <summary>GPU-05: збережений профіль benchmark застарілий (конфігурація змінилася); null — профілю немає.</summary>
    public bool? BenchmarkProfileStale { get; init; }
    /// <summary>GPU-06: стислий підсумок адаптивного планувальника (останнє рішення AUTO або стан очікування).</summary>
    public string SchedulerSummary { get; init; } = "";
    /// <summary>GPU-08: стислий стан Knowledge &amp; Vector Computing (embeddings/індексація, векторний пошук/порівняння).</summary>
    public string KnowledgeSummary { get; init; } = "";
    /// <summary>GPU-09: стислий стан Image &amp; Audio Computing (медіа-рушії не підключено; GPU-прискорення не реалізовано).</summary>
    public string MediaSummary { get; init; } = "";
    /// <summary>Wave 1: запитаний режим виконання BASIC / AUTO / MANUAL (з урахуванням AUTO_DETECT).</summary>
    public string ExecutionMode { get; init; } = "";
    /// <summary>Wave 1: джерело вибору режиму — AUTO_DETECT або USER_SELECTED.</summary>
    public string SelectionSource { get; init; } = "";
    public string ExecutionModeReasonCode { get; init; } = "";
    public string ExecutionModeReason { get; init; } = "";
    /// <summary>Wave 1: requestedMode vs effectiveState окремо для LLM, EMBEDDINGS та контрактів Vector/Image/Audio.</summary>
    public IReadOnlyList<GpuTaskEffectiveState> TaskStates { get; init; } = Array.Empty<GpuTaskEffectiveState>();
    public GpuHardwareReport Hardware { get; init; } = new();
}

/// <summary>Джерело сирих даних про адаптери (Windows — реєстр; тести — підміна).</summary>
public interface IGpuHardwareSource
{
    string SourceName { get; }
    IReadOnlyList<GpuRawAdapter> ReadAdapters();
}

/// <summary>Виявлення GPU (контракт ТЗ §11.1; у GPU-01 — єдина реалізована частина GPU ENGINE).</summary>
public interface IGpuDetector
{
    GpuHardwareReport Detect();
}
