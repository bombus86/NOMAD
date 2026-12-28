using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Nomad.Core;
using Nomad.Core.Configuration;
using Nomad.Core.Errors;
using Nomad.Core.Logging;
using Nomad.Core.Resources;

namespace Nomad.Ai;

/// <summary>
/// Локальний embedding-провайдер NOMAD (EMBEDDING-01): llama.cpp (llama-server --embedding, CPU-only, loopback).
/// Джерела runtime: явний embedding.runtimePath із локальної конфігурації або portable runtime у корені NOMAD
/// (engines/llama.cpp, runtime/llama.cpp, tools/llama.cpp). Модель: embedding.modelPath або каталоги
/// embedding.modelsDirectories (відносні від кореня NOMAD або явно задані). Диски не скануються, моделі не
/// завантажуються з інтернету. Підтримується EmbeddingGemma 2 (GGUF, архітектура gemma-embedding2):
/// запити — "task: search result | query: {content}", документи — "title: {title} | text: {content}",
/// усереднений пулінг (mean), L2-нормалізація, 768 вимірів (без Matryoshka-урізання).
/// </summary>
public sealed class LocalEmbeddingProvider : IEmbeddingProvider, IResourceReleasableModel, IDisposable
{
    public const string ProviderId = "llama.cpp";
    public const string QueryTemplate = "task: search result | query: {content}";
    public const string DocumentTemplate = "title: {title} | text: {content}";
    public const string PromptVersion = "embeddinggemma-2-v1";
    public const string Normalization = "L2";
    public const string Pooling = "mean";
    public const string Alias = "nomad-embed";

    private const int CatalogTtlMs = 2000;

    private readonly NomadPaths _paths;
    private readonly NomadConfig _config;
    private readonly ResourcePolicy _resources;
    private readonly INomadLog _log;
    private readonly object _scanLock = new();
    private readonly object _sync = new();
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly HttpClient _http;
    private readonly Dictionary<string, string> _versionCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (string Stamp, GgufHeaderInfo Header)> _inspectionCache = new(StringComparer.OrdinalIgnoreCase);

    private CatalogSnapshot? _catalog;
    private EmbeddingServerProcess? _process;
    private EmbeddingModelInfo? _loadedModel;
    private int? _dimension;
    private string? _loadingModelName;
    private int _activeRequests;
    private bool _userStopped;
    private string? _lastErrorCode;
    private string? _lastErrorMessage;
    private bool _disposed;
    private readonly Dictionary<string, string> _gpuLaunchFailures = new(StringComparer.OrdinalIgnoreCase);
    private AiGpuLaunchInfo? _launchInfo;
    private string? _residencyKey;

    /// <summary>
    /// GPU-08: планувальник GPU ENGINE (режим, backend, пристрій, gpuLayers, runtime, fallback) для embedding-рушія.
    /// null — CPU-only (типово). Помилка планувальника не блокує запуск: використовується CPU.
    /// </summary>
    public IEmbeddingGpuPlanner? GpuPlanner { get; set; }

    /// <summary>
    /// Wave 1: координатор резидентної пам'яті GPU ENGINE (GpuMemoryResidency). Реєструє embedding-модель,
    /// позначає активні запити (pin) і не дозволяє вивантажити її під час виконання/активних запитів.
    /// </summary>
    public IGpuResidencyCoordinator? Residency { get; set; }

    public LocalEmbeddingProvider(NomadPaths paths, NomadConfig config, ResourcePolicy resources, INomadLog log)
    {
        _paths = paths;
        _config = config;
        _resources = resources;
        _log = log;
        _http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };

