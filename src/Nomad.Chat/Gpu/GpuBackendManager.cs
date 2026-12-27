using System.Diagnostics;
using System.Globalization;

namespace Nomad.Chat.Gpu;

/// <summary>
/// Правила перетворення фактів перевірки API (GpuApiStatuses) у статуси підтримки NOMAD (ТЗ §6.6).
/// Чисті функції без побічних ефектів — перевіряються тестами без реального обладнання.
/// </summary>
public static class GpuSupportRules
{
    /// <summary>
    /// Статус підтримки backend у NOMAD на цій машині. Ключове правило: API може бути доступним,
    /// але обчислення на GPU backend у GPU-02 не реалізовано → UNSUPPORTED (з поясненням), не SUPPORTED.
    /// </summary>
    public static (string SupportStatus, string Reason) Evaluate(GpuApiProbeOutcome outcome)
    {
        switch (outcome.ApiStatus)
        {
            case GpuApiStatuses.NotApplicable:
                return (GpuSupportStatuses.Supported, "обов'язковий CPU backend NOMAD — обчислення на CPU доступні завжди.");
            case GpuApiStatuses.Failed:
                return (GpuSupportStatuses.Failed,
                    string.IsNullOrWhiteSpace(outcome.Detail) ? "помилка перевірки API." : outcome.Detail!);
            case GpuApiStatuses.NoBackend:
                return (GpuSupportStatuses.NoBackend,
                    string.IsNullOrWhiteSpace(outcome.Detail) ? $"бібліотека API для {outcome.Backend} не знайдена." : outcome.Detail!);
            case GpuApiStatuses.NoDriver:
                return (GpuSupportStatuses.NoDriver,
                    string.IsNullOrWhiteSpace(outcome.Detail) ? $"драйвер/ICD для {outcome.Backend} не знайдено." : outcome.Detail!);
            case GpuApiStatuses.Available:
            {
                var name = GpuBackendManager.DisplayName(outcome.Backend);
                return (GpuSupportStatuses.Unsupported,
                    $"API {name} доступний (перевірка GPU-02), але виконання обчислень на {name} у NOMAD не реалізовано (GPU-04+); обчислення виконуються на CPU.");
            }
            default:
                return (GpuSupportStatuses.Unknown,
                    string.IsNullOrWhiteSpace(outcome.Detail) ? "недостатньо інформації для визначення статусу підтримки." : outcome.Detail!);
        }
    }

    /// <summary>Статус операції на CPU backend: лише реально наявні в NOMAD CPU-рушії.</summary>
    public static (string Status, string Reason) CpuOperation(string operation) => operation switch
    {
        GpuOperations.LlmInference => (GpuSupportStatuses.Supported, "CPU backend NOMAD: локальний LLM-рушій llama.cpp (CPU-only)."),
        GpuOperations.Embeddings => (GpuSupportStatuses.Supported, "CPU backend NOMAD: локальний embedding-рушій."),
        GpuOperations.VectorSearch => (GpuSupportStatuses.Supported, "CPU backend NOMAD: семантичний/векторний пошук бази знань (cosine similarity, RRF)."),
        GpuOperations.ImageProcessing or GpuOperations.AudioProcessing or GpuOperations.Ocr or GpuOperations.Asr or GpuOperations.VideoProcessing =>
            (GpuSupportStatuses.Unsupported,
                "медіа-обчислення (зображення/OCR/аудіо/ASR/відео) у NOMAD не реалізовано: медіа-рушії не підключено (ADVANCED-01E — PLANNED), CPU-шлях відсутній; GPU-09 — лише оцінка готовності, NOMAD працює без цих операцій."),
        _ => (GpuSupportStatuses.Unsupported, "операція не реалізована в NOMAD (поза обсягом виконаних етапів GPU-01–GPU-09).")
    };

    /// <summary>Статус операції на GPU backend: успадковує статус backend; для UNSUPPORTED пояснює операцію.</summary>
    public static (string Status, string Reason) GpuOperation(GpuBackendInfo backend, string operation)
    {
        if (backend.SupportStatus == GpuSupportStatuses.Unsupported)
            return (GpuSupportStatuses.Unsupported,
                $"операція {operation}: виконання на {backend.Backend} не реалізовано в NOMAD (GPU-04+); обчислення виконуються на CPU.");
        return (backend.SupportStatus, backend.Reason);
    }
}

