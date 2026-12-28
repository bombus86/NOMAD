using System.Security.Cryptography;
using System.Text;
using Nomad.Core;
using Nomad.Core.Configuration;
using Nomad.Core.Errors;
using Nomad.Core.Logging;
using Nomad.Core.Resources;

namespace Nomad.Ai;

internal enum TaskComplexity
{
    Light,
    Normal,
    Complex
}

internal sealed record TaskHint(TaskComplexity Complexity)
{
    public static readonly TaskHint Generic = new(TaskComplexity.Normal);

    private static readonly string[] ComplexMarkers =
    {
        "детальн", "докладн", "покроков", "есе", "реферат", "проаналізуй", "порівняй", "поясни", "обґрунтуй",
        "напиши функцію", "програм", "інструкці", "склади план", "detailed", "explain", "compare", "analyze",
        "step by step", "essay", "report", "implement", "подробно", "объясни", "сравни", "анализ", "подробн"
    };

    public static TaskHint FromMessages(IReadOnlyList<LlmMessage> messages)
    {
        var lastUser = "";
        for (var i = messages.Count - 1; i >= 0; i--)
        {
            if (messages[i].Role == "user" && !string.IsNullOrWhiteSpace(messages[i].Content))
            {
                lastUser = messages[i].Content;
                break;
            }
        }
        return new TaskHint(Classify(lastUser));
    }

    public static TaskComplexity Classify(string? text)
    {
        var value = (text ?? "").Trim();
        if (value.Length == 0) return TaskComplexity.Normal;
        var lower = value.ToLowerInvariant();
        if (ComplexMarkers.Any(m => lower.Contains(m, StringComparison.Ordinal))) return TaskComplexity.Complex;
        return value.Length <= 220 ? TaskComplexity.Light : TaskComplexity.Normal;
    }
}

/// <summary>
/// Локальний AI-провайдер NOMAD (AI-LOCAL-01): llama.cpp (llama-server, CPU-only, loopback),
/// каталог GGUF-моделей, режими AUTO/BASIC/MANUAL, ресурсні перевірки, керування життєвим циклом runtime.
/// Реалізує ILlmProvider, тому NOMAD CHAT працює з ним через наявний інтерфейс без змін Chat Core.
/// </summary>
public sealed class LocalAiService : ILlmProvider, IAdaptiveLlmControl, IDisposable
{
    public const string ProviderId = "llama.cpp";
    private const string KeyMode = "ai.mode";
    private const string KeySelected = "ai.selectedModel";
    private const string KeySelectedName = "ai.selectedModelName";
    private const int CatalogTtlMs = 2000;
    private const int StartBackoffSeconds = 60;