        var snapshot = Refresh(force: true);
        if (!config.Embedding.Enabled)
            _log.Info("embedding", "Embedding Engine вимкнено в конфігурації (embedding.enabled=false); пошук FTS5 працює.");
        else if (snapshot.Runtime.Found && snapshot.Entries.Count > 0)
            _log.Info("embedding", $"Виявлено embedding-runtime: {snapshot.Runtime.Path} (версія {snapshot.Runtime.Version}); " +
                                   $"embedding-моделей: {snapshot.Entries.Count} ({string.Join(", ", snapshot.Entries.Select(e => e.Info.Name))}).");
        else
            _log.Warn("embedding", snapshot.Runtime.Found
                ? "Embedding-моделей не знайдено; NOMAD працює з FTS5 (Embedding Engine: NOT CONFIGURED)."
                : $"Embedding-runtime llama.cpp не знайдено ({snapshot.Runtime.Status}); NOMAD працює з FTS5 (Embedding Engine: NOT CONFIGURED).");
    }

    private EmbeddingConfig Cfg => _config.Embedding;

    // ==================== IEmbeddingProvider ====================

    public string Id => ProviderId;
    public bool IsConfigured => !_disposed && Cfg.Enabled && ComputeStatus(Refresh(force: false)).Configured;
    public string Status => _disposed ? EmbeddingStatuses.Stopped : ComputeStatus(Refresh(force: false)).Status;
    public string StatusDetail => _disposed ? "Embedding Engine зупинено." : ComputeStatus(Refresh(force: false)).Detail;
    public int? Dimension { get { lock (_sync) return _dimension; } }

    public EmbeddingProviderState GetState()
    {
        var snapshot = Refresh(force: false);
        if (_disposed)
        {
            return new EmbeddingProviderState
            {
                Status = EmbeddingStatuses.Stopped, Detail = "Embedding Engine зупинено.", ProviderId = ProviderId,
                Runtime = snapshot.Runtime, ModelDirectories = snapshot.Directories, Configured = false
            };
        }
        return BuildState(snapshot);
    }

    private EmbeddingProviderState BuildState(CatalogSnapshot snapshot)
    {
        EmbeddingServerProcess? proc;
        EmbeddingModelInfo? loaded;
        string? loadingName, lastCode, lastMsg;
        int? dim;
        bool userStopped;
        int active;
        AiGpuLaunchInfo? launchInfo;
        lock (_sync)
        {
            proc = _process;
            loaded = _loadedModel;
            loadingName = _loadingModelName;
            lastCode = _lastErrorCode;
            lastMsg = _lastErrorMessage;
            dim = _dimension;
            userStopped = _userStopped;
            active = _activeRequests;
            launchInfo = _launchInfo;
        }
        if (proc is not null && proc.HasExited)
        {
            lock (_sync)
            {
                if (ReferenceEquals(_process, proc)) HandleCrashLockedCore(proc);
                proc = _process;
                loaded = _loadedModel;
                lastCode = _lastErrorCode;
                lastMsg = _lastErrorMessage;
                launchInfo = _launchInfo;
            }
        }
        var running = proc is not null && !proc.HasExited;
        if (!running) loaded = null;
        var gpu = running && launchInfo is not null ? launchInfo : AiGpuLaunchInfo.Cpu();
        var (status, detail, configured) = ComputeStatus(snapshot, running, proc, loaded, loadingName, userStopped, lastMsg, active, gpu);
        var model = running && loaded is not null ? WithDimension(loaded, dim) : Candidate(snapshot);
        if (model is not null && dim is int d && model.Dimension is null && running) model = WithDimension(model, d);
        return new EmbeddingProviderState
        {
            Status = status,
            Detail = detail,
            ProviderId = ProviderId,
            Configured = configured,
            Running = running,
            ProcessId = running ? proc?.ProcessId : null,
            Endpoint = running ? proc?.Endpoint : null,
            Threads = running ? proc?.Threads : null,
            ContextSize = running ? proc?.ContextSize : null,
            Model = model,
            Runtime = snapshot.Runtime,
            ModelDirectories = snapshot.Directories,
            LastErrorCode = lastCode,
            LastErrorMessage = lastMsg,
            Notice = running ? "" : snapshot.Runtime.Found && snapshot.Entries.Count == 0 ? snapshot.ModelNotice : "",
            Gpu = gpu
        };
    }

    private static EmbeddingModelInfo WithDimension(EmbeddingModelInfo m, int? dim) => dim is null || m.Dimension == dim
        ? m
        : new EmbeddingModelInfo
        {
            Id = m.Id, Name = m.Name, Version = m.Version, FileName = m.FileName, Path = m.Path, SizeBytes = m.SizeBytes,
            SizeMb = m.SizeMb, Architecture = m.Architecture, Quantization = m.Quantization, License = m.License,
            Format = m.Format, ContextLength = m.ContextLength, LayerCount = m.LayerCount, HiddenSize = m.HiddenSize,
            Dimension = dim, Normalization = m.Normalization, Pooling = m.Pooling, QueryTemplate = m.QueryTemplate,
            DocumentTemplate = m.DocumentTemplate, PromptVersion = m.PromptVersion, Status = m.Status, Reason = m.Reason
        };

    private (string Status, string Detail, bool Configured) ComputeStatus(CatalogSnapshot snapshot)
    {
        EmbeddingServerProcess? proc;
        EmbeddingModelInfo? loaded;
        string? loadingName, lastMsg;
        bool userStopped;
        int active;
        AiGpuLaunchInfo? launchInfo;
        lock (_sync)
        {
            proc = _process;
            loaded = _loadedModel;
            loadingName = _loadingModelName;
            lastMsg = _lastErrorMessage;
            userStopped = _userStopped;
            active = _activeRequests;
            launchInfo = _launchInfo;
        }
        var running = proc is not null && !proc.HasExited;
        if (!running) loaded = null;
        var gpu = running && launchInfo is not null ? launchInfo : AiGpuLaunchInfo.Cpu();
        return ComputeStatus(snapshot, running, proc, loaded, loadingName, userStopped, lastMsg, active, gpu);
    }

    /// <summary>Опис фактичного режиму запуску embedding-рушія для текстів стану (GPU-08).</summary>
    private static string ModeLabel(AiGpuLaunchInfo? gpu) => gpu is { GpuLayers: > 0 }
        ? $"GPU offload: backend {gpu.Backend}, пристрій {gpu.Device}, gpuLayers {gpu.GpuLayers}" +
          (gpu.TotalLayers is int total ? $"/{total}" : "")
        : "CPU-only";

    private (string Status, string Detail, bool Configured) ComputeStatus(CatalogSnapshot snapshot, bool running,
        EmbeddingServerProcess? proc, EmbeddingModelInfo? loaded, string? loadingName, bool userStopped,
        string? lastMsg, int active, AiGpuLaunchInfo? gpu = null)
    {
        if (!Cfg.Enabled)
            return (EmbeddingStatuses.Disabled,
                "Embedding Engine вимкнено в конфігурації (embedding.enabled=false). NOMAD CHAT працює з повнотекстовим пошуком FTS5.", false);
        if (loadingName is not null)
            return (EmbeddingStatuses.Loading,
                $"Запуск embedding-моделі «{loadingName}» (llama.cpp --embedding, {ModeLabel(gpu)}, loopback 127.0.0.1). Зачекайте завершення.", true);
        if (running && loaded is not null && proc is not null)
        {
            if (active > 0)
                return (EmbeddingStatuses.Working,
                    $"Embedding-модель «{loaded.Name}» створює вектори (активних запитів: {active}; llama.cpp {snapshot.Runtime.Version}, {ModeLabel(gpu)}, потоків {proc.Threads}).", true);
            return (EmbeddingStatuses.Loaded,
                $"Embedding-модель «{loaded.Name}» завантажена (llama.cpp {snapshot.Runtime.Version}, {ModeLabel(gpu)}, " +
                $"розмірність {(_dimension is int d ? d.ToString() : "н/д")}, нормалізація L2, pooling mean, endpoint {proc.Endpoint} лише 127.0.0.1).", true);
        }
        if (!snapshot.Runtime.Found)
            return (EmbeddingStatuses.NotConfigured, snapshot.Runtime.Detail, false);
        if (snapshot.Entries.Count == 0)
            return (EmbeddingStatuses.NotConfigured, snapshot.ModelNotice, false);
        var candidate = Candidate(snapshot);
        if (candidate is null || candidate.Status != EmbeddingModelStatuses.Available)
            return (EmbeddingStatuses.NotConfigured,
                candidate is null ? snapshot.ModelNotice : $"Embedding-модель «{candidate.Name}» несумісна: {candidate.Reason}", false);
        if (userStopped)
            return (EmbeddingStatuses.Stopped,
                "Embedding-runtime зупинено користувачем. Наступний семантичний пошук або індексація запустить його знову; FTS5 працює.", true);
        if (lastMsg is not null)
            return (EmbeddingStatuses.Error, lastMsg + " Пошук FTS5 працює; семантичний пошук тимчасово недоступний.", true);
        var m = snapshot.Entries[0].Info;
        return (EmbeddingStatuses.Ready,
            $"Runtime llama.cpp знайдено (версія {snapshot.Runtime.Version}); embedding-модель «{m.Name}» ({m.Architecture}, " +
            $"{m.FileName}) буде запущено за потреби (CPU-only або GPU offload за рішенням GPU ENGINE у режимі CPU-GPU/GPU, " +
            "loopback 127.0.0.1, --embedding --pooling mean --embd-normalize 2).", true);
    }

    private static EmbeddingModelInfo? Candidate(CatalogSnapshot snapshot)
    {
        if (snapshot.Entries.Count == 0) return null;
        var available = snapshot.Entries.Where(e => e.Info.Status == EmbeddingModelStatuses.Available).ToList();
        if (available.Count == 0) return snapshot.Entries[0].Info;
        // Перевага моделі EmbeddingGemma (цільова модель ревізії), інакше перша доступна embedding-модель.
        var preferred = available.FirstOrDefault(e =>
            e.Info.Architecture.Contains("embeddinggemma", StringComparison.OrdinalIgnoreCase) ||
            e.Info.Name.Contains("embeddinggemma", StringComparison.OrdinalIgnoreCase));
        return (preferred ?? available[0]).Info;
    }

    public async Task<EmbeddingModelInfo> EnsureReadyAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed)
            throw new EmbeddingException(NomadErrorCodes.EmbeddingUnavailable, "Embedding Engine зупинено.");
        await _lifecycle.WaitAsync(cancellationToken);
        try
        {
            return await EnsureStartedCoreAsync(force: false, cancellationToken);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    public async Task<float[][]> EmbedAsync(IReadOnlyList<EmbeddingInput> inputs, EmbeddingKind kind, CancellationToken cancellationToken = default)
    {
        if (_disposed)
            throw new EmbeddingException(NomadErrorCodes.EmbeddingUnavailable, "Embedding Engine зупинено.");
        if (inputs.Count == 0)
            throw new EmbeddingException(NomadErrorCodes.EmbeddingInvalidText, "Порожній список текстів для створення embedding.", category: ErrorCategory.Validation, severity: ErrorSeverity.Low);
        var formatted = new List<string>(inputs.Count);
        foreach (var input in inputs)
        {
            var text = (input?.Text ?? "").Trim();
            if (text.Length == 0)
                throw new EmbeddingException(NomadErrorCodes.EmbeddingInvalidText, "Текст для embedding не може бути порожнім.", category: ErrorCategory.Validation, severity: ErrorSeverity.Low);
            formatted.Add(kind == EmbeddingKind.Query ? FormatQuery(text) : FormatDocument(input!.Title, text));
        }

        EmbeddingServerProcess proc;
        IDisposable? residencyLease = null;
        await _lifecycle.WaitAsync(cancellationToken);
        try
        {
            await EnsureStartedCoreAsync(force: false, cancellationToken);
            string? key;
            lock (_sync)
            {
                proc = _process ?? throw new EmbeddingException(NomadErrorCodes.EmbeddingRuntimeCrashed, "Embedding-runtime не запущено.");
                _activeRequests++;
                key = _residencyKey;
            }
            if (key is not null) residencyLease = Residency?.BeginRequest(key, kind == EmbeddingKind.Query ? "EMBEDDINGS_QUERY" : "EMBEDDINGS_DOCUMENT");
        }
        finally
        {
            _lifecycle.Release();
        }

        try
        {
            var vectors = await proc.EmbedAsync(_http, formatted, cancellationToken);
            var result = NormalizeAndValidate(vectors, inputs.Count);
            lock (_sync)
            {
                if (ReferenceEquals(_process, proc)) _lastErrorMessage = null;
            }
            return result;
        }
        catch (EmbeddingException ex)
        {
            if (ex.Code == NomadErrorCodes.EmbeddingRuntimeCrashed)
            {
                lock (_sync)
                {
                    if (ReferenceEquals(_process, proc)) HandleCrashLockedCore(proc);
                }
            }
            RecordError(ex.Code, ex.Message);
            _log.Warn("embedding", $"Помилка створення embedding [{ex.Code}]: {ex.Message}");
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

    private float[][] NormalizeAndValidate(float[][] vectors, int expectedCount)
    {
        if (vectors.Length != expectedCount)
            throw new EmbeddingException(NomadErrorCodes.EmbeddingRequestFailed,
                $"Embedding-рушій повернув {vectors.Length} вектор(ів) замість {expectedCount}.");
        int? dim;
        lock (_sync) dim = _dimension;
        var normalized = new float[vectors.Length][];
        for (var i = 0; i < vectors.Length; i++)
        {
            var v = vectors[i];
            if (v is null || v.Length == 0)
                throw new EmbeddingException(NomadErrorCodes.EmbeddingRequestFailed, "Embedding-рушій повернув порожній вектор.");
            if (dim is int known && v.Length != known)
                throw new EmbeddingException(NomadErrorCodes.EmbeddingRequestFailed,
                    $"Розмірність вектора ({v.Length}) не збігається з очікуваною ({known}); індекс не оновлено.");
            double sum = 0;
            for (var j = 0; j < v.Length; j++)
            {
                if (float.IsNaN(v[j]) || float.IsInfinity(v[j]))
                    throw new EmbeddingException(NomadErrorCodes.EmbeddingRequestFailed, "Embedding містить некоректні значення (NaN/Inf).");
                sum += (double)v[j] * v[j];
            }
            if (sum < 1e-12)
                throw new EmbeddingException(NomadErrorCodes.EmbeddingRequestFailed, "Embedding має нульову норму.");
            var norm = (float)Math.Sqrt(sum);
            var result = new float[v.Length];
            for (var j = 0; j < v.Length; j++) result[j] = v[j] / norm;
            normalized[i] = result;
        }
        if (dim is null && normalized.Length > 0)
        {
            lock (_sync) _dimension = normalized[0].Length;
        }
        return normalized;
    }

    public void Stop()
    {
        if (_disposed) return;
        lock (_sync)
        {
            if (_process is not null)
            {
                StopProcessLockedCore("зупинка користувачем");
                _userStopped = true;
                _lastErrorMessage = null;
                _log.Info("embedding", "Embedding-runtime зупинено користувачем.");
            }
        }
    }

    public static string FormatQuery(string text) => QueryTemplate.Replace("{content}", text.Trim());

    public static string FormatDocument(string? title, string text)
    {
        var t = string.IsNullOrWhiteSpace(title) ? "none" : title.Trim();
        return DocumentTemplate.Replace("{title}", t).Replace("{content}", text.Trim());
    }

    // ==================== lifecycle ====================

    private async Task<EmbeddingModelInfo> EnsureStartedCoreAsync(bool force, CancellationToken cancellationToken)
    {
        var snapshot = Refresh(force: true);
        var runtime = snapshot.Runtime;
        if (!Cfg.Enabled)
            throw new EmbeddingException(NomadErrorCodes.EmbeddingNotConfigured,
                "Embedding Engine вимкнено в конфігурації (embedding.enabled=false).", category: ErrorCategory.Configuration, severity: ErrorSeverity.Low);
        if (!runtime.Found)
        {
            var ex = new EmbeddingException(NomadErrorCodes.EmbeddingRuntimeNotFound, runtime.Detail, category: ErrorCategory.Configuration, severity: ErrorSeverity.High);
            RecordError(ex.Code, ex.Message);
            throw ex;
        }
        var entry = snapshot.Entries.Count == 0 ? null :
            snapshot.Entries.FirstOrDefault(e => e.Info.Status == EmbeddingModelStatuses.Available &&
                (e.Info.Architecture.Contains("embeddinggemma", StringComparison.OrdinalIgnoreCase) ||
                 e.Info.Name.Contains("embeddinggemma", StringComparison.OrdinalIgnoreCase)))
            ?? snapshot.Entries.FirstOrDefault(e => e.Info.Status == EmbeddingModelStatuses.Available)
            ?? snapshot.Entries[0];
        if (entry is null)
        {
            var explicitModel = (Cfg.ModelPath ?? "").Trim();
            var code = explicitModel.Length > 0 ? NomadErrorCodes.EmbeddingModelIncompatible : NomadErrorCodes.EmbeddingModelNotFound;
            var ex = new EmbeddingException(code, snapshot.ModelNotice, category: ErrorCategory.Configuration, severity: ErrorSeverity.High);
            RecordError(ex.Code, ex.Message);
            throw ex;
        }
        if (entry.Info.Status is EmbeddingModelStatuses.Incompatible or EmbeddingModelStatuses.Unreadable or EmbeddingModelStatuses.Missing)
        {
            var ex = new EmbeddingException(NomadErrorCodes.EmbeddingModelIncompatible,
                $"Embedding-модель «{entry.Info.Name}» несумісна: {entry.Info.Reason}", category: ErrorCategory.Configuration, severity: ErrorSeverity.High);
            RecordError(ex.Code, ex.Message);
            throw ex;
        }

        EmbeddingServerProcess? existing;
        EmbeddingModelInfo? loaded;
        int? dim;
        lock (_sync)
        {
            existing = _process;
            loaded = _loadedModel;
            dim = _dimension;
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
            else if (loaded is not null && loaded.Id == entry.Info.Id && dim is not null)
            {
                return WithDimension(loaded, dim);
            }
            else
            {
                lock (_sync) StopProcessLockedCore("зміна embedding-моделі");
            }
        }

        var resources = SafeSnapshot();
        var threads = ChooseThreads(resources);
        var ctx = ChooseContext(entry.Info);
        var estimateMb = EstimateMb(entry.Info);
        var totalMb = resources.TotalRamGb * 1024d;
        var availMb = resources.AvailableRamGb * 1024d;
        var reserveMb = ResourcePolicy.EffectiveRamReserveMb(totalMb, resources.RamReservePercent);
        if (totalMb > 0 && availMb < estimateMb)
        {
            var msg = $"Недостатньо вільної RAM для embedding-моделі «{entry.Info.Name}»: орієнтовно потрібно ~{estimateMb} МБ, " +
                      $"вільно {availMb:0} МБ із {totalMb:0} МБ — бракує ~{estimateMb - availMb:0} МБ навіть без резерву " +
                      $"(адаптивний запас {ResourcePolicy.EffectiveRamReservePercent(resources.RamReservePercent)}% = {reserveMb:0} МБ — лише попередження). " +
                      "Запуск скасовано; NOMAD CHAT працює з FTS5.";
            var ex = new EmbeddingException(NomadErrorCodes.EmbeddingInsufficientRam, msg, category: ErrorCategory.Resource, severity: ErrorSeverity.Medium);
            RecordError(ex.Code, ex.Message);
            _log.Warn("embedding", msg);
            throw ex;
        }
        if (totalMb > 0 && availMb - estimateMb < reserveMb)
            _log.Warn("embedding", $"Після запуску embedding-моделі «{entry.Info.Name}» залишиться ~{availMb - estimateMb:0} МБ — менше адаптивного запасу " +
                                   $"{ResourcePolicy.EffectiveRamReservePercent(resources.RamReservePercent)}% = {reserveMb:0} МБ; це попередження, не заборона — пробуємо запуск.");

        var exeFull = _paths.Resolve(runtime.Path);
        var timeout = 30 + (int)Math.Min(120, entry.Info.SizeBytes / 1048576 / 8);
        ulong? availRamBytes = resources.AvailableRamGb > 0
            ? (ulong)Math.Min(ulong.MaxValue, resources.AvailableRamGb * 1073741824d)
            : null;
        string? gpuFailure = null;
        lock (_sync) _gpuLaunchFailures.TryGetValue(entry.Info.Id, out gpuFailure);

        // GPU-08: параметри запуску (backend, пристрій, gpuLayers, KV-cache, runtime) формує GPU ENGINE; без нього — CPU-only.
        var gpuRequest = new EmbeddingGpuOffloadRequest
        {
            Operation = "EMBEDDINGS",
            Purpose = "embeddings",
            ModelId = entry.Info.Id,
            ModelName = entry.Info.Name,
            ModelPath = entry.FullPath,
            ModelFormat = entry.Info.Format,
            Quantization = entry.Info.Quantization,
            Architecture = entry.Info.Architecture,
            LayerCount = entry.Info.LayerCount,
            EmbeddingLength = entry.Info.HiddenSize,
            ContextSize = ctx,
            ModelSizeBytes = entry.Info.SizeBytes,
            AvailableRamBytes = availRamBytes,
            RuntimePath = exeFull,
            ForceCpu = gpuFailure is not null,
            FailureReason = gpuFailure
        };
        var plan = PlanEmbeddingLaunchSafe(GpuPlanner, gpuRequest);
        if (!plan.Runnable)
        {
            var blocked = new EmbeddingException(NomadErrorCodes.EmbeddingRuntimeStartFailed,
                $"GPU-режим недоступний, а повернення на CPU заборонено (gpuEngine.cpuFallback=false): " +
                $"{plan.FallbackReasonCode}: {plan.FallbackReason}", severity: ErrorSeverity.High);
            RecordError(blocked.Code, blocked.Message);
            _log.Error("embedding", $"Не вдалося запустити embedding-модель «{entry.Info.Name}» [{blocked.Code}]: {blocked.Message}");
            throw blocked;
        }

        var launchDesc = plan.GpuLayers > 0
            ? $"GPU offload: backend={plan.Backend}, device={plan.Device}, gpuLayers={plan.GpuLayers}" +
              (plan.TotalLayers is int totalL ? $"/{totalL}" : "") + $", kvCache={plan.KvCacheType}"
            : "CPU-only (без GPU offload)";
        if (plan.FallbackUsed)
            launchDesc += $"; fallback: {plan.FallbackReasonCode} — {plan.FallbackReason}";
        _log.Info("embedding", $"Запуск embedding-моделі «{entry.Info.Name}» ({entry.Info.FileName}, {entry.Info.SizeMb:0.0} МБ): " +
                               $"runtime={runtime.Path}, ctx={ctx}, threads={threads}; {launchDesc}, --embedding --pooling mean --embd-normalize 2.");
        lock (_sync) _loadingModelName = entry.Info.Name;
        EmbeddingServerProcess proc;
        try
        {
            var started = await StartProcessWithFallbackAsync(gpuRequest, plan, entry, exeFull, ctx, threads, timeout, cancellationToken);
            proc = started.Process;
            plan = started.Plan;
        }
        catch (EmbeddingException ex)
        {
            RecordError(ex.Code, ex.Message);
            _log.Error("embedding", $"Не вдалося запустити embedding-модель «{entry.Info.Name}» [{ex.Code}]: {ex.Message}");
            throw;
        }
        finally
        {
            lock (_sync) _loadingModelName = null;
        }

        // Пробний запит: визначаємо фактичну розмірність вектора та перевіряємо коректність відповіді.
        int probedDim;
        try
        {
            var probe = await proc.EmbedAsync(_http, new[] { FormatQuery("ping") }, cancellationToken);
            if (probe.Length != 1 || probe[0].Length == 0)
                throw new EmbeddingException(NomadErrorCodes.EmbeddingModelLoadFailed, "Пробний embedding повернув некоректну відповідь.");
            var p = probe[0];
            double norm = 0;
            for (var i = 0; i < p.Length; i++)
            {
                if (float.IsNaN(p[i]) || float.IsInfinity(p[i]))
                    throw new EmbeddingException(NomadErrorCodes.EmbeddingModelLoadFailed, "Пробний embedding містить NaN/Inf (перевірте формат моделі).");
                norm += (double)p[i] * p[i];
            }
            if (norm < 1e-12)
                throw new EmbeddingException(NomadErrorCodes.EmbeddingModelLoadFailed, "Пробний embedding має нульову норму.");
            probedDim = p.Length;
        }
        catch (Exception ex)
        {
            try { proc.Dispose(); } catch { /* ignore */ }
            if (ex is OperationCanceledException) throw;
            var embEx = ex as EmbeddingException ?? new EmbeddingException(NomadErrorCodes.EmbeddingModelLoadFailed,
                $"Пробний embedding не виконано: {ex.Message}", severity: ErrorSeverity.High, inner: ex);
            RecordError(embEx.Code, embEx.Message);
            _log.Error("embedding", $"Embedding-модель не пройшла пробний запит: {embEx.Message}");
            throw embEx;
        }

        EmbeddingModelInfo modelInfo;
        var gpuInfo = ToLaunchInfo(plan);
        lock (_sync)
        {
            _process = proc;
            _dimension = probedDim;
            _loadedModel = WithDimension(entry.Info, probedDim);
            modelInfo = _loadedModel;
            _userStopped = false;
            _lastErrorCode = null;
            _lastErrorMessage = null;
            _launchInfo = gpuInfo;
            _resources.SetModelFootprint("embedding", EstimateMb(modelInfo));
            _residencyKey = null;
            try { _residencyKey = Residency?.Register(BuildResidencyRequest(gpuRequest, plan)); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { _log.Warn("embedding", $"Реєстрація резидентної пам'яті embedding не вдалася: {ex.GetType().Name}."); }
        }
        _log.Info("embedding", $"Embedding-модель «{modelInfo.Name}» завантажено: pid={proc.ProcessId}, endpoint={proc.Endpoint} (loopback), " +
                               $"ctx={proc.ContextSize}, threads={proc.Threads}, режим: {ModeLabel(gpuInfo)}, розмірність={probedDim}, нормалізація L2, pooling mean.");
        return modelInfo;
    }

    private sealed record StartedEmbedding(EmbeddingServerProcess Process, EmbeddingGpuLaunchPlan Plan);

    private EmbeddingGpuLaunchPlan PlanEmbeddingLaunchSafe(IEmbeddingGpuPlanner? planner, EmbeddingGpuOffloadRequest request)
    {
        if (planner is null) return CpuEmbeddingPlan(request, false, EmbeddingGpuFallbackCodes.None, "");
        try
        {
            return planner.PlanEmbeddingLaunch(request) ?? CpuEmbeddingPlan(request, true, EmbeddingGpuFallbackCodes.GpuExecutionFailed,
                "планувальник GPU ENGINE не повернув план; обрано CPU.");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Warn("embedding", $"Помилка планувальника GPU ENGINE: {ex.GetType().Name}: {ex.Message}; обрано CPU (fallback).");
            return CpuEmbeddingPlan(request, true, EmbeddingGpuFallbackCodes.GpuExecutionFailed,
                $"помилка планувальника GPU ENGINE: {ex.Message}; обрано CPU.");
        }
    }

    private static EmbeddingGpuLaunchPlan CpuEmbeddingPlan(EmbeddingGpuOffloadRequest request, bool fallback, string code, string reason)
    {
        var detail = request.ForceCpu && !string.IsNullOrWhiteSpace(request.FailureReason) && string.IsNullOrEmpty(reason)
            ? $"GPU-запуск не вдався: {request.FailureReason}; обрано CPU."
            : reason;
        return new EmbeddingGpuLaunchPlan
        {
            Runnable = true, Mode = "CPU", RequestedMode = "CPU", Backend = "CPU", Device = "CPU", DeviceArgument = "",
            GpuLayers = 0, TotalLayers = request.LayerCount, GpuLayersSetting = "0", KvCacheType = "AUTO",
            AccelerationStatus = "NOT_IMPLEMENTED", FallbackUsed = fallback, FallbackReasonCode = code,
            FallbackReason = detail, CreatedAt = DateTimeOffset.Now.ToString("O"),
            LaunchParameters = new Dictionary<string, string>
            {
                ["operation"] = string.IsNullOrWhiteSpace(request.Operation) ? "EMBEDDINGS" : request.Operation,
                ["mode"] = "CPU", ["backend"] = "CPU", ["device"] = "CPU", ["gpuLayers"] = "0", ["kvCacheType"] = "AUTO"
            },
            Diagnostics = Array.Empty<string>()
        };
    }

    private static AiGpuLaunchInfo ToLaunchInfo(EmbeddingGpuLaunchPlan plan) => new()
    {
        Mode = plan.Mode, RequestedMode = plan.RequestedMode, Backend = plan.Backend, Device = plan.Device,
        GpuLayers = plan.GpuLayers, TotalLayers = plan.TotalLayers, GpuLayersSetting = plan.GpuLayersSetting,
        KvCacheType = plan.KvCacheType, AccelerationStatus = plan.AccelerationStatus, FallbackUsed = plan.FallbackUsed,
        FallbackReasonCode = plan.FallbackReasonCode, FallbackReason = plan.FallbackReason
    };

    private async Task<StartedEmbedding> StartProcessWithFallbackAsync(EmbeddingGpuOffloadRequest request, EmbeddingGpuLaunchPlan plan,
        CatalogEntry entry, string exeFull, int ctx, int threads, int timeout, CancellationToken cancellationToken)
    {
        var runtimeExe = exeFull;
        if (!string.IsNullOrWhiteSpace(plan.RuntimePath))
        {
            try { runtimeExe = _paths.Resolve(plan.RuntimePath!); }
            catch { runtimeExe = plan.RuntimePath!; }
        }
        var options = new EmbeddingLaunchOptions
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
                    throw new EmbeddingException(NomadErrorCodes.EmbeddingRuntimeStartFailed,
                        $"GPU: недостатньо резидентної пам'яті ({admission.ReasonCode}): {admission.Reason}", severity: ErrorSeverity.High);
            }
            var proc = await EmbeddingServerProcess.StartAsync(runtimeExe, entry.FullPath, ctx, threads, timeout,
                cancellationToken, options);
            return new StartedEmbedding(proc, plan);
        }
        catch (EmbeddingException ex) when (plan.GpuLayers > 0)
        {
            _log.Warn("embedding", $"GPU-запуск embedding-моделі «{entry.Info.Name}» (backend={plan.Backend}, gpuLayers={plan.GpuLayers}) " +
                                   $"не вдався [{ex.Code}]: {ex.Message}; повернення на CPU (fallback).");
            lock (_sync) _gpuLaunchFailures[entry.Info.Id] = ex.Message;
            var forced = request with { ForceCpu = true, FailureReason = ex.Message };
            var cpuPlan = PlanEmbeddingLaunchSafe(GpuPlanner, forced);
            if (!cpuPlan.Runnable || cpuPlan.GpuLayers > 0) throw;
            _log.Warn("embedding", $"Fallback на CPU ({cpuPlan.FallbackReasonCode}): {cpuPlan.FallbackReason}");
            var proc = await EmbeddingServerProcess.StartAsync(exeFull, entry.FullPath, ctx, threads, timeout,
                cancellationToken, EmbeddingLaunchOptions.CpuOnly);
            return new StartedEmbedding(proc, cpuPlan);
        }
    }

    private static int ChooseThreads(ResourceSnapshot s)
    {
        var cores = Math.Max(1, s.LogicalCores);
        var percent = s.CpuLimitPercent is > 0 and <= 100 ? s.CpuLimitPercent : 100;
        return Math.Max(1, Math.Min(cores, (int)Math.Floor(cores * percent / 100d)));
    }

    private int ChooseContext(EmbeddingModelInfo model)
    {
        var cap = Math.Clamp(Cfg.ContextSize, 512, 8192);
        var ctx = model.ContextLength is int trained && trained > 0 ? Math.Min(trained, cap) : cap;
        return Math.Max(512, ctx);
    }

    private static int EstimateMb(EmbeddingModelInfo model) =>
        (int)Math.Ceiling(model.SizeBytes / 1048576.0 * 1.15) + 128;

    private ResourceSnapshot SafeSnapshot()
    {
        try { return _resources.Snapshot(); }
        catch { return new ResourceSnapshot { LogicalCores = Environment.ProcessorCount, CpuLimitPercent = 100, RamReservePercent = ResourcePolicy.AdaptiveRamReservePercent }; }
    }

    private void RecordError(string code, string message)
    {
        lock (_sync)
        {
            _lastErrorCode = code;
            _lastErrorMessage = message;
        }
    }

    private static GpuResidencyRequest BuildResidencyRequest(EmbeddingGpuOffloadRequest request, EmbeddingGpuLaunchPlan plan) =>
        GpuResidencyFootprint.ForEmbeddings(request.ModelId, request.ModelName, plan.Device, plan.Backend, plan.Mode,
            plan.GpuLayers, plan.TotalLayers ?? request.LayerCount, request.ModelSizeBytes,
            GpuResidencyFootprint.ParseUlong(plan.LaunchParameters, "estimatedGpuMemoryBytes"), "embeddings-launch");

    /// <summary>
    /// Wave 1: безпечне вивантаження резидентної embedding-моделі на запит GpuMemoryResidency. Повертає false,
    /// якщо модель виконує операцію або має активні запити (_activeRequests &gt; 0) — ресурси НЕ звільняються.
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
                _lastErrorCode = null;
                _lastErrorMessage = null;
                _log.Info("embedding", $"Резидентну embedding-модель вивантажено (причина: {reason}); модель буде запущено повторно за потреби.");
                return true;
            }
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    private void HandleCrashLockedCore(EmbeddingServerProcess proc)
    {
        var code = proc.ExitCode;
        var hint = proc.TailHint();
        try { proc.Dispose(); } catch { /* ignore */ }
        var crashedKey = _residencyKey;
        _residencyKey = null;
        _process = null;
        _loadedModel = null;
        _resources.ClearModelFootprint("embedding");
        if (crashedKey is not null)
        {
            try { Residency?.MarkUnloaded(crashedKey, "embedding-runtime аварійно завершився"); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { /* облік не має ламати обробку збою */ }
        }
        _lastErrorCode = NomadErrorCodes.EmbeddingRuntimeCrashed;
        _lastErrorMessage = $"Embedding-runtime llama.cpp аварійно завершився (код {code?.ToString() ?? "н/д"}).{hint} " +
                            "Пошук FTS5 працює; індекс не пошкоджено.";
        _log.Error("embedding", $"Embedding-runtime аварійно завершився (pid={proc.ProcessId}, код {code?.ToString() ?? "н/д"}).");
    }

    private void StopProcessLockedCore(string reason)
    {
        var proc = _process;
        if (proc is null) return;
        var pid = proc.ProcessId;
        var key = _residencyKey;
        _residencyKey = null;
        _process = null;
        _loadedModel = null;
        _resources.ClearModelFootprint("embedding");
        try { proc.Dispose(); } catch { /* ignore */ }
        if (key is not null)
        {
            try { Residency?.MarkUnloaded(key, reason); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { /* облік не має ламати зупинку */ }
        }
        _log.Info("embedding", $"Embedding-runtime llama.cpp зупинено (причина: {reason}, pid={pid}).");
    }

    // ==================== RESOURCE-01: адаптивне керування ресурсами ====================

    /// <summary>
    /// Звільнення embedding-процесу на вимогу адаптивного режиму (RESOURCE-01):
    /// процес завершується й dispose-иться, footprint знімається; статус не стає «зупинено користувачем»,
    /// тому наступний семантичний пошук автоматично запустить модель знову.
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
                _userStopped = false;
                _lastErrorMessage = null;
                _lastErrorCode = null;
                return true;
            }
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    // ==================== discovery ====================

    private CatalogSnapshot Refresh(bool force)
    {
        lock (_scanLock)
        {
            var now = DateTimeOffset.UtcNow;
            if (!force && _catalog is not null && (now - _catalog.At).TotalMilliseconds < CatalogTtlMs)
                return _catalog;
            _catalog = Scan();
            return _catalog;
        }
    }

    private CatalogSnapshot Scan()
    {
        var runtime = EmbeddingRuntimeLocator.Locate(_paths, Cfg, _versionCache);
        var internalDir = NomadPaths.NormalizeDirectory(_paths.ModelsDir);
        var dirs = new List<(string Full, string Source, bool Recursive)> { (internalDir, "internal", true) };
        var directories = new List<string>();
        var missing = new List<string>();

        var explicitModel = (Cfg.ModelPath ?? "").Trim();
        if (explicitModel.Length > 0)
        {
            string full;
            try { full = _paths.Resolve(explicitModel); }
            catch { full = explicitModel; }
            if (!File.Exists(full))
            {
                return new CatalogSnapshot
                {
                    Runtime = runtime, Entries = new List<CatalogEntry>(), Directories = directories,
                    ModelNotice = $"Embedding-модель не знайдено: {_paths.Display(full)} (embedding.modelPath). " +
                                  "Вкажіть коректний шлях до GGUF embedding-моделі в config/nomad.local.json або приберіть embedding.modelPath, " +
                                  "щоб шукати в каталогах моделей. Автоматичне завантаження моделей вимкнено; NOMAD працює з FTS5.",
                    At = DateTimeOffset.UtcNow
                };
            }
            var info = BuildModelInfo(full, "configured", isExplicit: true);
            var entries = info.Status == EmbeddingModelStatuses.Available || info.Status == EmbeddingModelStatuses.Incompatible
                ? new List<CatalogEntry> { new(full, info) }
                : new List<CatalogEntry>();
            return new CatalogSnapshot
            {
                Runtime = runtime, Entries = entries, Directories = directories,
                ModelNotice = entries.Count == 0
                    ? $"Embedding-модель «{info.FileName}» недоступна: {info.Reason}"
                    : "",
                At = DateTimeOffset.UtcNow
            };
        }

        directories.Add(_paths.Display(internalDir));
        foreach (var raw in Cfg.ModelsDirectories ?? new List<string>())
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            string full;
            try { full = NomadPaths.NormalizeDirectory(_paths.Resolve(raw)); }
            catch { missing.Add(raw); continue; }
            if (string.Equals(full, internalDir, NomadPaths.PathComparison)) continue;
            if (!Directory.Exists(full)) { missing.Add(_paths.Display(full)); continue; }
            if (dirs.Any(d => string.Equals(d.Full, full, NomadPaths.PathComparison))) continue;
            dirs.Add((full, "external", false));
            directories.Add(_paths.Display(full));
        }

        var found = new List<CatalogEntry>();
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
                var info = BuildModelInfo(full, source, isExplicit: false);
                if (info.Status != EmbeddingModelStatuses.Available) continue;
                found.Add(new CatalogEntry(full, info));
            }
        }
        found.Sort((a, b) =>
        {
            var byName = string.Compare(a.Info.Name, b.Info.Name, StringComparison.OrdinalIgnoreCase);
            return byName != 0 ? byName : string.Compare(a.Info.FileName, b.Info.FileName, StringComparison.OrdinalIgnoreCase);
        });

        var allDirs = directories.Count == 0 ? _paths.Display(internalDir) : string.Join(", ", directories);
        return new CatalogSnapshot
        {
            Runtime = runtime,
            Entries = found,
            Directories = directories.Count == 0 ? new List<string> { _paths.Display(internalDir) } : directories,
            ModelNotice = found.Count == 0
                ? $"Сумісних GGUF embedding-моделей не знайдено. Каталоги пошуку: {allDirs}" +
                  (missing.Count > 0 ? $"; відсутні: {string.Join(", ", missing)}" : "") + ". " +
                  "Розмістіть GGUF embedding-модель (наприклад, EmbeddingGemma 2) у models/ або вкажіть embedding.modelPath / " +
                  "embedding.modelsDirectories у config/nomad.local.json. Автоматичне завантаження моделей вимкнено; NOMAD працює з FTS5."
                : "",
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
                // Каталог недоступний — пропускаємо; повне сканування дисків не виконується.
            }
        }
        Walk(dir, 0);
        return results;
    }

    /// <summary>Чи схожа архітектура GGUF на embedding-модель (генеративні чат-моделі не вважаються сумісними).</summary>
    public static bool IsEmbeddingArchitecture(string? architecture)
    {
        var a = (architecture ?? "").ToLowerInvariant();
        if (a.Length == 0) return false;
        return a.Contains("embed", StringComparison.Ordinal) || a.Contains("bert", StringComparison.Ordinal) ||
               a.Contains("roberta", StringComparison.Ordinal) || a.Contains("nomic", StringComparison.Ordinal) ||
               a.Contains("gte", StringComparison.Ordinal) || a.Contains("bge", StringComparison.Ordinal) ||
               a == "t5encoder" || a.StartsWith("e5", StringComparison.Ordinal);
    }

    private EmbeddingModelInfo BuildModelInfo(string fullPath, string source, bool isExplicit)
    {
        FileInfo fi;
        try { fi = new FileInfo(fullPath); }
        catch { fi = new FileInfo(Path.Combine(Path.GetTempPath(), "nomad-missing.gguf")); }
        var fileName = Path.GetFileName(fullPath);
        var id = "emb_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fullPath.ToLowerInvariant())))[..10].ToLowerInvariant();
        var nameFromFile = Path.GetFileNameWithoutExtension(fileName);
        var pathDisplay = _paths.Display(fullPath);
        if (!fi.Exists)
        {
            return new EmbeddingModelInfo
            {
                Id = id, Name = nameFromFile, FileName = fileName, Path = pathDisplay, Format = "UNKNOWN",
                Status = EmbeddingModelStatuses.Missing, Reason = "файл моделі відсутній"
            };
        }

        GgufHeaderInfo header;
        var stamp = fi.Length + "|" + fi.LastWriteTimeUtc.Ticks;
        lock (_inspectionCache)
        {
            if (_inspectionCache.TryGetValue(fullPath, out var cached) && cached.Stamp == stamp)
                header = cached.Header;
            else
            {
                header = GgufInspector.Inspect(fullPath);
                if (_inspectionCache.Count > 128) _inspectionCache.Clear();
                _inspectionCache[fullPath] = (stamp, header);
            }
        }

        var sizeMb = Math.Round(fi.Length / 1048576.0, 1);
        var arch = header.Architecture ?? "UNKNOWN";
        var quant = "UNKNOWN";
        if (header.FileType is uint ft)
            quant = GgufInspector.QuantizationFromFileType(ft) ?? "UNKNOWN";
        if (quant == "UNKNOWN")
            quant = GgufInspector.QuantizationFromName(fileName) ?? "UNKNOWN";

        string status, reason;
        if (!header.Readable)
        {
            status = EmbeddingModelStatuses.Unreadable; reason = $"файл недоступний для читання: {header.Error}";
        }
        else if (!header.IsGguf)
        {
            status = EmbeddingModelStatuses.Incompatible; reason = "файл не є коректним GGUF (magic не відповідає формату)";
        }
        else if (header.Version is < 1 or > 3)
        {
            status = EmbeddingModelStatuses.Incompatible; reason = $"непідтримувана версія GGUF v{header.Version}";
        }
        else if (!IsEmbeddingArchitecture(arch))
        {
            status = EmbeddingModelStatuses.Incompatible;
            reason = $"архітектура {arch} не є embedding-моделлю; звичайна генеративна GGUF-модель не використовується для embeddings";
        }
        else
        {
            status = EmbeddingModelStatuses.Available;
            reason = $"GGUF v{header.Version}, архітектура {arch}; embedding-режим llama.cpp (--embedding, pooling mean, L2-нормалізація).";
        }

        return new EmbeddingModelInfo
        {
            Id = id,
            Name = header.GeneralName ?? nameFromFile,
            Version = header.GeneralVersion ?? header.SizeLabel ?? "UNKNOWN",
            FileName = fileName,
            Path = pathDisplay,
            SizeBytes = fi.Length,
            SizeMb = sizeMb,
            Architecture = arch,
            Quantization = quant,
            License = header.License ?? "UNKNOWN",
            Format = header.IsGguf ? "GGUF" : "UNKNOWN",
            ContextLength = header.ContextLength,
            LayerCount = header.LayerCount,
            HiddenSize = header.EmbeddingLength,
            Dimension = Dimension,
            Normalization = Normalization,
            Pooling = Pooling,
            QueryTemplate = QueryTemplate,
            DocumentTemplate = DocumentTemplate,
            PromptVersion = PromptVersion,
            Status = status,
            Reason = reason
        };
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
        try { _lifecycle.Dispose(); } catch { /* ignore */ }
    }

    private sealed class CatalogEntry
    {
        public CatalogEntry(string fullPath, EmbeddingModelInfo info)
        {
            FullPath = fullPath;
            Info = info;
        }
        public string FullPath { get; }
        public EmbeddingModelInfo Info { get; }
    }

    private sealed class CatalogSnapshot
    {
        public AiRuntimeInfo Runtime { get; init; } = new();
        public IReadOnlyList<CatalogEntry> Entries { get; init; } = Array.Empty<CatalogEntry>();
        public IReadOnlyList<string> Directories { get; init; } = Array.Empty<string>();
        public string ModelNotice { get; init; } = "";
        public DateTimeOffset At { get; init; }
    }
}