/// <summary>
/// Backend Manager (GPU-02 — Backend Discovery): виявляє backend, перевіряє API, формує матрицю сумісності
/// та вибирає backend. Завантаження й ініціалізація GPU backend (OpenCL/Vulkan/CUDA) належить GPU-04+;
/// у GPU-02 ініціалізується лише обов'язковий CPU backend. Результати перевірки кешуються.
/// </summary>
public sealed class GpuBackendManager
{
    private readonly IReadOnlyList<IGpuApiProbe> _probes;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _lock = new();
    private IReadOnlyList<GpuApiProbeOutcome>? _outcomes;
    private long _probeDurationMs;

    public GpuBackendManager(IReadOnlyList<IGpuApiProbe>? probes = null, Func<DateTimeOffset>? clock = null)
    {
        _probes = probes ?? DefaultProbes();
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    public bool IsInitialized { get; private set; }
    public string InitializedBackend { get; private set; } = GpuBackends.Cpu;

    /// <summary>Стандартний набір перевірок API: CPU (обов'язковий), OpenCL, Vulkan, CUDA, SYCL.</summary>
    public static IReadOnlyList<IGpuApiProbe> DefaultProbes() => new IGpuApiProbe[]
    {
        new CpuBackendProbe(), new OpenClApiProbe(), new VulkanApiProbe(), new CudaApiProbe(), new SyclApiProbe()
    };

    public static string DisplayName(string backend) => backend switch
    {
        GpuBackends.Cpu => "CPU",
        GpuBackends.OpenCl => "OpenCL",
        GpuBackends.Vulkan => "Vulkan",
        GpuBackends.Cuda => "CUDA",
        GpuBackends.Sycl => "SYCL",
        _ => backend
    };

    /// <summary>Виявлення backend і перевірка API (кешується; refresh=true — повторна перевірка).</summary>
    public GpuBackendDiscoveryReport GetReport(bool refresh, string preferredBackend, string hardwareSummary, string platform)
    {
        lock (_lock)
        {
            if (_outcomes is null || refresh) _outcomes = RunProbes();
            return Build(preferredBackend, hardwareSummary, platform);
        }
    }

    /// <summary>Вибір backend за запитом конфігурації. У GPU-02 фактично завжди CPU (GPU-виконання не реалізовано).</summary>
    public static (string Selected, string Reason) SelectBackend(string? preferred, IReadOnlyList<GpuBackendInfo> backends)
    {
        var pref = string.IsNullOrWhiteSpace(preferred) ? GpuBackends.Auto : preferred.Trim().ToUpperInvariant();
        if (pref == GpuBackends.Cpu)
            return (GpuBackends.Cpu, "запитано CPU; обрано обов'язковий CPU backend.");
        if (pref == GpuBackends.Auto)
            return (GpuBackends.Cpu, "AUTO: жоден GPU backend не реалізовано для виконання в NOMAD (GPU-04+); обрано обов'язковий CPU backend.");
        var info = backends.FirstOrDefault(b => string.Equals(b.Backend, pref, StringComparison.OrdinalIgnoreCase));
        if (info is null)
            return (GpuBackends.Cpu, $"невідомий backend {pref}; обрано обов'язковий CPU backend.");
        if (info.SupportStatus is GpuSupportStatuses.Supported or GpuSupportStatuses.Partial or GpuSupportStatuses.Experimental)
            return (pref, $"запитаний backend {pref} має статус {info.SupportStatus}; обрано {pref}.");
        return (GpuBackends.Cpu,
            $"запитаний backend {pref}: статус {info.SupportStatus} ({info.Reason}); обрано CPU. NOMAD не блокується — обчислення виконуються на CPU.");
    }

    /// <summary>Ініціалізація вибраного backend. У GPU-02 ініціалізується лише CPU backend (GPU backend не завантажуються).</summary>
    public (bool Ok, string Note) Initialize(string selectedBackend)
    {
        lock (_lock)
        {
            // Завантаження GPU backend (OpenCL/Vulkan/CUDA) у GPU-02 не реалізовано: ініціалізується лише CPU backend.
            IsInitialized = true;
            InitializedBackend = GpuBackends.Cpu;
            return (true, "ініціалізовано CPU backend; GPU backend у GPU-04+ не завантажуються");
        }
    }

    /// <summary>Завершення роботи Backend Manager: у GPU-02 GPU backend не завантажувалися, скидання кешу перевірки.</summary>
    public string Shutdown()
    {
        lock (_lock)
        {
            IsInitialized = false;
            _outcomes = null;
            _probeDurationMs = 0;
            return "Backend Manager: завершення роботи; GPU backend не завантажувалися (GPU-02)";
        }
    }

    private IReadOnlyList<GpuApiProbeOutcome> RunProbes()
    {
        var watch = Stopwatch.StartNew();
        var results = new List<GpuApiProbeOutcome>();
        foreach (var probe in _probes)
        {
            var sw = Stopwatch.StartNew();
            GpuApiProbeOutcome outcome;
            try
            {
                outcome = probe.Probe() ?? new GpuApiProbeOutcome
                {
                    Backend = probe.Backend, ApiStatus = GpuApiStatuses.Failed, Detail = "перевірка API не повернула результат."
                };
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                outcome = new GpuApiProbeOutcome
                {
                    Backend = probe.Backend,
                    ApiStatus = GpuApiStatuses.Failed,
                    Detail = "Помилка перевірки API " + probe.Backend + ": " + ex.GetType().Name + "."
                };
            }
            if (string.IsNullOrEmpty(outcome.Backend)) outcome = outcome with { Backend = probe.Backend };
            results.Add(outcome with { DurationMs = outcome.DurationMs > 0 ? outcome.DurationMs : sw.ElapsedMilliseconds });
        }
        _probeDurationMs = watch.ElapsedMilliseconds;
        return results;
    }

    private GpuBackendDiscoveryReport Build(string preferredBackend, string hardwareSummary, string platform)
    {
        var now = _clock().ToString("O");
        var outcomes = _outcomes ?? Array.Empty<GpuApiProbeOutcome>();
        var infos = new List<GpuBackendInfo>();
        foreach (var o in outcomes)
        {
            var (status, reason) = GpuSupportRules.Evaluate(o);
            infos.Add(new GpuBackendInfo
            {
                Backend = o.Backend,
                DisplayName = DisplayName(o.Backend),
                ApiStatus = o.ApiStatus,
                LibraryName = o.LibraryName,
                LibraryStatus = o.LibraryStatus,
                LibraryVersion = o.LibraryVersion,
                SupportStatus = status,
                Reason = reason,
                Devices = o.Devices,
                Evidence = o.Evidence,
                Extensions = o.Extensions,
                DurationMs = o.DurationMs
            });
        }

        var (selected, selectionReason) = SelectBackend(preferredBackend, infos);
        var entries = new List<GpuOperationSupport>();
        foreach (var info in infos)
        {
            foreach (var op in GpuOperations.All)
            {
                var (st, rs) = info.Backend == GpuBackends.Cpu
                    ? GpuSupportRules.CpuOperation(op)
                    : GpuSupportRules.GpuOperation(info, op);
                entries.Add(new GpuOperationSupport { Backend = info.Backend, Operation = op, Status = st, Reason = rs });
            }
        }

        var matrix = new GpuCompatibilityMatrix
        {
            GeneratedAt = now,
            Entries = entries,
            Notes = new[]
            {
                "Локальна матриця сумісності (ТЗ §6.6): статус визначається окремо для кожного backend і типу операції.",
                "Статус підтримки GPU backend у NOMAD: SUPPORTED/PARTIAL/EXPERIMENTAL можливі лише після фактичного тестування на обладнанні (ТЗ §19); у GPU-02 обчислення на GPU не реалізовано."
            }
        };

        return new GpuBackendDiscoveryReport
        {
            GeneratedAt = now,
            Platform = platform,
            HardwareSummary = hardwareSummary,
            DurationMs = _probeDurationMs,
            PreferredBackend = string.IsNullOrWhiteSpace(preferredBackend) ? GpuBackends.Auto : preferredBackend.Trim().ToUpperInvariant(),
            SelectedBackend = selected,
            SelectionReason = selectionReason,
            Backends = infos,
            Matrix = matrix,
            AccelerationImplemented = false,
            AccelerationStatus = GpuAccelerationStatuses.NotImplemented,
            Notes = new[]
            {
                "Backend Manager (GPU-02): перевірка API — лише читання даних API, реєстру та файлів; обчислення не виконувалися, драйвери й компоненти не встановлювалися.",
                "У GPU-02 фактично виконується лише CPU backend; GPU backend мають статус UNSUPPORTED (API доступний, виконання не реалізовано), NO_DRIVER, NO_BACKEND або FAILED.",
                "Завантаження, ініціалізація та виконання на GPU backend (OpenCL/Vulkan/CUDA) належить етапу GPU-04+.",
                "Наявність API не гарантує сумісності з LLM-рушієм (ТЗ §6.2); сумісність конкретного GPU підтверджується лише фактичним тестуванням (ТЗ §19)."
            }
        };
    }
}
