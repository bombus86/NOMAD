namespace Nomad.Chat.Gpu;

/// <summary>
/// Типи операцій, для яких формується матриця сумісності backend × операція (ТЗ §6.6, §8).
/// Статус підтримки визначається окремо для кожного backend і типу операції.
/// </summary>
public static class GpuOperations
{
    public const string LlmInference = "LLM_INFERENCE";
    public const string Embeddings = "EMBEDDINGS";
    public const string VectorSearch = "VECTOR_SEARCH";
    public const string ImageProcessing = "IMAGE_PROCESSING";
    public const string AudioProcessing = "AUDIO_PROCESSING";
    /// <summary>GPU-09: оптичне розпізнавання тексту (ТЗ §8.3, §17 GPU-09).</summary>
    public const string Ocr = "OCR";
    /// <summary>GPU-09: розпізнавання мовлення / ASR (ТЗ §8.4, §17 GPU-09).</summary>
    public const string Asr = "ASR";
    /// <summary>GPU-09: інші сумісні мультимедійні операції (обробка відео; ТЗ §17 GPU-09).</summary>
    public const string VideoProcessing = "VIDEO_PROCESSING";
    public const string Math = "MATH";

    public static readonly string[] All =
    {
        LlmInference, Embeddings, VectorSearch, ImageProcessing, AudioProcessing, Ocr, Asr, VideoProcessing, Math
    };

    /// <summary>Розпізнає назву операції (без урахування регістру; '-'/'_' еквівалентні) або null.</summary>
    public static string? Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var v = value.Trim().ToUpperInvariant().Replace('-', '_');
        return v switch
        {
            "LLM" or "LLM_INFERENCE" or "INFERENCE" => LlmInference,
            "EMBEDDINGS" or "EMBEDDING" => Embeddings,
            "VECTOR" or "VECTOR_SEARCH" => VectorSearch,
            "IMAGE" or "IMAGE_PROCESSING" => ImageProcessing,
            "AUDIO" or "AUDIO_PROCESSING" => AudioProcessing,
            "OCR" => Ocr,
            "ASR" or "SPEECH" => Asr,
            "VIDEO" or "VIDEO_PROCESSING" => VideoProcessing,
            "MATH" => Math,
            _ => null
        };
    }
}

/// <summary>
/// Стан перевірки API backend на цій машині (GPU-02). Це факти перевірки API, а не статус підтримки
/// NOMAD: статус підтримки (GpuSupportStatuses) визначається правилами GpuSupportRules.
/// </summary>
public static class GpuApiStatuses
{
    /// <summary>Бібліотека API є і відповіла: платформа/пристрій знайдені.</summary>
    public const string Available = "AVAILABLE";
    /// <summary>Бібліотека/loader є, але ICD, драйвер або пристрій не знайдені.</summary>
    public const string NoDriver = "NO_DRIVER";
    /// <summary>Бібліотеки API немає (або backend не реалізовано й не має системної бібліотеки).</summary>
    public const string NoBackend = "NO_BACKEND";
    /// <summary>Помилка перевірки (виняток, помилка завантаження бібліотеки або виклику API).</summary>
    public const string Failed = "FAILED";
    public const string Unknown = "UNKNOWN";
    /// <summary>CPU: системний API не потрібен — обов'язковий CPU backend NOMAD.</summary>
    public const string NotApplicable = "NOT_APPLICABLE";
}

/// <summary>Пристрій, який повернув обчислювальний API під час перевірки (лише факти API).</summary>
public sealed record GpuApiDevice
{
    public string Name { get; init; } = GpuDetectionStatuses.Unknown;
    public string Vendor { get; init; } = GpuDetectionStatuses.Unknown;
    /// <summary>GPU / CPU / ACCELERATOR / INTEGRATED / DISCRETE / VIRTUAL / OTHER / UNKNOWN.</summary>
    public string DeviceType { get; init; } = GpuDeviceTypes.Unknown;
    /// <summary>Версія API/профілю пристрою, як її повідомляє API (напр. "OpenCL 2.0", "1.0.0", "compute 5.0").</summary>
    public string ApiVersion { get; init; } = GpuDetectionStatuses.Unknown;
    /// <summary>Версія драйвера, як її повідомляє API (або UNKNOWN).</summary>
    public string DriverVersion { get; init; } = GpuDetectionStatuses.Unknown;
    /// <summary>Пам'ять, заявлена API (байт), або null — API не повідомив / не запитувалося.</summary>
    public ulong? MemoryBytes { get; init; }
    public string Source { get; init; } = GpuDetectionStatuses.Unknown;
    public string? Note { get; init; }
}

