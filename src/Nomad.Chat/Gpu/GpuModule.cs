using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Nomad.Ai;
using Nomad.Core.Configuration;
using Nomad.Core.Logging;
using Nomad.Core.Resources;
using Nomad.Core.Storage;

namespace Nomad.Chat.Gpu;

/// <summary>
/// NOMAD GPU ENGINE: GPU-01 — виявлення обладнання; GPU-02 — Backend Discovery (перевірка API backend,
/// матриця сумісності, вибір backend); GPU-03 — режими виконання (CPU/CPU-GPU/GPU/AUTO), єдиний інтерфейс
/// виконання, Fallback Manager і явна зміна режиму з інтеграцією в конфігурацію; GPU-04 — LLM GPU Offloading
/// (планування запуску сумісного GGUF-runtime llama.cpp: backend, пристрій, gpuLayers, KV-cache, контроль
/// пам'яті, fallback на CPU); GPU-05 — Hardware Benchmark (вимірювання CPU/CPU-GPU, звіт, профіль обладнання,
/// рекомендація режиму; запуск лише вручну); GPU-06 — Adaptive GPU Scheduler (автоматичний вибір режиму AUTO
/// за профілем benchmark конкретної моделі, порогом вигоди та доступністю GPU-шляху; GPU-шари й пам'ять
/// перевіряє планувальник GPU-04); GPU-07 — Legacy GPU Support (каталог цільових поколінь і оцінка виявлених
/// пристроїв: вердикт, шлях LLM, задокументована причина; лише читання даних ОС/API); GPU-08 — Knowledge & Vector
/// Computing (план GPU offload для embeddings та індексації бази знань через сумісний GPU-runtime llama.cpp;
/// векторний пошук і порівняння векторів — CPU, GPU-обробник не зареєстровано; звіт /gpu knowledge); GPU-09 — Image &amp;
/// Audio Computing (оцінка готовності обробки зображень, OCR, аудіо, ASR і відео: медіа-рушіїв у NOMAD немає,
/// GPU-обробники не зареєстровано, вердикт NOT_IMPLEMENTED; звіт /gpu media). Модуль не встановлює драйверів/компонентів і не завантажує файлів
/// з мережі. Виявлення й перевірка backend кешуються; кожен крок журналюється в кореневий журнал (джерело "gpu")
/// і в system_events (kind="gpu"); помилка не блокує NOMAD — робота продовжується в CPU-only.
/// </summary>
public sealed class GpuModule : ILlmGpuOffloadPlanner, IEmbeddingGpuPlanner
{
    public const string LogSource = "gpu";
    public const string EventKind = "gpu";

    private static readonly JsonSerializerOptions ReportJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly NomadConfig _config;
    private readonly INomadLog _log;
    private readonly NomadDatabase? _db;
    private readonly string? _root;
    private readonly IGpuDetector _detector;
    private readonly GpuBackendManager _backends;
    private readonly GpuExecutionService _execution;
    private readonly GpuBenchmarkService _benchmark;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _lock = new();
    private GpuHardwareReport? _report;
    private GpuBackendDiscoveryReport? _backendsReport;
    private GpuSchedulerDecision? _lastSchedulerDecision;
    private EmbeddingGpuLaunchPlan? _lastEmbeddingPlan;

    /// <summary>
    /// GPU-08: постачальник стану EMBEDDING ENGINE для звіту /gpu knowledge (встановлює композиційний корінь).
    /// null або помилка не блокують звіт — стан показується як NOT_CONFIGURED / без деталей.
    /// </summary>
    public Func<EmbeddingState?>? EmbeddingStateProvider { get; set; }

    public GpuModule(NomadConfig config, INomadLog log, NomadDatabase? database = null, string? root = null,
        IGpuDetector? detector = null, Func<DateTimeOffset>? clock = null, GpuBackendManager? backends = null,
        IGpuBenchmarkProbe? benchmarkProbe = null, Func<string>? cpuName = null, Func<ResourceSnapshot?>? resourcesOverride = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _db = database;
        _root = string.IsNullOrWhiteSpace(root) ? null : root;
        _detector = detector ?? new GpuDetector();
        _backends = backends ?? new GpuBackendManager();
        _clock = clock ?? (() => DateTimeOffset.Now);
        _execution = new GpuExecutionService(() => BuildPolicy(), () => GetBackends(),
            () => _config.GpuEngine.OperationTimeoutMs, _log, _db, _clock);
        _benchmark = new GpuBenchmarkService(_config, _log, _root, () => GetReport(), PlanBenchmarkCandidate,
            benchmarkProbe ?? new LlamaGpuBenchmarkProbe(), _clock, cpuName, resourcesOverride);
    }

    public GpuEngineConfig Config => _config.GpuEngine;

    /// <summary>
    /// Звіт про обладнання. Перший виклик виконує виявлення, наступні повертають кешований результат;
    /// refresh=true — повторне виявлення (команда /gpu detect).
    /// </summary>
    public GpuHardwareReport GetReport(bool refresh = false)
    {
        lock (_lock)
        {
            if (_report is not null && !refresh) return _report;

            _log.Info(LogSource, refresh ? "Початок повторного виявлення GPU." : "Початок виявлення GPU.");
            GpuHardwareReport report;
            try
            {
                report = _detector.Detect();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                report = GpuDetector.FailedReport(ex, _clock);
                _log.Warn(LogSource, $"Виявлення GPU завершилося помилкою: {ex.GetType().Name}. NOMAD продовжує роботу у CPU-only режимі.");
            }

            _report = report;
            var summary = GpuTexts.Summary(report);
            _log.Info(LogSource, $"Виявлення GPU завершено: {summary}; тривалість {report.DetectionDurationMs.ToString(CultureInfo.InvariantCulture)} мс.");
            RecordEvent(report, summary);
            return report;
        }
    }

    /// <summary>
    /// GPU-02: Backend Discovery. Перший виклик виконує перевірку API всіх backend і формує матрицю сумісності
    /// (кешується до кінця процесу); refresh=true — повторна перевірка (/gpu detect, /gpu backends).
    /// Перевірка не виконує обчислень на GPU; помилка перевірки не блокує NOMAD.
    /// </summary>
    public GpuBackendDiscoveryReport GetBackends(bool refresh = false)
    {
        lock (_lock)
        {
            if (_backendsReport is not null && !refresh) return _backendsReport;

            _log.Info(LogSource, refresh ? "Початок повторної перевірки backend." : "Початок перевірки backend.");
            var hardware = GetReport();
            GpuBackendDiscoveryReport report;
            try
            {
                report = _backends.GetReport(refresh: true, _config.GpuEngine.PreferredBackend,
                    GpuTexts.Summary(hardware), GpuDetector.DescribePlatform());
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _log.Warn(LogSource, $"Перевірка backend завершилася помилкою: {ex.GetType().Name}. NOMAD продовжує роботу у CPU-only режимі.");
                report = new GpuBackendDiscoveryReport
                {
                    GeneratedAt = _clock().ToString("O"),
                    Platform = GpuDetector.DescribePlatform(),
                    HardwareSummary = GpuTexts.Summary(hardware),
                    PreferredBackend = _config.GpuEngine.PreferredBackend,
                    SelectedBackend = GpuBackends.Cpu,
                    SelectionReason = "помилка перевірки backend; обрано обов'язковий CPU backend.",
                    AccelerationImplemented = false,
                    AccelerationStatus = GpuAccelerationStatuses.NotImplemented,
                    Notes = new[] { "Помилка перевірки backend: " + ex.GetType().Name + ". NOMAD працює у CPU-only режимі." }
                };
            }

            _backendsReport = report;
            var summary = GpuTexts.BackendSummary(report);
            _log.Info(LogSource, $"Перевірку backend завершено: {summary}; тривалість {report.DurationMs.ToString(CultureInfo.InvariantCulture)} мс.");
            _log.Info(LogSource, $"Вибір backend: {report.SelectedBackend} — {report.SelectionReason}");
            if (!_backends.IsInitialized && report.Backends.Count > 0)
            {
                var (ok, note) = _backends.Initialize(report.SelectedBackend);
                if (ok) _log.Info(LogSource, "Backend Manager: " + note + ".");
            }
            SaveMatrixCache(report);
            RecordBackendEvent(report, summary);
            return report;
        }
    }

