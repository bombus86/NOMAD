using System.Globalization;

namespace Nomad.Chat.Gpu;

/// <summary>GPU-09: статуси медіа-операцій у звіті /gpu media (Image &amp; Audio Computing).</summary>
public static class GpuMediaStatuses
{
    /// <summary>Медіа-обчислення в NOMAD не реалізовано: медіа-рушія немає, GPU-обробника не зареєстровано, CPU-шлях відсутній.</summary>
    public const string NotImplemented = "NOT_IMPLEMENTED";
    /// <summary>Можливість задекларована як запланована (ADVANCED-01E), рушій не підключено.</summary>
    public const string Planned = "PLANNED";
    /// <summary>Backend не підтримує операцію (матриця сумісності, ТЗ §6.6).</summary>
    public const string Unsupported = "UNSUPPORTED";
    /// <summary>Недостатньо даних (наприклад, перевірка backend не виконувалася).</summary>
    public const string Unverified = "UNVERIFIED";
}

/// <summary>GPU-09: вердикт медіа-операції (без вигадок: заплановане не вважається реалізованим).</summary>
public static class GpuMediaVerdicts
{
    /// <summary>Операція не реалізована в NOMAD: медіа-рушія й GPU-обробника немає; CPU-only працює без неї.</summary>
    public const string NotImplemented = "NOT_IMPLEMENTED";
    /// <summary>Операція не підтримується backend/рушієм (матриця сумісності).</summary>
    public const string Unsupported = "UNSUPPORTED";
    /// <summary>Перевірка backend не виконувалася — підтримка не підтверджена.</summary>
    public const string Unverified = "UNVERIFIED";
}

/// <summary>GPU-09: коди причин вердикту (для журналу й звіту).</summary>
public static class GpuMediaCodes
{
    /// <summary>У NOMAD немає медіа-рушія для цієї операції (можливість ADVANCED-01E — PLANNED).</summary>
    public const string NoMediaModule = "NO_MEDIA_MODULE";
    /// <summary>GPU-обробник для операції не зареєстровано (єдиний інтерфейс GPU-03).</summary>
    public const string NoGpuHandler = "GPU_HANDLER_MISSING";
    /// <summary>Перевірка backend ще не виконувалася (див. /gpu backends).</summary>
    public const string BackendCheckPending = "BACKEND_CHECK_PENDING";
}

/// <summary>
/// GPU-09: запис каталогу медіа-операцій (ТЗ §8.3 Image Processing, §8.4 Audio Processing, §17 GPU-09).
/// Кандидатні зовнішні рушії наведено документально: у NOMAD вони не інтегровані й не перевірялися.
/// </summary>
public sealed record GpuMediaOperationDefinition
{
    /// <summary>Ідентифікатор підоперації (напр. IMAGE_SCALING, OCR, ASR).</summary>
    public string SubOperation { get; init; } = "";
    /// <summary>Тип операції в матриці сумісності (GpuOperations: IMAGE_PROCESSING, OCR, AUDIO_PROCESSING, ASR, VIDEO_PROCESSING).</summary>
    public string Operation { get; init; } = GpuOperations.ImageProcessing;
    public string Title { get; init; } = "";
    /// <summary>Пункт ТЗ (§8.3 / §8.4 / §17 GPU-09).</summary>
    public string SpecSection { get; init; } = "";
    /// <summary>Запланована можливість NOMAD (ADVANCED-01E, ToolCapabilityCatalog) — завжди PLANNED, не AVAILABLE.</summary>
    public string NomadCapability { get; init; } = "";
    /// <summary>Кандидатні зовнішні рушії (лише довідково; не інтегровані, не завантажуються).</summary>
    public IReadOnlyList<string> CandidateEngines { get; init; } = Array.Empty<string>();
    /// <summary>Потенційний GPU-шлях для майбутньої інтеграції (не реалізовано).</summary>
    public string CandidateGpuPath { get; init; } = "";
}