/// <summary>Пошук runtime llama.cpp для embeddings: embedding.runtimePath або portable-каталоги в корені NOMAD.</summary>
public static class EmbeddingRuntimeLocator
{
    private static readonly string[] PortableRoots = { "engines/llama.cpp", "runtime/llama.cpp", "tools/llama.cpp" };

    public static AiRuntimeInfo Locate(NomadPaths paths, EmbeddingConfig config, Dictionary<string, string>? versionCache = null)
    {
        var exeName = LlamaRuntimeLocator.ExecutableName;
        var configured = (config.RuntimePath ?? "").Trim();
        if (configured.Length > 0)
        {
            string resolved;
            try { resolved = paths.Resolve(configured); }
            catch { resolved = configured; }
            string? exe = null;
            if (Directory.Exists(resolved))
            {
                var candidate = Path.Combine(resolved, exeName);
                if (File.Exists(candidate)) exe = candidate;
            }
            else if (File.Exists(resolved)) exe = resolved;

            if (exe is not null)
            {
                var full = Path.GetFullPath(exe);
                var version = LlamaRuntimeLocator.ReadVersion(full, versionCache);
                return new AiRuntimeInfo
                {
                    Found = true, Status = "FOUND", Kind = "llama.cpp", Path = paths.Display(full),
                    Directory = paths.Display(Path.GetDirectoryName(full) ?? paths.Root), Source = "configured",
                    Version = version,
                    Detail = $"Embedding-runtime llama.cpp знайдено: {paths.Display(full)} (версія {version}, джерело: embedding.runtimePath). " +
                             "Запуск: CPU-only (-ngl 0) або GPU offload через GPU ENGINE (режим CPU-GPU/GPU і сумісний GPU-runtime); HTTP лише на 127.0.0.1."
                };
            }
            var configuredRoot = Path.GetPathRoot(resolved) ?? "";
            var actualRoot = Path.GetPathRoot(paths.Root) ?? "";
            var driveHint = configuredRoot.Length > 0 && actualRoot.Length > 0 &&
                            !string.Equals(configuredRoot, actualRoot, StringComparison.OrdinalIgnoreCase)
                ? $" Шлях вказує на інший диск ({configuredRoot.TrimEnd('\\')}), ніж фактичний корінь NOMAD ({actualRoot.TrimEnd('\\')}); підтримуються відносні шляхи від кореня."
                : "";
            return new AiRuntimeInfo
            {
                Found = false, Status = "NOT FOUND", Source = "configured", Path = paths.Display(resolved),
                Detail = $"У embedding.runtimePath вказано «{paths.Display(resolved)}», але {exeName} там не знайдено. " +
                         $"Фактичний корінь NOMAD: {paths.Root}.{driveHint} " +
                         "Виправте шлях у config/nomad.local.json (embedding.runtimePath) або приберіть його, щоб NOMAD використав " +
                         "portable runtime у корені (engines/llama.cpp). NOMAD працює без embeddings (FTS5)."
            };
        }

        foreach (var relative in PortableRoots)
        {
            var baseDir = Path.Combine(paths.Root, relative.Replace('/', Path.DirectorySeparatorChar));
            if (!Directory.Exists(baseDir)) continue;
            var direct = Path.Combine(baseDir, exeName);
            if (File.Exists(direct)) return Found(paths, direct, versionCache);
            string[] subDirs;
            try { subDirs = Directory.GetDirectories(baseDir); }
            catch { continue; }
            Array.Sort(subDirs, StringComparer.OrdinalIgnoreCase);
            Array.Reverse(subDirs);
            foreach (var sub in subDirs)
            {
                var candidate = Path.Combine(sub, exeName);
                if (File.Exists(candidate)) return Found(paths, candidate, versionCache);
            }
        }

        return new AiRuntimeInfo
        {
            Found = false, Status = "NOT FOUND", Source = "none",
            Detail = $"Embedding-runtime llama.cpp ({exeName} з підтримкою --embedding, наприклад свіжий офіційний build) не знайдено. " +
                     "Розмістіть portable runtime у каталозі engines/llama.cpp/ у корені NOMAD або вкажіть embedding.runtimePath " +
                     "у config/nomad.local.json. Автоматичне завантаження runtime вимкнено; NOMAD працює з FTS5."
        };
    }