    /// <summary>Стан модуля: конфігурація (запит власника), вибраний backend і фактичний режим (з плану виконання).</summary>
    public GpuEngineStatus GetStatus()
    {
        var report = GetReport();
        var backends = _backendsReport;
        var plan = _execution.Plan(new GpuExecutionRequest());
        var llm = BuildLlmOffloadSummary(backends, null, out var runtimeReady);
        var benchmark = _benchmark.GetView();
        return new GpuEngineStatus
        {
            Enabled = _config.GpuEngine.Enabled,
            ConfiguredMode = GpuExecutionPlanner.NormalizeMode(_config.GpuEngine.Mode) ?? _config.GpuEngine.Mode,
            EffectiveMode = plan.Runnable ? plan.EffectiveMode : GpuModes.None,
            EffectiveModeReasonCode = plan.FallbackReasonCode,
            EffectiveModeReason = plan.FallbackReason,
            AccelerationImplemented = runtimeReady,
            AccelerationStatus = runtimeReady ? GpuAccelerationStatuses.Partial : GpuAccelerationStatuses.NotImplemented,
            CpuFallback = _config.GpuEngine.CpuFallback,
            PreferredBackend = _config.GpuEngine.PreferredBackend,
            SelectedBackend = backends?.SelectedBackend ?? GpuBackends.Cpu,
            BackendSummary = backends is null ? "" : GpuTexts.BackendSummary(backends),
            LlmOffloadSummary = llm,
            BenchmarkSummary = benchmark.Summary,
            RecommendedMode = benchmark.Profile?.RecommendedMode ?? "",
            BenchmarkProfileStale = benchmark.HasProfile ? benchmark.Stale : null,
            SchedulerSummary = BuildSchedulerSummary(),
            KnowledgeSummary = BuildKnowledgeSummary(backends),
            MediaSummary = BuildMediaSummary(backends),
            GpuHandlers = string.Join(", ", _execution.RegisteredBackends),
            Hardware = report
        };
    }

    // ==================== GPU-05: Hardware Benchmark ====================

    /// <summary>
    /// GPU-05: виконує benchmark (порівняння CPU та CPU-GPU, вимірювання метрик ТЗ §9.2, збереження звіту й профілю,
    /// рекомендація режиму). Запуск лише за явним запитом власника (/gpu benchmark run); конфігурацію не змінює.
    /// Тайм-аут — gpuEngine.benchmarkTimeoutMs; помилка/тайм-аут не блокують NOMAD.
    /// </summary>
    public async Task<GpuBenchmarkReport> RunBenchmarkAsync(GpuBenchmarkRequest? request = null, CancellationToken cancellationToken = default)
    {
        var timeout = Math.Clamp(_config.GpuEngine.BenchmarkTimeoutMs, 1000, 600000);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);
        var started = _clock();
        var modelNote = string.IsNullOrWhiteSpace(request?.ModelQuery) ? "типова — найменша сумісна GGUF" : request!.ModelQuery;
        _log.Info(LogSource, $"GPU-05: початок benchmark (модель: {modelNote}; тайм-аут {timeout.ToString(CultureInfo.InvariantCulture)} мс).");

        GpuBenchmarkReport report;
        try
        {
            report = await _benchmark.RunAsync(request, cts.Token);
        }
        catch (OperationCanceledException)
        {
            report = new GpuBenchmarkReport
            {
                GeneratedAt = started.ToString("O", CultureInfo.InvariantCulture),
                DurationMs = Math.Round((_clock() - started).TotalMilliseconds, 1),
                Status = GpuBenchmarkStatuses.Timeout,
                RecommendedMode = GpuBenchmarkRecommendations.Unknown,
                RecommendationReason = "benchmark перервано (тайм-аут або скасування).",
                Notes = new[] { $"benchmark перервано: тайм-аут {timeout} мс або скасування." }
            };
            _log.Warn(LogSource, $"GPU-05: benchmark перервано (тайм-аут {timeout} мс або скасування); NOMAD продовжує роботу.");
        }

        var cpu = report.Cpu;
        var cpuGpu = report.CpuGpu;
        _log.Info(LogSource, $"GPU-05: результат benchmark: статус {report.Status}; рекомендовано {report.RecommendedMode} — {report.RecommendationReason}");
        try
        {
            var meta = new Dictionary<string, string>
            {
                ["status"] = report.Status,
                ["recommended"] = report.RecommendedMode,
                ["model"] = report.ModelName,
                ["quantization"] = report.Quantization,
                ["contextSize"] = report.ContextSize.ToString(CultureInfo.InvariantCulture),
                ["threads"] = report.Threads.ToString(CultureInfo.InvariantCulture),
                ["cpuStatus"] = cpu?.Status ?? "",
                ["cpuGenTps"] = cpu?.GenerationTokensPerSecond.ToString("0.0", CultureInfo.InvariantCulture) ?? "",
                ["cpuGpuStatus"] = cpuGpu?.Status ?? "",
                ["cpuGpuReason"] = cpuGpu?.ReasonCode ?? "",
                ["cpuGpuGenTps"] = cpuGpu?.GenerationTokensPerSecond.ToString("0.0", CultureInfo.InvariantCulture) ?? "",
                ["durationMs"] = report.DurationMs.ToString("0", CultureInfo.InvariantCulture),
                ["profileKey"] = report.ProfileKey.Length > 16 ? report.ProfileKey[..16] : report.ProfileKey,
                ["reportFile"] = report.ReportFile
            };
            _db?.RecordSystemEvent(EventKind, "benchmark", $"GPU-05 benchmark: {report.Status}; рекомендовано {report.RecommendedMode}", meta);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { /* журнал не має ламати benchmark */ }
        return report;
    }

    /// <summary>GPU-05: збережений профіль benchmark, його актуальність і стислий підсумок (без запуску вимірювань).</summary>
    public GpuBenchmarkView GetBenchmark() => _benchmark.GetView();