/// <summary>
/// GPU-09: статичний каталог медіа-операцій ТЗ §8.3/§8.4/§17. Джерело істини про реалізацію — код NOMAD:
/// жоден медіа-рушій не підключено, медіа-можливості ADVANCED-01E мають стан PLANNED.
/// </summary>
public static class GpuMediaCatalog
{
    public const string CandidateNote = "документально (відкриті проєкти рушіїв); у NOMAD не інтегровано й не перевірялося";

    private const string OpenCv = "OpenCV (OpenCL/CUDA) — " + CandidateNote;
    private const string Ffmpeg = "FFmpeg libavfilter (CPU; hwaccel лише декодування/кодування) — " + CandidateNote;
    private const string Onnx = "ONNX Runtime (CUDA/DirectML/CPU) — " + CandidateNote;
    private const string LlamaMtmd = "llama.cpp mtmd (vision-моделі; Vulkan/CUDA) — " + CandidateNote;
    private const string WhisperCpp = "whisper.cpp (Vulkan/CUDA/CPU) — " + CandidateNote;
    private const string Tesseract = "Tesseract OCR (CPU) — " + CandidateNote;
    private const string SileroVad = "Silero VAD через ONNX Runtime (CPU/CUDA) — " + CandidateNote;

    private static readonly IReadOnlyList<GpuMediaOperationDefinition> Definitions = new[]
    {
        // ===== §8.3 Image Processing =====
        Def("IMAGE_SCALING", GpuOperations.ImageProcessing, "Масштабування зображень", "§8.3",
            "vision.image.analyze", new[] { OpenCv, Ffmpeg },
            "OpenCV з OpenCL/CUDA або препроцесинг для vision-моделі (llama.cpp mtmd) — не реалізовано"),
        Def("IMAGE_COLOR_CONVERSION", GpuOperations.ImageProcessing, "Перетворення кольорів", "§8.3",
            "vision.image.analyze", new[] { OpenCv, Ffmpeg },
            "OpenCV з OpenCL/CUDA — не реалізовано"),
        Def("IMAGE_FILTERING", GpuOperations.ImageProcessing, "Фільтрація зображень", "§8.3",
            "vision.image.analyze", new[] { OpenCv, Ffmpeg },
            "OpenCV з OpenCL/CUDA — не реалізовано"),
        Def("IMAGE_PIXEL_PROCESSING", GpuOperations.ImageProcessing, "Обробка піксельних зображень", "§8.3",
            "vision.image.analyze", new[] { OpenCv, Onnx },
            "OpenCV з OpenCL/CUDA або власний GPU-обробник (не зареєстровано) — не реалізовано"),
        Def("OBJECT_DETECTION", GpuOperations.ImageProcessing, "Розпізнавання об'єктів на зображеннях", "§8.3",
            "vision.object.detect", new[] { OpenCv, Onnx, LlamaMtmd },
            "OpenCV DNN / ONNX Runtime (CUDA/DirectML) або vision-модель llama.cpp mtmd (Vulkan/CUDA) — не реалізовано"),
        Def("OCR", GpuOperations.Ocr, "Оптичне розпізнавання тексту (OCR)", "§8.3",
            "vision.ocr", new[] { Tesseract, Onnx, LlamaMtmd },
            "RapidOCR/ONNX Runtime (CUDA/DirectML) або vision-модель llama.cpp mtmd (Vulkan/CUDA) — не реалізовано"),
        Def("IMAGE_PREPROCESSING", GpuOperations.ImageProcessing, "Попередня обробка зображень", "§8.3",
            "vision.image.read", new[] { OpenCv, Ffmpeg },
            "OpenCV з OpenCL/CUDA — не реалізовано"),

        // ===== §8.4 Audio Processing =====
        Def("AUDIO_SIGNAL_PROCESSING", GpuOperations.AudioProcessing, "Обробка аудіосигналів", "§8.4",
            "audio.analyze", new[] { Ffmpeg, Onnx },
            "ONNX Runtime (CUDA/DirectML) або GPU-обробник AUDIO_PROCESSING (не зареєстровано) — не реалізовано"),
        Def("AUDIO_SPECTRAL_TRANSFORMS", GpuOperations.AudioProcessing, "Спектральні перетворення", "§8.4",
            "audio.analyze", new[] { Ffmpeg, Onnx },
            "ONNX Runtime (CUDA/DirectML) — не реалізовано"),
        Def("ASR", GpuOperations.Asr, "Розпізнавання мовлення (ASR)", "§8.4",
            "speech.recognize", new[] { WhisperCpp, Onnx },
            "whisper.cpp з Vulkan/CUDA або ONNX Runtime (CUDA/DirectML) — не реалізовано"),
        Def("ASR_OTHER", GpuOperations.Asr, "Інші сумісні операції ASR (VAD, визначення мови, діаризація)", "§8.4",
            "speech.detect_activity", new[] { WhisperCpp, SileroVad },
            "whisper.cpp (Vulkan/CUDA) / Silero VAD через ONNX Runtime — не реалізовано"),

        // ===== §17 GPU-09: інші сумісні мультимедійні операції =====
        Def("VIDEO_PROCESSING", GpuOperations.VideoProcessing, "Обробка відео (кадри, метадані, конвертація)", "§17 GPU-09",
            "video.read", new[] { Ffmpeg, OpenCv },
            "FFmpeg hwaccel (декодування/кодування; фільтри типово CPU) / OpenCV (OpenCL/CUDA) — не реалізовано")
    };