    private readonly NomadPaths _paths;
    private readonly NomadConfig _config;
    private readonly ResourcePolicy _resources;
    private readonly INomadLog _log;
    private readonly IAiSettingsStore _settings;
    private readonly object _scanLock = new();
    private readonly object _sync = new();
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly HttpClient _http;
    private readonly Dictionary<string, string> _versionCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string Stamp, GgufHeaderInfo Header)> _inspectionCache = new(StringComparer.OrdinalIgnoreCase);

    private CatalogSnapshot? _catalog;
    private AiMode _mode;
    private string? _selectedModelId;
    private string? _selectedModelName;
    private LlamaServerProcess? _process;
    private AiModelInfo? _loadedModel;
    private AiErrorInfo? _lastError;
    private string? _loadingModelName;
    private int _activeRequests;
    private bool _userStopped;
    // GPU-04: останній план запуску моделі та моделі, для яких GPU-запуск уже збоїв (наступний запуск — CPU).
    private AiGpuLaunchInfo? _launchInfo;
    private readonly Dictionary<string, string> _gpuLaunchFailures = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _lastStartFailureAt;
    private string? _lastStartFailureCode;
    private string? _lastStartFailureMessage;
    private string? _lastStartFailureModelId;
    private string? _residencyKey;
    private bool _disposed;

    public LocalAiService(NomadPaths paths, NomadConfig config, ResourcePolicy resources, INomadLog log, IAiSettingsStore settings)
    {
        _paths = paths;
        _config = config;
        _resources = resources;
        _log = log;
        _settings = settings;
        _http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };

        var persistedMode = ParseMode(_settings.GetValue(KeyMode));
        _mode = persistedMode ?? AiModes.Parse(_config.Ai.DefaultMode);
        var persistedSelected = _settings.GetValue(KeySelected);
        _selectedModelId = string.IsNullOrWhiteSpace(persistedSelected) ? null : persistedSelected!.Trim();
        var persistedName = _settings.GetValue(KeySelectedName);
        _selectedModelName = string.IsNullOrWhiteSpace(persistedName) ? null : persistedName!.Trim();

        // Первинне виявлення: журналюємо фактичний стан runtime і каталогу (без вмісту розмов).
        var snapshot = Refresh(force: true);
        var compatible = CompatibleModels(snapshot).Count;
        if (snapshot.Runtime.Found)
            _log.Info("ai", $"Виявлено runtime llama.cpp: {snapshot.Runtime.Path} (версія {snapshot.Runtime.Version}, джерело: {snapshot.Runtime.Source}).");
        else
            _log.Warn("ai", snapshot.Runtime.Detail);
        _log.Info("ai", $"Каталог GGUF-моделей: знайдено {snapshot.Entries.Count} (сумісних {compatible}); " +
                       $"внутрішній каталог: {snapshot.Directories.Internal}; зовнішні: {(snapshot.Directories.External.Count == 0 ? "немає" : string.Join(", ", snapshot.Directories.External))}" +
                       (snapshot.Directories.Missing.Count == 0 ? "" : $"; відсутні: {string.Join(", ", snapshot.Directories.Missing)}") + ". " +
                       $"Режим AI: {_mode}.");
    }

    /// <summary>
    /// GPU-04: планувальник запуску моделі з GPU offloading (реалізує NOMAD GPU ENGINE — GpuModule).
    /// null — GPU ENGINE не підключено: LLM запускається на CPU-only (типова поведінка AI-LOCAL-01).
    /// </summary>
    public ILlmGpuOffloadPlanner? GpuPlanner { get; set; }

    /// <summary>
    /// Wave 1: координатор резидентної пам'яті GPU ENGINE (GpuMemoryResidency). Реєструє завантажену модель,
    /// позначає активні запити (pin) і не дозволяє вивантажити модель під час виконання/активних запитів.
    /// </summary>
    public IGpuResidencyCoordinator? Residency { get; set; }

    // ==================== ILlmProvider ====================

    public string Id => ProviderId;

    public bool IsConfigured
    {
        get
        {
            if (_disposed) return false;
            var snapshot = Refresh(force: false);
            return snapshot.Runtime.Found && CompatibleModels(snapshot).Count > 0;
        }
    }

    public string Status => ComputeStatus(Refresh(force: false)).Status;
    public string StatusDetail => ComputeStatus(Refresh(force: false)).Detail;

    public AiMode Mode
    {
        get { lock (_sync) return _mode; }
    }

    public string ModuleStatus => Refresh(force: false).Runtime.Found ? "READY" : "LIMITED";

    public string ModuleDetail
    {
        get
        {
            var snapshot = Refresh(force: false);
            var compatible = CompatibleModels(snapshot).Count;
            string loaded;
            lock (_sync) loaded = _loadedModel?.Name ?? "немає";
            AiGpuLaunchInfo? gpu;
            lock (_sync) gpu = _launchInfo;
            var launchNote = gpu is { GpuLayers: > 0 }
                ? $"GPU offload: {gpu.GpuLayers} шар(ів), backend {gpu.Backend}, пристрій {gpu.Device}"
                : "CPU-only (GPU-04: GPU offload — за планом GPU ENGINE)";
            return $"Локальний AI (AI-LOCAL-01: llama.cpp, офлайн; {launchNote}): runtime " +
                   $"{(snapshot.Runtime.Found ? $"знайдено (версія {snapshot.Runtime.Version})" : "не знайдено")}; " +
                   $"GGUF-моделей: {snapshot.Entries.Count} (сумісних {compatible}); режим {Mode}; поточна модель: {loaded}. " +
                   "За відсутності runtime або моделі NOMAD CHAT працює в базовому режимі без LLM.";
        }
    }

    // ==================== public state / control ====================

    public LocalAiState GetState()
    {
        var snapshot = Refresh(force: false);
        return BuildState(snapshot);
    }

    public AiModelsResponse ListModels()
    {
        var snapshot = Refresh(force: true);
        var compatible = CompatibleModels(snapshot).Count;
        lock (_sync)
        {
            return new AiModelsResponse
            {
                Count = snapshot.Entries.Count,
                AvailableCount = compatible,
                Mode = _mode.ToString(),
                SelectedModelId = _selectedModelId,
                CurrentModelId = _loadedModel?.Id,
                Runtime = snapshot.Runtime,
                Directories = snapshot.Directories,
                Models = snapshot.Entries.Select(e => e.Info).ToList()
            };
        }
    }

    public AiCurrentModelResponse GetCurrent()
    {
        var snapshot = Refresh(force: false);
        lock (_sync)
        {
            var current = _process is { HasExited: false } ? _loadedModel : null;
            var selected = _selectedModelId is null
                ? null
                : snapshot.Entries.FirstOrDefault(e => e.Info.Id == _selectedModelId)?.Info;
            return new AiCurrentModelResponse
            {
                Loaded = current != null,
                Mode = _mode.ToString(),
                SelectedModelId = _selectedModelId,
                CurrentModelId = current?.Id,
                Model = current ?? selected,
                Gpu = current is not null ? (_launchInfo ?? AiGpuLaunchInfo.Cpu()) : null
            };
        }
    }

    public LocalAiState SetMode(string? mode)
    {
        var parsed = ParseMode(mode) ?? throw new LocalAiException(NomadErrorCodes.AiInvalidMode,
            $"Невідомий режим AI «{mode}». Дозволено: AUTO, BASIC, MANUAL.", severity: ErrorSeverity.Low);
        lock (_sync)
        {
            var old = _mode;
            _mode = parsed;
            _settings.SetValue(KeyMode, parsed.ToString());
            if (parsed == AiMode.MANUAL && _selectedModelId is null && _loadedModel is not null)
            {
                _selectedModelId = _loadedModel.Id;
                _selectedModelName = _loadedModel.Name;
                _settings.SetValue(KeySelected, _selectedModelId);
                _settings.SetValue(KeySelectedName, _selectedModelName);
            }
            _log.Info("ai", $"Режим AI змінено: {old} → {parsed}.");
        }
        return GetState();
    }

    public LocalAiState SelectModel(string? idOrName)
    {
        _lifecycle.Wait();
        try
        {
            SelectModelCore(idOrName);
            return GetState();
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    private void SelectModelCore(string? idOrName)
    {
        var raw = (idOrName ?? "").Trim();
        if (raw.Length == 0)
            throw new LocalAiException(NomadErrorCodes.ValidationFailed,
                "Не вказано модель. Використання: /ai select <id|номер|назва файлу>; список: /ai models.",
                severity: ErrorSeverity.Low);

        var snapshot = Refresh(force: true);
        var entry = ResolveEntry(snapshot, raw)
                    ?? throw new LocalAiException(NomadErrorCodes.AiModelNotFound,
                        $"Модель «{raw}» не знайдена в каталозі. Список моделей: /ai models або GET /api/ai/models.");
        if (entry.Info.Status is AiModelStatuses.Incompatible or AiModelStatuses.Unreadable or AiModelStatuses.Missing)
            throw new LocalAiException(NomadErrorCodes.AiModelIncompatible,
                $"Модель «{entry.Info.Name}» несумісна: {entry.Info.Reason}");

        lock (_sync)
        {
            _selectedModelId = entry.Info.Id;
            _selectedModelName = entry.Info.Name;
            _mode = AiMode.MANUAL;
            _settings.SetValue(KeySelected, entry.Info.Id);
            _settings.SetValue(KeySelectedName, entry.Info.Name);
            _settings.SetValue(KeyMode, nameof(AiMode.MANUAL));
            _log.Info("ai", $"Вибрано локальну модель «{entry.Info.Name}» ({entry.Info.Id}, {entry.Info.FileName}); режим AI: MANUAL.");
        }
    }

    public async Task<LocalAiState> StartAsync(string? modelIdOrName = null, CancellationToken cancellationToken = default)
    {
        await _lifecycle.WaitAsync(cancellationToken);
        try
        {
            if (!string.IsNullOrWhiteSpace(modelIdOrName))
                SelectModelCore(modelIdOrName);
            await EnsureStartedCoreAsync(TaskHint.Generic, force: true, cancellationToken);
            return GetState();
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    public LocalAiState Stop()
    {
        _lifecycle.Wait();
        try
        {
            lock (_sync)
            {
                if (_process is not null)
                {
                    StopProcessLockedCore("зупинка користувачем");
                    _userStopped = true;
                    _lastError = null;
                    _log.Info("ai", "Модель зупинено користувачем; runtime llama.cpp завершено.");
                }
                else
                {
                    _userStopped = true;
                    _log.Info("ai", "Зупинка моделі: runtime не запущено.");
                }
            }
            return GetState();
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    // ==================== generation ====================

    public async Task<LlmResponse?> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
    {
        if (_disposed) return null;
        var hint = TaskHint.FromMessages(request.Messages);

        LlamaServerProcess proc;
        string? modelName;
        IDisposable? residencyLease = null;
        await _lifecycle.WaitAsync(cancellationToken);
        try
        {
            try
            {
                proc = await EnsureStartedCoreAsync(hint, force: false, cancellationToken);
            }
            catch (LocalAiException ex)
            {
                RecordError(ex);
                _log.Warn("ai", $"Локальна модель недоступна для генерації [{ex.Code}]: {ex.Message}");
                throw;
            }
            // Wave 1: _activeRequests++ і pin резидентної моделі виконуються ПІД _lifecycle (до звільнення),
            // щоб ReleaseResident/Stop не могли зупинити runtime між EnsureStarted і початком запиту.
            string? key;
            lock (_sync)
            {
                modelName = _loadedModel?.Name;
                _activeRequests++;
                key = _residencyKey;
            }
            if (key is not null) residencyLease = Residency?.BeginRequest(key, "LLM_INFERENCE");
        }
        finally
        {
            _lifecycle.Release();
        }

        try
        {
            var response = await proc.CompleteAsync(_http, request, cancellationToken);
            lock (_sync)
            {
                if (ReferenceEquals(_process, proc)) _lastError = null;
            }
            return response with { Model = modelName };
        }
        catch (LocalAiException ex)
        {
            if (ex.Code == NomadErrorCodes.AiRuntimeCrashed)
            {
                lock (_sync)
                {
                    if (ReferenceEquals(_process, proc)) HandleCrashLockedCore(proc);
                }
            }
            RecordError(ex);
            _log.Warn("ai", $"Помилка генерації локальної моделі [{ex.Code}]: {ex.Message}");
            throw;
        }
        finally
        {
            residencyLease?.Dispose();
            lock (_sync)
            {
                if (_activeRequests > 0) _activeRequests--;
            }
        }
    }

    private async Task<LlamaServerProcess> EnsureStartedCoreAsync(TaskHint hint, bool force, CancellationToken cancellationToken)
    {
        var snapshot = Refresh(force: true);
        var runtime = snapshot.Runtime;

        LlamaServerProcess? existing;
        AiModelInfo? loaded;
        AiMode mode;
        lock (_sync)
        {
            existing = _process;
            loaded = _loadedModel;
            mode = _mode;
        }

        if (existing is not null)
        {
            if (existing.HasExited)
            {
                lock (_sync)
                {
                    if (ReferenceEquals(_process, existing)) HandleCrashLockedCore(existing);
                }
            }
            else
            {
                // Уже запущений runtime: AUTO/BASIC використовують завантажену модель повторно (без перезапусків на кожне повідомлення).
                if (mode != AiMode.MANUAL) return existing;
                var desired = ResolveSelectedEntry(snapshot, loaded?.Id);
                if (desired is not null && desired.Info.Id == loaded?.Id) return existing;
                lock (_sync) StopProcessLockedCore("перемикання на іншу модель");
            }
        }

        if (!runtime.Found)
        {
            var ex = new LocalAiException(NomadErrorCodes.AiRuntimeNotFound, runtime.Detail, severity: ErrorSeverity.High);
            RecordError(ex);
            throw ex;
        }

        var compatible = CompatibleModels(snapshot);
        if (compatible.Count == 0)
        {
            var ex = new LocalAiException(NomadErrorCodes.AiUnavailable, BuildNoModelsMessage(snapshot));
            RecordError(ex);
            throw ex;
        }

        var resources = _resources.Snapshot();
        var entry = ChooseModel(snapshot, hint, resources, mode);
        if (entry is null)
            throw new LocalAiException(NomadErrorCodes.AiUnavailable, "Не вдалося вибрати модель для запуску.");

        // Обмеження повторних спроб: після невдалого запуску тієї самої моделі автоматичні спроби припиняються на 60 с.
        if (!force)
        {
            lock (_sync)
            {
                if (_lastStartFailureCode is not null && _lastStartFailureModelId == entry.Info.Id &&
                    _lastStartFailureAt != default &&
                    DateTimeOffset.UtcNow - _lastStartFailureAt < TimeSpan.FromSeconds(StartBackoffSeconds))
                {
                    throw new LocalAiException(_lastStartFailureCode,
                        _lastStartFailureMessage ?? "Запуск моделі нещодавно завершився помилкою; повторна спроба обмежена.");
                }
            }
        }

        var check = CheckResources(entry.Info, resources, mode);
        if (!check.CanStart)
        {
            var ex = new LocalAiException(NomadErrorCodes.AiInsufficientRam, check.Explanation);
            RecordError(ex);
            _log.Warn("ai", check.Explanation);
            throw ex;
        }

        var exeFull = _paths.Resolve(runtime.Path);
        var ctx = ChooseContext(entry.Info, mode, resources);
        var timeout = 30 + (int)Math.Min(150, entry.Info.SizeBytes / 1048576 / 8);
        ulong? availRamBytes = resources.AvailableRamGb > 0
            ? (ulong)Math.Min(ulong.MaxValue, resources.AvailableRamGb * 1073741824d)
            : null;
        string? gpuFailure = null;
        lock (_sync) _gpuLaunchFailures.TryGetValue(entry.Info.Id, out gpuFailure);

        // GPU-04: параметри запуску (backend, пристрій, gpuLayers, KV-cache) формує GPU ENGINE; без нього — CPU-only.
        var request = new LlmGpuOffloadRequest
        {
            Operation = "LLM_INFERENCE",
            ModelId = entry.Info.Id,
            ModelName = entry.Info.Name,
            ModelPath = entry.FullPath,
            ModelFormat = entry.Info.Format,
            Quantization = entry.Info.Quantization,
            Architecture = entry.Info.Architecture,
            LayerCount = entry.Info.LayerCount,
            EmbeddingLength = entry.Info.EmbeddingLength,
            ContextSize = ctx,
            ModelSizeBytes = entry.Info.SizeBytes,
            EstimatedMemoryBytes = entry.Info.EstimatedMemoryMb is int estMb ? (ulong)Math.Max(0, estMb) * 1048576UL : null,
            AvailableRamBytes = availRamBytes,
            RuntimePath = exeFull,
            ForceCpu = gpuFailure is not null,
            FailureReason = gpuFailure
        };
        var plan = PlanLlmLaunchSafe(GpuPlanner, request);
        if (!plan.Runnable)
        {
            var blocked = new LocalAiException(NomadErrorCodes.AiGpuUnavailable,
                $"GPU-режим недоступний, а повернення на CPU заборонено (gpuEngine.cpuFallback=false): " +
                $"{plan.FallbackReasonCode}: {plan.FallbackReason}",
                severity: ErrorSeverity.High);
            RecordError(blocked);
            _log.Error("ai", $"Не вдалося запустити модель «{entry.Info.Name}» [{blocked.Code}]: {blocked.Message}");
            throw blocked;
        }

        var launchDesc = plan.GpuLayers > 0
            ? $"GPU offload: backend={plan.Backend}, device={plan.Device}, gpuLayers={plan.GpuLayers}" +
              (plan.TotalLayers is int totalL ? $"/{totalL}" : "") + $", kvCache={plan.KvCacheType}"
            : "CPU-only (без GPU offload)";
        if (plan.FallbackUsed)
            launchDesc += $"; fallback: {plan.FallbackReasonCode} — {plan.FallbackReason}";
        _log.Info("ai", $"Запуск локальної моделі «{entry.Info.Name}» ({entry.Info.FileName}, {entry.Info.SizeMb:0} МБ): " +
                        $"runtime={runtime.Path}, ctx={ctx}, threads={check.Threads}; {launchDesc}.");

        LlamaServerProcess proc;
        lock (_sync) _loadingModelName = entry.Info.Name;
        try
        {
            var started = await StartModelProcessAsync(request, plan, entry, exeFull, ctx, check.Threads, timeout, cancellationToken);
            proc = started.Process;
            plan = started.Plan;
        }
        catch (LocalAiException ex)
        {
            lock (_sync)
            {
                _lastStartFailureAt = DateTimeOffset.UtcNow;
                _lastStartFailureCode = ex.Code;
                _lastStartFailureMessage = ex.Message;
                _lastStartFailureModelId = entry.Info.Id;
            }
            RecordError(ex);
            _log.Error("ai", $"Не вдалося запустити модель «{entry.Info.Name}» [{ex.Code}]: {ex.Message}");
            throw;
        }
        finally
        {
            lock (_sync) _loadingModelName = null;
        }

        lock (_sync)
        {
            _process = proc;
            _loadedModel = entry.Info;
            _launchInfo = AiGpuLaunchInfo.FromPlan(plan);
            _userStopped = false;
            _lastError = null;
            _lastStartFailureAt = default;
            _lastStartFailureCode = null;
            _lastStartFailureMessage = null;
            _lastStartFailureModelId = null;
            _resources.SetModelFootprint("llm", EstimateMb(entry.Info));
            _residencyKey = null;
            try { _residencyKey = Residency?.Register(BuildResidencyRequest(request, plan)); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { _log.Warn("ai", $"Реєстрація резидентної пам'яті LLM не вдалася: {ex.GetType().Name}."); }
            if (_mode == AiMode.MANUAL && _selectedModelId is null)
            {
                _selectedModelId = entry.Info.Id;
                _selectedModelName = entry.Info.Name;
                _settings.SetValue(KeySelected, _selectedModelId);
                _settings.SetValue(KeySelectedName, _selectedModelName);
            }
        }
        _log.Info("ai", $"Локальну модель «{entry.Info.Name}» завантажено: pid={proc.ProcessId}, endpoint={proc.Endpoint} (loopback), " +
                        $"ctx={proc.ContextSize}, threads={proc.Threads}, {LaunchText(proc)}, час запуску {(DateTimeOffset.Now - proc.StartedAt).TotalSeconds:0.0} с.");
        return proc;
    }

    private sealed record StartedModel(LlamaServerProcess Process, LlmGpuLaunchPlan Plan);

    private LlmGpuLaunchPlan PlanLlmLaunchSafe(ILlmGpuOffloadPlanner? planner, LlmGpuOffloadRequest request)
    {
        if (planner is null) return CpuLaunchPlan(request, false, LlmGpuFallbackCodes.None, "");
        try
        {
            return planner.PlanLlmLaunch(request) ?? CpuLaunchPlan(request, true, LlmGpuFallbackCodes.GpuExecutionFailed,
                "планувальник GPU ENGINE не повернув план; обрано CPU.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Warn("ai", $"Помилка планувальника GPU ENGINE: {ex.GetType().Name}: {ex.Message}; обрано CPU (fallback).");
            return CpuLaunchPlan(request, true, LlmGpuFallbackCodes.GpuExecutionFailed,
                $"помилка планувальника GPU ENGINE: {ex.Message}; обрано CPU.");
        }
    }

    private static LlmGpuLaunchPlan CpuLaunchPlan(LlmGpuOffloadRequest request, bool fallback, string code, string reason)
    {
        var detail = request.ForceCpu && !string.IsNullOrWhiteSpace(request.FailureReason)
            ? $"GPU-запуск не вдався: {request.FailureReason}; обрано CPU."
            : reason;
        return new LlmGpuLaunchPlan
        {
            Runnable = true, Mode = "CPU", RequestedMode = "CPU", Backend = "CPU", Device = "CPU", DeviceArgument = "",
            GpuLayers = 0, TotalLayers = request.LayerCount, GpuLayersSetting = "0", KvCacheType = "AUTO",
            AccelerationStatus = "NOT_IMPLEMENTED", FallbackUsed = fallback, FallbackReasonCode = code,
            FallbackReason = detail, CreatedAt = DateTimeOffset.Now.ToString("O"),
            LaunchParameters = new Dictionary<string, string>
            {
                ["operation"] = request.Operation ?? "LLM_INFERENCE", ["mode"] = "CPU", ["backend"] = "CPU",
                ["device"] = "CPU", ["gpuLayers"] = "0", ["kvCacheType"] = "AUTO"
            },
            Diagnostics = Array.Empty<string>()
        };
    }

    private async Task<StartedModel> StartModelProcessAsync(LlmGpuOffloadRequest request, LlmGpuLaunchPlan plan,
        CatalogEntry entry, string exeFull, int ctx, int threads, int timeout, CancellationToken cancellationToken)
    {
        var runtimeExe = exeFull;
        if (!string.IsNullOrWhiteSpace(plan.RuntimePath))
        {
            try { runtimeExe = _paths.Resolve(plan.RuntimePath!); }
            catch { runtimeExe = plan.RuntimePath!; }
        }
        var options = new LlamaLaunchOptions
        {
            GpuLayers = Math.Max(0, plan.GpuLayers),
            DeviceArgument = plan.DeviceArgument ?? "",
            KvCacheType = string.IsNullOrWhiteSpace(plan.KvCacheType) ? "AUTO" : plan.KvCacheType
        };
        try
        {
            // Wave 1: перед GPU-запуском перевіряємо бюджет резидентної пам'яті (повний слід); простоюючі моделі
            // можуть бути безпечно вивантажені, зайняті — ні. Відмова → fallback (AUTO) або явна відмова (MANUAL).
            if (plan.GpuLayers > 0)
            {
                var admission = Residency?.Admit(BuildResidencyRequest(request, plan));
                if (admission is { Allowed: false })
                    throw new LocalAiException(NomadErrorCodes.AiGpuUnavailable,
                        $"GPU: недостатньо резидентної пам'яті ({admission.ReasonCode}): {admission.Reason}", severity: ErrorSeverity.High);
            }
            var proc = await LlamaServerProcess.StartAsync(runtimeExe, entry.FullPath, ctx, threads, timeout,
                cancellationToken, options);
            return new StartedModel(proc, plan);
        }
        catch (LocalAiException ex) when (plan.GpuLayers > 0)
        {
            _log.Warn("ai", $"GPU-запуск моделі «{entry.Info.Name}» (backend={plan.Backend}, gpuLayers={plan.GpuLayers}) " +
                            $"не вдався [{ex.Code}]: {ex.Message}; повернення на CPU (fallback).");
            lock (_sync) _gpuLaunchFailures[entry.Info.Id] = ex.Message;
            var forced = request with { ForceCpu = true, FailureReason = ex.Message };
            var cpuPlan = PlanLlmLaunchSafe(GpuPlanner, forced);
            if (!cpuPlan.Runnable || cpuPlan.GpuLayers > 0) throw;
            _log.Warn("ai", $"Fallback на CPU ({cpuPlan.FallbackReasonCode}): {cpuPlan.FallbackReason}");
            var proc = await LlamaServerProcess.StartAsync(exeFull, entry.FullPath, ctx, threads, timeout,
                cancellationToken, LlamaLaunchOptions.CpuOnly);
            return new StartedModel(proc, cpuPlan);
        }
    }

    private CatalogEntry? ResolveSelectedEntry(CatalogSnapshot snapshot, string? loadedId)
    {
        string? selectedId;
        lock (_sync) selectedId = _selectedModelId;
        if (selectedId is null) return null;
        return snapshot.Entries.FirstOrDefault(e => e.Info.Id == selectedId);
    }

    // ==================== selection rules ====================

    private static List<CatalogEntry> CompatibleModels(CatalogSnapshot snapshot) =>
        snapshot.Entries
            .Where(e => e.Info.Status == AiModelStatuses.Available && e.Info.RuntimeCompatibility == AiCompatibility.Compatible)
            .OrderBy(e => e.Info.EstimatedMemoryMb ?? int.MaxValue)
            .ThenBy(e => e.Info.SizeBytes)
            .ThenBy(e => e.Info.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private CatalogEntry? ChooseModel(CatalogSnapshot snapshot, TaskHint hint, ResourceSnapshot resources, AiMode mode)
    {
        var compatible = CompatibleModels(snapshot);
        if (compatible.Count == 0) return null;

        if (mode == AiMode.MANUAL)
        {
            string? selectedId;
            lock (_sync) selectedId = _selectedModelId;
            if (selectedId is null)
                throw new LocalAiException(NomadErrorCodes.AiNoModelSelected,
                    "Режим MANUAL: модель не вибрана. Виберіть модель командою /ai select <id|номер> або в WEB (розділ AI). " +
                    "Інша модель автоматично не підставляється.");
            var selected = snapshot.Entries.FirstOrDefault(e => e.Info.Id == selectedId)
                           ?? throw new LocalAiException(NomadErrorCodes.AiModelNotFound,
                               $"Вибрану модель (id {selectedId}) не знайдено в каталозі. Виберіть модель знову: /ai models, /ai select <id>.");
            if (selected.Info.Status != AiModelStatuses.Available || selected.Info.RuntimeCompatibility != AiCompatibility.Compatible)
                throw new LocalAiException(NomadErrorCodes.AiModelIncompatible,
                    $"Вибрана модель «{selected.Info.Name}» недоступна або несумісна: {selected.Info.Reason} " +
                    "Інша модель автоматично не підставляється.");
            return selected;
        }

        var budgetMb = BudgetMb(resources);
        bool Fits(CatalogEntry e) => budgetMb is null || EstimateMb(e.Info) <= budgetMb.Value;
        var fits = compatible.Where(Fits).ToList();
        if (fits.Count == 0)
        {
            var smallest = compatible[0];
            var check = CheckResources(smallest.Info, resources, mode);
            throw new LocalAiException(NomadErrorCodes.AiInsufficientRam, check.Explanation);
        }

        if (mode == AiMode.BASIC)
            return fits[0];

        // AUTO: враховуємо тип завдання й доступні ресурси.
        return hint.Complexity switch
        {
            TaskComplexity.Light => fits[0],
            TaskComplexity.Complex => fits[^1],
            _ => fits.LastOrDefault(e => budgetMb is null || EstimateMb(e.Info) <= budgetMb.Value * 0.6) ?? fits[0]
        };
    }

    private int ChooseContext(AiModelInfo model, AiMode mode, ResourceSnapshot resources)
    {
        var cap = Math.Clamp(_config.Ai.ContextSize, 512, 32768);
        var ctx = model.ContextLength is int trained && trained > 0 ? Math.Min(trained, cap) : cap;
        return Math.Max(512, ctx);
    }

    private static int EstimateMb(AiModelInfo model) =>
        model.EstimatedMemoryMb ?? (int)Math.Ceiling(model.SizeBytes / 1048576.0 * 1.15) + 128;

    private static double? BudgetMb(ResourceSnapshot snapshot)
    {
        if (snapshot.TotalRamGb <= 0) return null;
        // Адаптивний резерв RAM є попередженням, а не забороною: бюджет вибору — фактично вільна RAM.
        return snapshot.AvailableRamGb * 1024d;
    }

    private AiResourceCheck CheckResources(AiModelInfo? model, ResourceSnapshot snapshot, AiMode mode, bool loadedAndRunning = false)
    {
        var totalMb = snapshot.TotalRamGb * 1024d;
        var availMb = snapshot.AvailableRamGb * 1024d;
        var usedMb = Math.Max(0, totalMb - availMb);
        var effectiveReservePercent = ResourcePolicy.EffectiveRamReservePercent(snapshot.RamReservePercent);
        var reserveMb = ResourcePolicy.EffectiveRamReserveMb(totalMb, snapshot.RamReservePercent);
        var threads = Math.Max(1, Math.Min(snapshot.LogicalCores, (int)Math.Floor(snapshot.LogicalCores * Math.Clamp(snapshot.CpuLimitPercent, 1, 100) / 100d)));

        if (model is null)
        {
            return new AiResourceCheck
            {
                TotalRamGb = snapshot.TotalRamGb, AvailableRamGb = snapshot.AvailableRamGb,
                UsedRamGb = Math.Round(usedMb / 1024d, 2), CpuLoadPercent = snapshot.CpuLoadPercent,
                RamReservePercent = effectiveReservePercent, ReserveRamGb = Math.Round(reserveMb / 1024d, 2),
                CpuLimitPercent = snapshot.CpuLimitPercent, CpuLimitEnforced = snapshot.CpuLimit.Enforced,
                CpuLimitMechanism = snapshot.CpuLimit.Mechanism.ToString(), EffectiveProfile = snapshot.EffectiveProfile,
                LogicalCores = snapshot.LogicalCores, Threads = threads,
                RootVolumeFreeGb = snapshot.RootVolumeFreeGb, RootVolumeReserveOk = snapshot.RootVolumeReserveOk,
                CanStart = false, Explanation = "Немає сумісної моделі для перевірки ресурсів."
            };
        }

        var estMb = EstimateMb(model);
        var afterMb = availMb - estMb;
        var fitsModel = totalMb <= 0 || afterMb >= 0;
        var headroomOk = totalMb <= 0 || afterMb >= reserveMb;
        var cpuText = $"CPU: {threads} потоків із {snapshot.LogicalCores}, навантаження {snapshot.CpuLoadPercent:0.#}% " +
                      $"(адаптивно {(snapshot.CpuLimitPercent >= 100 ? "100% — повне використання" : $"{snapshot.CpuLimitPercent}%")}, CPU-only{(snapshot.CpuLimit.Enforced ? ", Job Object успадковується runtime" : ", штучного обмеження CPU немає")}).";
        var explanation = loadedAndRunning
            ? $"Модель «{model.Name}» уже завантажена й працює: RAM вільно {availMb:0} МБ із {totalMb:0} МБ (зайнято {usedMb:0} МБ); " +
              $"оцінка пам'яті моделі ~{estMb} МБ; мінімальний адаптивний запас {effectiveReservePercent}% = {reserveMb:0} МБ. " +
              cpuText + " Запуск не потрібен; для іншої моделі звільніть RAM або зупиніть поточну."
            : fitsModel && headroomOk
            ? $"Достатньо ресурсів: орієнтовно потрібно ~{estMb} МБ; RAM вільно {availMb:0} МБ із {totalMb:0} МБ (зайнято {usedMb:0} МБ); " +
              $"після завантаження залишиться ~{afterMb:0} МБ (мінімальний адаптивний запас {effectiveReservePercent}% = {reserveMb:0} МБ). " + cpuText
            : fitsModel
            ? $"Достатньо RAM для запуску моделі «{model.Name}» за оцінкою: орієнтовно потрібно ~{estMb} МБ; RAM вільно {availMb:0} МБ із {totalMb:0} МБ (зайнято {usedMb:0} МБ); " +
              $"після завантаження залишиться ~{afterMb:0} МБ, що менше адаптивного запасу {effectiveReservePercent}% = {reserveMb:0} МБ. " +
              "Це попередження, не заборона: запуск дозволено; якщо пам'яті не вистачить, NOMAD повідомить про фактичну помилку завантаження. " + cpuText
            : $"Недостатньо вільної RAM для моделі «{model.Name}»: орієнтовно потрібно ~{estMb} МБ; RAM вільно {availMb:0} МБ із {totalMb:0} МБ (зайнято {usedMb:0} МБ); " +
              $"після завантаження бракує ~{Math.Max(0, -afterMb):0} МБ навіть без резерву (адаптивний запас {effectiveReservePercent}% = {reserveMb:0} МБ — лише попередження). " +
              "Запуск неможливий; NOMAD працює в базовому режимі без LLM. Альтернативи: закрити зайві програми або вибрати меншу модель.";

        return new AiResourceCheck
        {
            TotalRamGb = snapshot.TotalRamGb, AvailableRamGb = snapshot.AvailableRamGb,
            UsedRamGb = Math.Round(usedMb / 1024d, 2), CpuLoadPercent = snapshot.CpuLoadPercent,
            RamReservePercent = effectiveReservePercent, ReserveRamGb = Math.Round(reserveMb / 1024d, 2),
            CpuLimitPercent = snapshot.CpuLimitPercent, CpuLimitEnforced = snapshot.CpuLimit.Enforced,
            CpuLimitMechanism = snapshot.CpuLimit.Mechanism.ToString(), EffectiveProfile = snapshot.EffectiveProfile,
            LogicalCores = snapshot.LogicalCores, Threads = threads,
            RootVolumeFreeGb = snapshot.RootVolumeFreeGb, RootVolumeReserveOk = snapshot.RootVolumeReserveOk,
            ModelEstimatedMemoryMb = estMb,
            FreeRamAfterModelGb = Math.Round(afterMb / 1024d, 2),
            CanStart = loadedAndRunning || fitsModel,
            Explanation = explanation
        };
    }

    // ==================== state building ====================

    private LocalAiState BuildState(CatalogSnapshot snapshot)
    {
        AiMode mode;
        string? selectedId, selectedName, lastErrorCode = null, lastErrorMsg = null, lastErrorAt = null;
        bool userStopped;
        string? loadingModel;
        int activeRequests;
        LlamaServerProcess? proc;
        AiModelInfo? loaded;
        AiGpuLaunchInfo? launchInfo;
        lock (_sync)
        {
            mode = _mode;
            selectedId = _selectedModelId;
            selectedName = _selectedModelName;
            userStopped = _userStopped;
            loadingModel = _loadingModelName;
            activeRequests = _activeRequests;
            proc = _process;
            loaded = _loadedModel;
            launchInfo = _launchInfo;
            if (_lastError is not null)
            {
                lastErrorCode = _lastError.Code;
                lastErrorMsg = _lastError.Message;
                lastErrorAt = _lastError.At;
            }
        }

        if (proc is not null && proc.HasExited)
        {
            lock (_sync)
            {
                if (ReferenceEquals(_process, proc)) HandleCrashLockedCore(proc);
                proc = _process;
                loaded = _loadedModel;
                if (_lastError is not null)
                {
                    lastErrorCode = _lastError.Code;
                    lastErrorMsg = _lastError.Message;
                    lastErrorAt = _lastError.At;
                }
            }
        }

        var running = proc is not null && !proc.HasExited;
        if (!running) loaded = null;
        var compatible = CompatibleModels(snapshot);
        var (status, detail) = ComputeStatus(snapshot, running, proc, loaded, userStopped, lastErrorMsg, loadingModel, activeRequests);

        if (selectedId is not null && selectedName is null)
            selectedName = snapshot.Entries.FirstOrDefault(e => e.Info.Id == selectedId)?.Info.Name;

        // Ресурсна перевірка для поточного вибору (лише інформативно, без запуску).
        ResourceSnapshot res;
        try { res = _resources.Snapshot(); }
        catch { res = new ResourceSnapshot(); }
        var candidate = running ? loaded : CandidateForState(snapshot, mode, res, selectedId);
        var check = CheckResources(candidate, res, mode, running && candidate is not null);

        var notice = "";
        if (!snapshot.Runtime.Found) notice = snapshot.Runtime.Detail;
        else if (compatible.Count == 0) notice = BuildNoModelsMessage(snapshot);
        else if (lastErrorMsg is not null && !running) notice = lastErrorMsg;
        else if (userStopped && !running) notice = "Модель зупинено користувачем. Наступний запит у режимі AUTO/BASIC або /ai start запустить модель знову.";
        else if (check.CanStart && candidate is not null) notice = check.Explanation;

        return new LocalAiState
        {
            Status = status,
            Detail = detail,
            Mode = mode.ToString(),
            DefaultMode = AiModes.Parse(_config.Ai.DefaultMode).ToString(),
            SelectedModelId = selectedId,
            SelectedModelName = selectedName,
            CurrentModelId = running ? loaded?.Id : null,
            CurrentModelName = running ? loaded?.Name : null,
            RuntimeRunning = running,
            RuntimeProcessId = running ? proc?.ProcessId : null,
            RuntimeEndpoint = running ? proc?.Endpoint : null,
            RuntimeContextSize = running ? proc?.ContextSize : null,
            RuntimeThreads = running ? proc?.Threads : null,
            Runtime = snapshot.Runtime,
            Directories = snapshot.Directories,
            ModelsTotal = snapshot.Entries.Count,
            ModelsAvailable = compatible.Count,
            LastError = lastErrorCode is null ? null : new AiErrorInfo { Code = lastErrorCode, Message = lastErrorMsg ?? "", At = lastErrorAt ?? "" },
            Resources = check,
            Gpu = running ? (launchInfo ?? AiGpuLaunchInfo.Cpu()) : null,
            Notice = notice
        };
    }

    private AiModelInfo? CandidateForState(CatalogSnapshot snapshot, AiMode mode, ResourceSnapshot resources, string? selectedId)
    {
        var compatible = CompatibleModels(snapshot);
        if (compatible.Count == 0) return null;
        if (mode == AiMode.MANUAL)
        {
            var selected = selectedId is null ? null : snapshot.Entries.FirstOrDefault(e => e.Info.Id == selectedId);
            return selected?.Info;
        }
        if (mode == AiMode.BASIC) return compatible[0].Info;
        // AUTO: для інформативного стану — найбільша модель у межах 60% бюджету (типове завдання).
        var budget = BudgetMb(resources);
        var fits = compatible.Where(e => budget is null || EstimateMb(e.Info) <= budget.Value).ToList();
        if (fits.Count == 0) return compatible[0].Info;
        return (budget is null ? fits[0] : fits.LastOrDefault(e => EstimateMb(e.Info) <= budget.Value * 0.6) ?? fits[0]).Info;
    }

    private (string Status, string Detail) ComputeStatus(CatalogSnapshot snapshot)
    {
        bool userStopped;
        string? loadingModel;
        int activeRequests;
        LlamaServerProcess? proc;
        AiModelInfo? loaded;
        string? lastErrorMsg;
        lock (_sync)
        {
            userStopped = _userStopped;
            loadingModel = _loadingModelName;
            activeRequests = _activeRequests;
            proc = _process;
            loaded = _loadedModel;
            lastErrorMsg = _lastError?.Message;
        }
        var running = proc is not null && !proc.HasExited;
        if (!running) loaded = null;
        return ComputeStatus(snapshot, running, proc, loaded, userStopped, lastErrorMsg, loadingModel, activeRequests);
    }

    private (string Status, string Detail) ComputeStatus(CatalogSnapshot snapshot, bool running, LlamaServerProcess? proc,
        AiModelInfo? loaded, bool userStopped, string? lastErrorMsg, string? loadingModel = null, int activeRequests = 0)
    {
        var runtime = snapshot.Runtime;
        var compatible = CompatibleModels(snapshot);
        if (loadingModel is not null)
        {
            return (AiStatuses.Loading,
                $"Завантаження локальної моделі «{loadingModel}» у пам'ять (llama.cpp). Зачекайте завершення запуску.");
        }
        if (running && loaded is not null && proc is not null)
        {
            var launch = LaunchText(proc);
            if (activeRequests > 0)
            {
                return (AiStatuses.Working,
                    $"Локальна модель «{loaded.Name}» виконує генерацію відповіді (активних запитів: {activeRequests}; " +
                    $"llama.cpp {runtime.Version}, {launch}, контекст {proc.ContextSize}, потоків {proc.Threads}).");
            }
            return (AiStatuses.Loaded,
                $"Локальна модель «{loaded.Name}» завантажена (llama.cpp {runtime.Version}, {launch}, контекст {proc.ContextSize}, " +
                $"потоків {proc.Threads}, endpoint {proc.Endpoint} лише на 127.0.0.1).");
        }
        if (!runtime.Found)
            return (AiStatuses.NotConfigured, runtime.Detail);
        if (compatible.Count == 0)
            return (AiStatuses.NotConfigured, BuildNoModelsMessage(snapshot));
        if (userStopped)
            return (AiStatuses.Stopped,
                "Модель зупинено користувачем. Наступний запит у режимі AUTO/BASIC або команда /ai start запустить модель знову.");
        if (lastErrorMsg is not null)
            return (AiStatuses.Error, lastErrorMsg + " NOMAD працює в базовому режимі без LLM.");
        return (AiStatuses.Ready,
            $"Runtime llama.cpp знайдено (версія {runtime.Version}); сумісних GGUF-моделей: {compatible.Count}. " +
            $"Режим {Mode}: модель буде вибрано й запущено за потреби (CPU-only; GPU offload — за планом GPU ENGINE, GPU-04; loopback 127.0.0.1).");
    }

    /// <summary>Опис фактичного запуску runtime для стану AI (GPU-04: шари на GPU або CPU-only).</summary>
    private string LaunchText(LlamaServerProcess proc)
    {
        if (proc.GpuLayers <= 0) return "CPU-only";
        AiGpuLaunchInfo? info;
        lock (_sync) info = _launchInfo;
        var kv = string.Equals(proc.LaunchOptions.KvCacheType, "AUTO", StringComparison.OrdinalIgnoreCase)
            ? "" : $", KV-cache {proc.LaunchOptions.KvCacheType}";
        return $"GPU offload: {proc.GpuLayers} шар(ів) на {info?.Backend ?? "GPU"} ({info?.Device ?? "пристрій за замовчуванням"}){kv}";
    }

    private string BuildNoModelsMessage(CatalogSnapshot snapshot)
    {
        var dirs = new List<string> { snapshot.Directories.Internal };
        dirs.AddRange(snapshot.Directories.External);
        var missing = snapshot.Directories.Missing.Count > 0
            ? "; відсутні каталоги: " + string.Join(", ", snapshot.Directories.Missing)
            : "";
        return "Сумісних GGUF-моделей не знайдено. Каталоги пошуку: " + string.Join(", ", dirs) + missing + ". " +
               "Додайте файл .gguf у каталог models/ у корені NOMAD або вкажіть зовнішній каталог у config/nomad.local.json " +
               "(ai.modelsDirectories). Автоматичне завантаження моделей з інтернету вимкнено; NOMAD працює без LLM.";
    }

    // ==================== discovery / catalog ====================

    private CatalogSnapshot Refresh(bool force)
    {
        lock (_scanLock)
        {
            var now = DateTimeOffset.UtcNow;
            if (!force && _catalog is not null && (now - _catalog.At).TotalMilliseconds < CatalogTtlMs)
                return Annotate(_catalog);
            _catalog = Scan();
            return Annotate(_catalog);
        }
    }

    private CatalogSnapshot Annotate(CatalogSnapshot snapshot)
    {
        string? selectedId, loadedId;
        lock (_sync)
        {
            selectedId = _selectedModelId;
            loadedId = _process is { HasExited: false } ? _loadedModel?.Id : null;
        }
        foreach (var entry in snapshot.Entries)
        {
            entry.Info.IsSelected = selectedId is not null && entry.Info.Id == selectedId;
            entry.Info.IsLoaded = loadedId is not null && entry.Info.Id == loadedId;
        }
        return snapshot;
    }

    private CatalogSnapshot Scan()
    {
        var runtime = LlamaRuntimeLocator.Locate(_paths, _config.Ai, _versionCache);
        var internalDir = NomadPaths.NormalizeDirectory(_paths.ModelsDir);
        var dirs = new List<(string Full, string Source, bool Recursive)>
        {
            (internalDir, AiModelSources.Internal, true)
        };
        var external = new List<string>();
        var missing = new List<string>();

        foreach (var raw in _config.Ai.ModelsDirectories ?? new List<string>())
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string full;
            try
            {
                full = NomadPaths.NormalizeDirectory(_paths.Resolve(raw));
            }
            catch
            {
                missing.Add(raw);
                continue;
            }
            if (string.Equals(full, internalDir, NomadPaths.PathComparison)) continue;
            if (!Directory.Exists(full))
            {
                missing.Add(_paths.Display(full));
                continue;
            }
            if (dirs.Any(d => string.Equals(d.Full, full, NomadPaths.PathComparison))) continue;
            dirs.Add((full, AiModelSources.External, false));
            external.Add(_paths.Display(full));
        }

        var entries = new List<CatalogEntry>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (dirFull, source, recursive) in dirs)
        {
            if (!Directory.Exists(dirFull)) continue;
            foreach (var file in EnumerateGguf(dirFull, recursive))
            {
                string full;
                try { full = Path.GetFullPath(file); }
                catch { continue; }
                if (!seen.Add(full)) continue;
                entries.Add(new CatalogEntry(full, BuildModelInfo(full, source, runtime)));
            }
        }
        entries.Sort((a, b) =>
        {
            var byName = string.Compare(a.Info.Name, b.Info.Name, StringComparison.OrdinalIgnoreCase);
            return byName != 0 ? byName : string.Compare(a.Info.FileName, b.Info.FileName, StringComparison.OrdinalIgnoreCase);
        });

        return new CatalogSnapshot
        {
            Runtime = runtime,
            Entries = entries,
            Directories = new AiModelDirectories
            {
                Internal = _paths.Display(internalDir),
                External = external,
                Missing = missing
            },
            At = DateTimeOffset.UtcNow
        };
    }

    private static IEnumerable<string> EnumerateGguf(string dir, bool recursive)
    {
        var results = new List<string>();
        void Walk(string current, int depth)
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(current, "*.gguf", SearchOption.TopDirectoryOnly))
                    results.Add(file);
                if (!recursive || depth >= 3) return;
                foreach (var sub in Directory.EnumerateDirectories(current))
                {
                    var name = Path.GetFileName(sub);
                    if (name.StartsWith('.') || name.StartsWith('_')) continue;
                    Walk(sub, depth + 1);
                }
            }
            catch
            {
                // Каталог недоступний — пропускаємо без сканування дисків.
            }
        }
        Walk(dir, 0);
        return results;
    }

    private AiModelInfo BuildModelInfo(string fullPath, string source, AiRuntimeInfo runtime)
    {
        FileInfo fi;
        try { fi = new FileInfo(fullPath); }
        catch { fi = new FileInfo(Path.Combine(Path.GetTempPath(), "nomad-missing.gguf")); }

        var fileName = Path.GetFileName(fullPath);
        var id = ModelId(fullPath);
        var pathDisplay = _paths.Display(fullPath);
        var dirDisplay = _paths.Display(Path.GetDirectoryName(fullPath) ?? "");
        var nameFromFile = Path.GetFileNameWithoutExtension(fileName);
        var quantFromName = GgufInspector.QuantizationFromName(fileName);

        if (!fi.Exists)
        {
            return new AiModelInfo
            {
                Id = id, Name = nameFromNameSafe(fileName), FileName = fileName, Path = pathDisplay, Directory = dirDisplay,
                Source = source, Format = "UNKNOWN", Quantization = "UNKNOWN", QuantizationFromName = quantFromName,
                Architecture = "UNKNOWN", RuntimeCompatibility = AiCompatibility.Unknown,
                CompatibilityReason = "файл відсутній",
                Status = AiModelStatuses.Missing, Reason = "Файл моделі не знайдено на диску.",
                QuantizationSource = "none"
            };
        }

        var size = fi.Length;
        var modified = fi.LastWriteTimeUtc.ToString("O");
        GgufHeaderInfo header;
        var stamp = size + "|" + fi.LastWriteTimeUtc.Ticks;
        lock (_inspectionCache)
        {
            if (_inspectionCache.TryGetValue(fullPath, out var cached) && cached.Stamp == stamp)
            {
                header = cached.Header;
            }
            else
            {
                header = GgufInspector.Inspect(fullPath);
                if (_inspectionCache.Count > 512) _inspectionCache.Clear();
                _inspectionCache[fullPath] = (stamp, header);
            }
        }

        var sizeMb = Math.Round(size / 1048576.0, 1);
        var isMmproj = fileName.Contains("mmproj", StringComparison.OrdinalIgnoreCase);

        string quant = "UNKNOWN", quantSource = "none", fileTypeText = "UNKNOWN";
        string architecture = "UNKNOWN";
        if (header.IsGguf && header.Version is >= 1 and <= 3)
        {
            if (header.FileType is uint ft)
            {
                var mapped = GgufInspector.QuantizationFromFileType(ft);
                quant = mapped ?? "UNKNOWN";
                quantSource = mapped is not null ? "metadata" : "none";
                fileTypeText = mapped is not null ? $"{ft} ({mapped})" : $"UNKNOWN (file_type={ft})";
            }
            architecture = header.Architecture ?? "UNKNOWN";
        }

        if (!header.Readable)
        {
            return BaseInfo(AiModelStatuses.Unreadable, AiCompatibility.Unknown,
                $"Файл недоступний для читання: {header.Error}", header, null);
        }
        if (!header.IsGguf)
        {
            return BaseInfo(AiModelStatuses.Incompatible, AiCompatibility.Incompatible,
                "Файл не є коректним GGUF (magic не відповідає формату).", header, null);
        }
        if (header.Version is < 1 or > 3)
        {
            return BaseInfo(AiModelStatuses.Incompatible, AiCompatibility.Incompatible,
                header.Error ?? $"непідтримувана версія GGUF v{header.Version}", header, null);
        }
        if (isMmproj)
        {
            return BaseInfo(AiModelStatuses.Incompatible, AiCompatibility.Incompatible,
                "mmproj — мультимодальний проєктор, не є самостійною мовною моделлю.", header, null);
        }
        var nonChatReason = NonChatArchitectureReason(architecture);
        if (nonChatReason is not null)
        {
            return BaseInfo(AiModelStatuses.Incompatible, AiCompatibility.Incompatible,
                nonChatReason, header, null);
        }

        string compatibility, compatReason;
        if (architecture == "UNKNOWN")
        {
            compatibility = AiCompatibility.Unknown;
            compatReason = "Архітектуру моделі не визначено з метаданих GGUF — сумісність буде перевірено під час запуску.";
        }
        else if (!runtime.Found)
        {
            compatibility = AiCompatibility.Unknown;
            compatReason = "Runtime llama.cpp не знайдено — сумісність не перевірено.";
        }
        else
        {
            compatibility = AiCompatibility.Compatible;
            compatReason = $"GGUF v{header.Version}, архітектура {architecture}; runtime llama.cpp {runtime.Version}.";
        }

        var estimatedMb = size > 0 ? (int)Math.Ceiling(size / 1048576.0 * 1.15) + 128 : (int?)null;
        return BaseInfo(AiModelStatuses.Available, compatibility, compatReason, header, estimatedMb);

        AiModelInfo BaseInfo(string status, string compat, string reason, GgufHeaderInfo h, int? estMb) => new()
        {
            Id = id,
            Name = h.GeneralName ?? nameFromFile,
            GeneralName = h.GeneralName,
            FileName = fileName,
            Path = pathDisplay,
            Directory = dirDisplay,
            Source = source,
            SizeBytes = size,
            SizeMb = sizeMb,
            Format = h.IsGguf ? "GGUF" : "UNKNOWN",
            GgufVersion = h.IsGguf ? "v" + h.Version : null,
            Quantization = h.IsGguf ? quant : "UNKNOWN",
            QuantizationSource = h.IsGguf ? quantSource : "none",
            QuantizationFromName = quantFromName,
            Architecture = h.IsGguf ? architecture : "UNKNOWN",
            ContextLength = h.IsGguf ? h.ContextLength : null,
            LayerCount = h.IsGguf ? h.LayerCount : null,
            EmbeddingLength = h.IsGguf ? h.EmbeddingLength : null,
            EstimatedMemoryMb = estMb,
            RuntimeCompatibility = compat,
            CompatibilityReason = reason,
            Status = status,
            Reason = reason,
            FileType = h.IsGguf ? fileTypeText : "UNKNOWN",
            ModifiedAt = modified
        };
    }

    /// <summary>
    /// Архітектури GGUF, які не є самостійними чат-моделями: MTP/assistant-«чернетки» (наприклад, gemma4-assistant),
    /// проєктори, ембеддери та аудіо/whisper. Такі файли лишаються в каталозі, але не обираються для чату.
    /// </summary>
    private static string? NonChatArchitectureReason(string architecture)
    {
        var a = architecture.ToLowerInvariant();
        if (a is "clip" or "whisper" or "t5encoder" or "mmproj")
            return $"Архітектура {architecture} — допоміжна/не чат-модель; не може використовуватися для генерації відповідей.";
        if (LocalEmbeddingProvider.IsEmbeddingArchitecture(a))
            return $"Архітектура {architecture} — embedding-модель (векторні представлення); не використовується для генерації відповідей " +
                   "і не є сумісною чат-моделлю. Для неї призначено NOMAD EMBEDDING ENGINE (EMBEDDING-01).";
        if (a.EndsWith("-assistant", StringComparison.Ordinal) || a.Contains("mtp", StringComparison.Ordinal))
            return $"Архітектура {architecture} — MTP/assistant-чернетка (draft head), не є самостійною чат-моделлю.";
        return null;
    }

    private static string nameFromNameSafe(string fileName)
    {
        var n = Path.GetFileNameWithoutExtension(fileName);
        return string.IsNullOrWhiteSpace(n) ? fileName : n;
    }

    private CatalogEntry? ResolveEntry(CatalogSnapshot snapshot, string raw)
    {
        var value = raw.Trim();
        if (value.Length == 0) return null;

        var byId = snapshot.Entries.FirstOrDefault(e => string.Equals(e.Info.Id, value, StringComparison.OrdinalIgnoreCase));
        if (byId is not null) return byId;

        var byPrefix = snapshot.Entries.Where(e => e.Info.Id.StartsWith(value, StringComparison.OrdinalIgnoreCase)).ToList();
        if (byPrefix.Count == 1) return byPrefix[0];

        var byFile = snapshot.Entries.FirstOrDefault(e => string.Equals(e.Info.FileName, value, StringComparison.OrdinalIgnoreCase));
        if (byFile is not null) return byFile;

        var byName = snapshot.Entries.Where(e => string.Equals(e.Info.Name, value, StringComparison.OrdinalIgnoreCase)).ToList();
        if (byName.Count == 1) return byName[0];

        if (int.TryParse(value, out var index) && index >= 1 && index <= snapshot.Entries.Count)
            return snapshot.Entries[index - 1];

        return null;
    }

    private static string ModelId(string fullPath)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(fullPath.ToLowerInvariant()));
        return "mdl_" + Convert.ToHexString(hash)[..10].ToLowerInvariant();
    }

    private static AiMode? ParseMode(string? raw) => (raw ?? "").Trim().ToUpperInvariant() switch
    {
        "AUTO" => AiMode.AUTO,
        "BASIC" => AiMode.BASIC,
        "MANUAL" => AiMode.MANUAL,
        _ => null
    };

    // ==================== internal helpers ====================

    private void RecordError(LocalAiException ex)
    {
        lock (_sync)
        {
            _lastError = new AiErrorInfo { Code = ex.Code, Message = ex.Message, At = DateTimeOffset.Now.ToString("O") };
        }
    }

    /// <summary>Викликати під lock(_sync).</summary>
    private void HandleCrashLockedCore(LlamaServerProcess proc)
    {
        var code = proc.ExitCode;
        var hint = proc.TailHint();
        var gpuWasActive = _launchInfo is { GpuLayers: > 0 } || proc.GpuLayers > 0;
        if (gpuWasActive && _loadedModel is not null)
        {
            // GPU-04: після аварійного завершення GPU-запуску (імовірно OOM/помилка backend) ця модель
            // наступного разу запускається на CPU (повернення до CPU, ТЗ §5.6, GPU-04).
            _gpuLaunchFailures[_loadedModel.Id] =
                $"runtime llama.cpp аварійно завершився під час GPU-запуску (gpuLayers={proc.GpuLayers}, код {code?.ToString() ?? "н/д"}).";
            _log.Warn("ai", $"GPU-запуск моделі «{_loadedModel.Name}» аварійно завершився; наступний запуск цієї моделі — на CPU (fallback).");
        }
        try { proc.Dispose(); } catch { /* ignore */ }
        var crashedKey = _residencyKey;
        _residencyKey = null;
        _process = null;
        _loadedModel = null;
        _launchInfo = null;
        _resources.ClearModelFootprint("llm");
        if (crashedKey is not null)
        {
            try { Residency?.MarkUnloaded(crashedKey, "runtime аварійно завершився"); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { /* облік не має ламати обробку збою */ }
        }
        _lastError = new AiErrorInfo
        {
            Code = NomadErrorCodes.AiRuntimeCrashed,
            Message = $"Runtime llama.cpp аварійно завершився (код {code?.ToString() ?? "н/д"}).{hint} NOMAD працює в базовому режимі без LLM.",
            At = DateTimeOffset.Now.ToString("O")
        };
        _log.Error("ai", $"Runtime llama.cpp аварійно завершився (pid={proc.ProcessId}, код {code?.ToString() ?? "н/д"}). " +
                         "Нескінченних перезапусків немає: наступна спроба — лише за запитом користувача або новим повідомленням.");
    }

    /// <summary>Викликати під lock(_sync).</summary>
    private void StopProcessLockedCore(string reason)
    {
        var proc = _process;
        if (proc is null) return;
        var pid = proc.ProcessId;
        var key = _residencyKey;
        _residencyKey = null;
        _process = null;
        _loadedModel = null;
        _launchInfo = null;
        _resources.ClearModelFootprint("llm");
        try { proc.Dispose(); } catch { /* ignore */ }
        if (key is not null)
        {
            try { Residency?.MarkUnloaded(key, reason); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { /* облік не має ламати зупинку */ }
        }
        _log.Info("ai", $"Runtime llama.cpp зупинено (причина: {reason}, pid={pid}); дочірній процес завершено.");
    }

    private static GpuResidencyRequest BuildResidencyRequest(LlmGpuOffloadRequest request, LlmGpuLaunchPlan plan) =>
        GpuResidencyFootprint.ForLlm(request.ModelId, request.ModelName, plan.Device, plan.Backend, plan.Mode,
            plan.GpuLayers, plan.TotalLayers ?? request.LayerCount, request.ModelSizeBytes,
            GpuResidencyFootprint.ParseUlong(plan.LaunchParameters, "estimatedGpuMemoryBytes"), "llm-launch");

    /// <summary>
    /// Wave 1: безпечне вивантаження резидентної LLM на запит GpuMemoryResidency. Повертає false, якщо модель
    /// виконує генерацію або має активні запити (_activeRequests &gt; 0) — ресурси НЕ звільняються.
    /// Виклик синхронізований _lifecycle: новий запит не може початися між перевіркою та зупинкою runtime.
    /// </summary>
    public bool ReleaseResident(string key, string reason)
    {
        if (_disposed || string.IsNullOrWhiteSpace(key)) return false;
        _lifecycle.Wait();
        try
        {
            lock (_sync)
            {
                if (!string.Equals(_residencyKey, key, StringComparison.OrdinalIgnoreCase)) return false;
                if (_process is null) return false;
                if (_process.HasExited)
                {
                    HandleCrashLockedCore(_process);
                    return false;
                }
                if (_activeRequests > 0) return false;
                StopProcessLockedCore(reason);
                _userStopped = false;
                _lastError = null;
                _log.Info("ai", $"Резидентну LLM вивантажено (причина: {reason}); модель буде запущено повторно за потреби.");
                return true;
            }
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    // ==================== RESOURCE-01: адаптивне керування ресурсами ====================

    /// <summary>
    /// Оцінка пам'яті для адаптивного вибору режиму: активна модель (Running=true) або модель,
    /// яку буде обрано для наступного запуску. Не запускає процес і не змінює стан.
    /// </summary>
    public ModelMemoryPlan GetMemoryPlan()
    {
        if (_disposed)
            return new ModelMemoryPlan(false, false, null, 0, "Локальний AI зупинено.");
        var snapshot = Refresh(force: true);
        LlamaServerProcess? existing;
        AiModelInfo? loaded;
        AiMode mode;
        string? selectedId;
        lock (_sync)
        {
            existing = _process;
            loaded = _loadedModel;
            mode = _mode;
            selectedId = _selectedModelId;
        }
        if (existing is not null && !existing.HasExited && loaded is not null)
            return new ModelMemoryPlan(true, true, loaded.Name, EstimateMb(loaded));

        if (!snapshot.Runtime.Found)
            return new ModelMemoryPlan(false, false, null, 0, snapshot.Runtime.Detail);
        var compatible = CompatibleModels(snapshot);
        if (compatible.Count == 0)
            return new ModelMemoryPlan(false, false, null, 0, "Немає сумісних GGUF-моделей для запуску.");

        CatalogEntry? candidate;
        if (mode == AiMode.MANUAL)
        {
            if (selectedId is null)
                return new ModelMemoryPlan(false, false, null, 0, "Режим MANUAL: модель не вибрана.");
            candidate = compatible.FirstOrDefault(e => e.Info.Id == selectedId);
            if (candidate is null)
                return new ModelMemoryPlan(false, false, null, 0, "Вибрану модель не знайдено серед сумісних.");
            return new ModelMemoryPlan(true, false, candidate.Info.Name, EstimateMb(candidate.Info));
        }

        // AUTO/BASIC: та сама логіка вибору, що й у ChooseModel, але без винятків:
        // якщо жодна модель не вміщується в бюджет — повертаємо найменшу, рішення про відмову ухвалює адаптивний менеджер.
        var resources = _resources.Snapshot();
        var budgetMb = BudgetMb(resources);
        bool Fits(CatalogEntry e) => budgetMb is null || EstimateMb(e.Info) <= budgetMb.Value;
        var fits = compatible.Where(Fits).ToList();
        if (fits.Count == 0)
            candidate = compatible[0];
        else if (mode == AiMode.BASIC)
            candidate = fits[0];
        else
            candidate = fits.LastOrDefault(e => budgetMb is null || EstimateMb(e.Info) <= budgetMb.Value * 0.6) ?? fits[0];
        return new ModelMemoryPlan(true, false, candidate.Info.Name, EstimateMb(candidate.Info));
    }

    /// <summary>
    /// Коректно завершує власний дочірній runtime llama.cpp, щоб звільнити RAM (послідовний режим RESOURCE-01).
    /// Не позначає модель як «зупинену користувачем» — наступний запит запустить її повторно автоматично.
    /// Сторонні процеси не чіпаються; активна генерація не переривається.
    /// </summary>
    public bool ReleaseForResources(string reason)
    {
        if (_disposed) return false;
        _lifecycle.Wait();
        try
        {
            lock (_sync)
            {
                if (_process is null) return false;
                if (_process.HasExited)
                {
                    HandleCrashLockedCore(_process);
                    return false;
                }
                if (_activeRequests > 0) return false;
                StopProcessLockedCore(reason);
                _log.Info("ai", $"Локальну LLM звільнено для ресурсів (причина: {reason}); модель буде запущено повторно за потреби.");
                return true;
            }
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    public void RecordResourceRefusal(string message)
    {
        if (_disposed) return;
        RecordError(new LocalAiException(NomadErrorCodes.AiInsufficientRam, message, severity: ErrorSeverity.Medium));
        _log.Warn("ai", message);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            lock (_sync)
            {
                if (_process is not null) StopProcessLockedCore("зупинка NOMAD");
            }
        }
        catch
        {
            // Зупинка не має кидати винятків під час завершення застосунку.
        }
        try { _http.Dispose(); } catch { /* ignore */ }
    }

    private sealed class CatalogEntry
    {
        public CatalogEntry(string fullPath, AiModelInfo info)
        {
            FullPath = fullPath;
            Info = info;
        }
        public string FullPath { get; }
        public AiModelInfo Info { get; }
    }

    private sealed class CatalogSnapshot
    {
        public AiRuntimeInfo Runtime { get; init; } = new();
        public IReadOnlyList<CatalogEntry> Entries { get; init; } = Array.Empty<CatalogEntry>();
        public AiModelDirectories Directories { get; init; } = new();
        public DateTimeOffset At { get; init; }
    }
}