    private static AiRuntimeInfo Found(NomadPaths paths, string exePath, Dictionary<string, string>? versionCache)
    {
        var full = Path.GetFullPath(exePath);
        var version = LlamaRuntimeLocator.ReadVersion(full, versionCache);
        return new AiRuntimeInfo
        {
            Found = true, Status = "FOUND", Kind = "llama.cpp", Path = paths.Display(full),
            Directory = paths.Display(Path.GetDirectoryName(full) ?? paths.Root), Source = "portable", Version = version,
            Detail = $"Embedding-runtime llama.cpp знайдено: {paths.Display(full)} (версія {version}, джерело: portable у корені NOMAD). " +
                     "Запуск: CPU-only (-ngl 0) або GPU offload через GPU ENGINE (режим CPU-GPU/GPU і сумісний GPU-runtime); HTTP лише на 127.0.0.1."
        };
    }
}

/// <summary>
/// Керований дочірній процес llama-server у режимі embeddings: loopback HTTP із випадковим API-ключем,
/// очікування /health, запити /v1/embeddings. Типово CPU-only (-ngl 0); GPU-08: GPU offload (-ngl N, -dev, -ctk/-ctv)
/// лише за планом GPU ENGINE. Один процес на провайдер; паралельні запити серіалізуються викликачем.
/// </summary>
public sealed class EmbeddingServerProcess : IDisposable
{
    private const int TailLimit = 80;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly Process _process;
    private readonly Queue<string> _tail = new();
    private readonly object _tailLock = new();
    private bool _stopped;