    private static GpuMediaOperationDefinition Def(string subOperation, string operation, string title, string section,
        string capability, IReadOnlyList<string> candidates, string gpuPath) => new()
    {
        SubOperation = subOperation,
        Operation = operation,
        Title = title,
        SpecSection = section,
        NomadCapability = capability,
        CandidateEngines = candidates,
        CandidateGpuPath = gpuPath
    };

    public static IReadOnlyList<GpuMediaOperationDefinition> All => Definitions;

    /// <summary>Типи операцій матриці, які охоплює GPU-09 (у порядку каталогу).</summary>
    public static IReadOnlyList<string> OperationTypes => Definitions.Select(d => d.Operation).Distinct(StringComparer.Ordinal).ToList();
}

/// <summary>GPU-09: стан одного GPU backend для медіа-операції (факти перевірки API + статус у матриці).</summary>
public sealed record GpuMediaBackendSupport
{
    public string Backend { get; init; } = "";
    public string ApiStatus { get; init; } = GpuApiStatuses.Unknown;
    public string SupportStatus { get; init; } = GpuSupportStatuses.Unknown;
    public string MatrixStatus { get; init; } = GpuSupportStatuses.Unknown;
}

/// <summary>GPU-09: одна медіа-операція у звіті /gpu media (без вигаданого прискорення).</summary>
public sealed record GpuMediaOperation
{
    public string SubOperation { get; init; } = "";
    public string Operation { get; init; } = "";
    public string Title { get; init; } = "";
    public string SpecSection { get; init; } = "";
    public string NomadCapability { get; init; } = "";
    /// <summary>Стан можливості NOMAD: PLANNED (ADVANCED-01E) — не AVAILABLE.</summary>
    public string NomadCapabilityStatus { get; init; } = GpuMediaStatuses.Planned;
    public string CpuStatus { get; init; } = GpuMediaStatuses.NotImplemented;
    public string GpuStatus { get; init; } = GpuMediaStatuses.NotImplemented;
    public string MatrixCpuStatus { get; init; } = GpuSupportStatuses.Unknown;
    public IReadOnlyList<GpuMediaBackendSupport> BackendSupport { get; init; } = Array.Empty<GpuMediaBackendSupport>();
    public string PlannedMode { get; init; } = GpuModes.Cpu;
    public string PlannedBackend { get; init; } = GpuBackends.Cpu;
    public int GpuLayers { get; init; }
    public string Verdict { get; init; } = GpuMediaVerdicts.NotImplemented;
    public string VerdictCode { get; init; } = GpuMediaCodes.NoMediaModule;
    public string VerdictReason { get; init; } = "";
    public string CpuPath { get; init; } = "";
    public string GpuPath { get; init; } = "";
    public IReadOnlyList<string> CandidateEngines { get; init; } = Array.Empty<string>();
    public string CandidateGpuPath { get; init; } = "";
    /// <summary>Завжди false: GPU-прискорення медіа-операцій у NOMAD не реалізовано.</summary>
    public bool GpuAccelerationAvailable { get; init; }
}

