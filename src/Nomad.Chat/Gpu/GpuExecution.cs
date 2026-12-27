using System.Diagnostics;
using System.Globalization;
using System.Text;
using Nomad.Core.Logging;
using Nomad.Core.Storage;

namespace Nomad.Chat.Gpu;

/// <summary>Політика планування виконання: конфігурація GPU ENGINE (ТЗ §12) + сесійне перевизначення режиму.</summary>
public sealed record GpuExecutionPolicy
{
    public bool Enabled { get; init; }
    public string ConfiguredMode { get; init; } = GpuModes.Cpu;
    /// <summary>Сесійне перевизначення режиму (null — не задано; типово режим береться з конфігурації).</summary>
    public string? SessionMode { get; init; }
    public string PreferredBackend { get; init; } = GpuBackends.Auto;
    public string PreferredDevice { get; init; } = "AUTO";
    public bool CpuFallback { get; init; } = true;
    public bool AllowExperimental { get; init; }
    public string GpuLayers { get; init; } = "AUTO";
    /// <summary>GPU-04: тип KV-cache для LLM (AUTO або f16/q8_0/q4_0…).</summary>
    public string KvCacheType { get; init; } = "AUTO";
}

/// <summary>
/// Планувальник виконання GPU-03: визначає фактичний режим, backend, пристрій, параметри запуску
/// та причину fallback/відхилення. Чисті функції: не виконують обчислень, не завантажують backend,
/// не змінюють конфігурацію. GPU-виконання не реалізовано (GPU-04+): якщо GPU-обробник відсутній або
/// backend не підтримує операцію, план повертає fallback на CPU (коли cpuFallback=true) або відхиляє виконання.
/// </summary>
public static class GpuExecutionPlanner
{
    /// <summary>Канонічна назва режиму (CPU / CPU-GPU / GPU / AUTO) або null для невідомого значення.</summary>
    public static string? NormalizeMode(string? mode)
    {
        if (string.IsNullOrWhiteSpace(mode)) return null;
        var m = mode.Trim().ToUpperInvariant();
        return GpuModes.All.Contains(m) ? m : null;
    }

    /// <summary>Режим запиту: запит → сесія → конфігурація → CPU (типово).</summary>
    public static string ResolveRequestedMode(string? requestMode, string? sessionMode, string configuredMode)
        => NormalizeMode(requestMode) ?? NormalizeMode(sessionMode) ?? NormalizeMode(configuredMode) ?? GpuModes.Cpu;

    /// <summary>Значення gpuLayers: "AUTO" або ціле 0–999; некоректне → "AUTO".</summary>
    public static string NormalizeGpuLayers(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "AUTO";
        var v = value.Trim().ToUpperInvariant();
        if (v == "AUTO") return v;
        return int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n is >= 0 and <= 999
            ? n.ToString(CultureInfo.InvariantCulture)
            : "AUTO";
    }