    public string Endpoint { get; }
    public int Port { get; }
    public int ProcessId { get; }
    public string ApiKey { get; }
    public int ContextSize { get; }
    public int Threads { get; }
    /// <summary>GPU-08: фактично застосована кількість GPU-шарів (0 — CPU-only).</summary>
    public int GpuLayers { get; }
    /// <summary>GPU-08: значення -dev (порожнє — пристрій backend за замовчуванням).</summary>
    public string DeviceArgument { get; }
    /// <summary>GPU-08: тип KV-cache (AUTO — не передається).</summary>
    public string KvCacheType { get; }
    public DateTimeOffset StartedAt { get; } = DateTimeOffset.Now;

    private EmbeddingServerProcess(Process process, int port, string apiKey, int contextSize, int threads, EmbeddingLaunchOptions options)
    {
        _process = process;
        Port = port;
        ProcessId = process.Id;
        ApiKey = apiKey;
        ContextSize = contextSize;
        Threads = threads;
        GpuLayers = Math.Max(0, options.GpuLayers);
        DeviceArgument = options.DeviceArgument ?? "";
        KvCacheType = string.IsNullOrWhiteSpace(options.KvCacheType) ? "AUTO" : options.KvCacheType;
        Endpoint = $"http://127.0.0.1:{port}";
    }