/// <summary>Звіт GPU-09: оцінка Image &amp; Audio Computing (обробка зображень, OCR, аудіо, ASR, відео).</summary>
public sealed record GpuMediaReport
{
    public string GeneratedAt { get; init; } = "";
    public string Platform { get; init; } = "";
    public string HardwareSummary { get; init; } = "";
    public bool BackendsChecked { get; init; }
    public string BackendSummary { get; init; } = "";
    public IReadOnlyList<string> RuntimeBackends { get; init; } = Array.Empty<string>();
    /// <summary>Стислий опис стану медіа-модулів NOMAD (рушіїв не підключено).</summary>
    public string MediaModulesSummary { get; init; } = "";
    /// <summary>Стан медіа-можливостей ADVANCED-01E (усі PLANNED).</summary>
    public string CapabilitiesSummary { get; init; } = "";
    /// <summary>Завжди false: медіа-обчислення на GPU у NOMAD не реалізовано.</summary>
    public bool GpuAccelerationAvailable { get; init; }
    public string GpuAccelerationSummary { get; init; } = "";
    public IReadOnlyList<GpuMediaOperation> Operations { get; init; } = Array.Empty<GpuMediaOperation>();
    public string Summary { get; init; } = "";
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();
}

/// <summary>
/// GPU-09: чиста оцінка Image &amp; Audio Computing. Спирається на факти виявлення обладнання й перевірки backend
/// (лише читання даних ОС/API) та на код NOMAD: медіа-рушії не підключено, медіа-можливості ADVANCED-01E — PLANNED.
/// Обчислень не виконує, процесів не запускає, конфігурацію не змінює; вердикт — NOT_IMPLEMENTED, не AVAILABLE.
/// </summary>
public static class GpuMediaAssessor
{
    public static GpuMediaReport Assess(GpuHardwareReport? hardware, GpuBackendDiscoveryReport? backends,
        IReadOnlyList<string>? runtimeBackends, Func<DateTimeOffset> clock)
    {
        var checkedBackends = backends is not null;
        var gpuBackends = backends?.Backends.Where(b => !string.Equals(b.Backend, GpuBackends.Cpu, StringComparison.OrdinalIgnoreCase)).ToList()
                          ?? new List<GpuBackendInfo>();
        var operations = GpuMediaCatalog.All.Select(def => Build(def, backends, gpuBackends)).ToList();
        var implemented = operations.Count(o => o.GpuAccelerationAvailable);
        var runtimes = runtimeBackends is null ? Array.Empty<string>() : runtimeBackends.ToArray();

        var report = new GpuMediaReport
        {
            GeneratedAt = clock().ToString("O", CultureInfo.InvariantCulture),
            Platform = GpuDetector.DescribePlatform(),
            HardwareSummary = hardware is null ? "DETECTED: 0" : GpuTexts.Summary(hardware),
            BackendsChecked = checkedBackends,
            BackendSummary = backends is null ? "" : GpuTexts.BackendSummary(backends),
            RuntimeBackends = runtimes,
            MediaModulesSummary = "медіа-рушії не підключено (0): обробка зображень, OCR, аудіо, ASR і відео в NOMAD не реалізовано",
            CapabilitiesSummary = "ADVANCED-01E: медіа-можливості (audio.*, speech.*, vision.*, video.*, perception.*, ml.*) задекларовані як PLANNED; " +
                                  "жодного медіа-провайдера не зареєстровано (ToolProviderRegistry містить лише вбудований nomad.builtin)",
            GpuAccelerationAvailable = implemented > 0,
            GpuAccelerationSummary = implemented > 0
                ? $"реалізовано медіа-операцій на GPU: {implemented}"
                : "GPU-прискорення зображень/OCR/аудіо/ASR/відео не реалізовано: медіа-рушіїв немає, GPU-обробники для IMAGE_PROCESSING/AUDIO_PROCESSING/OCR/ASR/VIDEO_PROCESSING не зареєстровано; NOMAD працює у CPU-only без цих операцій",
            Operations = operations,
            Notes = new[]
            {
                "GPU-09: медіа-обчислення (обробка зображень, OCR, аудіо, ASR, відео) у NOMAD не реалізовано: медіа-рушії не підключено " +
                "(ADVANCED-01E — PLANNED), GPU-обробники для IMAGE_PROCESSING/AUDIO_PROCESSING/OCR/ASR/VIDEO_PROCESSING не зареєстровано.",
                "Оцінка не виконує обчислень, не запускає процесів, не встановлює рушіїв/драйверів і не завантажує файлів; кандидатні рушії " +
                "наведено документально (ТЗ §8.5: не переносити операції на GPU лише заради формальної наявності прискорення).",
                "NOMAD працює у CPU-only без медіа-операцій; FTS5, LLM (GPU-04) і embeddings (GPU-08) від медіа-модулів не залежать.",
                "Наявність API backend (OpenCL/Vulkan/CUDA) не є підтвердженням підтримки медіа-операцій: потрібні інтегрований рушій " +
                "і фактичний вимір на обладнанні (ТЗ §19)."
            }
        };
        return report with { Summary = GpuTexts.MediaSummary(report) };
    }