    /// <summary>
    /// Формує план виконання. backends викликається лише тоді, коли план доходить до вибору GPU backend
    /// (режим CPU-GPU/GPU, GPU ENGINE увімкнено, preferredBackend не CPU).
    /// </summary>
    public static GpuExecutionPlan Plan(GpuExecutionRequest request, GpuExecutionPolicy policy,
        Func<GpuBackendDiscoveryReport?> backends, IReadOnlyList<IGpuExecutionHandler>? handlers, Func<DateTimeOffset> clock)
    {
        var now = clock().ToString("O");
        var op = string.IsNullOrWhiteSpace(request.Operation) ? GpuOperations.LlmInference : request.Operation.Trim().ToUpperInvariant();
        var configured = NormalizeMode(policy.ConfiguredMode) ?? GpuModes.Cpu;
        var requested = ResolveRequestedMode(request.RequestedMode, policy.SessionMode, configured);
        var diagnostics = new List<string>
        {
            $"режим: запит {requested}; конфігурація {configured}; сесія {policy.SessionMode ?? "—"}; " +
            $"gpuEngine.enabled={Bool(policy.Enabled)}; cpuFallback={Bool(policy.CpuFallback)}; " +
            $"allowExperimental={Bool(policy.AllowExperimental)}; preferredBackend={NormalizeBackend(policy.PreferredBackend)}"
        };

        GpuExecutionPlan CpuPlan(bool fallbackUsed, string code, string reason)
        {
            var launch = new GpuLaunchParameters
            {
                Backend = GpuBackends.Cpu, Device = "CPU", GpuLayers = "0", Mode = GpuModes.Cpu, Operation = op,
                Parameters = BuildParameters(request, GpuModes.Cpu, GpuBackends.Cpu, "CPU", "0", op)
            };
            return new GpuExecutionPlan
            {
                Operation = op, ConfiguredMode = configured, RequestedMode = requested, EffectiveMode = GpuModes.Cpu,
                Runnable = true, FallbackUsed = fallbackUsed, FallbackReasonCode = code, FallbackReason = reason,
                SelectedBackend = GpuBackends.Cpu, SelectedDevice = "CPU", Launch = launch,
                AccelerationStatus = GpuAccelerationStatuses.NotImplemented, Diagnostics = diagnostics, CreatedAt = now
            };
        }

        GpuExecutionPlan Reject(string code, string reason)
        {
            var launch = new GpuLaunchParameters
            {
                Backend = GpuBackends.None, Device = "NONE", GpuLayers = "0", Mode = GpuModes.None, Operation = op,
                Parameters = BuildParameters(request, GpuModes.None, GpuBackends.None, "NONE", "0", op)
            };
            return new GpuExecutionPlan
            {
                Operation = op, ConfiguredMode = configured, RequestedMode = requested, EffectiveMode = GpuModes.None,
                Runnable = false, FallbackUsed = false, FallbackReasonCode = code, FallbackReason = reason,
                SelectedBackend = GpuBackends.None, SelectedDevice = "NONE", Launch = launch,
                AccelerationStatus = GpuAccelerationStatuses.NotImplemented, Diagnostics = diagnostics, CreatedAt = now
            };
        }

        // GPU-шлях недоступний: повернення на CPU лише коли це дозволено (cpuFallback=true) і операція на CPU безпечна.
        GpuExecutionPlan FallbackOrReject(string code, string reason)
        {
            var (cpuStatus, cpuReason) = GpuSupportRules.CpuOperation(op);
            if (!policy.CpuFallback)
            {
                diagnostics.Add("gpuEngine.cpuFallback=false — повернення на CPU заборонено; виконання відхилено.");
                return Reject(GpuFallbackCodes.CpuFallbackDisabled,
                    $"{reason} Повернення на CPU заборонено (gpuEngine.cpuFallback=false).");
            }
            if (cpuStatus != GpuSupportStatuses.Supported)
            {
                diagnostics.Add($"CPU не підтримує операцію {op}: {cpuReason}");
                return Reject(GpuFallbackCodes.OperationNotOnCpu,
                    $"GPU-шлях недоступний ({reason}); CPU не підтримує операцію {op}: {cpuReason}");
            }
            diagnostics.Add($"Fallback на CPU ({code}): {reason}");
            return CpuPlan(true, code, reason);
        }

        // 1. Режим CPU: GPU не використовується; операція має підтримуватися CPU backend.
        if (requested == GpuModes.Cpu)
        {
            var (cpuStatus, cpuReason) = GpuSupportRules.CpuOperation(op);
            if (cpuStatus != GpuSupportStatuses.Supported)
            {
                diagnostics.Add($"операція {op} не підтримується на CPU backend NOMAD: {cpuReason}");
                return Reject(GpuFallbackCodes.OperationNotOnCpu, $"операція {op} не підтримується на CPU backend NOMAD: {cpuReason}");
            }
            diagnostics.Add("режим CPU: GPU не використовується для обчислень.");
            return CpuPlan(false, GpuFallbackCodes.None, "");
        }

        // 2. GPU ENGINE вимкнено конфігурацією: жоден GPU-режим не застосовується.
        if (!policy.Enabled)
        {
            const string reason = "gpuEngine.enabled=false — GPU ENGINE вимкнено конфігурацією; GPU не використовується.";
            diagnostics.Add(reason);
            return FallbackOrReject(GpuFallbackCodes.Disabled, reason);
        }

        // 3. AUTO для загальних GPU-операцій: LLM має окремий адаптивний планувальник GPU-06.
        if (requested == GpuModes.Auto)
        {
            var (cpuStatus, cpuReason) = GpuSupportRules.CpuOperation(op);
            if (cpuStatus != GpuSupportStatuses.Supported)
            {
                diagnostics.Add($"операція {op} не підтримується на CPU backend NOMAD: {cpuReason}");
                return Reject(GpuFallbackCodes.OperationNotOnCpu, $"операція {op} не підтримується на CPU backend NOMAD: {cpuReason}");
            }
            const string reason = "AUTO: для цієї GPU-операції немає зареєстрованого обчислювального GPU-обробника; обрано CPU (ТЗ §4.4). Для LLM рішення приймає GPU-06 за benchmark-профілем.";
            diagnostics.Add(reason);
            return CpuPlan(false, GpuFallbackCodes.AutoCpu, reason);
        }

        // 4. Режими CPU-GPU / GPU: вибір GPU backend.
        var pref = NormalizeBackend(policy.PreferredBackend);
        if (pref == GpuBackends.Cpu)
            return FallbackOrReject(GpuFallbackCodes.PreferredCpu, "gpuEngine.preferredBackend=CPU — GPU backend не вибирається.");
        if (pref != GpuBackends.Auto && !GpuBackends.All.Contains(pref))
            return FallbackOrReject(GpuFallbackCodes.NoGpuBackend, $"невідомий gpuEngine.preferredBackend '{policy.PreferredBackend}'; GPU backend не вибрано.");

        var report = backends();
        if (report is null || report.Backends.Count == 0)
            return FallbackOrReject(GpuFallbackCodes.BackendCheckPending, "перевірка backend не дала результатів (див. /gpu backends).");

        var candidates = pref == GpuBackends.Auto
            ? report.Backends.Where(b => !string.Equals(b.Backend, GpuBackends.Cpu, StringComparison.OrdinalIgnoreCase)).ToList()
            : report.Backends.Where(b => string.Equals(b.Backend, pref, StringComparison.OrdinalIgnoreCase)).ToList();

        if (candidates.Count == 0)
            return FallbackOrReject(GpuFallbackCodes.NoGpuBackend,
                pref == GpuBackends.Auto
                    ? "у перевірці backend немає жодного GPU backend (див. /gpu backends)."
                    : $"backend {pref} відсутній у перевірці backend (див. /gpu backends).");

        bool StatusAllows(string status) => status is GpuSupportStatuses.Supported or GpuSupportStatuses.Partial
            || (status == GpuSupportStatuses.Experimental && policy.AllowExperimental);

        string? EntryStatus(string backend) => report.Matrix.Entries
            .FirstOrDefault(e => string.Equals(e.Backend, backend, StringComparison.OrdinalIgnoreCase) && e.Operation == op)?.Status;

        var usable = candidates.Where(b => StatusAllows(b.SupportStatus) && EntryStatus(b.Backend) is string es && StatusAllows(es)).ToList();
        var summary = string.Join("; ", candidates.Select(b => $"{b.Backend}={b.SupportStatus}"));
        if (usable.Count == 0)
        {
            var experimentalBlocked = !policy.AllowExperimental &&
                candidates.Any(b => b.SupportStatus == GpuSupportStatuses.Experimental || EntryStatus(b.Backend) == GpuSupportStatuses.Experimental);
            if (experimentalBlocked)
                return FallbackOrReject(GpuFallbackCodes.ExperimentalNotAllowed,
                    $"GPU backend має статус EXPERIMENTAL, а gpuEngine.allowExperimental=false ({summary}).");
            if (candidates.Any(b => StatusAllows(b.SupportStatus)))
                return FallbackOrReject(GpuFallbackCodes.OperationUnsupported,
                    $"операція {op} не підтримується GPU backend ({summary}).");
            return FallbackOrReject(GpuFallbackCodes.NoGpuBackend,
                $"жоден GPU backend не здатен виконати операцію {op}: {summary}.");
        }

        var chosen = usable[0];
        var device = PickDevice(chosen, policy.PreferredDevice, out var deviceNote);
        diagnostics.Add($"вибрано GPU backend {chosen.Backend} ({chosen.SupportStatus}); {deviceNote}; операція {op}.");
        if (EntryStatus(chosen.Backend) is string entryStatus && entryStatus != chosen.SupportStatus)
            diagnostics.Add($"матриця сумісності: {chosen.Backend} × {op} = {entryStatus}.");

        var handler = handlers?.FirstOrDefault(h =>
            string.Equals(h.Backend, chosen.Backend, StringComparison.OrdinalIgnoreCase) && h.Operations.Contains(op));
        if (handler is null)
            return FallbackOrReject(GpuFallbackCodes.GpuHandlerMissing,
                $"GPU-обробник для {chosen.Backend} (операція {op}) не зареєстровано: виконання на GPU у NOMAD не реалізовано (GPU-04+).");

        var layers = NormalizeGpuLayers(request.GpuLayers ?? policy.GpuLayers);
        var gpuLaunch = new GpuLaunchParameters
        {
            Backend = chosen.Backend, Device = device, GpuLayers = layers, Mode = requested, Operation = op,
            Parameters = BuildParameters(request, requested, chosen.Backend, device, layers, op)
        };
        return new GpuExecutionPlan
        {
            Operation = op, ConfiguredMode = configured, RequestedMode = requested, EffectiveMode = requested,
            Runnable = true, FallbackUsed = false, FallbackReasonCode = GpuFallbackCodes.None, FallbackReason = "",
            SelectedBackend = chosen.Backend, SelectedDevice = device, Launch = gpuLaunch,
            AccelerationStatus = GpuAccelerationStatuses.NotImplemented, Diagnostics = diagnostics, CreatedAt = now
        };
    }