    public bool HasExited
    {
        get { try { return _process.HasExited; } catch { return true; } }
    }

    public int? ExitCode
    {
        get { try { return _process.HasExited ? _process.ExitCode : null; } catch { return null; } }
    }

    public string TailHint()
    {
        lock (_tailLock)
        {
            if (_tail.Count == 0) return "";
            // Найінформативніший рядок: причина відмови завантаження моделі, а не лише фінальне "exiting".
            var important = _tail.LastOrDefault(l =>
                l.Contains("unknown model architecture", StringComparison.OrdinalIgnoreCase) ||
                l.Contains("error loading model", StringComparison.OrdinalIgnoreCase) ||
                l.Contains("failed to load model", StringComparison.OrdinalIgnoreCase) ||
                l.Contains("out of memory", StringComparison.OrdinalIgnoreCase));
            var last = !string.IsNullOrWhiteSpace(important) ? important : _tail.LastOrDefault(l => l.Length > 0);
            return string.IsNullOrWhiteSpace(last) ? "" : " Останній рядок журналу runtime: " + last;
        }
    }

    /// <summary>
    /// Аргументи запуску embedding llama-server (GPU-08): типово CPU-only (-ngl 0); з планом GPU ENGINE —
    /// -ngl N, необов'язково -dev та -ctk/-ctv. --embedding: режим векторних представлень;
    /// --pooling mean і --embd-normalize 2 (L2) відповідають специфікації EmbeddingGemma 2.
    /// -b/-ub = контекст, щоб фрагмент будь-якої допустимої довжини оброблявся одним батчем.
    /// </summary>
    public static IReadOnlyList<string> BuildArguments(string modelPath, int port, string apiKey, int contextSize, int threads,
        EmbeddingLaunchOptions? options = null)
    {
        var o = options ?? EmbeddingLaunchOptions.CpuOnly;
        var args = new List<string>
        {
            "-m", modelPath, "--host", "127.0.0.1", "--port", port.ToString(),
            "-c", contextSize.ToString(), "-t", threads.ToString(), "-ngl", Math.Max(0, o.GpuLayers).ToString()
        };
        if (!string.IsNullOrWhiteSpace(o.DeviceArgument))
        {
            args.Add("-dev");
            args.Add(o.DeviceArgument.Trim());
        }
        var kv = (o.KvCacheType ?? "AUTO").Trim();
        if (kv.Length > 0 && !string.Equals(kv, "AUTO", StringComparison.OrdinalIgnoreCase))
        {
            args.Add("-ctk");
            args.Add(kv);
            args.Add("-ctv");
            args.Add(kv);
        }
        args.AddRange(new[]
        {
            "-b", contextSize.ToString(), "-ub", contextSize.ToString(),
            "-np", "1", "--no-webui", "--api-key", apiKey, "--alias", LocalEmbeddingProvider.Alias,
            "--embedding", "--pooling", "mean", "--embd-normalize", "2"
        });
        return args;
    }

