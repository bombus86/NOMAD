using Nomad.Core.Errors;

namespace Nomad.Ai;

/// <summary>Стан локального AI-провайдера (llama.cpp). Не завищений: відображає реальний стан runtime і моделі.</summary>
public static class AiStatuses
{
    /// <summary>Runtime знайдено, сумісні моделі є; модель буде запущено за потреби (стан «доступна»).</summary>
    public const string Ready = "READY";
    /// <summary>Модель завантажена й готова приймати запити (простоює).</summary>
    public const string Loaded = "LOADED";
    /// <summary>Триває запуск runtime / завантаження моделі в пам'ять.</summary>
    public const string Loading = "LOADING";
    /// <summary>Модель виконує генерацію відповіді (є активний запит).</summary>
    public const string Working = "WORKING";
    public const string Stopped = "STOPPED";
    public const string Error = "ERROR";
    public const string NotConfigured = "NOT CONFIGURED";
}

public static class AiModelSources
{
    public const string Internal = "INTERNAL";
    public const string External = "EXTERNAL";
}

public static class AiCompatibility
{
    public const string Compatible = "COMPATIBLE";
    public const string Incompatible = "INCOMPATIBLE";
    public const string Unknown = "UNKNOWN";
}

public static class AiModelStatuses
{
    public const string Available = "AVAILABLE";
    public const string Incompatible = "INCOMPATIBLE";
    public const string Unreadable = "UNREADABLE";
    public const string Missing = "MISSING";
}

/// <summary>Опис локальної GGUF-моделі. Невідомі характеристики позначаються UNKNOWN, а не вигадуються.</summary>
public sealed class AiModelInfo
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string FileName { get; init; } = "";
    /// <summary>Шлях для показу: відносно кореня NOMAD для внутрішніх моделей, абсолютний для зовнішніх.</summary>
    public string Path { get; init; } = "";
    public string Directory { get; init; } = "";
    public string Source { get; init; } = AiModelSources.Internal;
    public long SizeBytes { get; init; }
    public double SizeMb { get; init; }
    public string Format { get; init; } = "UNKNOWN";
    public string? GgufVersion { get; init; }
    public string Quantization { get; init; } = "UNKNOWN";
    /// <summary>metadata — з general.file_type; file-name — лише здогад із назви файлу (не є характеристикою моделі).</summary>
    public string QuantizationSource { get; init; } = "none";
    public string? QuantizationFromName { get; init; }
    public string Architecture { get; init; } = "UNKNOWN";
    public int? ContextLength { get; init; }
    public string ContextLengthText => ContextLength is int c && c > 0 ? c.ToString() : "UNKNOWN";
    public int? LayerCount { get; init; }
    public int? EmbeddingLength { get; init; }
    public int? EstimatedMemoryMb { get; init; }
    public string EstimatedMemoryText => EstimatedMemoryMb is int mb
        ? $"~{mb} МБ (оцінка: ваги + ~15% + 128 МБ буферів)"
        : "UNKNOWN";
    public string RuntimeCompatibility { get; init; } = AiCompatibility.Unknown;
    public string CompatibilityReason { get; init; } = "";
    public string Status { get; init; } = AiModelStatuses.Available;
    public string Reason { get; init; } = "";
    public string? GeneralName { get; init; }
    public string? FileType { get; init; }
    public string? ModifiedAt { get; init; }
    public bool IsSelected { get; set; }
    public bool IsLoaded { get; set; }
}

public sealed class AiRuntimeInfo
{
    public bool Found { get; init; }
    public string Status { get; init; } = "NOT FOUND";
    public string Kind { get; init; } = "llama.cpp";
    public string Path { get; init; } = "";
    public string Directory { get; init; } = "";
    /// <summary>portable — знайдено в корені NOMAD; configured — шлях із ai.runtimePath.</summary>
    public string Source { get; init; } = "none";
    public string Version { get; init; } = "UNKNOWN";
    public string Detail { get; init; } = "";
}

public sealed class AiErrorInfo
{
    public string Code { get; init; } = "";
    public string Message { get; init; } = "";
    public string At { get; init; } = "";
}