    private static GpuMediaOperation Build(GpuMediaOperationDefinition def, GpuBackendDiscoveryReport? backends,
        IReadOnlyList<GpuBackendInfo> gpuBackends)
    {
        var matrixCpu = backends?.Matrix.Entries
            .FirstOrDefault(e => string.Equals(e.Backend, GpuBackends.Cpu, StringComparison.OrdinalIgnoreCase) &&
                                 string.Equals(e.Operation, def.Operation, StringComparison.OrdinalIgnoreCase))?.Status
            ?? GpuSupportStatuses.Unknown;
        var support = gpuBackends.Select(b => new GpuMediaBackendSupport
        {
            Backend = b.Backend,
            ApiStatus = b.ApiStatus,
            SupportStatus = b.SupportStatus,
            MatrixStatus = backends?.Matrix.Entries
                .FirstOrDefault(e => string.Equals(e.Backend, b.Backend, StringComparison.OrdinalIgnoreCase) &&
                                     string.Equals(e.Operation, def.Operation, StringComparison.OrdinalIgnoreCase))?.Status
                ?? GpuSupportStatuses.Unknown
        }).ToList();

        var reason = "у NOMAD немає медіа-рушія для цієї операції (можливість ADVANCED-01E — PLANNED); " +
                     $"GPU-обробник для {def.Operation} не зареєстровано; CPU-only NOMAD працює без цієї операції.";
        if (!string.IsNullOrEmpty(def.CandidateGpuPath))
            reason += $" Майбутній шлях (не реалізовано): {def.CandidateGpuPath}.";

        return new GpuMediaOperation
        {
            SubOperation = def.SubOperation,
            Operation = def.Operation,
            Title = def.Title,
            SpecSection = def.SpecSection,
            NomadCapability = def.NomadCapability,
            NomadCapabilityStatus = GpuMediaStatuses.Planned,
            CpuStatus = GpuMediaStatuses.NotImplemented,
            GpuStatus = GpuMediaStatuses.NotImplemented,
            MatrixCpuStatus = matrixCpu,
            BackendSupport = support,
            PlannedMode = GpuModes.Cpu,
            PlannedBackend = GpuBackends.Cpu,
            GpuLayers = 0,
            Verdict = GpuMediaVerdicts.NotImplemented,
            VerdictCode = GpuMediaCodes.NoMediaModule,
            VerdictReason = reason,
            CpuPath = "не реалізовано: медіа-рушій у NOMAD не підключено; CPU-шлях відсутній (NOMAD працює без цієї операції)",
            GpuPath = $"не реалізовано: GPU-обробник для {def.Operation} не зареєстровано; зовнішній GPU-рушій не інтегровано",
            CandidateEngines = def.CandidateEngines,
            CandidateGpuPath = def.CandidateGpuPath,
            GpuAccelerationAvailable = false
        };
    }
}