    /// <summary>План CPU-виконання після збою GPU-обробника під час виконання (Fallback Manager, ТЗ §5.6).</summary>
    public static GpuExecutionPlan WithCpuFallback(GpuExecutionPlan plan, string error, Func<DateTimeOffset> clock)
    {
        var reason = $"GPU-виконання на {plan.SelectedBackend} не вдалося: {error}; операція виконана на CPU.";
        var diagnostics = plan.Diagnostics.ToList();
        diagnostics.Add($"Fallback на CPU ({GpuFallbackCodes.GpuExecutionFailed}): {error}");
        return new GpuExecutionPlan
        {
            Operation = plan.Operation, ConfiguredMode = plan.ConfiguredMode, RequestedMode = plan.RequestedMode,
            EffectiveMode = GpuModes.Cpu, Runnable = true, FallbackUsed = true,
            FallbackReasonCode = GpuFallbackCodes.GpuExecutionFailed, FallbackReason = reason,
            SelectedBackend = GpuBackends.Cpu, SelectedDevice = "CPU",
            Launch = new GpuLaunchParameters
            {
                Backend = GpuBackends.Cpu, Device = "CPU", GpuLayers = "0", Mode = GpuModes.Cpu, Operation = plan.Operation,
                Parameters = new Dictionary<string, string>(plan.Launch.Parameters)
                {
                    ["mode"] = GpuModes.Cpu, ["backend"] = GpuBackends.Cpu, ["device"] = "CPU", ["gpuLayers"] = "0"
                }
            },
            AccelerationStatus = GpuAccelerationStatuses.NotImplemented, Diagnostics = diagnostics,
            CreatedAt = clock().ToString("O")
        };
    }