/// <summary>Результат перевірки API одного backend (сирі факти; статус підтримки обчислює GpuSupportRules).</summary>
public sealed record GpuApiProbeOutcome
{
    public string Backend { get; init; } = "";
    public string LibraryName { get; init; } = GpuDetectionStatuses.Unknown;
    public string LibraryStatus { get; init; } = GpuLibraryStatuses.Unknown;
    public string? LibraryVersion { get; init; }
    public string ApiStatus { get; init; } = GpuApiStatuses.Unknown;
    public string? Detail { get; init; }
    public IReadOnlyList<string> Evidence { get; init; } = Array.Empty<string>();
    public IReadOnlyList<GpuApiDevice> Devices { get; init; } = Array.Empty<GpuApiDevice>();
    public IReadOnlyList<string> Extensions { get; init; } = Array.Empty<string>();
    public long DurationMs { get; init; }
}

/// <summary>Перевірка API одного backend. Реалізація не виконує обчислень і не встановлює компонентів.</summary>
public interface IGpuApiProbe
{
    string Backend { get; }
    GpuApiProbeOutcome Probe();
}

/// <summary>Стан одного backend на цій машині: факти перевірки API + статус підтримки NOMAD.</summary>
public sealed record GpuBackendInfo
{
    public string Backend { get; init; } = "";
    public string DisplayName { get; init; } = "";
    /// <summary>Стан перевірки API (GpuApiStatuses).</summary>
    public string ApiStatus { get; init; } = GpuApiStatuses.Unknown;
    public string LibraryName { get; init; } = GpuDetectionStatuses.Unknown;
    public string LibraryStatus { get; init; } = GpuLibraryStatuses.Unknown;
    public string? LibraryVersion { get; init; }
    /// <summary>Статус підтримки NOMAD (GpuSupportStatuses, ТЗ §6.6).</summary>
    public string SupportStatus { get; init; } = GpuSupportStatuses.Unknown;
    public string Reason { get; init; } = "";
    public IReadOnlyList<GpuApiDevice> Devices { get; init; } = Array.Empty<GpuApiDevice>();
    public IReadOnlyList<string> Evidence { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Extensions { get; init; } = Array.Empty<string>();
    public long DurationMs { get; init; }
}

/// <summary>Один осередок матриці сумісності: backend × операція → статус і причина.</summary>
public sealed record GpuOperationSupport
{
    public string Backend { get; init; } = "";
    public string Operation { get; init; } = "";
    public string Status { get; init; } = GpuSupportStatuses.Unknown;
    public string Reason { get; init; } = "";
}

/// <summary>Локальна матриця сумісності (ТЗ §6.6): статус для кожного backend і типу операції.</summary>
public sealed record GpuCompatibilityMatrix
{
    public string GeneratedAt { get; init; } = "";
    public IReadOnlyList<GpuOperationSupport> Entries { get; init; } = Array.Empty<GpuOperationSupport>();
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();
}

/// <summary>Звіт GPU-02: Backend Discovery — виявлені backend, перевірка API, матриця сумісності, вибір backend.</summary>
public sealed record GpuBackendDiscoveryReport
{
    public string GeneratedAt { get; init; } = "";
    public string Platform { get; init; } = "";
    public string HardwareSummary { get; init; } = "";
    public long DurationMs { get; init; }
    public string PreferredBackend { get; init; } = GpuBackends.Auto;
    public string SelectedBackend { get; init; } = GpuBackends.Cpu;
    public string SelectionReason { get; init; } = "";
    public IReadOnlyList<GpuBackendInfo> Backends { get; init; } = Array.Empty<GpuBackendInfo>();
    public GpuCompatibilityMatrix Matrix { get; init; } = new();
    public bool AccelerationImplemented { get; init; }
    public string AccelerationStatus { get; init; } = GpuAccelerationStatuses.NotImplemented;
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();
}