    public static async Task<EmbeddingServerProcess> StartAsync(string exePath, string modelPath, int contextSize, int threads,
        int timeoutSeconds, CancellationToken cancellationToken, EmbeddingLaunchOptions? options = null)
    {
        var port = FreeLoopbackPort();
        var apiKey = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        var launch = options ?? EmbeddingLaunchOptions.CpuOnly;
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            WorkingDirectory = Path.GetDirectoryName(exePath) ?? "",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var arg in BuildArguments(modelPath, port, apiKey, contextSize, threads, launch))
            psi.ArgumentList.Add(arg);

        Process? process;
        try
        {
            process = Process.Start(psi);
        }
        catch (Exception ex)
        {
            throw new EmbeddingException(NomadErrorCodes.EmbeddingRuntimeStartFailed,
                $"Не вдалося запустити embedding-runtime llama.cpp ({Path.GetFileName(exePath)}): {ex.Message}", severity: ErrorSeverity.High);
        }
        if (process is null)
            throw new EmbeddingException(NomadErrorCodes.EmbeddingRuntimeStartFailed,
                "Не вдалося запустити embedding-runtime llama.cpp: процес не створено.", severity: ErrorSeverity.High);

        var server = new EmbeddingServerProcess(process, port, apiKey, contextSize, threads, launch);
        process.OutputDataReceived += (_, e) => server.AppendTail(e.Data);
        process.ErrorDataReceived += (_, e) => server.AppendTail(e.Data);
        try
        {
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
        }
        catch
        {
            // Діагностичний tail не є критичним для роботи runtime.
        }

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var deadline = DateTimeOffset.UtcNow.AddSeconds(Math.Max(10, timeoutSeconds));
        while (true)
        {
            if (server.HasExited)
            {
                var code = server.ExitCode;
                var hint = server.TailHint();
                server.Dispose();
                throw new EmbeddingException(NomadErrorCodes.EmbeddingModelLoadFailed,
                    $"Embedding-модель не завантажується: runtime llama.cpp завершився з кодом {code?.ToString() ?? "н/д"}.{hint}",
                    severity: ErrorSeverity.High);
            }
            if (await server.IsHealthyAsync(http, cancellationToken))
                return server;
            if (DateTimeOffset.UtcNow >= deadline)
            {
                var hint = server.TailHint();
                server.Dispose();
                throw new EmbeddingException(NomadErrorCodes.EmbeddingModelLoadFailed,
                    $"Embedding-модель не завантажилася за {Math.Max(10, timeoutSeconds)} с (таймаут очікування готовності runtime).{hint}",
                    severity: ErrorSeverity.High);
            }
            try
            {
                await Task.Delay(250, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                server.Dispose();
                throw;
            }
        }
    }