    private static string NormalizeBackend(string? backend) =>
        string.IsNullOrWhiteSpace(backend) ? GpuBackends.Auto : backend.Trim().ToUpperInvariant();

    private static string Bool(bool value) => value ? "true" : "false";

    internal static string PickDevice(GpuBackendInfo backend, string? preferredDevice, out string note)
    {
        var pref = string.IsNullOrWhiteSpace(preferredDevice) ? "AUTO" : preferredDevice.Trim();
        if (!string.Equals(pref, "AUTO", StringComparison.OrdinalIgnoreCase))
        {
            var exact = backend.Devices.FirstOrDefault(d => string.Equals(d.Name, pref, StringComparison.OrdinalIgnoreCase));
            if (exact is not null) { note = $"пристрій {exact.Name} (запитано {pref})"; return exact.Name; }
            var partial = backend.Devices.FirstOrDefault(d => d.Name.Contains(pref, StringComparison.OrdinalIgnoreCase));
            if (partial is not null) { note = $"пристрій {partial.Name} (запитано {pref})"; return partial.Name; }
            note = $"запитаний пристрій {pref} не знайдено серед пристроїв {backend.Backend}; обрано перший доступний";
        }
        else
        {
            note = "";
        }
        var device = backend.Devices.FirstOrDefault(d => string.Equals(d.DeviceType, "GPU", StringComparison.OrdinalIgnoreCase))
            ?? backend.Devices.FirstOrDefault();
        if (device is null)
        {
            note = (note.Length > 0 ? note + "; " : "") + $"API {backend.Backend} не повернув пристроїв; пристрій UNKNOWN";
            return GpuDetectionStatuses.Unknown;
        }
        note = (note.Length > 0 ? note + "; " : "") + $"пристрій {device.Name} ({device.DeviceType})";
        return device.Name;
    }

