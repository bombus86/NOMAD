using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Nomad.Core.Configuration;
using Nomad.Core.Logging;
using Nomad.Core.Storage;

namespace Nomad.Chat.Gpu;

/// <summary>
/// NOMAD GPU ENGINE: GPU-01 — виявлення обладнання; GPU-02 — Backend Discovery (перевірка API backend,
/// матриця сумісності, вибір backend); GPU-03 — режими виконання (CPU/CPU-GPU/GPU/AUTO), єдиний інтерфейс
/// виконання, Fallback Manager і явна зміна режиму з інтеграцією в конфігурацію. Модуль не виконує обчислень
/// на GPU, не запускає LLM на GPU і не встановлює драйверів/компонентів. Виявлення й перевірка backend
/// кешуються; кожен крок журналюється в кореневий журнал (джерело "gpu") і в system_events (kind="gpu");
/// помилка не блокує NOMAD — робота продовжується в CPU-only.
/// </summary>
public sealed class GpuModule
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
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _lock = new();
    private GpuHardwareReport? _report;
    private GpuBackendDiscoveryReport? _backendsReport;

    public GpuModule(NomadConfig config, INomadLog log, NomadDatabase? database = null, string? root = null,
        IGpuDetector? detector = null, Func<DateTimeOffset>? clock = null, GpuBackendManager? backends = null)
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
        return new GpuEngineStatus
        {
            Enabled = _config.GpuEngine.Enabled,
            ConfiguredMode = GpuExecutionPlanner.NormalizeMode(_config.GpuEngine.Mode) ?? _config.GpuEngine.Mode,
            EffectiveMode = plan.Runnable ? plan.EffectiveMode : GpuModes.None,
            EffectiveModeReasonCode = plan.FallbackReasonCode,
            EffectiveModeReason = plan.FallbackReason,
            AccelerationImplemented = false,
            AccelerationStatus = GpuAccelerationStatuses.NotImplemented,
            CpuFallback = _config.GpuEngine.CpuFallback,
            PreferredBackend = _config.GpuEngine.PreferredBackend,
            SelectedBackend = backends?.SelectedBackend ?? GpuBackends.Cpu,
            BackendSummary = backends is null ? "" : GpuTexts.BackendSummary(backends),
            GpuHandlers = string.Join(", ", _execution.RegisteredBackends),
            Hardware = report
        };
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
        GpuLayers = _config.GpuEngine.GpuLayers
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