    /// <summary>
    /// GPU-05: план кандидата benchmark. Оцінюється за поточних налаштувань backend/пристрою/gpuLayers/KV-cache,
    /// але з gpuEngine.enabled=true і cpuFallback=true — щоб визначити, чи GPU-шлях взагалі доступний,
    /// без зміни конфігурації власника (результат лише діагностичний).
    /// </summary>
    private LlmGpuLaunchPlan PlanBenchmarkCandidate(LlmGpuOffloadRequest request)
    {
        var mode = GpuExecutionPlanner.NormalizeMode(request.RequestedMode) ?? GpuModes.Cpu;
        GpuBackendDiscoveryReport? backends = mode == GpuModes.Cpu ? null : GetBackends();
        var matches = RuntimeMatches(backends, request.RuntimePath);
        var policy = BuildPolicy() with { Enabled = true, ConfiguredMode = mode, CpuFallback = true };
        return GpuLlmOffloadPlanner.Plan(request, policy, backends, matches, _clock);
    }

    // ==================== GPU-06: Adaptive GPU Scheduler ====================

    /// <summary>
    /// GPU-06: попередній перегляд рішення планувальника для конкретної моделі (команда /gpu scheduler [модель]).
    /// Не змінює конфігурацію, не запускає процесів і не оновлює останнє рішення реальних запусків.
    /// </summary>
    public GpuSchedulerReport InspectScheduler(string? modelQuery = null)
    {
        var info = _benchmark.BuildSchedulerRequest(modelQuery, out var notes);
        var configured = _config.GpuEngine.Mode;
        var request = info is not null
            ? info.Request with { RequestedMode = configured }
            : new LlmGpuOffloadRequest { RequestedMode = configured };
        var plan = PlanLlmLaunchCore(request, out var decision);
        _log.Info(LogSource, $"GPU-06: перегляд рішення планувальника: {decision.Summary}.");
        return new GpuSchedulerReport
        {
            EvaluatedAt = _clock().ToString("O", CultureInfo.InvariantCulture),
            RequestedMode = decision.RequestedMode,
            Enabled = _config.GpuEngine.Enabled,
            MinGainPercent = _config.GpuEngine.AutoMinGainPercent,
            ModelName = info?.ModelName ?? "",
            ModelFile = info?.ModelFile ?? "",
            Quantization = info?.Quantization ?? "",
            ContextSize = info?.ContextSize ?? 0,
            Threads = info?.Threads ?? 0,
            Decision = decision,
            Plan = plan,
            Notes = notes
        };
    }

    /// <summary>Рішення GPU-06 для режиму AUTO: профілі benchmark конкретної моделі + актуальність + поріг вигоди.</summary>
    private GpuSchedulerDecision DecideAutoMode(LlmGpuOffloadRequest request)
    {
        var profiles = new List<GpuSchedulerProfileInfo>();
        try
        {
            foreach (var profile in _benchmark.GetProfiles())
            {
                var stale = _benchmark.EvaluateStaleness(profile);
                profiles.Add(new GpuSchedulerProfileInfo { Profile = profile, Stale = stale.Stale, ChangedComponents = stale.ChangedComponents });
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Warn(LogSource, $"GPU-06: не вдалося завантажити профілі benchmark: {ex.GetType().Name}; AUTO → CPU.");
        }
        return GpuScheduler.Decide(new GpuSchedulerInput
        {
            RequestedMode = GpuModes.Auto,
            Enabled = _config.GpuEngine.Enabled,
            ModelKey = ModelKey(request),
            Quantization = request.Quantization,
            ContextSize = request.ContextSize,
            MinGainPercent = _config.GpuEngine.AutoMinGainPercent,
            Profiles = profiles
        });
    }

    /// <summary>Ключ моделі для зіставлення з profile.ModelFile: відносний шлях від кореня NOMAD, інакше ModelId.</summary>
    private string ModelKey(LlmGpuOffloadRequest request)
    {
        if (_root is not null && !string.IsNullOrWhiteSpace(request.ModelPath))
        {
            try
            {
                var full = Path.GetFullPath(request.ModelPath);
                var rootFull = Path.GetFullPath(_root);
                var relative = Path.GetRelativePath(rootFull, full);
                if (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative))
                    return relative.Replace('\\', '/');
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                // некоректний шлях — використовуємо ModelId
            }
        }
        return (request.ModelId ?? "").Replace('\\', '/');
    }

    private string BuildSchedulerSummary()
    {
        GpuSchedulerDecision? last;
        lock (_lock) last = _lastSchedulerDecision;
        if (last is not null) return "Планувальник (GPU-06): " + last.Summary;
        var configured = GpuExecutionPlanner.NormalizeMode(_config.GpuEngine.Mode) ?? GpuModes.Cpu;
        return $"Планувальник (GPU-06): рішень ще не було (режим {configured}; /gpu scheduler).";
    }

    // ==================== GPU-07: Legacy GPU Support ====================