    private static IReadOnlyDictionary<string, string> BuildParameters(GpuExecutionRequest request, string mode,
        string backend, string device, string gpuLayers, string op)
    {
        var p = new Dictionary<string, string>
        {
            ["operation"] = op,
            ["mode"] = mode,
            ["backend"] = backend,
            ["device"] = device,
            ["gpuLayers"] = gpuLayers
        };
        if (!string.IsNullOrWhiteSpace(request.ModelId)) p["modelId"] = request.ModelId!;
        if (!string.IsNullOrWhiteSpace(request.ModelFormat)) p["modelFormat"] = request.ModelFormat!;
        if (!string.IsNullOrWhiteSpace(request.Quantization)) p["quantization"] = request.Quantization!;
        if (request.ContextSize is int ctx) p["contextSize"] = ctx.ToString(CultureInfo.InvariantCulture);
        if (request.EstimatedMemoryBytes is ulong mem) p["estimatedMemoryBytes"] = mem.ToString(CultureInfo.InvariantCulture);
        return p;
    }
}

/// <summary>
/// Єдиний сервіс виконання GPU-03: план → обробник backend → результат; Fallback Manager (ТЗ §5.6) —
/// повернення на CPU за помилки/тайм-аут/відсутність GPU-обробника, лише коли це безпечно й дозволено
/// (gpuEngine.cpuFallback=true). Кожен крок журналюється (джерело "gpu") і в system_events (kind="gpu").
/// </summary>
public sealed class GpuExecutionService
{
    public const string LogSource = "gpu";
    public const string EventKind = "gpu";
    public const string EventSource = "gpu-engine";

    private readonly Func<GpuExecutionPolicy> _policy;
    private readonly Func<GpuBackendDiscoveryReport?> _backends;
    private readonly Func<int> _operationTimeoutMs;
    private readonly INomadLog _log;
    private readonly NomadDatabase? _db;
    private readonly Func<DateTimeOffset> _clock;
    private readonly object _lock = new();
    private readonly List<IGpuExecutionHandler> _handlers = new();