public sealed class AiResourceCheck
{
    public double TotalRamGb { get; init; }
    public double AvailableRamGb { get; init; }
    /// <summary>Загальний, зайнятий і вільний обсяг RAM (ГБ).</summary>
    public double UsedRamGb { get; init; }
    /// <summary>Фактичне поточне навантаження CPU всієї системи, % (не ліміт).</summary>
    public double CpuLoadPercent { get; init; }
    public int RamReservePercent { get; init; }
    public double ReserveRamGb { get; init; }
    public int CpuLimitPercent { get; init; }
    public bool CpuLimitEnforced { get; init; }
    public string CpuLimitMechanism { get; init; } = "";
    public string EffectiveProfile { get; init; } = "";
    public int LogicalCores { get; init; }
    public int Threads { get; init; }
    public double? RootVolumeFreeGb { get; init; }
    public bool? RootVolumeReserveOk { get; init; }
    public double? ModelEstimatedMemoryMb { get; init; }
    public double? FreeRamAfterModelGb { get; init; }
    public bool CanStart { get; init; }
    public string Explanation { get; init; } = "";
}

public sealed class AiModelDirectories
{
    public string Internal { get; init; } = "";
    public IReadOnlyList<string> External { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Missing { get; init; } = Array.Empty<string>();
}

/// <summary>Повний стан локального AI для WEB, CLI та API (спільне джерело правди).</summary>
public sealed class LocalAiState
{
    public string Status { get; init; } = AiStatuses.NotConfigured;
    public string Detail { get; init; } = "";
    public string Mode { get; init; } = "AUTO";
    public IReadOnlyList<string> ConfigurableModes { get; init; } = new[] { "AUTO", "BASIC", "MANUAL" };
    public string DefaultMode { get; init; } = "AUTO";
    public string? SelectedModelId { get; init; }
    public string? SelectedModelName { get; init; }
    public string? CurrentModelId { get; init; }
    public string? CurrentModelName { get; init; }
    public bool RuntimeRunning { get; init; }
    public int? RuntimeProcessId { get; init; }
    public string? RuntimeEndpoint { get; init; }
    public int? RuntimeContextSize { get; init; }
    public int? RuntimeThreads { get; init; }
    public AiRuntimeInfo Runtime { get; init; } = new();
    public AiModelDirectories Directories { get; init; } = new();
    public int ModelsTotal { get; init; }
    public int ModelsAvailable { get; init; }
    public AiErrorInfo? LastError { get; init; }
    public AiResourceCheck Resources { get; init; } = new();
    /// <summary>GPU-04: фактичний план запуску моделі (backend, пристрій, gpuLayers, KV-cache, fallback).</summary>
    public AiGpuLaunchInfo? Gpu { get; init; }
    public string Notice { get; init; } = "";
}

public sealed class AiModelsResponse
{
    public int Count { get; init; }
    public int AvailableCount { get; init; }
    public string Mode { get; init; } = "AUTO";
    public string? SelectedModelId { get; init; }
    public string? CurrentModelId { get; init; }
    public AiRuntimeInfo Runtime { get; init; } = new();
    public AiModelDirectories Directories { get; init; } = new();
    public IReadOnlyList<AiModelInfo> Models { get; init; } = Array.Empty<AiModelInfo>();
}

public sealed class AiCurrentModelResponse
{
    public bool Loaded { get; init; }
    public string Mode { get; init; } = "AUTO";
    public string? SelectedModelId { get; init; }
    public string? CurrentModelId { get; init; }
    public AiModelInfo? Model { get; init; }
    /// <summary>GPU-04: фактичний план запуску завантаженої моделі (null — модель не завантажена).</summary>
    public AiGpuLaunchInfo? Gpu { get; init; }
}

/// <summary>Сховище локальних налаштувань AI (режим, вибрана модель) у спільній SQLite-базі NOMAD.</summary>
public interface IAiSettingsStore
{
    string? GetValue(string key);
    void SetValue(string key, string value);
}

/// <summary>Помилка локального AI зі стабільним кодом і зрозумілим українським повідомленням.</summary>
public sealed class LocalAiException : Exception
{
    public string Code { get; }
    public ErrorCategory Category { get; }
    public ErrorSeverity Severity { get; }
    public bool Recoverable { get; }

    public LocalAiException(string code, string message, ErrorCategory category = ErrorCategory.Ai,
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