    /// <summary>
    /// GPU-07: оцінка legacy-підтримки виявлених пристроїв і довідник цільових поколінь (команда /gpu legacy).
    /// Спирається на факти виявлення та перевірки backend (лише читання даних ОС/API) і наявність сумісного
    /// GPU-runtime llama.cpp; обчислень не виконує, конфігурацію не змінює, процесів не запускає.
    /// </summary>
    public GpuLegacyReport GetLegacyReport()
    {
        var hardware = GetReport();
        var backends = GetBackends();
        var runtimes = RuntimeMatches(backends, null).Keys.ToList();
        var report = GpuLegacyAssessor.Assess(hardware, backends, runtimes, _clock);
        var summary = GpuTexts.LegacySummary(report);
        _log.Info(LogSource, $"GPU-07: оцінка legacy-підтримки: {summary}.");
        try
        {
            var meta = new Dictionary<string, string>
            {
                ["backendsChecked"] = report.BackendsChecked ? "true" : "false",
                ["runtimes"] = string.Join(",", report.RuntimeBackends),
                ["devices"] = report.Devices.Count.ToString(CultureInfo.InvariantCulture)
            };
            for (var i = 0; i < report.Devices.Count && i < 8; i++)
            {
                var d = report.Devices[i];
                meta["device" + (i + 1)] = $"{d.Name} | {d.Verdict} | {d.ReasonCode} | {d.LlmPath}";
            }
            _db?.RecordSystemEvent(EventKind, "legacy", "GPU-07: " + summary, meta);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { /* журнал не має ламати оцінку */ }
        return report;
    }

    /// <summary>Зберігає JSON-звіт GPU-07 у &lt;корінь&gt;/GPU/Reports/legacy-&lt;UTC&gt;.json; повертає відносний шлях або null.</summary>
    public string? SaveLegacyReport()
    {
        if (_root is null) return null;
        var report = GetLegacyReport();
        var dir = Path.Combine(_root, "GPU", "Reports");
        Directory.CreateDirectory(dir);
        var stamp = _clock().ToUniversalTime().ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        var path = Path.Combine(dir, "legacy-" + stamp + ".json");
        File.WriteAllText(path, JsonSerializer.Serialize(report, ReportJsonOptions) + Environment.NewLine, new UTF8Encoding(false));
        var relative = Path.GetRelativePath(_root, path).Replace('\\', '/');
        _log.Info(LogSource, $"Звіт legacy-підтримки збережено: {relative}.");
        try
        {
            _db?.RecordSystemEvent(EventKind, "legacy", $"Звіт legacy-підтримки збережено: {relative}",
                new Dictionary<string, string> { ["file"] = relative });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { /* журнал не має ламати команду */ }
        return relative;
    }

    // ==================== GPU-08: Knowledge & Vector Computing ====================

    /// <summary>
    /// GPU-08: план запуску embedding-рушія llama.cpp для EMBEDDING ENGINE (ТЗ §11.3). Повертає backend, пристрій,
    /// gpuLayers, KV-cache, runtime, фактичний режим і причину fallback. Не запускає процесів і не змінює конфігурацію;
    /// за відсутності GPU-шляху повертає CPU-план (fallback, якщо cpuFallback=true). Кожен виклик журналюється.
    /// </summary>
    public EmbeddingGpuLaunchPlan PlanEmbeddingLaunch(EmbeddingGpuOffloadRequest request)
    {
        request ??= new EmbeddingGpuOffloadRequest();
        var plan = PlanEmbeddingLaunchCore(request, out _);
        lock (_lock) _lastEmbeddingPlan = plan;
        var runtimeNote = string.IsNullOrWhiteSpace(plan.RuntimePath) ? "—" : Path.GetFileName(plan.RuntimePath);
        var desc = $"embedding «{request.ModelName}» ({request.Purpose}): режим {plan.Mode} (запит {plan.RequestedMode}); backend {plan.Backend}; " +
                   $"пристрій {plan.Device}; gpuLayers {plan.GpuLayers}" +
                   (plan.TotalLayers is int t ? $"/{t}" : "") + $"; kvCache {plan.KvCacheType}; runtime {runtimeNote}" +
                   (plan.FallbackUsed ? $"; fallback {plan.FallbackReasonCode}: {plan.FallbackReason}" : "");
        _log.Info(LogSource, "GPU-08: " + desc + ".");
        try
        {
            var meta = new Dictionary<string, string>
            {
                ["operation"] = string.IsNullOrWhiteSpace(request.Operation) ? GpuOperations.Embeddings : request.Operation,
                ["purpose"] = request.Purpose ?? "",
                ["modelId"] = request.ModelId ?? "",
                ["requestedMode"] = plan.RequestedMode,
                ["mode"] = plan.Mode,
                ["backend"] = plan.Backend,
                ["device"] = plan.Device,
                ["gpuLayers"] = plan.GpuLayers.ToString(CultureInfo.InvariantCulture),
                ["kvCacheType"] = plan.KvCacheType,
                ["fallback"] = plan.FallbackUsed ? "true" : "false",
                ["reasonCode"] = plan.FallbackReasonCode,
                ["runnable"] = plan.Runnable ? "true" : "false"
            };
            _db?.RecordSystemEvent(EventKind, "knowledge", "GPU-08: " + desc, meta);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { /* журнал не має ламати планування */ }
        return plan;
    }

    private EmbeddingGpuLaunchPlan PlanEmbeddingLaunchCore(EmbeddingGpuOffloadRequest request, out bool backendsChecked)
    {
        var requestedMode = GpuExecutionPlanner.NormalizeMode(request.RequestedMode)
                            ?? GpuExecutionPlanner.NormalizeMode(_config.GpuEngine.Mode) ?? GpuModes.Cpu;
        GpuBackendDiscoveryReport? backends = null;
        backendsChecked = false;
        if (requestedMode is GpuModes.CpuGpu or GpuModes.Gpu or GpuModes.Auto && _config.GpuEngine.Enabled)
        {
            backends = GetBackends();
            backendsChecked = true;
        }
        var matches = RuntimeMatches(backends, ResolveRuntimeExe(request.RuntimePath));
        return GpuEmbeddingPlanner.Plan(request, BuildPolicy(), backends, matches, _clock);
    }

    /// <summary>Відносний шлях runtime (як його показує EMBEDDING ENGINE) → абсолютний від кореня NOMAD.</summary>
    private string? ResolveRuntimeExe(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var trimmed = path.Trim();
        try
        {
            if (Path.IsPathRooted(trimmed)) return Path.GetFullPath(trimmed);
            if (_root is not null) return Path.GetFullPath(Path.Combine(_root, trimmed));
            return Path.GetFullPath(trimmed);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private string BuildKnowledgeSummary(GpuBackendDiscoveryReport? backends)
    {
        const string vectorNote = "векторний пошук/порівняння — CPU (GPU-обробник не зареєстровано)";
        if (backends is null)
            return $"Knowledge & Vector Computing: перевірка backend ще не виконувалася (див. /gpu backends); embeddings/індексація — CPU-only, {vectorNote}.";
        bool StatusOk(string s) => s is GpuSupportStatuses.Supported or GpuSupportStatuses.Partial ||
            (s == GpuSupportStatuses.Experimental && _config.GpuEngine.AllowExperimental);
        var gpuBackends = backends.Backends.Where(b =>
            !string.Equals(b.Backend, GpuBackends.Cpu, StringComparison.OrdinalIgnoreCase)).ToList();
        var matches = RuntimeMatches(new GpuBackendDiscoveryReport { Backends = gpuBackends }, null);
        var usable = gpuBackends.Where(b =>
            (StatusOk(b.SupportStatus) && StatusOk(backends.Matrix.Entries
                .FirstOrDefault(e => e.Backend == b.Backend && e.Operation == GpuOperations.Embeddings)?.Status ?? "")) ||
            (b.ApiStatus == GpuApiStatuses.Available &&
             (b.SupportStatus != GpuSupportStatuses.Experimental || _config.GpuEngine.AllowExperimental))).ToList();
        if (usable.Count == 0)
            return $"Knowledge & Vector Computing: жоден GPU backend не придатний для EMBEDDINGS (див. /gpu backends); embeddings/індексація — CPU-only, {vectorNote}.";
        var ready = usable.Where(b => matches.ContainsKey(b.Backend)).ToList();
        if (ready.Count == 0)
            return $"Knowledge & Vector Computing: GPU backend {string.Join("/", usable.Select(b => b.Backend))} доступний, але сумісний " +
                   $"GPU-runtime llama.cpp не знайдено; embeddings/індексація — CPU-only, {vectorNote}.";
        var lines = ready.Select(b => $"{b.Backend}: runtime {matches[b.Backend].RuntimeExe} ({matches[b.Backend].Library})");
        return "Knowledge & Vector Computing: embeddings/індексація — GPU offload готовий (за умови gpuEngine.enabled=true і режиму CPU-GPU/GPU): " +
               string.Join("; ", lines) + $"; {vectorNote}.";
    }

    private EmbeddingGpuOffloadRequest BuildEmbeddingPreviewRequest(EmbeddingState state)
    {
        var model = state.Model!;
        var ctx = model.ContextLength is int trained && trained > 0 ? Math.Min(trained, 2048) : 512;
        return new EmbeddingGpuOffloadRequest
        {
            Operation = GpuOperations.Embeddings,
            Purpose = "preview",
            ModelId = model.Id,
            ModelName = model.Name,
            ModelPath = model.Path,
            ModelFormat = model.Format,
            Quantization = model.Quantization,
            Architecture = model.Architecture,
            LayerCount = model.LayerCount,
            EmbeddingLength = model.HiddenSize,
            ContextSize = ctx,
            ModelSizeBytes = model.SizeBytes,
            AvailableRamBytes = state.Resources.AvailableRamGb > 0
                ? (ulong)Math.Min(ulong.MaxValue, state.Resources.AvailableRamGb * 1073741824d)
                : null,
            RuntimePath = ResolveRuntimeExe(state.Runtime.Path)
        };
    }

    /// <summary>
    /// GPU-08: звіт про Knowledge &amp; Vector Computing (команда /gpu knowledge): стан EMBEDDING ENGINE, план GPU offload
    /// для embeddings та індексації, план і фактичний режим векторного пошуку/порівняння векторів. Обчислень не виконує,
    /// процесів не запускає, конфігурацію не змінює.
    /// </summary>
    public GpuKnowledgeReport GetKnowledgeReport()
    {
        var hardware = GetReport();
        var backends = GetBackends();
        var matches = RuntimeMatches(backends, null);
        var runtimeBackends = matches.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList();

        EmbeddingState? emb = null;
        try { emb = EmbeddingStateProvider?.Invoke(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Warn(LogSource, $"GPU-08: не вдалося отримати стан EMBEDDING ENGINE: {ex.GetType().Name}.");
        }

        EmbeddingGpuLaunchPlan? embeddingPlan = emb?.Model is not null
            ? PlanEmbeddingLaunchCore(BuildEmbeddingPreviewRequest(emb), out _)
            : null;
        var vectorPlan = _execution.Plan(new GpuExecutionRequest { Operation = GpuOperations.VectorSearch });
        var gpu = emb?.Gpu ?? new AiGpuLaunchInfo();

        var embGpuReady = embeddingPlan is { Runnable: true, GpuLayers: > 0, FallbackUsed: false };
        var embStatusKind = embGpuReady
            ? GpuKnowledgeStatuses.GpuReady
            : embeddingPlan?.FallbackUsed == true
                ? GpuKnowledgeStatuses.CpuFallback
                : emb?.Model is null ? GpuKnowledgeStatuses.NotConfigured : GpuKnowledgeStatuses.Cpu;
        var embFallbackCode = embeddingPlan?.FallbackReasonCode
                              ?? (emb?.Model is null ? "NOT_CONFIGURED" : EmbeddingGpuFallbackCodes.None);
        var embFallbackReason = embeddingPlan?.FallbackReason
                                ?? (emb?.Model is null ? "embedding-модель не визначена (див. /embedding status)" : "");
        const string embCpuPath = "CPU backend: llama.cpp --embedding (--pooling mean, --embd-normalize 2, -ngl 0); завжди доступний";
        const string embGpuPath = "GPU backend: той самий llama.cpp з GPU-runtime (ggml-vulkan/ggml-cuda), -ngl N; план GPU-08";

        GpuKnowledgeOperation EmbOp(string operation, string title, string gpuPath) => new()
        {
            Operation = operation,
            Title = title,
            CpuPath = embCpuPath,
            GpuPath = gpuPath,
            PlannedMode = embeddingPlan?.Mode ?? GpuModes.Cpu,
            PlannedBackend = embeddingPlan?.Backend ?? GpuBackends.Cpu,
            PlannedDevice = embeddingPlan?.Device ?? "CPU",
            GpuLayers = embeddingPlan?.GpuLayers ?? 0,
            FallbackReasonCode = embFallbackCode,
            FallbackReason = embFallbackReason,
            ActualMode = gpu.Mode,
            ActualBackend = gpu.Backend,
            GpuAccelerationAvailable = embGpuReady,
            Status = embStatusKind
        };

        var operations = new List<GpuKnowledgeOperation>
        {
            EmbOp(GpuOperations.Embeddings, "Embeddings (векторизація тексту й документів)", embGpuPath),
            EmbOp("KB_INDEXING", "Індексація бази знань і векторизація документів",
                embGpuPath + "; індексація виконується тим самим embedding-рушієм через EmbedAsync (Document)"),
            new GpuKnowledgeOperation
            {
                Operation = GpuOperations.VectorSearch,
                Title = "Векторний пошук (cosine/dot-подібність, RRF)",
                CpuPath = "CPU backend: керований код NOMAD (EmbeddingIndex.Dot, HybridRanker RRF); завжди доступний",
                GpuPath = "GPU-обчислення векторного пошуку не реалізовано: GPU-обробник для VECTOR_SEARCH не зареєстровано",
                PlannedMode = vectorPlan.Runnable ? vectorPlan.EffectiveMode : GpuModes.None,
                PlannedBackend = vectorPlan.SelectedBackend,
                PlannedDevice = vectorPlan.SelectedDevice,
                GpuLayers = 0,
                FallbackReasonCode = vectorPlan.FallbackReasonCode,
                FallbackReason = vectorPlan.FallbackReason,
                ActualMode = GpuModes.Cpu,
                ActualBackend = GpuBackends.Cpu,
                GpuAccelerationAvailable = false,
                Status = GpuKnowledgeStatuses.Cpu
            },
            new GpuKnowledgeOperation
            {
                Operation = "VECTOR_COMPARE",
                Title = "Порівняння векторів (скалярний добуток/косинус)",
                CpuPath = "CPU backend: керований код NOMAD (EmbeddingIndex.Dot, L2-нормалізовані вектори); завжди доступний",
                GpuPath = "GPU-обчислення порівняння векторів не реалізовано: GPU-обробник для VECTOR_SEARCH не зареєстровано",
                PlannedMode = vectorPlan.Runnable ? vectorPlan.EffectiveMode : GpuModes.None,
                PlannedBackend = vectorPlan.SelectedBackend,
                PlannedDevice = vectorPlan.SelectedDevice,
                GpuLayers = 0,
                FallbackReasonCode = vectorPlan.FallbackReasonCode,
                FallbackReason = vectorPlan.FallbackReason,
                ActualMode = GpuModes.Cpu,
                ActualBackend = GpuBackends.Cpu,
                GpuAccelerationAvailable = false,
                Status = GpuKnowledgeStatuses.Cpu
            }
        };

        var report = new GpuKnowledgeReport
        {
            GeneratedAt = _clock().ToString("O", CultureInfo.InvariantCulture),
            HardwareSummary = GpuTexts.Summary(hardware),
            BackendsChecked = true,
            BackendSummary = GpuTexts.BackendSummary(backends),
            RuntimeBackends = runtimeBackends,
            EmbeddingOffloadReady = embGpuReady,
            EmbeddingStatus = emb is null ? GpuKnowledgeStatuses.NotConfigured : emb.Status,
            EmbeddingModel = emb?.Model?.Name ?? "",
            EmbeddingActualMode = gpu.Mode,
            EmbeddingActualBackend = gpu.Backend,
            EmbeddingGpu = gpu,
            EmbeddingPlan = embeddingPlan,
            VectorPlan = vectorPlan,
            Operations = operations,
            Notes = new[]
            {
                "GPU-08: embeddings, індексація бази знань і векторизація документів виконуються embedding-рушієм llama.cpp (--embedding); " +
                "GPU offload (-ngl N) застосовується лише за рішенням GPU ENGINE у режимі CPU-GPU/GPU і за наявності сумісного GPU-runtime llama.cpp.",
                "Векторний пошук і порівняння векторів виконуються на CPU (керований код NOMAD); GPU-обробник для цих операцій не реалізовано (ТЗ §8, §20).",
                "AUTO обирає CPU для embeddings: benchmark-профіль існує лише для LLM (GPU-05/06).",
                "Помилка GPU-запуску embedding-рушія не блокує NOMAD: одноразове повернення на CPU (-ngl 0), FTS5 працює завжди."
            }
        };
        report = report with { Summary = GpuTexts.KnowledgeSummary(report) };
        _log.Info(LogSource, $"GPU-08: оцінка Knowledge & Vector Computing: {report.Summary}.");
        try
        {
            var meta = new Dictionary<string, string>
            {
                ["backendsChecked"] = "true",
                ["runtimes"] = string.Join(",", runtimeBackends),
                ["embeddingStatus"] = report.EmbeddingStatus,
                ["embeddingMode"] = report.EmbeddingActualMode,
                ["embeddingPlanMode"] = embeddingPlan?.Mode ?? "NONE",
                ["embeddingPlanReason"] = embFallbackCode,
                ["embeddingGpuLayers"] = (embeddingPlan?.GpuLayers ?? 0).ToString(CultureInfo.InvariantCulture),
                ["vectorPlanMode"] = vectorPlan.EffectiveMode,
                ["vectorPlanReason"] = vectorPlan.FallbackReasonCode
            };
            _db?.RecordSystemEvent(EventKind, "knowledge", "GPU-08: " + report.Summary, meta);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { /* журнал не має ламати звіт */ }
        return report;
    }

    /// <summary>Зберігає JSON-звіт GPU-08 у &lt;корінь&gt;/GPU/Reports/knowledge-&lt;UTC&gt;.json; повертає відносний шлях або null.</summary>
    public string? SaveKnowledgeReport()
    {
        if (_root is null) return null;
        var report = GetKnowledgeReport();
        var dir = Path.Combine(_root, "GPU", "Reports");
        Directory.CreateDirectory(dir);
        var stamp = _clock().ToUniversalTime().ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        var path = Path.Combine(dir, "knowledge-" + stamp + ".json");
        File.WriteAllText(path, JsonSerializer.Serialize(report, ReportJsonOptions) + Environment.NewLine, new UTF8Encoding(false));
        var relative = Path.GetRelativePath(_root, path).Replace('\\', '/');
        _log.Info(LogSource, $"Звіт Knowledge & Vector Computing збережено: {relative}.");
        try
        {
            _db?.RecordSystemEvent(EventKind, "knowledge", $"Звіт Knowledge & Vector Computing збережено: {relative}",
                new Dictionary<string, string> { ["file"] = relative });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { /* журнал не має ламати команду */ }
        return relative;
    }

    // ==================== GPU-09: Image & Audio Computing ====================

    /// <summary>
    /// GPU-09: оцінка Image &amp; Audio Computing (команда /gpu media): обробка зображень, OCR, аудіо, ASR, відео.
    /// Спирається на факти виявлення й перевірки backend (лише читання даних ОС/API) та на код NOMAD: медіа-рушії
    /// не підключено, медіа-можливості ADVANCED-01E — PLANNED. Обчислень не виконує, процесів не запускає,
    /// конфігурацію не змінює; вердикт — NOT_IMPLEMENTED (заплановане не вважається реалізованим).
    /// </summary>
    public GpuMediaReport GetMediaReport()
    {
        var hardware = GetReport();
        var backends = GetBackends();
        var runtimes = RuntimeMatches(backends, null).Keys.ToList();
        var report = GpuMediaAssessor.Assess(hardware, backends, runtimes, _clock);
        var summary = GpuTexts.MediaSummary(report);
        _log.Info(LogSource, $"GPU-09: оцінка Image & Audio Computing: {summary}.");
        try
        {
            var meta = new Dictionary<string, string>
            {
                ["backendsChecked"] = report.BackendsChecked ? "true" : "false",
                ["runtimes"] = string.Join(",", report.RuntimeBackends),
                ["operations"] = report.Operations.Count.ToString(CultureInfo.InvariantCulture),
                ["implemented"] = report.Operations.Count(o => o.GpuAccelerationAvailable).ToString(CultureInfo.InvariantCulture),
                ["verdicts"] = string.Join(",", report.Operations.Select(o => o.Verdict).Distinct(StringComparer.Ordinal))
            };
            _db?.RecordSystemEvent(EventKind, "media", "GPU-09: " + summary, meta);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { /* журнал не має ламати оцінку */ }
        return report;
    }

    /// <summary>Зберігає JSON-звіт GPU-09 у &lt;корінь&gt;/GPU/Reports/media-&lt;UTC&gt;.json; повертає відносний шлях або null.</summary>
    public string? SaveMediaReport()
    {
        if (_root is null) return null;
        var report = GetMediaReport();
        var dir = Path.Combine(_root, "GPU", "Reports");
        Directory.CreateDirectory(dir);
        var stamp = _clock().ToUniversalTime().ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        var path = Path.Combine(dir, "media-" + stamp + ".json");
        File.WriteAllText(path, JsonSerializer.Serialize(report, ReportJsonOptions) + Environment.NewLine, new UTF8Encoding(false));
        var relative = Path.GetRelativePath(_root, path).Replace('\\', '/');
        _log.Info(LogSource, $"Звіт Image & Audio Computing збережено: {relative}.");
        try
        {
            _db?.RecordSystemEvent(EventKind, "media", $"Звіт Image & Audio Computing збережено: {relative}",
                new Dictionary<string, string> { ["file"] = relative });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { /* журнал не має ламати команду */ }
        return relative;
    }

    private string BuildMediaSummary(GpuBackendDiscoveryReport? backends)
    {
        var body = "медіа-рушії не підключено, GPU-прискорення зображень/OCR/аудіо/ASR/відео не реалізовано " +
                   $"({GpuMediaCatalog.All.Count.ToString(CultureInfo.InvariantCulture)} операцій NOT_IMPLEMENTED; GPU-обробники не зареєстровано)";
        if (backends is null)
            return $"Image & Audio Computing (GPU-09): {body}; перевірка backend ще не виконувалася (див. /gpu media).";
        return $"Image & Audio Computing (GPU-09): {body}; CPU-only без медіа-операцій (/gpu media).";
    }

    // ==================== GPU-04: LLM GPU Offloading ====================

    /// <summary>
    /// GPU-04: план запуску LLM для LLM Engine (ТЗ §11.2). Повертає backend, пристрій, gpuLayers, KV-cache,
    /// runtime, фактичний режим, причину fallback і діагностику. Не запускає процесів і не змінює конфігурацію.
    /// GPU-06: для режиму AUTO рішення ухвалює адаптивний планувальник (профіль benchmark + пам'ять конкретної моделі).
    /// </summary>
    public LlmGpuLaunchPlan PlanLlmLaunch(LlmGpuOffloadRequest request)
    {
        request ??= new LlmGpuOffloadRequest();
        var plan = PlanLlmLaunchCore(request, out var decision);
        var desc = $"LLM «{request.ModelName}»: режим {plan.Mode} (запит {plan.RequestedMode}); backend {plan.Backend}; " +
                   $"пристрій {plan.Device}; gpuLayers {plan.GpuLayers}" +
                   (plan.TotalLayers is int t ? $"/{t}" : "") + $"; kvCache {plan.KvCacheType}" +
                   (plan.FallbackUsed ? $"; fallback {plan.FallbackReasonCode}: {plan.FallbackReason}" : "");
        _log.Info(LogSource, "GPU-04: " + desc + ".");
        if (decision.Adaptive)
        {
            lock (_lock) _lastSchedulerDecision = decision;
            _log.Info(LogSource, "GPU-06: " + decision.Summary + ".");
            try
            {
                var meta = new Dictionary<string, string>
                {
                    ["requestedMode"] = decision.RequestedMode,
                    ["selectedMode"] = decision.SelectedMode,
                    ["reasonCode"] = decision.ReasonCode,
                    ["profileKey"] = decision.ProfileKey.Length > 16 ? decision.ProfileKey[..16] : decision.ProfileKey,
                    ["modelId"] = request.ModelId,
                    ["planMode"] = plan.Mode,
                    ["backend"] = plan.Backend,
                    ["gpuLayers"] = plan.GpuLayers.ToString(CultureInfo.InvariantCulture),
                    ["fallback"] = plan.FallbackUsed ? "true" : "false",
                    ["fallbackCode"] = plan.FallbackReasonCode
                };
                if (decision.GainPercent is double gain) meta["gainPercent"] = gain.ToString("0.0", CultureInfo.InvariantCulture);
                _db?.RecordSystemEvent(EventKind, "scheduler", "GPU-06: " + decision.Summary, meta);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { /* журнал не має ламати планування */ }
        }
        try
        {
            if (plan.RequestedMode != GpuModes.Cpu)
            {
                var meta = new Dictionary<string, string>
                {
                    ["operation"] = plan.LaunchParameters.TryGetValue("operation", out var op) ? op : GpuOperations.LlmInference,
                    ["modelId"] = request.ModelId,
                    ["requestedMode"] = plan.RequestedMode,
                    ["mode"] = plan.Mode,
                    ["backend"] = plan.Backend,
                    ["device"] = plan.Device,
                    ["gpuLayers"] = plan.GpuLayers.ToString(CultureInfo.InvariantCulture),
                    ["kvCacheType"] = plan.KvCacheType,
                    ["fallback"] = plan.FallbackUsed ? "true" : "false",
                    ["reasonCode"] = plan.FallbackReasonCode,
                    ["runnable"] = plan.Runnable ? "true" : "false"
                };
                if (decision.Adaptive) meta["scheduler"] = decision.ReasonCode;
                _db?.RecordSystemEvent(EventKind, "llm-offload", "GPU-04: " + desc, meta);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { /* журнал не має ламати планування */ }
        return plan;
    }

    private LlmGpuLaunchPlan PlanLlmLaunchCore(LlmGpuOffloadRequest request, out GpuSchedulerDecision decision)
    {
        var requestedMode = GpuExecutionPlanner.NormalizeMode(request.RequestedMode)
                            ?? GpuExecutionPlanner.NormalizeMode(_config.GpuEngine.Mode) ?? GpuModes.Cpu;
        // Перевірка backend потрібна лише для GPU-режимів (CPU та вимкнений GPU ENGINE не викликають перевірку).
        GpuBackendDiscoveryReport? backends = null;
        if (requestedMode is GpuModes.CpuGpu or GpuModes.Gpu or GpuModes.Auto && _config.GpuEngine.Enabled)
            backends = GetBackends();
        var matches = RuntimeMatches(backends, request.RuntimePath);
        GpuSchedulerDecision? scheduler = null;
        if (requestedMode == GpuModes.Auto)
        {
            scheduler = request.ForceCpu
                ? new GpuSchedulerDecision
                {
                    RequestedMode = GpuModes.Auto, SelectedMode = GpuModes.Cpu,
                    ReasonCode = LlmGpuFallbackCodes.GpuExecutionFailed,
                    Reason = string.IsNullOrWhiteSpace(request.FailureReason)
                        ? "GPU-запуск не вдався; обрано CPU."
                        : $"GPU-запуск не вдався: {request.FailureReason}; обрано CPU."
                }
                : DecideAutoMode(request);
        }
        decision = scheduler ?? GpuScheduler.Explicit(requestedMode);
        return GpuLlmOffloadPlanner.Plan(request, BuildPolicy(), backends, matches, _clock, scheduler);
    }

    private IReadOnlyDictionary<string, GpuLlmRuntimeMatch> RuntimeMatches(GpuBackendDiscoveryReport? backends,
        string? preferredRuntimeExe)
    {
        var result = new Dictionary<string, GpuLlmRuntimeMatch>(StringComparer.OrdinalIgnoreCase);
        if (backends is null) return result;
        foreach (var b in backends.Backends)
        {
            if (string.Equals(b.Backend, GpuBackends.Cpu, StringComparison.OrdinalIgnoreCase)) continue;
            var match = GpuLlmRuntimeLocator.FindForBackend(b.Backend, preferredRuntimeExe, _root);
            if (match is not null) result[match.Backend] = match;
        }
        return result;
    }

    private string BuildLlmOffloadSummary(GpuBackendDiscoveryReport? backends, string? preferredRuntimeExe, out bool runtimeReady)
    {
        runtimeReady = false;
        if (backends is null)
            return "LLM GPU offload: перевірка backend ще не виконувалася (див. /gpu backends); запуск LLM — CPU-only.";
        bool StatusOk(string s) => s is GpuSupportStatuses.Supported or GpuSupportStatuses.Partial ||
            (s == GpuSupportStatuses.Experimental && _config.GpuEngine.AllowExperimental);
        var gpuBackends = backends.Backends.Where(b =>
            !string.Equals(b.Backend, GpuBackends.Cpu, StringComparison.OrdinalIgnoreCase)).ToList();
        var matches = RuntimeMatches(new GpuBackendDiscoveryReport { Backends = gpuBackends }, preferredRuntimeExe);
        var usable = gpuBackends.Where(b =>
            (StatusOk(b.SupportStatus) && StatusOk(backends.Matrix.Entries
                .FirstOrDefault(e => e.Backend == b.Backend && e.Operation == GpuOperations.LlmInference)?.Status ?? "")) ||
            (b.ApiStatus == GpuApiStatuses.Available &&
             (b.SupportStatus != GpuSupportStatuses.Experimental || _config.GpuEngine.AllowExperimental))).ToList();
        if (usable.Count == 0)
            return "LLM GPU offload: жоден GPU backend не підтримує LLM_INFERENCE (див. /gpu backends); запуск LLM — CPU-only.";
        var ready = usable.Where(b => matches.ContainsKey(b.Backend)).ToList();
        if (ready.Count == 0)
            return $"LLM GPU offload: GPU backend {string.Join("/", usable.Select(b => b.Backend))} доступний, але сумісний " +
                   "GPU-runtime llama.cpp не знайдено (очікується llama-server і бібліотека ggml-<backend> у теці runtime, " +
                   "напр. engines/llama.cpp/<gpu-build>); запуск LLM — CPU-only.";
        runtimeReady = true;
        var lines = ready.Select(b => $"{b.Backend}: runtime {matches[b.Backend].RuntimeExe} ({matches[b.Backend].Library})");
        return "LLM GPU offload готовий (за умови gpuEngine.enabled=true і режиму CPU-GPU/GPU): " + string.Join("; ", lines) + ".";
    }

    // ==================== GPU-03: єдиний інтерфейс виконання та режими ====================

    private GpuExecutionPolicy BuildPolicy() => new()
    {
        Enabled = _config.GpuEngine.Enabled,
        ConfiguredMode = _config.GpuEngine.Mode,
        SessionMode = null,
        PreferredBackend = _config.GpuEngine.PreferredBackend,
        PreferredDevice = _config.GpuEngine.PreferredDevice,
        CpuFallback = _config.GpuEngine.CpuFallback,
        AllowExperimental = _config.GpuEngine.AllowExperimental,
        GpuLayers = _config.GpuEngine.GpuLayers,
        KvCacheType = _config.GpuEngine.KvCacheType
    };

    /// <summary>План виконання операції (режим, backend, пристрій, параметри запуску, причина fallback) без виконання.</summary>
    public GpuExecutionPlan PlanExecution(GpuExecutionRequest? request = null) => _execution.Plan(request);

    /// <summary>Виконує операцію через єдиний інтерфейс GPU ENGINE (план → обробник → fallback → результат).</summary>
    public GpuExecutionResult Execute(GpuExecutionRequest? request = null, IGpuExecutionHandler? cpuHandler = null)
        => _execution.Execute(request, cpuHandler);

    /// <summary>Реєструє обробник backend (GPU-обробники з'являться на етапах GPU-04+).</summary>
    public void RegisterHandler(IGpuExecutionHandler handler) => _execution.RegisterHandler(handler);

    /// <summary>Зареєстровані обробники виконання (backend).</summary>
    public IReadOnlyList<string> RegisteredHandlers => _execution.RegisteredBackends;

    /// <summary>
    /// Явна зміна режиму обчислення власником (/gpu mode ...): оновлює режим у пам'яті та зберігає його
    /// в config/nomad.local.json (gpuEngine.mode). Інші параметри не змінюються; gpuEngine.enabled не вмикається.
    /// </summary>
    public GpuModeChangeResult SetMode(string? mode)
    {
        var normalized = GpuExecutionPlanner.NormalizeMode(mode);
        if (normalized is null)
            return new GpuModeChangeResult
            {
                Ok = false,
                Mode = mode ?? "",
                Error = $"невідомий режим '{mode}'; дозволено CPU, CPU-GPU, GPU, AUTO."
            };

        lock (_lock)
        {
            var previous = GpuExecutionPlanner.NormalizeMode(_config.GpuEngine.Mode) ?? _config.GpuEngine.Mode;
            _config.GpuEngine.Mode = normalized;

            var persisted = false;
            string? path = null;
            string? persistError = null;
            if (_root is not null)
            {
                var localPath = Path.Combine(_root, "config", "nomad.local.json");
                try
                {
                    NomadConfigLoader.SaveGpuEngineMode(localPath, normalized);
                    persisted = true;
                    path = "config/nomad.local.json";
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException)
                {
                    persistError = ex.GetType().Name + ": " + ex.Message;
                }
            }
            else
            {
                persistError = "корінь NOMAD невідомий — режим діє лише в межах поточного процесу.";
            }

            _log.Info(LogSource, $"Режим GPU ENGINE змінено власником: {previous} → {normalized}; збережено: " +
                (persisted ? path : "ні (" + persistError + ")") + ".");
            RecordModeEvent(previous, normalized, persisted);
            var plan = _execution.Plan(new GpuExecutionRequest());
            return new GpuModeChangeResult
            {
                Ok = true, PreviousMode = previous, Mode = normalized, Persisted = persisted,
                PersistPath = path, PersistError = persistError, Plan = plan
            };
        }
    }

    private void RecordModeEvent(string previous, string mode, bool persisted)
    {
        if (_db is null) return;
        try
        {
            var plan = _execution.Plan(new GpuExecutionRequest());
            _db.RecordSystemEvent(EventKind, "gpu-engine", $"Режим GPU ENGINE змінено: {previous} → {mode}",
                new Dictionary<string, string>
                {
                    ["previous"] = previous,
                    ["mode"] = mode,
                    ["persisted"] = persisted ? "true" : "false",
                    ["effectiveMode"] = plan.Runnable ? plan.EffectiveMode : GpuModes.None,
                    ["reason"] = plan.FallbackReasonCode
                });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { /* журнал не має ламати зміну режиму */ }
    }

    /// <summary>
    /// Зберігає JSON-звіт про обладнання в &lt;корінь&gt;/GPU/Reports/hardware-&lt;UTC&gt;.json.
    /// Повертає відносний шлях від кореня або null, якщо корінь невідомий.
    /// </summary>
    public string? SaveReport()
    {
        if (_root is null) return null;
        var report = GetReport();
        var dir = Path.Combine(_root, "GPU", "Reports");
        Directory.CreateDirectory(dir);
        var stamp = _clock().ToUniversalTime().ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        var path = Path.Combine(dir, "hardware-" + stamp + ".json");
        var json = JsonSerializer.Serialize(report, ReportJsonOptions);
        File.WriteAllText(path, json + Environment.NewLine, new UTF8Encoding(false));
        var relative = Path.GetRelativePath(_root, path).Replace('\\', '/');
        _log.Info(LogSource, $"Звіт про обладнання збережено: {relative}.");
        try
        {
            _db?.RecordSystemEvent(EventKind, "gpu-engine", $"Звіт про обладнання збережено: {relative}",
                new Dictionary<string, string> { ["file"] = relative });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { /* журнал не має ламати команду */ }
        return relative;
    }

    /// <summary>Локальна матриця сумісності зберігається в &lt;корінь&gt;/GPU/Cache/compatibility-matrix.json.</summary>
    private void SaveMatrixCache(GpuBackendDiscoveryReport report)
    {
        if (_root is null || report.Backends.Count == 0) return;
        try
        {
            var dir = Path.Combine(_root, "GPU", "Cache");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "compatibility-matrix.json");
            File.WriteAllText(path, JsonSerializer.Serialize(report, ReportJsonOptions) + Environment.NewLine, new UTF8Encoding(false));
            _log.Info(LogSource, "Матрицю сумісності збережено: GPU/Cache/compatibility-matrix.json.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _log.Warn(LogSource, $"Не вдалося зберегти матрицю сумісності: {ex.GetType().Name}. NOMAD продовжує роботу у CPU-only режимі.");
        }
    }

    private void RecordBackendEvent(GpuBackendDiscoveryReport report, string summary)
    {
        if (_db is null) return;
        try
        {
            var meta = new Dictionary<string, string>
            {
                ["selected"] = report.SelectedBackend,
                ["preferred"] = report.PreferredBackend,
                ["acceleration"] = report.AccelerationStatus,
                ["operations"] = report.Matrix.Entries.Count.ToString(CultureInfo.InvariantCulture)
            };
            for (var i = 0; i < report.Backends.Count && i < 8; i++)
                meta["backend" + (i + 1)] = report.Backends[i].Backend + "=" + report.Backends[i].SupportStatus;
            _db.RecordSystemEvent(EventKind, "gpu-engine", $"Перевірка backend: {summary}; вибрано {report.SelectedBackend}", meta);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { /* журнал не має ламати перевірку backend */ }
    }

    private void RecordEvent(GpuHardwareReport report, string summary)
    {
        if (_db is null) return;
        try
        {
            var meta = new Dictionary<string, string>
            {
                ["status"] = report.DetectionStatus,
                ["devices"] = report.Devices.Count.ToString(CultureInfo.InvariantCulture),
                ["acceleration"] = report.AccelerationStatus,
                ["source"] = report.Source
            };
            for (var i = 0; i < report.Devices.Count && i < 8; i++)
            {
                var d = report.Devices[i];
                meta["device" + (i + 1)] = $"{d.Name} | {d.PciId} | {d.Type} | {d.DriverVersion}";
            }
            _db.RecordSystemEvent(EventKind, "gpu-engine", $"Виявлення GPU: {summary}", meta);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { /* журнал не має ламати виявлення */ }
    }
}