    public GpuExecutionService(Func<GpuExecutionPolicy> policy, Func<GpuBackendDiscoveryReport?> backends,
        Func<int> operationTimeoutMs, INomadLog log, NomadDatabase? db, Func<DateTimeOffset> clock)
    {
        _policy = policy ?? throw new ArgumentNullException(nameof(policy));
        _backends = backends ?? throw new ArgumentNullException(nameof(backends));
        _operationTimeoutMs = operationTimeoutMs ?? throw new ArgumentNullException(nameof(operationTimeoutMs));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _db = db;
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    /// <summary>Реєструє обробник backend (повторна реєстрація замінює попередній обробник того ж backend).</summary>
    public void RegisterHandler(IGpuExecutionHandler handler)
    {
        if (handler is null) throw new ArgumentNullException(nameof(handler));
        if (string.IsNullOrWhiteSpace(handler.Backend)) throw new ArgumentException("Обробник має вказати backend.", nameof(handler));
        lock (_lock)
        {
            _handlers.RemoveAll(h => string.Equals(h.Backend, handler.Backend, StringComparison.OrdinalIgnoreCase));
            _handlers.Add(handler);
        }
    }

    public IReadOnlyList<string> RegisteredBackends
    {
        get { lock (_lock) return _handlers.Select(h => h.Backend).ToList(); }
    }

    /// <summary>План виконання без виконання операції.</summary>
    public GpuExecutionPlan Plan(GpuExecutionRequest? request = null)
    {
        var req = request ?? new GpuExecutionRequest();
        lock (_lock)
            return GpuExecutionPlanner.Plan(req, _policy(), _backends, _handlers.ToList(), _clock);
    }

    /// <summary>
    /// Виконує операцію через єдиний інтерфейс. cpuHandler — CPU-обробник викликача (існуючий CPU-рушій NOMAD);
    /// якщо null, використовується зареєстрований обробник CPU. GPU-обробник береться з реєстру (GPU-04+).
    /// </summary>
    public GpuExecutionResult Execute(GpuExecutionRequest? request = null, IGpuExecutionHandler? cpuHandler = null)
    {
        var req = request ?? new GpuExecutionRequest();
        lock (_lock)
        {
            var handlers = _handlers.ToList();
            var policy = _policy();
            var plan = GpuExecutionPlanner.Plan(req, policy, _backends, handlers, _clock);
            var cpu = cpuHandler ?? handlers.FirstOrDefault(h => string.Equals(h.Backend, GpuBackends.Cpu, StringComparison.OrdinalIgnoreCase));
            return Run(req, plan, policy, handlers, cpu);
        }
    }

    private GpuExecutionResult Run(GpuExecutionRequest request, GpuExecutionPlan plan, GpuExecutionPolicy policy,
        IReadOnlyList<IGpuExecutionHandler> handlers, IGpuExecutionHandler? cpu)
    {
        var sw = Stopwatch.StartNew();
        _log.Info(LogSource,
            $"Виконання операції {plan.Operation}: режим запиту {plan.RequestedMode}; фактичний режим {plan.EffectiveMode}; " +
            $"backend {plan.SelectedBackend}; пристрій {plan.SelectedDevice}; запуск: mode={plan.Launch.Mode}, " +
            $"backend={plan.Launch.Backend}, device={plan.Launch.Device}, gpuLayers={plan.Launch.GpuLayers}.");
        if (plan.FallbackUsed)
            _log.Warn(LogSource, $"Fallback на CPU ({plan.FallbackReasonCode}): {plan.FallbackReason}");

        GpuExecutionResult result;
        if (!plan.Runnable)
        {
            _log.Warn(LogSource, $"Виконання операції {plan.Operation} відхилено планом ({plan.FallbackReasonCode}): {plan.FallbackReason}");
            result = new GpuExecutionResult
            {
                Status = GpuExecutionStatuses.Rejected, BackendUsed = GpuBackends.None, ModeUsed = GpuModes.None,
                Plan = plan, FallbackUsed = false, FallbackReason = plan.FallbackReason, Attempts = 0
            };
        }
        else if (string.Equals(plan.SelectedBackend, GpuBackends.Cpu, StringComparison.OrdinalIgnoreCase))
        {
            result = RunOnCpu(request, plan, cpu, plan.FallbackReason, plan.FallbackUsed);
        }
        else
        {
            result = RunOnGpu(request, plan, policy, handlers, cpu);
        }

        sw.Stop();
        result = result with { DurationMs = sw.ElapsedMilliseconds };
        var tail = $"Виконання операції {plan.Operation} завершено: статус {result.Status}; backend {result.BackendUsed}; " +
                   $"режим {result.ModeUsed}; спроби {result.Attempts}; тривалість {result.DurationMs.ToString(CultureInfo.InvariantCulture)} мс.";
        if (result.FallbackUsed) tail += $" Fallback: {result.FallbackReason}";
        if (!string.IsNullOrEmpty(result.Error)) tail += $" Помилка: {result.Error}";
        if (result.Status == GpuExecutionStatuses.Failed) _log.Warn(LogSource, tail);
        else _log.Info(LogSource, tail);
        RecordEvent(result);
        return result;
    }

    private GpuExecutionResult RunOnCpu(GpuExecutionRequest request, GpuExecutionPlan plan, IGpuExecutionHandler? cpu,
        string fallbackReason, bool fallbackUsed)
    {
        if (cpu is null)
        {
            _log.Warn(LogSource, $"Операція {plan.Operation}: CPU-обробник не надано; виконання неможливе.");
            return new GpuExecutionResult
            {
                Status = GpuExecutionStatuses.Failed, BackendUsed = GpuBackends.None, ModeUsed = GpuModes.None,
                Plan = plan, FallbackUsed = fallbackUsed, FallbackReason = fallbackReason,
                Error = "CPU-обробник не надано.", Attempts = 0
            };
        }

        var outcome = Invoke(cpu, request, plan, 0);
        if (outcome.Ok)
            return new GpuExecutionResult
            {
                Status = fallbackUsed ? GpuExecutionStatuses.FallbackOk : GpuExecutionStatuses.Ok,
                BackendUsed = GpuBackends.Cpu, ModeUsed = GpuModes.Cpu, Plan = plan, FallbackUsed = fallbackUsed,
                FallbackReason = fallbackReason, Output = outcome.Result?.Output, Attempts = 1
            };
        return new GpuExecutionResult
        {
            Status = GpuExecutionStatuses.Failed, BackendUsed = GpuBackends.Cpu, ModeUsed = GpuModes.Cpu, Plan = plan,
            FallbackUsed = fallbackUsed, FallbackReason = fallbackReason, Error = outcome.Error, Attempts = 1
        };
    }

    private GpuExecutionResult RunOnGpu(GpuExecutionRequest request, GpuExecutionPlan plan, GpuExecutionPolicy policy,
        IReadOnlyList<IGpuExecutionHandler> handlers, IGpuExecutionHandler? cpu)
    {
        var gpu = handlers.FirstOrDefault(h =>
            string.Equals(h.Backend, plan.SelectedBackend, StringComparison.OrdinalIgnoreCase) && h.Operations.Contains(plan.Operation));
        var outcome = gpu is null
            ? new Invocation(false, null, $"GPU-обробник для {plan.SelectedBackend} не зареєстровано.")
            : Invoke(gpu, request, plan, _operationTimeoutMs());

        if (outcome.Ok)
            return new GpuExecutionResult
            {
                Status = GpuExecutionStatuses.Ok, BackendUsed = plan.SelectedBackend, ModeUsed = plan.EffectiveMode,
                Plan = plan, FallbackUsed = false, Output = outcome.Result?.Output, Attempts = 1
            };

        var error = outcome.Error ?? "невідома помилка GPU-обробника";
        _log.Warn(LogSource, $"Операція {plan.Operation} на {plan.SelectedBackend} не вдалася: {error}");
        if (!policy.CpuFallback)
            return new GpuExecutionResult
            {
                Status = GpuExecutionStatuses.Failed, BackendUsed = plan.SelectedBackend, ModeUsed = plan.EffectiveMode,
                Plan = plan, Error = error + " Повернення на CPU заборонено (gpuEngine.cpuFallback=false).", Attempts = 1
            };
        if (cpu is null)
            return new GpuExecutionResult
            {
                Status = GpuExecutionStatuses.Failed, BackendUsed = plan.SelectedBackend, ModeUsed = plan.EffectiveMode,
                Plan = plan, Error = error + " Fallback неможливий: CPU-обробник не надано.", Attempts = 1
            };
        var (cpuStatus, cpuReason) = GpuSupportRules.CpuOperation(plan.Operation);
        if (cpuStatus != GpuSupportStatuses.Supported)
            return new GpuExecutionResult
            {
                Status = GpuExecutionStatuses.Failed, BackendUsed = plan.SelectedBackend, ModeUsed = plan.EffectiveMode,
                Plan = plan, Error = error + $" Fallback неможливий: операція {plan.Operation} не підтримується на CPU ({cpuReason}).", Attempts = 1
            };

        _log.Warn(LogSource, $"Fallback на CPU ({GpuFallbackCodes.GpuExecutionFailed}): {error}");
        var cpuPlan = GpuExecutionPlanner.WithCpuFallback(plan, error, _clock);
        var cpuOutcome = Invoke(cpu, request, cpuPlan, 0);
        if (cpuOutcome.Ok)
            return new GpuExecutionResult
            {
                Status = GpuExecutionStatuses.FallbackOk, BackendUsed = GpuBackends.Cpu, ModeUsed = GpuModes.Cpu,
                Plan = cpuPlan, FallbackUsed = true, FallbackReason = cpuPlan.FallbackReason,
                Output = cpuOutcome.Result?.Output, Attempts = 2
            };
        return new GpuExecutionResult
        {
            Status = GpuExecutionStatuses.Failed, BackendUsed = GpuBackends.Cpu, ModeUsed = GpuModes.Cpu, Plan = cpuPlan,
            FallbackUsed = true, FallbackReason = cpuPlan.FallbackReason,
            Error = $"GPU: {error}; CPU: {cpuOutcome.Error}", Attempts = 2
        };
    }

    private readonly record struct Invocation(bool Ok, GpuExecutionResult? Result, string? Error);

    private static Invocation Invoke(IGpuExecutionHandler handler, GpuExecutionRequest request, GpuExecutionPlan plan, int timeoutMs)
    {
        GpuExecutionResult? Run() => handler.Execute(request, plan);
        try
        {
            // Тайм-аут застосовується до GPU-обробника (gpuEngine.operationTimeoutMs); CPU-обробник — синхронний in-process.
            if (timeoutMs <= 0 || string.Equals(handler.Backend, GpuBackends.Cpu, StringComparison.OrdinalIgnoreCase))
                return Interpret(Run());
            var task = Task.Run(Run);
            if (!task.Wait(timeoutMs))
                return new Invocation(false, null, $"перевищено тайм-аут операції ({timeoutMs.ToString(CultureInfo.InvariantCulture)} мс, gpuEngine.operationTimeoutMs).");
            return Interpret(task.Result);
        }
        catch (AggregateException ex)
        {
            var inner = ex.InnerException ?? ex;
            return new Invocation(false, null, $"виняток обробника {handler.Backend}: {inner.GetType().Name}: {inner.Message}");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new Invocation(false, null, $"виняток обробника {handler.Backend}: {ex.GetType().Name}: {ex.Message}");
        }

        static Invocation Interpret(GpuExecutionResult? r)
        {
            if (r is null) return new Invocation(false, null, "обробник не повернув результат.");
            if (r.Status == GpuExecutionStatuses.Failed)
                return new Invocation(false, r, string.IsNullOrWhiteSpace(r.Error) ? "обробник повернув статус FAILED." : r.Error);
            return new Invocation(true, r, null);
        }
    }

    private void RecordEvent(GpuExecutionResult result)
    {
        if (_db is null) return;
        try
        {
            var plan = result.Plan;
            var meta = new Dictionary<string, string>
            {
                ["operation"] = plan.Operation,
                ["status"] = result.Status,
                ["requestedMode"] = plan.RequestedMode,
                ["effectiveMode"] = plan.EffectiveMode,
                ["backend"] = result.BackendUsed,
                ["modeUsed"] = result.ModeUsed,
                ["fallback"] = plan.FallbackReasonCode,
                ["attempts"] = result.Attempts.ToString(CultureInfo.InvariantCulture),
                ["durationMs"] = result.DurationMs.ToString(CultureInfo.InvariantCulture)
            };
            _db.RecordSystemEvent(EventKind, EventSource,
                $"Виконання операції {plan.Operation}: {result.Status}; backend {result.BackendUsed}; режим {result.ModeUsed}", meta);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { /* журнал не має ламати виконання */ }
    }
}

/// <summary>
/// Службовий CPU-обробник для діагностичної команди /gpu exec: підтверджує, що єдиний інтерфейс виконання
/// доходить до CPU backend. Не виконує LLM-інференсу і не замінює реальний CPU-рушій NOMAD.
/// </summary>
public sealed class GpuCpuDiagnosticHandler : IGpuExecutionHandler
{
    public static readonly GpuCpuDiagnosticHandler Instance = new();

    public string Backend => GpuBackends.Cpu;

    public IReadOnlyList<string> Operations { get; } = new[]
    {
        GpuOperations.LlmInference, GpuOperations.Embeddings, GpuOperations.VectorSearch
    };

    public GpuExecutionResult Execute(GpuExecutionRequest request, GpuExecutionPlan plan)
    {
        if (!Operations.Contains(plan.Operation))
            return new GpuExecutionResult
            {
                Status = GpuExecutionStatuses.Failed, BackendUsed = GpuBackends.Cpu, ModeUsed = GpuModes.Cpu, Plan = plan,
                Error = $"операція {plan.Operation} не підтримується діагностичним CPU-обробником."
            };
        var sb = new StringBuilder();
        sb.Append("cpu-diagnostic: operation=").Append(plan.Operation);
        sb.Append("; modelId=").Append(string.IsNullOrWhiteSpace(request.ModelId) ? "—" : request.ModelId);
        sb.Append("; modelFormat=").Append(string.IsNullOrWhiteSpace(request.ModelFormat) ? "—" : request.ModelFormat);
        sb.Append("; quantization=").Append(string.IsNullOrWhiteSpace(request.Quantization) ? "—" : request.Quantization);
        sb.Append("; contextSize=").Append(request.ContextSize?.ToString(CultureInfo.InvariantCulture) ?? "—");
        sb.Append("; gpuLayers=").Append(plan.Launch.GpuLayers);
        sb.Append("; (діагностичне виконання через єдиний інтерфейс GPU ENGINE; LLM не запускався)");
        return new GpuExecutionResult
        {
            Status = GpuExecutionStatuses.Ok, BackendUsed = GpuBackends.Cpu, ModeUsed = GpuModes.Cpu, Plan = plan,
            Output = sb.ToString(), Attempts = 1
        };
    }
}
