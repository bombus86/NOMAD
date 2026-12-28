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
public sealed class GpuModule : ILlmGpuOffloadPlanner, IEmbeddingGpuPlanner, IGpuResidencyCoordinator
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
    private readonly Func<ResourceSnapshot?>? _resourcesSnapshot;
    private readonly GpuMemoryResidency _residency;
    private readonly GpuWorkloadManager _workloads;
    private readonly object _lock = new();
    private GpuHardwareReport? _report;
    private GpuBackendDiscoveryReport? _backendsReport;
    private GpuSchedulerDecision? _lastSchedulerDecision;
    private EmbeddingGpuLaunchPlan? _lastEmbeddingPlan;
    private GpuPairedComparisonReport? _lastPaired;
    private string? _lastPairedReportFile;
    private string? _lastWave1ReportFile;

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
        _resourcesSnapshot = resourcesOverride;
        _residency = new GpuMemoryResidency(BuildResidencyEnvironment, _clock);
        _workloads = new GpuWorkloadManager(_residency, _clock);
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
        var legacy = new GpuEngineStatus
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
        // Wave 1: стан режиму виконання обчислюється ПІСЛЯ legacy-полів, щоб не впливати на їхні значення
        // (напр., AccelerationImplemented до першого планування).
        var wave = GetExecutionModeState();
        var tasks = BuildTaskStates(wave);
        return legacy with
        {
            ExecutionMode = wave.RequestedMode,
            SelectionSource = wave.SelectionSource,
            ExecutionModeReasonCode = wave.ReasonCode,
            ExecutionModeReason = wave.Reason,
            TaskStates = tasks
        };
    }

    // ==================== Wave 1: HYBRID COMPUTE ENGINE & EXECUTION MODES ====================

    /// <summary>Wave 1: середовище бюджету пам'яті для GpuMemoryResidency (підтверджений VRAM крос-API звіркою + фактична RAM).</summary>
    private GpuResidencyEnvironment BuildResidencyEnvironment()
    {
        var devices = new List<GpuResidencyDeviceBudget>();
        try
        {
            var hardware = GetReport();
            var backends = _backendsReport;
            foreach (var dev in hardware.Devices)
            {
                var apiMemory = backends?.Backends
                    .Where(b => !string.Equals(b.Backend, GpuBackends.Cpu, StringComparison.OrdinalIgnoreCase))
                    .SelectMany(b => b.Devices)
                    .Where(d => d.MemoryBytes is > 0 && !string.IsNullOrWhiteSpace(d.Name) &&
                                string.Equals(d.Name.Trim(), dev.Name.Trim(), StringComparison.OrdinalIgnoreCase))
                    .Select(d => d.MemoryBytes!.Value)
                    .ToArray() ?? Array.Empty<ulong>();
                ulong? confirmed = apiMemory.Length > 0 ? apiMemory.Min() : null;
                var total = confirmed ?? dev.ReportedMemoryBytes;
                var reserve = total is ulong t && t > 0 ? Math.Max(64UL * 1024 * 1024, t / 10) : 0;
                devices.Add(new GpuResidencyDeviceBudget
                {
                    Name = dev.Name, TotalBytes = total, ReserveBytes = reserve,
                    Source = confirmed is not null ? "api-corroborated" : dev.MemoryStatus == "REPORTED" ? "reported" : "unknown",
                    IsGpu = true
                });
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { /* бюджет не має ламати роботу */ }

        double totalRam = 0, availableRam = 0, footprint = 0;
        try
        {
            var snapshot = _resourcesSnapshot?.Invoke();
            if (snapshot is not null)
            {
                totalRam = snapshot.TotalRamGb;
                availableRam = snapshot.AvailableRamGb;
                footprint = snapshot.ModelsFootprintGb;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { /* RAM не має ламати роботу */ }
        return new GpuResidencyEnvironment
        {
            Devices = devices, TotalRamGb = totalRam, AvailableRamGb = availableRam, ModelsFootprintGb = footprint,
            EvaluatedAt = _clock().ToString("O", CultureInfo.InvariantCulture)
        };
    }

    /// <summary>
    /// Wave 1: стан режиму виконання. Явний вибір власника (gpuEngine.executionMode + selectionSource=USER_SELECTED)
    /// не перезаписується автовизначенням. Стан AUTO_DETECT: сумісний GPU + підтримуваний обчислювальний сценарій →
    /// AUTO; GPU відсутній, GPU ENGINE вимкнено або немає сценарію → BASIC (гарантований CPU-only).
    /// </summary>
    public GpuExecutionModeState GetExecutionModeState()
    {
        var now = _clock().ToString("O", CultureInfo.InvariantCulture);
        var configured = GpuExecutionModes.Normalize(_config.GpuEngine.ExecutionMode);
        var legacy = GpuExecutionPlanner.NormalizeMode(_config.GpuEngine.Mode) ?? GpuModes.Cpu;
        var hardware = GetReport();

        if (configured is not null)
        {
            var (compat, scenario, _) = EvaluateGpuCapability(hardware, _config.GpuEngine.Enabled ? GetBackends() : _backendsReport);
            return new GpuExecutionModeState
            {
                SelectionSource = GpuSelectionSources.UserSelected, RequestedMode = configured, EffectiveMode = configured,
                ReasonCode = GpuWave1Codes.UserSelected,
                Reason = $"режим {configured} явно вибраний власником (gpuEngine.executionMode, selectionSource=USER_SELECTED); автоперемикання не виконується.",
                AutoDetected = false, GpuCompatible = compat, SupportedScenario = scenario, LegacyMode = legacy, EvaluatedAt = now
            };
        }

        if (hardware.Devices.Count == 0)
            return AutoDetectState(GpuExecutionModes.Basic, GpuWave1Codes.AutoDetectNoGpu,
                "GPU не виявлено — обрано BASIC (гарантований CPU-only).", false, false, legacy, now);
        if (!_config.GpuEngine.Enabled)
            return AutoDetectState(GpuExecutionModes.Basic, GpuWave1Codes.AutoDetectDisabled,
                "gpuEngine.enabled=false — підтримуваний обчислювальний GPU-сценарій неактивний; обрано BASIC (CPU-only).", false, false, legacy, now);

        var backends = GetBackends();
        var (compatible, supported, detail) = EvaluateGpuCapability(hardware, backends);
        if (!compatible || !supported)
            return AutoDetectState(GpuExecutionModes.Basic, GpuWave1Codes.AutoDetectNoScenario,
                "сумісний GPU є, але підтримуваного обчислювального сценарію немає (" + detail + "); обрано BASIC (CPU-only).",
                compatible, supported, legacy, now);
        return AutoDetectState(GpuExecutionModes.Auto, GpuWave1Codes.AutoDetectGpuAvailable,
            "виявлено сумісний GPU і підтримуваний обчислювальний сценарій (" + detail + "); обрано AUTO (CPU-GPU Hybrid).",
            true, true, legacy, now);
    }

    private static GpuExecutionModeState AutoDetectState(string mode, string code, string reason, bool compatible, bool scenario,
        string legacy, string now) => new()
    {
        SelectionSource = GpuSelectionSources.AutoDetect, RequestedMode = mode, EffectiveMode = mode,
        ReasonCode = code, Reason = reason, AutoDetected = true, GpuCompatible = compatible,
        SupportedScenario = scenario, LegacyMode = legacy, EvaluatedAt = now
    };

    /// <summary>Сумісний GPU (API AVAILABLE) і підтримуваний обчислювальний сценарій (сумісний GPU-runtime llama.cpp).</summary>
    private (bool Compatible, bool Supported, string Detail) EvaluateGpuCapability(GpuHardwareReport hardware, GpuBackendDiscoveryReport? backends)
    {
        if (hardware.Devices.Count == 0) return (false, false, "GPU не виявлено");
        if (backends is null || backends.Backends.Count == 0) return (false, false, "перевірка backend недоступна");
        var usable = backends.Backends.Where(b =>
            !string.Equals(b.Backend, GpuBackends.Cpu, StringComparison.OrdinalIgnoreCase) &&
            b.ApiStatus == GpuApiStatuses.Available &&
            (b.SupportStatus != GpuSupportStatuses.Experimental || _config.GpuEngine.AllowExperimental)).ToList();
        if (usable.Count == 0) return (false, false, "жоден GPU backend не має доступного API");
        var matches = RuntimeMatches(backends, null);
        var ready = usable.Where(b => matches.ContainsKey(b.Backend)).ToList();
        if (ready.Count == 0)
            return (true, false, "API доступний (" + string.Join("/", usable.Select(b => b.Backend)) + "), але сумісний GPU-runtime llama.cpp не знайдено");
        return (true, true, string.Join("; ", ready.Select(b => $"{b.Backend}: {Path.GetFileName(matches[b.Backend].RuntimeExe)} ({matches[b.Backend].Library})")));
    }

    /// <summary>
    /// Wave 1: явний вибір режиму BASIC / AUTO / MANUAL (команда /gpu mode basic|auto|manual, WEB).
    /// Зберігається в локальному overlay config/nomad.local.json (gpuEngine.executionMode, selectionSource=USER_SELECTED,
    /// сумісний gpuEngine.mode); базовий config/nomad.json не змінюється. Автоперемикання після вибору не відбувається.
    /// </summary>
    public GpuExecutionModeChangeResult SetExecutionMode(string? mode)
    {
        var normalized = GpuExecutionModes.Normalize(mode);
        if (normalized is null)
            return new GpuExecutionModeChangeResult
            {
                Ok = false, Mode = mode ?? "",
                Error = $"невідомий режим '{mode}'; дозволено BASIC, AUTO, MANUAL."
            };

        lock (_lock)
        {
            var previous = GetExecutionModeState().RequestedMode;
            var previousLegacy = GpuExecutionPlanner.NormalizeMode(_config.GpuEngine.Mode) ?? _config.GpuEngine.Mode;
            _config.GpuEngine.ExecutionMode = normalized;
            _config.GpuEngine.SelectionSource = GpuSelectionSources.UserSelected;
            _config.GpuEngine.Mode = normalized switch { GpuExecutionModes.Basic => GpuModes.Cpu, GpuExecutionModes.Manual => GpuModes.Gpu, _ => GpuModes.Auto };

            var persisted = false;
            string? path = null;
            string? persistError = null;
            if (_root is not null)
            {
                var localPath = Path.Combine(_root, "config", "nomad.local.json");
                try
                {
                    NomadConfigLoader.SaveGpuExecutionMode(localPath, normalized);
                    persisted = true;
                    path = "config/nomad.local.json";
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    persistError = ex.GetType().Name + ": " + ex.Message;
                }
            }
            else
            {
                persistError = "корінь NOMAD невідомий — режим діє лише в межах поточного процесу.";
            }

            _workloads.ClearTaskStates();
            var state = GetExecutionModeState();
            _log.Info(LogSource, $"Wave 1: режим виконання змінено власником: {previous} → {normalized} (selectionSource=USER_SELECTED); збережено: " +
                (persisted ? path : "ні (" + persistError + ")") + ".");
            RecordWave1Decision("MODE", "MODE_CHANGE", "", normalized, state.EffectiveMode, "CPU", GpuBackends.Cpu,
                GpuWave1Codes.UserSelected, state.Reason, "COMPLETED", 0, GpuSelectionSources.UserSelected);
            RecordWave1Event("Режим виконання Wave 1 змінено: " + previous + " → " + normalized, new Dictionary<string, string>
            {
                ["previous"] = previous, ["mode"] = normalized, ["selectionSource"] = GpuSelectionSources.UserSelected,
                ["persisted"] = persisted ? "true" : "false", ["reasonCode"] = state.ReasonCode
            });
            // Сумісна подія legacy-режиму (gpuEngine.mode) для наявних інструментів журналу.
            try
            {
                _db?.RecordSystemEvent(EventKind, "gpu-engine", $"Режим GPU ENGINE змінено: {previousLegacy} → {_config.GpuEngine.Mode}",
                    new Dictionary<string, string>
                    {
                        ["previous"] = previousLegacy, ["mode"] = _config.GpuEngine.Mode,
                        ["wave1Mode"] = normalized, ["selectionSource"] = GpuSelectionSources.UserSelected,
                        ["persisted"] = persisted ? "true" : "false"
                    });
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { /* журнал не має ламати зміну режиму */ }
            return new GpuExecutionModeChangeResult
            {
                Ok = true, PreviousMode = previous, Mode = normalized, SelectionSource = GpuSelectionSources.UserSelected,
                Persisted = persisted, PersistPath = path, PersistError = persistError, State = state
            };
        }
    }

    /// <summary>Wave 1: звіт /gpu devices — GPU, backend/API, підтверджений VRAM, зайняте/вільне NOMAD, сумісний runtime.</summary>
    public GpuDevicesReport GetDevicesReport()
    {
        var hardware = GetReport();
        var backends = GetBackends();
        var matches = RuntimeMatches(backends, null);
        var residency = _residency.Snapshot();
        var gpuModels = residency.Models.Where(m => m.GpuLayers > 0).ToList();
        var usedByDevice = new Dictionary<int, ulong>();
        foreach (var m in gpuModels)
        {
            var idx = -1;
            for (var i = 0; i < hardware.Devices.Count; i++)
            {
                var name = hardware.Devices[i].Name;
                if (!string.IsNullOrWhiteSpace(name) &&
                    (string.Equals(m.Device, name, StringComparison.OrdinalIgnoreCase) ||
                     name.Contains(m.Device, StringComparison.OrdinalIgnoreCase) ||
                     m.Device.Contains(name, StringComparison.OrdinalIgnoreCase)))
                { idx = i; break; }
            }
            if (idx < 0 && hardware.Devices.Count > 0) idx = 0;
            if (idx >= 0) usedByDevice[idx] = usedByDevice.TryGetValue(idx, out var u) ? u + m.TotalBytes : m.TotalBytes;
        }

        var devices = new List<GpuDeviceSummary>();
        for (var i = 0; i < hardware.Devices.Count; i++)
        {
            var d = hardware.Devices[i];
            var apiDevices = backends.Backends
                .Where(b => !string.Equals(b.Backend, GpuBackends.Cpu, StringComparison.OrdinalIgnoreCase))
                .SelectMany(b => b.Devices)
                .Where(x => !string.IsNullOrWhiteSpace(x.Name) && string.Equals(x.Name.Trim(), d.Name.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToList();
            var memoryValues = apiDevices.Where(x => x.MemoryBytes is > 0).Select(x => x.MemoryBytes!.Value).ToArray();
            ulong? confirmed = memoryValues.Length > 0 ? memoryValues.Min() : null;
            var total = confirmed ?? d.ReportedMemoryBytes;
            var reserve = total is ulong t && t > 0 ? Math.Max(64UL * 1024 * 1024, t / 10) : 0;
            ulong? budget = total is ulong tv && tv > 0 ? (tv > reserve ? tv - reserve : 0) : null;
            var used = usedByDevice.TryGetValue(i, out var u) ? u : 0;
            ulong? free = budget is ulong b ? (b > used ? b - used : 0) : null;
            var backend = backends.Backends.FirstOrDefault(x =>
                              !string.Equals(x.Backend, GpuBackends.Cpu, StringComparison.OrdinalIgnoreCase) &&
                              x.Devices.Any(dd => string.Equals(dd.Name?.Trim(), d.Name.Trim(), StringComparison.OrdinalIgnoreCase)))
                          ?? backends.Backends.FirstOrDefault(x =>
                              !string.Equals(x.Backend, GpuBackends.Cpu, StringComparison.OrdinalIgnoreCase) && x.ApiStatus == GpuApiStatuses.Available);
            devices.Add(new GpuDeviceSummary
            {
                Index = d.Index, Name = d.Name, Vendor = d.Vendor, Type = d.Type, DriverVersion = d.DriverVersion, PciId = d.PciId,
                VramReportedBytes = d.ReportedMemoryBytes, VramConfirmedBytes = confirmed,
                VramSource = confirmed is not null ? "api-corroborated" : d.MemoryStatus == "REPORTED" ? "reported" : "unknown",
                VramUsedByNomadBytes = used, VramFreeForNomadBytes = free,
                Backend = backend?.Backend ?? "", ApiStatus = backend?.ApiStatus ?? "", SupportStatus = backend?.SupportStatus ?? "",
                Runtime = backend is not null && matches.TryGetValue(backend.Backend, out var match) ? match.RuntimeExe : "",
                Notes = string.IsNullOrWhiteSpace(d.Note) ? Array.Empty<string>() : new[] { d.Note! }
            });
        }
        return new GpuDevicesReport
        {
            GeneratedAt = _clock().ToString("O", CultureInfo.InvariantCulture),
            HardwareSummary = GpuTexts.Summary(hardware),
            BackendSummary = GpuTexts.BackendSummary(backends),
            Devices = devices,
            RuntimeBackends = matches.Keys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase).ToList(),
            Notes = new[]
            {
                "VRAM: заявлений драйвером/ОС обсяг і підтверджений крос-API звіркою (найменше відоме значення); бюджет NOMAD = підтверджений VRAM мінус резерв max(64 МБ, 10%).",
                "Вільне для NOMAD = бюджет мінус повний слід резидентної пам'яті (weights + runtime/batch/KV overhead); не є загальним вільним VRAM системи."
            }
        };
    }

    /// <summary>Wave 1: звіт /gpu workloads — активні задачі, журнал рішень, стани типів задач, реєстр операцій.</summary>
    public GpuWorkloadsReport GetWorkloadsReport() => _workloads.GetReport(GetExecutionModeState());

    /// <summary>Wave 1: звіт /gpu memory — резидентні моделі, повний слід, бюджет, пікові RAM/VRAM, події вивантаження.</summary>
    public GpuResidencySnapshot GetMemoryReport() => _residency.Snapshot();

    /// <summary>Wave 1: GPU Opportunity Detection усередині AUTO (embeddings/контракти; наявність GPU не є доказом прискорення).</summary>
    public GpuOpportunityReport GetOpportunityReport() => BuildOpportunityReport(GetExecutionModeState());

    /// <summary>
    /// Wave 1: якщо GPU API не повідомив VRAM пристрою (типово Vulkan), для планування Wave 1 використовується
    /// заявлений драйвером/ОС обсяг із виявлення обладнання (точна назва адаптера) — з явною позначкою в Note.
    /// Крос-API звірка GPU-06 зберігається: справжнє значення API має пріоритет; заявлене драйвером не вважається
    /// підтвердженим крос-API.
    /// </summary>
    private GpuBackendDiscoveryReport BackendsWithHardwareMemory(GpuBackendDiscoveryReport backends, GpuHardwareReport hardware)
    {
        if (hardware.Devices.Count == 0) return backends;
        var changed = false;
        var updated = new List<GpuBackendInfo>();
        foreach (var b in backends.Backends)
        {
            if (string.Equals(b.Backend, GpuBackends.Cpu, StringComparison.OrdinalIgnoreCase) || b.ApiStatus != GpuApiStatuses.Available)
            {
                updated.Add(b);
                continue;
            }
            var devices = new List<GpuApiDevice>();
            var backendChanged = false;
            foreach (var d in b.Devices)
            {
                if (d.MemoryBytes is > 0)
                {
                    devices.Add(d);
                    continue;
                }
                var hw = hardware.Devices.FirstOrDefault(h =>
                    !string.IsNullOrWhiteSpace(h.Name) && h.ReportedMemoryBytes is > 0 &&
                    string.Equals(h.Name.Trim(), d.Name?.Trim(), StringComparison.OrdinalIgnoreCase));
                if (hw is not null)
                {
                    devices.Add(d with
                    {
                        MemoryBytes = hw.ReportedMemoryBytes,
                        Note = (string.IsNullOrEmpty(d.Note) ? "" : d.Note + " ") +
                               "VRAM: заявлено драйвером/ОС (hardware detection), крос-API звірка не підтвердила."
                    });
                    backendChanged = true;
                    changed = true;
                }
                else devices.Add(d);
            }
            updated.Add(backendChanged ? b with { Devices = devices } : b);
        }
        return changed ? backends with { Backends = updated } : backends;
    }

    private GpuOpportunityReport BuildOpportunityReport(GpuExecutionModeState wave)
    {
        EmbeddingState? emb = null;
        try { emb = EmbeddingStateProvider?.Invoke(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Warn(LogSource, $"Wave 1: не вдалося отримати стан EMBEDDING ENGINE для GPU Opportunity Detection: {ex.GetType().Name}.");
        }
        var hardware = GetReport();
        var backends = _backendsReport;
        var gpuEnabled = wave.RequestedMode == GpuExecutionModes.Auto ? true : _config.GpuEngine.Enabled;
        if (wave.RequestedMode == GpuExecutionModes.Auto && backends is null && gpuEnabled)
            backends = GetBackends();
        if (backends is not null && wave.RequestedMode == GpuExecutionModes.Auto)
            backends = BackendsWithHardwareMemory(backends, hardware);
        var matches = backends is null
            ? new Dictionary<string, GpuLlmRuntimeMatch>(StringComparer.OrdinalIgnoreCase)
            : RuntimeMatches(backends, null);
        var input = new GpuOpportunityInput
        {
            Enabled = gpuEnabled,
            AllowExperimental = _config.GpuEngine.AllowExperimental,
            PreferredBackend = _config.GpuEngine.PreferredBackend,
            PreferredDevice = _config.GpuEngine.PreferredDevice,
            Hardware = hardware,
            Backends = backends,
            RuntimeMatches = matches,
            Embedding = emb,
            InteractiveBusy = _workloads.IsInteractiveBusy,
            ExecutionMode = wave.RequestedMode
        };
        return GpuOpportunityDetector.Detect(input, _clock);
    }

    /// <summary>Wave 1: повний стан для WEB/API (/api/gpu/status) — єдиний контракт CLI та WEB.</summary>
    public GpuWave1Status GetWave1Status()
    {
        var wave = GetExecutionModeState();
        var engine = GetStatus();
        var devices = GetDevicesReport();
        var memory = _residency.Snapshot();
        var workloads = _workloads.GetReport(wave);
        var opportunities = BuildOpportunityReport(wave);
        return new GpuWave1Status
        {
            GeneratedAt = _clock().ToString("O", CultureInfo.InvariantCulture),
            ExecutionMode = wave, Engine = engine, TaskStates = engine.TaskStates,
            Devices = devices, Memory = memory, Workloads = workloads, Opportunities = opportunities,
            Paired = _lastPaired,
            Notes = new[]
            {
                "Wave 1: BASIC — гарантований CPU-only; AUTO — CPU-GPU Hybrid (окремі effectiveState для LLM/EMBEDDINGS, GPU Opportunity Detection, резидентність, безпечний fallback); MANUAL — строгий GPU-Only без прихованого CPU fallback (GPU_INSUFFICIENT_VRAM / GPU_OP_UNSUPPORTED).",
                "GpuMemoryResidency не звільняє ресурси моделі, поки вона виконує операцію або має активні запити (MODEL_BUSY_ACTIVE_REQUESTS).",
                "VECTOR/IMAGE/AUDIO — лише інтерфейсні контракти розширення без імітації готовності."
            }
        };
    }

    private IReadOnlyList<GpuTaskEffectiveState> BuildTaskStates(GpuExecutionModeState wave)
    {
        var now = _clock().ToString("O", CultureInfo.InvariantCulture);
        var states = _workloads.GetTaskStates(wave).ToList();
        var opportunity = wave.RequestedMode == GpuExecutionModes.Auto ? BuildOpportunityReport(wave) : null;
        for (var i = 0; i < states.Count; i++)
        {
            var s = states[i];
            if (s.ContractOnly || !string.IsNullOrEmpty(s.UpdatedAt)) continue;
            if (s.TaskType == GpuTaskTypes.Llm)
            {
                states[i] = wave.RequestedMode switch
                {
                    GpuExecutionModes.Basic => DefaultTaskState(GpuTaskTypes.Llm, wave, GpuEffectiveStates.Cpu, "CPU", GpuBackends.Cpu, GpuWave1Codes.BasicCpuOnly,
                        "BASIC: гарантований CPU-only; GPU не використовується.", now),
                    GpuExecutionModes.Manual => DefaultTaskState(GpuTaskTypes.Llm, wave, GpuEffectiveStates.Gpu, "GPU", GpuBackends.Auto, GpuWave1Codes.ManualStrictGpu,
                        "MANUAL: строгий GPU-Only для LLM_INFERENCE; прихований CPU fallback заборонено; фактичний стан оновиться після планування моделі.", now),
                    _ => DefaultTaskState(GpuTaskTypes.Llm, wave, GpuEffectiveStates.Cpu, "CPU", GpuBackends.Cpu, GpuFallbackCodes.AutoCpu,
                        "AUTO: LLM — адаптивний вибір (профіль benchmark конкретної моделі, GPU-06); без придатного профілю — CPU. GPU Opportunity Detection шукає роботу для GPU незалежно від LLM.", now)
                };
            }
            else if (s.TaskType == GpuTaskTypes.Embeddings)
            {
                if (wave.RequestedMode == GpuExecutionModes.Basic)
                    states[i] = DefaultTaskState(GpuTaskTypes.Embeddings, wave, GpuEffectiveStates.Cpu, "CPU", GpuBackends.Cpu, GpuWave1Codes.BasicCpuOnly,
                        "BASIC: гарантований CPU-only; embeddings виконуються на CPU.", now);
                else if (wave.RequestedMode == GpuExecutionModes.Manual)
                    states[i] = DefaultTaskState(GpuTaskTypes.Embeddings, wave, GpuEffectiveStates.Gpu, "GPU", GpuBackends.Auto, GpuWave1Codes.ManualStrictGpu,
                        "MANUAL: строгий GPU-Only для EMBEDDINGS; прихований CPU fallback заборонено; фактичний стан оновиться після планування.", now);
                else
                {
                    var cand = opportunity?.Candidates.FirstOrDefault(c => c.TaskType == GpuTaskTypes.Embeddings && !c.ContractOnly);
                    states[i] = cand is { Available: true }
                        ? DefaultTaskState(GpuTaskTypes.Embeddings, wave, GpuEffectiveStates.CpuGpu, cand.RecommendedDevice, cand.Backend,
                            GpuWave1Codes.OpportunityEmbeddings, "AUTO + GPU Opportunity Detection: " + cand.Reason, now) with { ModelId = cand.ModelId, GpuLayers = cand.GpuLayers, GpuActive = true }
                        : DefaultTaskState(GpuTaskTypes.Embeddings, wave, GpuEffectiveStates.Cpu, "CPU", GpuBackends.Cpu,
                            cand?.ReasonCode ?? GpuWave1Codes.NoGpuOpportunity,
                            "AUTO: GPU Opportunity Detection не знайшов придатної GPU-роботи для embeddings — CPU" +
                            (string.IsNullOrEmpty(cand?.Reason) ? "." : ": " + cand!.Reason), now);
                }
            }
        }
        return states;
    }

    private static GpuTaskEffectiveState DefaultTaskState(string taskType, GpuExecutionModeState wave, string effectiveState,
        string device, string backend, string reasonCode, string reason, string now) => new()
    {
        TaskType = taskType, RequestedMode = wave.RequestedMode, EffectiveState = effectiveState, Device = device, Backend = backend,
        ReasonCode = reasonCode, Reason = reason, UpdatedAt = now
    };

    private void RecordTaskState(string taskType, GpuExecutionModeState wave, string effectiveState, string device, string backend,
        string reasonCode, string reason, string modelId, int gpuLayers)
    {
        _workloads.SetTaskState(new GpuTaskEffectiveState
        {
            TaskType = taskType, RequestedMode = wave.RequestedMode, EffectiveState = effectiveState, Device = device,
            Backend = backend, ReasonCode = reasonCode, Reason = reason, ModelId = modelId ?? "", GpuLayers = gpuLayers,
            GpuActive = effectiveState is GpuEffectiveStates.Gpu or GpuEffectiveStates.CpuGpu,
            UpdatedAt = _clock().ToString("O", CultureInfo.InvariantCulture)
        });
    }

    private void RecordWave1Decision(string taskType, string operation, string modelId, string requestedMode, string effectiveState,
        string device, string backend, string reasonCode, string reason, string status, long durationMs, string selectionSource = "",
        double peakRamMb = 0, double peakVramMb = 0, string priority = "", string modeForState = "")
    {
        _workloads.RecordDecision(new GpuDecisionRecord
        {
            At = _clock().ToString("O", CultureInfo.InvariantCulture),
            TaskType = taskType, Operation = operation, ModelId = modelId ?? "", Priority = priority,
            SelectionSource = string.IsNullOrEmpty(selectionSource) ? GpuSelectionSources.AutoDetect : selectionSource,
            RequestedMode = requestedMode, EffectiveState = effectiveState, Device = device, Backend = backend,
            ReasonCode = reasonCode, Reason = reason ?? "", Status = status, DurationMs = durationMs,
            PeakRamMb = peakRamMb, PeakVramMb = peakVramMb
        });
    }

    private void RecordWave1Event(string message, Dictionary<string, string> meta)
    {
        if (_db is null) return;
        try { _db.RecordSystemEvent(EventKind, "wave1", message, meta); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { /* журнал не має ламати роботу */ }
    }

    // ==================== Wave 1: IGpuResidencyCoordinator (LLM / EMBEDDING ENGINE) ====================

    /// <summary>Реєструє обробник фактичного вивантаження runtime для типу задачі (LLM / EMBEDDINGS).</summary>
    public void RegisterResidencyUnloadHandler(string taskType, Func<string, string, bool> handler) => _residency.RegisterUnloadHandler(taskType, handler);

    public GpuResidencyAdmission Admit(GpuResidencyRequest request) => _residency.Admit(request);
    public string Register(GpuResidencyRequest request) => _residency.Register(request);
    public void MarkUnloaded(string key, string reason) => _residency.MarkUnloaded(key, reason);
    public IDisposable? BeginRequest(string key, string operation) => _workloads.BeginResidentRequest(key, operation);
    public GpuResidencyUnloadResult RequestUnload(string key, string reason) => _residency.RequestUnload(key, reason);
    public int ReleaseIdle(string reason) => _residency.ReleaseIdle(reason);

    // ==================== Wave 1: парне порівняння p95 ====================

    /// <summary>Останній звіт парного порівняння p95 (без запуску вимірювань) або null.</summary>
    public GpuPairedComparisonReport? GetLastPairedReport()
    {
        lock (_lock) return _lastPaired;
    }

    /// <summary>
    /// Wave 1: реальний парний прогін p95 на фіксованому профілі: інтерактивна LLM (CPU) без фонового GPU-навантаження
    /// (baseline) vs той самий профіль із фоновим GPU-навантаженням (treatment, embeddings на GPU). Профілі
    /// baseline/treatment ідентичні; відхилення, тайм-аути, своп, пікові RAM+VRAM і сирітські процеси фіксуються у звіті.
    /// </summary>
    public async Task<GpuPairedComparisonReport> RunPairedComparisonAsync(GpuPairedRunOptions? options = null, CancellationToken cancellationToken = default)
    {
        var opts = options ?? BuildDefaultPairedOptions();
        var started = _clock();
        if (opts is null)
        {
            var incomplete = GpuPairedComparison.Compare(new GpuPairedRunData
            {
                IncompleteReasonCode = "PAIRED_RUNTIME_UNAVAILABLE",
                IncompleteReason = "не знайдено runtime/модель для парного прогону p95 (перевірте models/ та engines/llama.cpp).",
                LimitPercent = _config.GpuEngine.InteractiveP95LimitPercent
            }, _clock);
            _log.Warn(LogSource, "Wave 1: парне порівняння p95 не запущено — " + incomplete.Reason);
            return incomplete;
        }

        _log.Info(LogSource, $"Wave 1: початок парного порівняння p95 (профіль {opts.ProfileId}, модель {Path.GetFileName(opts.ModelPath)}, ctx {opts.ContextSize}, " +
                             $"потоки {(opts.Threads > 0 ? opts.Threads : Math.Max(1, Environment.ProcessorCount / 2))}, фон {opts.BackgroundLoad}); " +
                             $"вимірювань на фазу {opts.MeasuredRequests}, прогрів {opts.WarmupRequests}, ліміт відхилення {_config.GpuEngine.InteractiveP95LimitPercent}%.");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(290000); // NEQCS: ліміт одного запуску 300 с
        GpuPairedComparisonReport report;
        try
        {
            report = await GpuPairedRunner.RunAsync(opts, _clock, cts.Token);
        }
        catch (OperationCanceledException)
        {
            report = GpuPairedComparison.Compare(new GpuPairedRunData
            {
                IncompleteReasonCode = "PAIRED_TIMEOUT", IncompleteReason = "парний прогін перервано (тайм-аут 290 с або скасування).",
                LimitPercent = _config.GpuEngine.InteractiveP95LimitPercent
            }, _clock);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            report = GpuPairedComparison.Compare(new GpuPairedRunData
            {
                IncompleteReasonCode = "PAIRED_RUNTIME_ERROR", IncompleteReason = ex.GetType().Name + ": " + ex.Message,
                LimitPercent = _config.GpuEngine.InteractiveP95LimitPercent
            }, _clock);
        }

        string? file = null;
        if (_root is not null)
        {
            file = TryWriteReport("paired", report, "парного порівняння p95");
            if (file is not null) report = report with { ReportFile = file };
        }
        lock (_lock)
        {
            _lastPaired = report;
            _lastPairedReportFile = file;
        }
        var durationMs = (long)Math.Max(0, (_clock() - started).TotalMilliseconds);
        _log.Info(LogSource, $"Wave 1: парне порівняння p95 завершено: {report.Status} ({report.ReasonCode}); p95 baseline {report.Baseline.P95Ms:0.0} мс → treatment {report.Treatment.P95Ms:0.0} мс " +
                             $"(відхилення {report.DeltaP95Percent:+0.0;-0.0}%), тайм-аути {report.BaselineTimeouts + report.TreatmentTimeouts}, своп {(report.SwapDetected ? "ТАК" : "ні")}, " +
                             $"сирітські процеси {(report.OrphanProcesses.Count == 0 ? "немає" : string.Join(", ", report.OrphanProcesses))}; тривалість {durationMs} мс" +
                             (file is null ? "." : $"; звіт {file}."));
        RecordWave1Decision("LLM", "PAIRED_P95", report.Profile.ModelId, GpuExecutionModes.Auto, GpuEffectiveStates.Cpu, "CPU", GpuBackends.Cpu,
            report.ReasonCode, report.Reason, report.Status, durationMs, GpuSelectionSources.AutoDetect, report.PeakRamMb, report.PeakVramMb, GpuWorkloadPriorities.Interactive);
        RecordWave1Event("Wave 1: парне порівняння p95: " + report.Status + " (" + report.ReasonCode + ")", new Dictionary<string, string>
        {
            ["status"] = report.Status, ["reasonCode"] = report.ReasonCode, ["profile"] = report.Profile.ProfileId,
            ["fingerprint"] = report.ProfileFingerprint.Length > 16 ? report.ProfileFingerprint[..16] : report.ProfileFingerprint,
            ["baselineP95Ms"] = report.Baseline.P95Ms.ToString("0.0", CultureInfo.InvariantCulture),
            ["treatmentP95Ms"] = report.Treatment.P95Ms.ToString("0.0", CultureInfo.InvariantCulture),
            ["deltaP95Percent"] = report.DeltaP95Percent.ToString("+0.0;-0.0", CultureInfo.InvariantCulture),
            ["timeouts"] = (report.BaselineTimeouts + report.TreatmentTimeouts).ToString(CultureInfo.InvariantCulture),
            ["swap"] = report.SwapDetected ? "true" : "false",
            ["orphans"] = report.OrphanProcesses.Count.ToString(CultureInfo.InvariantCulture),
            ["peakRamMb"] = report.PeakRamMb.ToString("0.0", CultureInfo.InvariantCulture),
            ["peakVramMb"] = report.PeakVramMb.ToString("0.0", CultureInfo.InvariantCulture),
            ["file"] = file ?? ""
        });
        return report;
    }

    /// <summary>Фіксований профіль за замовчуванням для /gpu p95 run: найменша сумісна чат-модель, CPU-runtime, ctx/потоки з benchmark-конфігурації.</summary>
    private GpuPairedRunOptions? BuildDefaultPairedOptions()
    {
        var info = _benchmark.BuildSchedulerRequest(null, out _);
        if (info is null) return null;
        var req = info.Request;
        var runtimeExe = req.RuntimePath ?? "";
        if (string.IsNullOrWhiteSpace(runtimeExe) || !File.Exists(runtimeExe))
        {
            runtimeExe = FindPortableRuntime(gpu: false) ?? "";
        }
        if (string.IsNullOrWhiteSpace(runtimeExe) || !File.Exists(runtimeExe) || !File.Exists(req.ModelPath)) return null;

        // Фонове GPU-навантаження: embeddings на GPU (окремий embedding-рутійм llama.cpp з -ngl).
        var embModel = ResolveEmbeddingModelPath();
        var embRuntime = FindPortableRuntime(gpu: true)
                         ?? ResolveExistingRuntime(_config.Embedding.RuntimePath)
                         ?? ResolveExistingRuntime(_config.Ai.RuntimePath);
        var gpuRuntime = embRuntime ?? FindPortableRuntime(gpu: false) ?? runtimeExe;
        return new GpuPairedRunOptions
        {
            ProfileId = "interactive-fixed-v1",
            LoadScenario = "interactive-chat-short",
            InteractiveRuntimeExe = runtimeExe,
            ModelPath = req.ModelPath,
            ModelId = req.ModelId,
            Quantization = req.Quantization,
            ContextSize = Math.Max(512, info.ContextSize),
            Threads = info.Threads,
            Backend = GpuBackends.Cpu,
            GpuLayers = 0,
            KvCacheType = "AUTO",
            Prompt = "Say hello in one short sentence.",
            MaxTokens = Math.Clamp(_config.GpuEngine.PairedMaxTokens, 4, 256),
            WarmupRequests = Math.Clamp(_config.GpuEngine.PairedWarmupRequests, 0, 20),
            MeasuredRequests = Math.Clamp(_config.GpuEngine.PairedMeasuredRequests, 1, 50),
            BackgroundLoad = "embeddings-gpu",
            BackgroundRuntimeExe = gpuRuntime,
            BackgroundModelPath = embModel ?? "",
            BackgroundModelId = string.IsNullOrWhiteSpace(embModel) ? "" : Path.GetFileName(embModel),
            BackgroundGpuLayers = 99,
            BackgroundIterations = 60,
            RequestTimeoutMs = Math.Clamp(_config.GpuEngine.PairedTimeoutMs, 1000, 300000),
            LoadTimeoutSeconds = 180,
            LimitPercent = Math.Clamp(_config.GpuEngine.InteractiveP95LimitPercent, 0, 1000),
            VramPeakMbProvider = () => _residency.Snapshot().PeakVramMb
        };
    }

    private string? ResolveEmbeddingModelPath()
    {
        try
        {
            var state = EmbeddingStateProvider?.Invoke();
            if (state?.Model is not null && !string.IsNullOrWhiteSpace(state.Model.Path))
            {
                var p = ResolveRootPath(state.Model.Path);
                if (p is not null && File.Exists(p)) return p;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        if (_root is null) return null;
        try
        {
            foreach (var dir in new[] { Path.Combine(_root, "models") }.Concat((_config.Embedding.ModelsDirectories ?? new List<string>())
                         .Where(d => !string.IsNullOrWhiteSpace(d)).Select(d => ResolveRootPath(d) ?? d)))
            {
                if (!Directory.Exists(dir)) continue;
                var file = Directory.GetFiles(dir, "*.gguf").OrderBy(f => new FileInfo(f).Length).FirstOrDefault(f =>
                    Path.GetFileName(f).Contains("embed", StringComparison.OrdinalIgnoreCase));
                if (file is not null) return Path.GetFullPath(file);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        return null;
    }

    private string? ResolveExistingFile(string? path)
    {
        var resolved = ResolveRootPath(path ?? "");
        return resolved is not null && File.Exists(resolved) ? resolved : null;
    }

    /// <summary>Шлях із конфігурації (файл llama-server.exe або каталог runtime) → наявний виконуваний файл.</summary>
    private string? ResolveExistingRuntime(string? path)
    {
        var resolved = ResolveRootPath(path ?? "");
        if (resolved is null) return null;
        if (File.Exists(resolved)) return resolved;
        if (Directory.Exists(resolved))
        {
            var exe = Path.Combine(resolved, OperatingSystem.IsWindows() ? "llama-server.exe" : "llama-server");
            if (File.Exists(exe)) return exe;
        }
        return null;
    }

    private string? ResolveRootPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try
        {
            var trimmed = path.Trim();
            if (Path.IsPathRooted(trimmed)) return Path.GetFullPath(trimmed);
            return _root is null ? Path.GetFullPath(trimmed) : Path.GetFullPath(Path.Combine(_root, trimmed));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    /// <summary>Портативний runtime llama.cpp у корені: CPU (без ggml-* GPU бібліотек) або GPU (з ggml-vulkan/cuda/...).</summary>
    private string? FindPortableRuntime(bool gpu)
    {
        if (_root is null) return null;
        try
        {
            var baseDir = Path.Combine(_root, "engines", "llama.cpp");
            if (!Directory.Exists(baseDir)) return null;
            var exeName = OperatingSystem.IsWindows() ? "llama-server.exe" : "llama-server";
            var gpuLibs = new[] { "ggml-vulkan", "ggml-cuda", "ggml-sycl", "ggml-opencl" };
            foreach (var dir in Directory.GetDirectories(baseDir).OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
            {
                var exe = Path.Combine(dir, exeName);
                if (!File.Exists(exe)) continue;
                var files = Directory.GetFiles(dir).Select(Path.GetFileName).Where(n => n is not null).ToList();
                var hasGpuLib = files.Any(f => gpuLibs.Any(g => f!.StartsWith(g, StringComparison.OrdinalIgnoreCase)));
                if (hasGpuLib == gpu) return Path.GetFullPath(exe);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        return null;
    }

    /// <summary>Wave 1: зберігає повний звіт Wave 1 (режим, задачі, пристрої, пам'ять, задачі/рішення, paired p95) у GPU/Reports/wave1-&lt;UTC&gt;.json.</summary>
    public string? SaveWave1Report()
    {
        if (_root is null) return null;
        var status = GetWave1Status();
        var relative = TryWriteReport("wave1", status, "Wave 1");
        if (relative is null) return null;
        _lastWave1ReportFile = relative;
        _log.Info(LogSource, $"Wave 1: звіт збережено: {relative}.");
        RecordWave1Event("Wave 1: звіт збережено: " + relative, new Dictionary<string, string> { ["file"] = relative });
        return relative;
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
        var relative = TryWriteReport("legacy", report, "legacy-підтримки");
        if (relative is null) return null;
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
        var wave = GetExecutionModeState();
        var plan = PlanEmbeddingLaunchCore(request, out _, applyWave1: true, wave);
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
        var effective = plan.Runnable
            ? (plan.Mode == GpuModes.None ? GpuEffectiveStates.None : plan.Mode)
            : GpuEffectiveStates.None;
        var taskCode = plan.FallbackReasonCode;
        if (plan.Runnable && !plan.FallbackUsed)
        {
            if (wave.RequestedMode == GpuExecutionModes.Basic) taskCode = GpuWave1Codes.BasicCpuOnly;
            else if (wave.RequestedMode == GpuExecutionModes.Manual && plan.GpuLayers > 0) taskCode = GpuWave1Codes.ManualStrictGpu;
            else if (wave.RequestedMode == GpuExecutionModes.Auto && plan.GpuLayers > 0) taskCode = GpuWave1Codes.OpportunityEmbeddings;
        }
        RecordTaskState(GpuTaskTypes.Embeddings, wave, effective, plan.Device, plan.Backend, taskCode,
            plan.FallbackReason, request.ModelId ?? "", plan.GpuLayers);
        RecordWave1Decision(GpuTaskTypes.Embeddings, string.IsNullOrWhiteSpace(request.Operation) ? GpuOperations.Embeddings : request.Operation,
            request.ModelId ?? "", wave.RequestedMode, effective, plan.Device, plan.Backend, taskCode, plan.FallbackReason,
            plan.Runnable ? GpuWorkloadStates.Planned : GpuWorkloadStates.Deferred, 0, wave.SelectionSource,
            priority: GpuWorkloadPriorities.Background);
        return plan;
    }

    private EmbeddingGpuLaunchPlan PlanEmbeddingLaunchCore(EmbeddingGpuOffloadRequest request, out bool backendsChecked,
        bool applyWave1 = false, GpuExecutionModeState? waveState = null)
    {
        var requestedMode = GpuExecutionPlanner.NormalizeMode(request.RequestedMode)
                            ?? GpuExecutionPlanner.NormalizeMode(_config.GpuEngine.Mode) ?? GpuModes.Cpu;
        GpuBackendDiscoveryReport? backends = null;
        backendsChecked = false;
        var wave = applyWave1 ? (waveState ?? GetExecutionModeState()) : null;
        if (wave is not null && Wave1Applies(wave))
            return PlanEmbeddingWave1(request, wave, out backendsChecked);
        if (requestedMode is GpuModes.CpuGpu or GpuModes.Gpu or GpuModes.Auto && _config.GpuEngine.Enabled)
        {
            backends = GetBackends();
            backendsChecked = true;
        }
        var matches = RuntimeMatches(backends, ResolveRuntimeExe(request.RuntimePath));
        return GpuEmbeddingPlanner.Plan(request, BuildPolicy(), backends, matches, _clock);
    }

    /// <summary>Wave 1: планування embeddings за режимом BASIC / AUTO (GPU Opportunity Detection) / MANUAL (строгий GPU-Only).</summary>
    private EmbeddingGpuLaunchPlan PlanEmbeddingWave1(EmbeddingGpuOffloadRequest request, GpuExecutionModeState wave, out bool backendsChecked)
    {
        backendsChecked = false;
        if (wave.RequestedMode == GpuExecutionModes.Basic)
        {
            var policy = BuildPolicy() with { ConfiguredMode = GpuModes.Cpu, SessionMode = GpuModes.Cpu, CpuFallback = true };
            return GpuEmbeddingPlanner.Plan(request with { RequestedMode = GpuModes.Cpu, ForceCpu = false, FailureReason = null },
                policy, null, EmptyRuntimeMatches, _clock);
        }

        var backends = BackendsWithHardwareMemory(GetBackends(), GetReport());
        backendsChecked = true;
        var matches = RuntimeMatches(backends, ResolveRuntimeExe(request.RuntimePath));

        if (wave.RequestedMode == GpuExecutionModes.Manual)
        {
            const string hint = GpuWave1Codes.ManualHintSwitchMode;
            if (request.ForceCpu)
            {
                var why = string.IsNullOrWhiteSpace(request.FailureReason) ? "GPU-запуск не вдався" : request.FailureReason!;
                var mem = LooksLikeMemoryFailure(why) || why.Contains(EmbeddingGpuFallbackCodes.InsufficientGpuMemory, StringComparison.OrdinalIgnoreCase);
                return ManualRejectEmbedding(request, mem ? GpuWave1Codes.GpuInsufficientVram : GpuWave1Codes.GpuOpUnsupported,
                    $"MANUAL (строгий GPU-Only): {why}. {hint}");
            }
            var probePolicy = BuildPolicy() with { ConfiguredMode = GpuModes.Gpu, SessionMode = GpuModes.Gpu, CpuFallback = true };
            var raw = GpuEmbeddingPlanner.Plan(request with { RequestedMode = GpuModes.Gpu }, probePolicy, backends, matches, _clock);
            if (raw.Runnable && !raw.FallbackUsed && raw.GpuLayers > 0 && raw.Mode != GpuModes.Cpu)
            {
                var partial = raw.Mode == GpuModes.CpuGpu || (raw.TotalLayers is int total && raw.GpuLayers < total);
                if (!partial) return raw with { RequestedMode = GpuModes.Gpu };
                return ManualRejectEmbedding(request, GpuWave1Codes.GpuInsufficientVram,
                    $"MANUAL (строгий GPU-Only): у бюджеті пам'яті GPU вміщується лише {raw.GpuLayers} із {raw.TotalLayers?.ToString(CultureInfo.InvariantCulture) ?? "UNKNOWN"} шарів — " +
                    $"частковий offload заборонено. {hint}", raw);
            }
            var mapped = raw.FallbackReasonCode == EmbeddingGpuFallbackCodes.InsufficientGpuMemory
                ? GpuWave1Codes.GpuInsufficientVram : GpuWave1Codes.GpuOpUnsupported;
            return ManualRejectEmbedding(request, mapped,
                $"MANUAL (строгий GPU-Only): {raw.FallbackReasonCode} — {raw.FallbackReason} {hint}", raw);
        }

        // AUTO: embeddings — кандидат GPU Opportunity Detection. Безпечний fallback на CPU дозволено;
        // пріоритет інтерактивного чату: під час активного діалогу фонова GPU-задача відкладається.
        if (request.ForceCpu)
        {
            var policy = BuildPolicy() with { ConfiguredMode = GpuModes.Auto, SessionMode = null, CpuFallback = true };
            return GpuEmbeddingPlanner.Plan(request with { RequestedMode = GpuModes.Auto, ForceCpu = true }, policy, backends, matches, _clock);
        }
        if (!_workloads.CanStartBackgroundGpu(out var priorityCode, out var priorityReason))
            return CpuEmbeddingWave1Plan(request, wave, true, priorityCode, priorityReason);

        var opportunity = BuildOpportunityReport(wave);
        var candidate = opportunity.Candidates.FirstOrDefault(c => c.TaskType == GpuTaskTypes.Embeddings && !c.ContractOnly);
        if (candidate is { Available: true })
        {
            var policy = BuildPolicy() with { ConfiguredMode = GpuModes.CpuGpu, SessionMode = null, CpuFallback = true };
            var gpuPlan = GpuEmbeddingPlanner.Plan(request with { RequestedMode = GpuModes.CpuGpu }, policy, backends, matches, _clock);
            if (gpuPlan.Runnable && !gpuPlan.FallbackUsed && gpuPlan.GpuLayers > 0)
            {
                var diagnostics = gpuPlan.Diagnostics.ToList();
                diagnostics.Add("Wave 1 GPU Opportunity Detection: " + candidate.Reason);
                return gpuPlan with { RequestedMode = GpuModes.Auto, Diagnostics = diagnostics };
            }
            return CpuEmbeddingWave1Plan(request, wave, false, GpuWave1Codes.NoGpuOpportunity,
                "GPU Opportunity Detection: план GPU для embeddings не вдався — " + gpuPlan.FallbackReasonCode + ": " + gpuPlan.FallbackReason);
        }
        return CpuEmbeddingWave1Plan(request, wave, false, candidate?.ReasonCode ?? GpuWave1Codes.NoGpuOpportunity,
            candidate?.Reason ?? "GPU Opportunity Detection не знайшов придатної GPU-роботи для embeddings — CPU.");
    }

    private EmbeddingGpuLaunchPlan CpuEmbeddingWave1Plan(EmbeddingGpuOffloadRequest request, GpuExecutionModeState wave,
        bool fallbackUsed, string code, string reason)
    {
        var basePolicy = BuildPolicy() with { ConfiguredMode = GpuModes.Cpu, SessionMode = GpuModes.Cpu, CpuFallback = true };
        var basePlan = GpuEmbeddingPlanner.Plan(request with { RequestedMode = GpuModes.Cpu, ForceCpu = false, FailureReason = null },
            basePolicy, null, EmptyRuntimeMatches, _clock);
        var diagnostics = basePlan.Diagnostics.ToList();
        diagnostics.Add("Wave 1 AUTO: " + reason);
        return basePlan with
        {
            RequestedMode = wave.RequestedMode, Mode = GpuModes.Cpu, FallbackUsed = fallbackUsed,
            FallbackReasonCode = code, FallbackReason = reason, Diagnostics = diagnostics
        };
    }

    private EmbeddingGpuLaunchPlan ManualRejectEmbedding(EmbeddingGpuOffloadRequest request, string code, string reason, EmbeddingGpuLaunchPlan? raw = null)
    {
        var diagnostics = (raw?.Diagnostics ?? Array.Empty<string>()).ToList();
        diagnostics.Add($"Wave 1 MANUAL: відмова {code} — {reason}");
        return new EmbeddingGpuLaunchPlan
        {
            Runnable = false, Mode = GpuModes.None, RequestedMode = GpuModes.Gpu, Backend = GpuBackends.None, Device = "NONE",
            DeviceArgument = "", GpuLayers = 0, GpuLayersSetting = raw?.GpuLayersSetting ?? "0", TotalLayers = raw?.TotalLayers ?? request.LayerCount,
            KvCacheType = raw?.KvCacheType ?? "AUTO", RuntimePath = null, AccelerationStatus = GpuAccelerationStatuses.NotImplemented,
            FallbackUsed = false, FallbackReasonCode = code, FallbackReason = reason, Error = reason,
            LaunchParameters = new Dictionary<string, string>
            {
                ["operation"] = string.IsNullOrWhiteSpace(request.Operation) ? GpuOperations.Embeddings : request.Operation,
                ["mode"] = GpuModes.None, ["backend"] = GpuBackends.None, ["device"] = "NONE", ["gpuLayers"] = "0"
            },
            Diagnostics = diagnostics, CreatedAt = _clock().ToString("O", CultureInfo.InvariantCulture)
        };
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
        var relative = TryWriteReport("knowledge", report, "Knowledge & Vector Computing");
        if (relative is null) return null;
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
        var relative = TryWriteReport("media", report, "Image & Audio Computing");
        if (relative is null) return null;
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
        var wave = GetExecutionModeState();
        var effective = plan.Runnable
            ? (plan.Mode == GpuModes.None ? GpuEffectiveStates.None : plan.Mode)
            : GpuEffectiveStates.None;
        var taskCode = plan.FallbackReasonCode;
        if (plan.Runnable && !plan.FallbackUsed)
        {
            if (wave.RequestedMode == GpuExecutionModes.Basic) taskCode = GpuWave1Codes.BasicCpuOnly;
            else if (wave.RequestedMode == GpuExecutionModes.Manual && plan.GpuLayers > 0) taskCode = GpuWave1Codes.ManualStrictGpu;
        }
        RecordTaskState(GpuTaskTypes.Llm, wave, effective, plan.Device, plan.Backend, taskCode,
            plan.FallbackReason, request.ModelId ?? "", plan.GpuLayers);
        RecordWave1Decision(GpuTaskTypes.Llm, GpuOperations.LlmInference, request.ModelId ?? "", wave.RequestedMode, effective,
            plan.Device, plan.Backend, taskCode, plan.FallbackReason,
            plan.Runnable ? GpuWorkloadStates.Planned : GpuWorkloadStates.Deferred, 0, wave.SelectionSource,
            priority: GpuWorkloadPriorities.Interactive);
        return plan;
    }

    private static readonly IReadOnlyDictionary<string, GpuLlmRuntimeMatch> EmptyRuntimeMatches =
        new Dictionary<string, GpuLlmRuntimeMatch>(StringComparer.OrdinalIgnoreCase);

    private bool Wave1Applies(GpuExecutionModeState wave) =>
        wave.SelectionSource == GpuSelectionSources.UserSelected ||
        (wave.AutoDetected && wave.RequestedMode == GpuExecutionModes.Auto &&
         string.Equals(GpuExecutionPlanner.NormalizeMode(_config.GpuEngine.Mode), GpuModes.Auto, StringComparison.OrdinalIgnoreCase));

    private static bool LooksLikeMemoryFailure(string? text)
    {
        var s = text ?? "";
        return s.Contains("пам'ят", StringComparison.OrdinalIgnoreCase) || s.Contains("памяти", StringComparison.OrdinalIgnoreCase) ||
               s.Contains("memory", StringComparison.OrdinalIgnoreCase) || s.Contains("vram", StringComparison.OrdinalIgnoreCase) ||
               s.Contains("out of memory", StringComparison.OrdinalIgnoreCase) || s.Contains("oom", StringComparison.OrdinalIgnoreCase) ||
               s.Contains(LlmGpuFallbackCodes.InsufficientGpuMemory, StringComparison.OrdinalIgnoreCase);
    }

    private LlmGpuLaunchPlan PlanLlmLaunchCore(LlmGpuOffloadRequest request, out GpuSchedulerDecision decision)
    {
        var wave = GetExecutionModeState();
        var configuredMode = GpuExecutionPlanner.NormalizeMode(request.RequestedMode)
                            ?? GpuExecutionPlanner.NormalizeMode(_config.GpuEngine.Mode) ?? GpuModes.Cpu;

        // Wave 1: явний вибір BASIC/AUTO/MANUAL (USER_SELECTED) або режим AUTO (гнучкий гібрид) керуються новою політикою.
        // Інші legacy-режими (CPU/CPU-GPU/GPU у AUTO_DETECT) зберігають попередню поведінку GPU-04/GPU-06.
        if (!Wave1Applies(wave))
            return PlanLlmLegacy(request, configuredMode, out decision);

        if (wave.RequestedMode == GpuExecutionModes.Basic)
        {
            // BASIC: гарантований CPU-only — GPU не використовується, перевірка backend не потрібна.
            decision = GpuScheduler.Explicit(GpuModes.Cpu);
            var policy = BuildPolicy() with { ConfiguredMode = GpuModes.Cpu, SessionMode = GpuModes.Cpu, CpuFallback = true };
            return GpuLlmOffloadPlanner.Plan(request with { RequestedMode = GpuModes.Cpu, ForceCpu = false, FailureReason = null },
                policy, null, EmptyRuntimeMatches, _clock);
        }

        if (wave.RequestedMode == GpuExecutionModes.Manual)
        {
            decision = GpuScheduler.Explicit(GpuModes.Gpu);
            return PlanLlmManual(request);
        }

        // AUTO: CPU-GPU Hybrid. LLM — адаптивний вибір GPU-06 (профіль benchmark конкретної моделі); без профілю — CPU.
        // Безпечний fallback на CPU дозволено; GPU Opportunity Detection працює для фонових/допоміжних задач (embeddings).
        decision = request.ForceCpu
            ? new GpuSchedulerDecision
            {
                RequestedMode = GpuModes.Auto, SelectedMode = GpuModes.Cpu, ReasonCode = LlmGpuFallbackCodes.GpuExecutionFailed,
                Reason = string.IsNullOrWhiteSpace(request.FailureReason)
                    ? "GPU-запуск не вдався; обрано CPU."
                    : $"GPU-запуск не вдався: {request.FailureReason}; обрано CPU."
            }
            : DecideAutoMode(request);
        var autoBackends = _config.GpuEngine.Enabled ? BackendsWithHardwareMemory(GetBackends(), GetReport()) : null;
        var autoMatches = RuntimeMatches(autoBackends, request.RuntimePath);
        var autoPolicy = BuildPolicy() with { ConfiguredMode = GpuModes.Auto, SessionMode = null, CpuFallback = true };
        return GpuLlmOffloadPlanner.Plan(request with { RequestedMode = GpuModes.Auto }, autoPolicy, autoBackends, autoMatches, _clock, decision);
    }

    /// <summary>Wave 1 MANUAL: строгий GPU-Only для LLM_INFERENCE. Жодного прихованого CPU fallback.</summary>
    private LlmGpuLaunchPlan PlanLlmManual(LlmGpuOffloadRequest request)
    {
        const string hint = GpuWave1Codes.ManualHintSwitchMode;
        if (request.ForceCpu)
        {
            var why = string.IsNullOrWhiteSpace(request.FailureReason) ? "GPU-запуск не вдався" : request.FailureReason!;
            var code = LooksLikeMemoryFailure(why) ? GpuWave1Codes.GpuInsufficientVram : GpuWave1Codes.GpuOpUnsupported;
            return ManualRejectLlm(request, code, $"MANUAL (строгий GPU-Only): {why}. {hint}");
        }

        var backends = BackendsWithHardwareMemory(GetBackends(), GetReport());
        var matches = RuntimeMatches(backends, request.RuntimePath);
        var probePolicy = BuildPolicy() with { ConfiguredMode = GpuModes.Gpu, SessionMode = GpuModes.Gpu, CpuFallback = true };
        var raw = GpuLlmOffloadPlanner.Plan(request with { RequestedMode = GpuModes.Gpu }, probePolicy, backends, matches, _clock);
        if (raw.Runnable && !raw.FallbackUsed && raw.GpuLayers > 0 && raw.Mode != GpuModes.Cpu)
        {
            var partial = raw.Mode == GpuModes.CpuGpu || (raw.TotalLayers is int total && raw.GpuLayers < total);
            if (!partial) return raw with { RequestedMode = GpuModes.Gpu };
            return ManualRejectLlm(request, GpuWave1Codes.GpuInsufficientVram,
                $"MANUAL (строгий GPU-Only): у бюджеті пам'яті GPU вміщується лише {raw.GpuLayers} із {raw.TotalLayers?.ToString(CultureInfo.InvariantCulture) ?? "UNKNOWN"} шарів — " +
                $"частковий offload заборонено. {hint}", raw);
        }

        var mapped = raw.FallbackReasonCode == LlmGpuFallbackCodes.InsufficientGpuMemory
            ? GpuWave1Codes.GpuInsufficientVram : GpuWave1Codes.GpuOpUnsupported;
        var reason = $"MANUAL (строгий GPU-Only): {raw.FallbackReasonCode} — {raw.FallbackReason} {hint}";
        return ManualRejectLlm(request, mapped, reason, raw);
    }

    private LlmGpuLaunchPlan ManualRejectLlm(LlmGpuOffloadRequest request, string code, string reason, LlmGpuLaunchPlan? raw = null)
    {
        var diagnostics = (raw?.Diagnostics ?? Array.Empty<string>()).ToList();
        diagnostics.Add($"Wave 1 MANUAL: відмова {code} — {reason}");
        return new LlmGpuLaunchPlan
        {
            Runnable = false, Mode = GpuModes.None, RequestedMode = GpuModes.Gpu, Backend = GpuBackends.None, Device = "NONE",
            DeviceArgument = "", GpuLayers = 0, GpuLayersSetting = raw?.GpuLayersSetting ?? "0", TotalLayers = raw?.TotalLayers ?? request.LayerCount,
            KvCacheType = raw?.KvCacheType ?? "AUTO", RuntimePath = null, AccelerationStatus = GpuAccelerationStatuses.NotImplemented,
            FallbackUsed = false, FallbackReasonCode = code, FallbackReason = reason, Error = reason,
            LaunchParameters = new Dictionary<string, string>
            {
                ["operation"] = string.IsNullOrWhiteSpace(request.Operation) ? GpuOperations.LlmInference : request.Operation,
                ["mode"] = GpuModes.None, ["backend"] = GpuBackends.None, ["device"] = "NONE", ["gpuLayers"] = "0"
            },
            Diagnostics = diagnostics, CreatedAt = _clock().ToString("O", CultureInfo.InvariantCulture)
        };
    }

    private LlmGpuLaunchPlan PlanLlmLegacy(LlmGpuOffloadRequest request, string requestedMode, out GpuSchedulerDecision decision)
    {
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
        // Wave 1: кандидати runtime — явний preferred (запит), налаштовані ai.runtimePath / embedding.runtimePath
        // (зокрема абсолютні шляхи з overlay-конфігу), далі портативні каталоги кореня NOMAD.
        var candidates = new List<string?>();
        if (!string.IsNullOrWhiteSpace(preferredRuntimeExe)) candidates.Add(preferredRuntimeExe);
        foreach (var configured in new[] { _config.Ai.RuntimePath, _config.Embedding.RuntimePath })
        {
            var resolved = ResolveExistingRuntime(configured);
            if (!string.IsNullOrWhiteSpace(resolved) &&
                !candidates.Any(c => string.Equals(c, resolved, StringComparison.OrdinalIgnoreCase)))
                candidates.Add(resolved);
        }
        candidates.Add(null);
        foreach (var b in backends.Backends)
        {
            if (string.Equals(b.Backend, GpuBackends.Cpu, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var candidate in candidates)
            {
                var match = GpuLlmRuntimeLocator.FindForBackend(b.Backend, candidate, _root);
                if (match is not null)
                {
                    result[match.Backend] = match;
                    break;
                }
            }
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

    private GpuExecutionPolicy BuildPolicy()
    {
        var policy = new GpuExecutionPolicy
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
        // Wave 1: явний вибір BASIC/AUTO/MANUAL власником керує політикою виконання.
        var wave = GetExecutionModeState();
        if (wave.SelectionSource != GpuSelectionSources.UserSelected) return policy;
        return wave.RequestedMode switch
        {
            GpuExecutionModes.Basic => policy with { ConfiguredMode = GpuModes.Cpu, SessionMode = GpuModes.Cpu, CpuFallback = true },
            GpuExecutionModes.Auto => policy with { ConfiguredMode = GpuModes.Auto, SessionMode = null, CpuFallback = true },
            GpuExecutionModes.Manual => policy with { ConfiguredMode = GpuModes.Gpu, SessionMode = GpuModes.Gpu, CpuFallback = false },
            _ => policy
        };
    }

    private GpuExecutionRequest ApplyWave1Request(GpuExecutionRequest request, GpuExecutionModeState wave)
    {
        if (wave.SelectionSource != GpuSelectionSources.UserSelected) return request;
        return wave.RequestedMode switch
        {
            GpuExecutionModes.Basic => request with { RequestedMode = GpuModes.Cpu },
            GpuExecutionModes.Auto => request with { RequestedMode = GpuModes.Auto },
            GpuExecutionModes.Manual => request with { RequestedMode = GpuModes.Gpu },
            _ => request
        };
    }

    /// <summary>Wave 1: для MANUAL невиконуваний план перекладається в GPU_INSUFFICIENT_VRAM / GPU_OP_UNSUPPORTED (без CPU fallback).</summary>
    private GpuExecutionPlan ApplyWave1ExecutionPlan(GpuExecutionPlan plan, GpuExecutionModeState wave)
    {
        if (wave.SelectionSource != GpuSelectionSources.UserSelected || wave.RequestedMode != GpuExecutionModes.Manual) return plan;
        if (plan.Runnable && !string.Equals(plan.SelectedBackend, GpuBackends.Cpu, StringComparison.OrdinalIgnoreCase) &&
            plan.EffectiveMode is GpuModes.Gpu or GpuModes.CpuGpu) return plan;
        var source = plan.FallbackReasonCode + " " + plan.FallbackReason;
        var mapped = LooksLikeMemoryFailure(source) ? GpuWave1Codes.GpuInsufficientVram : GpuWave1Codes.GpuOpUnsupported;
        var reason = $"MANUAL (строгий GPU-Only): {plan.FallbackReasonCode} — {plan.FallbackReason} {GpuWave1Codes.ManualHintSwitchMode}";
        var diagnostics = plan.Diagnostics.ToList();
        diagnostics.Add($"Wave 1 MANUAL: відмова {mapped} — {reason}");
        return plan with
        {
            Runnable = false, EffectiveMode = GpuModes.None, SelectedBackend = GpuBackends.None, SelectedDevice = "NONE",
            FallbackUsed = false, FallbackReasonCode = mapped, FallbackReason = reason, Diagnostics = diagnostics,
            Launch = new GpuLaunchParameters
            {
                Backend = GpuBackends.None, Device = "NONE", GpuLayers = "0", Mode = GpuModes.None, Operation = plan.Operation,
                Parameters = new Dictionary<string, string>(plan.Launch.Parameters)
                {
                    ["mode"] = GpuModes.None, ["backend"] = GpuBackends.None, ["device"] = "NONE", ["gpuLayers"] = "0"
                }
            }
        };
    }

    /// <summary>План виконання операції (режим, backend, пристрій, параметри запуску, причина fallback) без виконання.</summary>
    public GpuExecutionPlan PlanExecution(GpuExecutionRequest? request = null)
    {
        var wave = GetExecutionModeState();
        var req = ApplyWave1Request(request ?? new GpuExecutionRequest(), wave);
        return ApplyWave1ExecutionPlan(_execution.Plan(req), wave);
    }

    /// <summary>Виконує операцію через єдиний інтерфейс GPU ENGINE (план → обробник → fallback → результат).</summary>
    public GpuExecutionResult Execute(GpuExecutionRequest? request = null, IGpuExecutionHandler? cpuHandler = null)
    {
        var wave = GetExecutionModeState();
        var req = ApplyWave1Request(request ?? new GpuExecutionRequest(), wave);
        var result = _execution.Execute(req, cpuHandler);
        if (wave.SelectionSource != GpuSelectionSources.UserSelected || wave.RequestedMode != GpuExecutionModes.Manual) return result;
        var mappedPlan = ApplyWave1ExecutionPlan(result.Plan, wave);
        if (ReferenceEquals(mappedPlan, result.Plan)) return result;
        return result with
        {
            Plan = mappedPlan, Status = GpuExecutionStatuses.Rejected, BackendUsed = GpuBackends.None, ModeUsed = GpuModes.None,
            FallbackUsed = false, FallbackReason = mappedPlan.FallbackReason, Error = null, Attempts = 0
        };
    }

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
            // Legacy-команда /gpu mode cpu|cpu-gpu|gpu|auto знімає явний вибір Wave 1 (режим знову визначається legacy-політикою;
            // для AUTO у AUTO_DETECT діє гібридна політика Wave 1). Overlay очищається від executionMode/selectionSource.
            _config.GpuEngine.ExecutionMode = "";
            _config.GpuEngine.SelectionSource = GpuSelectionSources.AutoDetect;
            _workloads.ClearTaskStates();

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
                catch (Exception ex) when (ex is not OutOfMemoryException)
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
        var relative = TryWriteReport("hardware", report, "про обладнання");
        if (relative is null) return null;
        _log.Info(LogSource, $"Звіт про обладнання збережено: {relative}.");
        try
        {
            _db?.RecordSystemEvent(EventKind, "gpu-engine", $"Звіт про обладнання збережено: {relative}",
                new Dictionary<string, string> { ["file"] = relative });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { /* журнал не має ламати команду */ }
        return relative;
    }

    /// <summary>
    /// GPU-10: безпечний запис JSON-звіту в &lt;корінь&gt;/GPU/Reports/&lt;prefix&gt;-&lt;UTC&gt;.json.
    /// Помилка файлової системи не перериває роботу NOMAD: журналюється попередження, повертається null.
    /// </summary>
    private string? TryWriteReport<T>(string prefix, T report, string label)
    {
        if (_root is null) return null;
        try
        {
            var dir = Path.Combine(_root, "GPU", "Reports");
            Directory.CreateDirectory(dir);
            var stamp = _clock().ToUniversalTime().ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
            var path = Path.Combine(dir, prefix + "-" + stamp + ".json");
            File.WriteAllText(path, JsonSerializer.Serialize(report, ReportJsonOptions) + Environment.NewLine, new UTF8Encoding(false));
            return Path.GetRelativePath(_root, path).Replace('\\', '/');
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Warn(LogSource, $"Не вдалося зберегти звіт {label}: {ex.GetType().Name}. NOMAD продовжує роботу у CPU-only режимі.");
            return null;
        }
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
        catch (Exception ex) when (ex is not OutOfMemoryException)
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