    private async Task<bool> IsHealthyAsync(HttpClient http, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, Endpoint + "/health");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ApiKey);
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode) return false;
            var body = await resp.Content.ReadAsStringAsync(ct);
            if (string.IsNullOrWhiteSpace(body)) return true;
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("status", out var status))
                    return string.Equals(status.GetString(), "ok", StringComparison.OrdinalIgnoreCase);
                return true;
            }
            catch (JsonException)
            {
                return true;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    public async Task<float[][]> EmbedAsync(HttpClient http, IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Serialize(new { model = LocalEmbeddingProvider.Alias, input = texts }, JsonOptions);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(120));

        HttpResponseMessage response;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, Endpoint + "/v1/embeddings");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ApiKey);
            req.Content = new StringContent(payload, Encoding.UTF8, "application/json");
            response = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw new EmbeddingException(NomadErrorCodes.EmbeddingRequestFailed, "Запит embedding перевищив час очікування (120 с).");
        }
        catch (HttpRequestException ex)
        {
            if (HasExited) throw Crashed();
            throw new EmbeddingException(NomadErrorCodes.EmbeddingRequestFailed, $"Не вдалося звернутися до embedding-runtime llama.cpp: {ex.Message}");
        }

        using (response)
        {
            string body;
            try
            {
                body = await response.Content.ReadAsStringAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw new EmbeddingException(NomadErrorCodes.EmbeddingRequestFailed, "Читання відповіді embedding перевищило час очікування.");
            }

            if (!response.IsSuccessStatusCode)
            {
                if (HasExited) throw Crashed();
                throw new EmbeddingException(NomadErrorCodes.EmbeddingRequestFailed,
                    $"Embedding-runtime повернув помилку HTTP {(int)response.StatusCode}: {ExtractError(body)}");
            }

            try
            {
                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                    throw new EmbeddingException(NomadErrorCodes.EmbeddingRequestFailed, "Відповідь embedding не містить масиву data.");
                var list = new List<(int Index, float[] Vector)>();
                var pos = 0;
                foreach (var item in data.EnumerateArray())
                {
                    var index = item.TryGetProperty("index", out var idxEl) && idxEl.TryGetInt32(out var idx) ? idx : pos;
                    if (!item.TryGetProperty("embedding", out var embEl) || embEl.ValueKind != JsonValueKind.Array)
                        throw new EmbeddingException(NomadErrorCodes.EmbeddingRequestFailed, "Відповідь embedding не містить вектора.");
                    var vector = new float[embEl.GetArrayLength()];
                    var k = 0;
                    foreach (var num in embEl.EnumerateArray())
                    {
                        vector[k++] = num.GetSingle();
                    }
                    list.Add((index, vector));
                    pos++;
                }
                if (list.Count != texts.Count)
                    throw new EmbeddingException(NomadErrorCodes.EmbeddingRequestFailed,
                        $"Embedding-runtime повернув {list.Count} вектор(ів) замість {texts.Count}.");
                return list.OrderBy(x => x.Index).Select(x => x.Vector).ToArray();
            }
            catch (JsonException ex)
            {
                throw new EmbeddingException(NomadErrorCodes.EmbeddingRequestFailed, $"Не вдалося розібрати відповідь embedding: {ex.Message}");
            }
            catch (InvalidOperationException ex)
            {
                throw new EmbeddingException(NomadErrorCodes.EmbeddingRequestFailed, $"Некоректний формат вектора у відповіді embedding: {ex.Message}");
            }
        }
    }

    private EmbeddingException Crashed() =>
        new(NomadErrorCodes.EmbeddingRuntimeCrashed,
            $"Embedding-runtime llama.cpp аварійно завершився під час запиту (код {ExitCode?.ToString() ?? "н/д"}).{TailHint()}",
            severity: ErrorSeverity.High);

    private static string ExtractError(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return "порожня відповідь";
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err))
            {
                if (err.ValueKind == JsonValueKind.Object && err.TryGetProperty("message", out var msg))
                    return Truncate(msg.GetString() ?? body, 240);
                if (err.ValueKind == JsonValueKind.String)
                    return Truncate(err.GetString() ?? body, 240);
            }
        }
        catch (JsonException)
        {
            // Нижче — сирий текст.
        }
        return Truncate(body, 240);
    }

    private static string Truncate(string value, int max)
    {
        var line = value.Replace("\r", " ").Replace('\n', ' ').Trim();
        return line.Length <= max ? line : line[..max] + "…";
    }

    private static int FreeLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private void AppendTail(string? line)
    {
        if (line is null) return;
        var trimmed = line.Trim();
        if (trimmed.Length == 0) return;
        if (trimmed.Length > 300) trimmed = trimmed[..300];
        lock (_tailLock)
        {
            _tail.Enqueue(trimmed);
            while (_tail.Count > TailLimit) _tail.Dequeue();
        }
    }

    public void Stop()
    {
        if (_stopped) return;
        _stopped = true;
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(5000);
            }
        }
        catch
        {
            // Процес уже завершився або недоступний.
        }
        try { _process.CancelOutputRead(); } catch { /* ignore */ }
        try { _process.CancelErrorRead(); } catch { /* ignore */ }
        try { _process.Dispose(); } catch { /* ignore */ }
    }

    public void Dispose() => Stop();
}
