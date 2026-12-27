using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Nomad.Ai;
using Nomad.Core;
using Nomad.Core.Configuration;
using Nomad.Core.Errors;
using Nomad.Core.Logging;
using Nomad.Core.Resources;
using Nomad.Core.Security;
using Nomad.Core.Storage;

namespace Nomad.Chat;

/// <summary>
/// NOMAD EMBEDDING ENGINE (EMBEDDING-01): окремий сервісний модуль.
/// Складові: Embedding Provider (адаптер моделі/рушія, IEmbeddingProvider), Embedding Index
/// (SQLite: вектори, джерела, метадані сумісності, пошук найближчих), Embedding Service (цей клас:
/// створення embeddings, черга/фонова індексація, скасування, безпечна перебудова, версіонування)
/// та Hybrid Search (RRF-злиття FTS5 і семантичного пошуку).
/// Модуль не залежить від генеративної LLM, конкретного векторного сховища чи конкретної моделі;
/// не створює паралельної бази документів (використовує kb_documents/kb_chunks і memory_drafts);
/// не змінює рівень довіри до джерел; за будь-якого збою NOMAD CHAT працює з FTS5.
/// </summary>
public sealed class EmbeddingService : IKnowledgeSemanticSearch, IEmbeddingEvents, IAdaptiveEmbeddingControl, IDisposable
{
    public const string KeyMode = "embedding.mode";

    private readonly NomadDatabase _db;
    private readonly NomadPaths _paths;
    private readonly NomadConfig _config;
    private readonly INomadLog _log;
    private readonly IEmbeddingProvider _provider;
    private readonly ResourcePolicy? _resources;
    private readonly IAiSettingsStore _settings;
    private readonly KnowledgeBaseService _kb;
    private readonly MemoryService _memory;
    private readonly EmbeddingIndex _index;
    private readonly SecretRedactor _redactor = new();
    private readonly object _sync = new();
    private readonly SemaphoreSlim _indexLock = new(1, 1);
    private readonly ManualResetEventSlim _jobDone = new(true);
    private readonly Queue<(string Kind, string Id)> _queue = new();
    private readonly HashSet<string> _queueKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _queueSignal = new(0);
    private static readonly Regex RefusalWhitespace = new(@"\s+", RegexOptions.Compiled);

    private string _mode;
    private CancellationTokenSource? _jobCts;
    private string _jobKind = "NONE";
    private string _jobState = EmbeddingJobStates.Idle;
    private string _jobCurrent = "";
    private int _jobTotal;
    private int _jobProcessed;
    private string _jobStartedAt = "";
    private string _jobFinishedAt = "";
    private string _jobError = "";
    private EmbeddingErrorInfo? _lastError;
    private CancellationTokenSource? _workerCts;
    private Task? _workerTask;
    private bool _workerActive;
    private bool _disposed;

    public EmbeddingService(NomadDatabase db, NomadPaths paths, NomadConfig config, INomadLog log, IEmbeddingProvider provider,
        ResourcePolicy? resources, IAiSettingsStore settings, KnowledgeBaseService kb, MemoryService memory)
    {
        _db = db;
        _paths = paths;
        _config = config;
        _log = log;
        _provider = provider;
        _resources = resources;
        _settings = settings;
        _kb = kb;
        _memory = memory;
        _index = new EmbeddingIndex(db);
        _mode = EmbeddingModes.Normalize(settings.GetValue(KeyMode))
                ?? EmbeddingModes.Normalize(config.Embedding.Mode)
                ?? EmbeddingModes.Auto;

        // Інтеграція без зміни Chat Core: KB і пам'ять повідомляють про зміни та звертаються до семантичного каналу.
        kb.SemanticSearch = this;
        kb.EmbeddingEvents = this;
        memory.EmbeddingEvents = this;

        _log.Info("embedding", $"NOMAD EMBEDDING ENGINE: провайдер {_provider.Id}, режим пошуку {_mode}, " +
                               $"batch {config.Embedding.BatchSize}, chunk {config.Embedding.ChunkChars}/{config.Embedding.ChunkOverlap}, " +
                               $"RRF k={config.Embedding.RrfK}, ваги fts={config.Embedding.FtsWeight}/sem={config.Embedding.SemanticWeight}, " +
                               $"minSemanticSimilarity={config.Embedding.MinSemanticSimilarity}.");
    }

    // ==================== state ====================

    private EmbeddingProviderState SafeProviderState()
    {
        try { return _provider.GetState(); }
        catch (Exception ex)
        {
            return new EmbeddingProviderState
            {
                Status = EmbeddingStatuses.Error, Detail = $"Помилка стану embedding-провайдера: {ex.Message}",
                ProviderId = _provider.Id, Configured = false
            };
        }
    }

    public string GetMode()
    {
        lock (_sync) return _mode;
    }

    // ==================== RESOURCE-01: адаптивне керування ресурсами ====================

    /// <summary>Оцінка пам'яті embedding-моделі (активної або тієї, що буде запущена) для адаптивного вибору режиму.</summary>
    public ModelMemoryPlan GetMemoryPlan()
    {
        if (_disposed)
            return new ModelMemoryPlan(false, false, null, 0, "Embedding Engine зупинено.");
        if (!_config.Embedding.Enabled)
            return new ModelMemoryPlan(false, false, null, 0, "Embedding Engine вимкнено в конфігурації.");
        var pst = SafeProviderState();
        var model = pst.Model;
        if (!pst.Configured || model is null)
            return new ModelMemoryPlan(false, pst.Running, model?.Name, 0, pst.Detail);
        return new ModelMemoryPlan(true, pst.Running, model.Name, AdaptiveMemoryEstimate.EstimateMb(model.SizeBytes));
    }

    /// <summary>
    /// Коректно звільняє embedding-процес для RAM (послідовний режим RESOURCE-01).
    /// Якщо виконується фонова індексація — спочатку коректно зупиняє її (часткові дані прибираються, попередній індекс зберігається).
    /// Результати вже виконаного пошуку не зачіпаються; сторонні процеси не чіпаються.
    /// </summary>
    public bool ReleaseForResources(string reason)
    {
        if (_disposed) return false;
        bool wasRunning;
        try { wasRunning = SafeProviderState().Running; }
        catch { wasRunning = false; }

        bool indexing;
        lock (_sync) indexing = _jobCts is not null && _jobState == EmbeddingJobStates.Running;
        if (indexing)
        {
            _log.Info("embedding", $"Фонову індексацію зупинено для звільнення RAM (причина: {reason}); попередній індекс збережено.");
            try { StopIndexing(); }
            catch (Exception ex) { _log.Warn("embedding", $"Не вдалося зупинити фонову індексацію: {ex.Message}"); }
        }

        if (!wasRunning) return false;
        try
        {
            bool released;
            if (_provider is IResourceReleasableModel releasable)
            {
                released = releasable.ReleaseForResources(reason);
            }
            else
            {
                _provider.Stop();
                released = true;
            }
            if (released)
                _log.Info("embedding", $"Embedding-модель звільнено для ресурсів (причина: {reason}); результати пошуку збережено, наступний пошук запустить модель повторно.");
            return released;
        }
        catch (Exception ex)
        {
            _log.Warn("embedding", $"Не вдалося звільнити embedding-модель (причина: {reason}): {ex.Message}");
            return false;
        }
    }

    public string ResolveSearchMode()
    {
        var pst = SafeProviderState();
        var index = BuildIndexState(pst);
        return ResolveEffectiveMode(GetMode(), pst, index);
    }

    private static string ResolveEffectiveMode(string mode, EmbeddingProviderState pst, EmbeddingIndexState index)
    {
        if (mode == EmbeddingModes.FtsOnly) return EmbeddingModes.FtsOnly;
        if (mode == EmbeddingModes.SemanticOnly) return EmbeddingModes.SemanticOnly;
        // AUTO / HYBRID: семантика доступна лише за налаштованого провайдера, сумісного й непорожнього індексу.
        var usable = pst.Configured && pst.Model is not null && index.Compatible &&
                     index.State != EmbeddingIndexStates.Incompatible && index.State != EmbeddingIndexStates.Empty &&
                     index.State != EmbeddingIndexStates.Error &&
                     (index.IndexedFragments + index.IndexedMemoryFragments) > 0;
        return usable ? EmbeddingModes.Hybrid : EmbeddingModes.FtsOnly;
    }

    public EmbeddingState GetState()
    {
        var pst = SafeProviderState();
        var index = BuildIndexState(pst);
        var mode = GetMode();
        var effective = ResolveEffectiveMode(mode, pst, index);
        var resources = BuildResourceInfo();

        var moduleStatus = !_config.Embedding.Enabled
            ? "DISABLED"
            : pst.Configured
                ? (string.Equals(pst.Status, "ERROR", StringComparison.OrdinalIgnoreCase)
                    ? "ERROR"
                    : index.State == EmbeddingIndexStates.Incompatible ? "LIMITED" : "READY")
                : "NOT CONFIGURED";
        var modelName = pst.Model?.Name ?? "немає";
        var moduleDetail = $"NOMAD EMBEDDING ENGINE (EMBEDDING-01): провайдер {pst.ProviderId} — {pst.Status}; модель: {modelName}; " +
                           $"індекс: {index.State} (документів {index.IndexedDocuments}, фрагментів {index.IndexedFragments}, " +
                           $"записів пам'яті {index.IndexedMemoryRecords}/{index.IndexedMemoryFragments}); режим пошуку: {mode} (фактично {effective}). " +
                           "Повнотекстовий пошук FTS5 працює завжди, навіть без моделі та рушія.";

        EmbeddingErrorInfo? lastError;
        lock (_sync) lastError = _lastError;
        if (lastError is null && pst.LastErrorMessage is not null)
            lastError = new EmbeddingErrorInfo { Code = pst.LastErrorCode ?? "", Message = pst.LastErrorMessage, At = "" };

        var notice = "";
        if (!_config.Embedding.Enabled) notice = pst.Detail;
        else if (!pst.Configured) notice = pst.Detail;
        else if (!index.Compatible) notice = index.IncompatibleReason;
        else if (!string.IsNullOrEmpty(index.LastError)) notice = index.LastError!;
        else if (pst.Running) notice = "";
        else if (index.State == EmbeddingIndexStates.Empty) notice = "Векторний індекс порожній. Запустіть індексацію: /embedding index (або WEB → Embedding Engine → Індексувати все).";

        return new EmbeddingState
        {
            Status = pst.Status,
            Detail = pst.Detail,
            ModuleStatus = moduleStatus,
            ModuleDetail = moduleDetail,
            Enabled = _config.Embedding.Enabled,
            ProviderConfigured = pst.Configured,
            ProviderId = pst.ProviderId,
            Mode = mode,
            EffectiveMode = effective,
            Modes = EmbeddingModes.All,
            Model = pst.Model,
            Runtime = pst.Runtime,
            ModelDirectories = pst.ModelDirectories,
            Index = index,
            LastError = lastError,
            Resources = resources,
            Notice = notice,
            Gpu = pst.Gpu
        };
    }

    private EmbeddingIndexState BuildIndexState(EmbeddingProviderState pst)
    {
        string? gen = null, descJson = null, key = null, dimText = null, lastIndexed = null;
        try
        {
            gen = _index.GetMeta(EmbeddingMetaKeys.ActiveGeneration);
            descJson = _index.GetMeta(EmbeddingMetaKeys.ActiveDescriptor);
            key = _index.GetMeta(EmbeddingMetaKeys.ActiveKey);
            dimText = _index.GetMeta(EmbeddingMetaKeys.ActiveDimension);
            lastIndexed = _index.GetMeta(EmbeddingMetaKeys.LastIndexedAt);
        }
        catch (Exception ex)
        {
            _log.Debug("embedding", $"Не вдалося прочитати метадані індексу: {ex.Message}");
        }

        (int KbDocs, int KbFragments, int MemoryRecords, int MemoryFragments) counts = (0, 0, 0, 0);
        if (!string.IsNullOrEmpty(gen))
        {
            try { counts = _index.GetCounts(gen); }
            catch (Exception ex) { _log.Debug("embedding", $"Не вдалося порахувати вектори: {ex.Message}"); }
        }
        (int Documents, int EligibleMemory) totals = (0, 0);
        try { totals = _index.GetTotals(); }
        catch (Exception ex) { _log.Debug("embedding", $"Не вдалося порахувати джерела: {ex.Message}"); }

        var stored = EmbeddingIndexDescriptor.FromJson(descJson);
        var compatible = true;
        var reason = "";
        if (!string.IsNullOrEmpty(gen))
        {
            if (stored is null)
            {
                compatible = false;
                reason = "Метадані сумісності індексу відсутні або пошкоджені; потрібна перебудова індексу: /embedding rebuild.";
            }
            else if (pst.Configured && pst.Model is not null)
            {
                var current = BuildDescriptor(pst);
                var staticMismatch = stored.StaticKey != current.StaticKey;
                var dimMismatch = stored.Dimension is int sd && current.Dimension is int cd && sd != cd;
                if (staticMismatch || dimMismatch)
                {
                    compatible = false;
                    var diffs = EmbeddingIndexDescriptor.Diff(stored, current);
                    reason = "Індекс несумісний з поточною конфігурацією" +
                             (diffs.Count > 0 ? " (" + string.Join("; ", diffs) + ")" : "") +
                             ". Потрібна перебудова: /embedding index або /embedding rebuild. Вектори різних конфігурацій не змішуються.";
                }
            }
        }

        string jobState, jobKind, jobCurrent, jobStarted, jobFinished, jobError;
        int jobTotal, jobProcessed, queued;
        lock (_sync)
        {
            jobState = _jobState;
            jobKind = _jobKind;
            jobCurrent = _jobCurrent;
            jobTotal = _jobTotal;
            jobProcessed = _jobProcessed;
            jobStarted = _jobStartedAt;
            jobFinished = _jobFinishedAt;
            jobError = _jobError;
            queued = _queue.Count;
        }

        var totalFragments = counts.KbFragments + counts.MemoryFragments;
        string state;
        if (jobState is EmbeddingJobStates.Running or EmbeddingJobStates.Stopping) state = EmbeddingIndexStates.Indexing;
        else if (string.IsNullOrEmpty(gen)) state = jobState == EmbeddingJobStates.Failed ? EmbeddingIndexStates.Error : EmbeddingIndexStates.Empty;
        else if (!compatible) state = EmbeddingIndexStates.Incompatible;
        else state = totalFragments > 0 ? EmbeddingIndexStates.Ready : EmbeddingIndexStates.Empty;

        int pending;
        if (!compatible || string.IsNullOrEmpty(gen))
            pending = totals.Documents + totals.EligibleMemory;
        else
            pending = Math.Max(0, totals.Documents - counts.KbDocs) + Math.Max(0, totals.EligibleMemory - counts.MemoryRecords);

        int? activeDim = null;
        if (int.TryParse(dimText, out var parsedDim) && parsedDim > 0) activeDim = parsedDim;
        else if (stored?.Dimension is int sd2) activeDim = sd2;

        return new EmbeddingIndexState
        {
            State = state,
            Compatible = compatible,
            IncompatibleReason = reason,
            IndexedDocuments = counts.KbDocs,
            IndexedFragments = counts.KbFragments,
            IndexedMemoryRecords = counts.MemoryRecords,
            IndexedMemoryFragments = counts.MemoryFragments,
            TotalDocuments = totals.Documents,
            TotalEligibleMemory = totals.EligibleMemory,
            PendingSources = pending,
            JobState = jobState,
            JobKind = jobKind,
            JobTotal = jobTotal,
            JobProcessed = jobProcessed,
            CurrentSource = jobCurrent,
            Queued = queued,
            LastIndexedAt = lastIndexed,
            LastError = jobError.Length > 0 ? jobError : null,
            ActiveConfigKey = key,
            ActiveGeneration = gen,
            ActiveDescriptorJson = descJson,
            ActiveDimension = activeDim,
            JobStartedAt = jobStarted,
            JobFinishedAt = jobFinished
        };
    }

    private EmbeddingResourceInfo BuildResourceInfo()
    {
        var cfg = _config.Embedding;
        try
        {
            if (_resources is not null)
            {
                var s = _resources.Snapshot();
                var cores = Math.Max(1, s.LogicalCores);
                var threads = Math.Max(1, Math.Min(cores, (int)Math.Floor(cores * Math.Max(1, s.CpuLimitPercent) / 100d)));
                return new EmbeddingResourceInfo
                {
                    EffectiveProfile = s.EffectiveProfile, CpuLimitPercent = s.CpuLimitPercent, RamReservePercent = s.RamReservePercent,
                    TotalRamGb = s.TotalRamGb, AvailableRamGb = s.AvailableRamGb, UsedRamGb = s.UsedRamGb, CpuLoadPercent = s.CpuLoadPercent,
                    RamReserveOk = s.RamReserveOk,
                    LogicalCores = s.LogicalCores, Threads = threads, BatchSize = cfg.BatchSize, MaxQueueSize = cfg.MaxQueueSize
                };
            }
        }
        catch
        {
            // Інформація про ресурси не має ламати стан модуля.
        }
        return new EmbeddingResourceInfo { BatchSize = cfg.BatchSize, MaxQueueSize = cfg.MaxQueueSize, Threads = 1 };
    }

    private EmbeddingIndexDescriptor BuildDescriptor(EmbeddingProviderState st)
    {
        var model = st.Model ?? new EmbeddingModelInfo();
        return new EmbeddingIndexDescriptor(
            EngineVersion: NomadInfo.Revision + "/" + _provider.Id,
            ProviderId: _provider.Id,
            ModelId: model.Id,
            ModelName: model.Name,
            ModelVersion: model.Version,
            ModelFile: model.FileName,
            ModelSizeBytes: model.SizeBytes,
            RuntimeVersion: st.Runtime.Version ?? "UNKNOWN",
            Pooling: model.Pooling,
            Normalization: model.Normalization,
            PromptVersion: model.PromptVersion,
            QueryTemplate: model.QueryTemplate,
            DocumentTemplate: model.DocumentTemplate,
            SourceChunking: "kb_chunks_v1+memory_window_v1",
            ChunkChars: _config.Embedding.ChunkChars,
            ChunkOverlap: _config.Embedding.ChunkOverlap,
            MaxChunksPerSource: _config.Embedding.MaxChunksPerSource,
            Dimension: model.Dimension);
    }

    public EmbeddingModelResponse GetModelInfo()
    {
        var pst = SafeProviderState();
        EmbeddingIndexDescriptor? desc = null;
        string? key = null;
        try
        {
            desc = EmbeddingIndexDescriptor.FromJson(_index.GetMeta(EmbeddingMetaKeys.ActiveDescriptor));
            key = _index.GetMeta(EmbeddingMetaKeys.ActiveKey);
        }
        catch { /* метадані можуть бути відсутні */ }
        var model = pst.Model;
        return new EmbeddingModelResponse
        {
            Configured = pst.Configured,
            Status = pst.Status,
            ProviderId = pst.ProviderId,
            Runtime = pst.Runtime,
            Model = model,
            Dimension = model?.Dimension,
            Normalization = model?.Normalization ?? LocalEmbeddingProvider.Normalization,
            Pooling = model?.Pooling ?? LocalEmbeddingProvider.Pooling,
            QueryTemplate = model?.QueryTemplate ?? LocalEmbeddingProvider.QueryTemplate,
            DocumentTemplate = model?.DocumentTemplate ?? LocalEmbeddingProvider.DocumentTemplate,
            PromptVersion = model?.PromptVersion ?? LocalEmbeddingProvider.PromptVersion,
            ActiveConfigKey = key,
            ActiveIndex = desc
        };
    }

    // ==================== mode ====================

    public EmbeddingState SetMode(string? mode)
    {
        var normalized = EmbeddingModes.Normalize(mode);
        if (normalized is null)
            throw new EmbeddingException(NomadErrorCodes.EmbeddingInvalidMode,
                $"Невідомий режим пошуку «{mode}». Дозволено: {string.Join(", ", EmbeddingModes.All)}.",
                category: ErrorCategory.Validation, severity: ErrorSeverity.Low).ToNomadException();
        string old;
        lock (_sync)
        {
            old = _mode;
            _mode = normalized;
        }
        _settings.SetValue(KeyMode, normalized);
        _log.Info("embedding", $"Режим пошуку embeddings змінено: {old} → {normalized}.");
        return GetState();
    }

    // ==================== embedding for text ====================

    private void EnsureConfiguredOrThrow()
    {
        var st = _provider.GetState();
        if (st.Configured && st.Model is not null && st.Model.Status == EmbeddingModelStatuses.Available) return;
        if (!_config.Embedding.Enabled)
            throw new EmbeddingException(NomadErrorCodes.EmbeddingNotConfigured, st.Detail, category: ErrorCategory.Configuration, severity: ErrorSeverity.Low).ToNomadException();
        if (!st.Runtime.Found)
            throw new EmbeddingException(NomadErrorCodes.EmbeddingRuntimeNotFound, st.Detail, category: ErrorCategory.Configuration, severity: ErrorSeverity.High).ToNomadException();
        if (st.Model is null || st.Model.Status == EmbeddingModelStatuses.Missing)
            throw new EmbeddingException(NomadErrorCodes.EmbeddingModelNotFound, st.Detail, category: ErrorCategory.Configuration, severity: ErrorSeverity.High).ToNomadException();
        if (st.Model.Status == EmbeddingModelStatuses.Incompatible)
            throw new EmbeddingException(NomadErrorCodes.EmbeddingModelIncompatible, st.Detail, category: ErrorCategory.Configuration, severity: ErrorSeverity.High).ToNomadException();
        throw new EmbeddingException(NomadErrorCodes.EmbeddingNotConfigured, st.Detail, category: ErrorCategory.Configuration, severity: ErrorSeverity.Low).ToNomadException();
    }

    public async Task<EmbeddingTextResult> EmbedTextAsync(string? text, string? kind = "query", bool includeVector = false,
        CancellationToken cancellationToken = default)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0)
            throw new EmbeddingException(NomadErrorCodes.EmbeddingInvalidText, "Текст для embedding не може бути порожнім.",
                category: ErrorCategory.Validation, severity: ErrorSeverity.Low).ToNomadException();
        var k = (kind ?? "query").Trim().ToLowerInvariant();
        EmbeddingKind ek;
        if (k is "query" or "search_query" or "search") ek = EmbeddingKind.Query;
        else if (k is "document" or "doc" or "text") ek = EmbeddingKind.Document;
        else
            throw new EmbeddingException(NomadErrorCodes.EmbeddingInvalidText, $"Невідомий тип тексту «{kind}». Дозволено: query, document.",
                category: ErrorCategory.Validation, severity: ErrorSeverity.Low).ToNomadException();
        try
        {
            EnsureConfiguredOrThrow();
            var vectors = await _provider.EmbedAsync(new[] { new EmbeddingInput(t) }, ek, cancellationToken);
            if (vectors.Length != 1)
                throw new EmbeddingException(NomadErrorCodes.EmbeddingRequestFailed, "Провайдер повернув неправильну кількість векторів.");
            var v = vectors[0];
            var model = _provider.GetState().Model;
            lock (_sync) _lastError = null;
            return new EmbeddingTextResult
            {
                Kind = ek == EmbeddingKind.Query ? "query" : "document",
                Dimension = v.Length,
                Normalization = "L2",
                ModelName = model?.Name ?? "",
                ModelVersion = model?.Version ?? "UNKNOWN",
                Vector = includeVector ? v.ToList() : null,
                Norm = 1.0
            };
        }
        catch (OperationCanceledException) { throw; }
        catch (NomadException) { throw; }
        catch (EmbeddingException ex)
        {
            RecordError(ex.Code, ex.Message);
            _log.Warn("embedding", $"Не вдалося створити embedding [{ex.Code}]: {ex.Message}");
            throw ex.ToNomadException();
        }
        catch (Exception ex)
        {
            var ne = NomadException.Create(NomadErrorCodes.EmbeddingRequestFailed, ErrorCategory.Ai,
                $"Не вдалося створити embedding: {ex.Message}", ErrorSeverity.Medium, true, null, ex);
            RecordError(ne.Error.Code, ne.Error.Message);
            throw ne;
        }
    }

    // ==================== indexing job plumbing ====================

    private void EnterJobFieldsLocked(string kind, CancellationToken external, out CancellationToken token)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(external);
        lock (_sync)
        {
            _jobCts = cts;
            _jobDone.Reset();
            _jobKind = kind;
            _jobState = EmbeddingJobStates.Running;
            _jobTotal = 0;
            _jobProcessed = 0;
            _jobCurrent = "";
            _jobStartedAt = DateTimeOffset.Now.ToString("O");
            _jobFinishedAt = "";
            _jobError = "";
        }
        token = cts.Token;
    }

    private void ExitJob(string state, string? error)
    {
        lock (_sync)
        {
            _jobState = state;
            if (error is not null) _jobError = error;
            _jobFinishedAt = DateTimeOffset.Now.ToString("O");
            _jobCurrent = "";
            var cts = _jobCts;
            _jobCts = null;
            try { cts?.Dispose(); } catch { /* ignore */ }
        }
        try { _jobDone.Set(); } catch { /* ignore */ }
        try { _indexLock.Release(); } catch { /* ignore */ }
    }

    private void SetJobProgress(int processed, int total, string? current = null)
    {
        lock (_sync)
        {
            _jobProcessed = processed;
            _jobTotal = total;
            if (current is not null) _jobCurrent = current;
        }
    }

    private void SetJobCurrent(string current)
    {
        lock (_sync) _jobCurrent = current;
    }

    private void RecordError(string code, string message)
    {
        lock (_sync)
        {
            _lastError = new EmbeddingErrorInfo { Code = code, Message = message, At = DateTimeOffset.Now.ToString("O") };
        }
    }

    public EmbeddingState StartIndexAll(bool rebuild = false)
    {
        EnsureConfiguredOrThrow();
        if (!_indexLock.Wait(0))
            throw new EmbeddingException(NomadErrorCodes.EmbeddingIndexBusy,
                "Індексація вже виконується. Дочекайтеся завершення або зупиніть її: /embedding stop.",
                category: ErrorCategory.Resource, severity: ErrorSeverity.Low).ToNomadException();
        EnterJobFieldsLocked(rebuild ? "REBUILD" : "INDEX_ALL", CancellationToken.None, out var token);
        _ = Task.Run(async () =>
        {
            try { await RunIndexAllBodyAsync(rebuild, token); }
            catch (Exception ex)
            {
                try { _log.Error("embedding", $"Фонова індексація завершилася з помилкою: {ex.Message}"); } catch { /* ignore */ }
            }
        });
        return GetState();
    }

    public async Task<EmbeddingIndexState> IndexAllAsync(bool rebuild = false, CancellationToken cancellationToken = default)
    {
        if (!_indexLock.Wait(0))
            throw new EmbeddingException(NomadErrorCodes.EmbeddingIndexBusy,
                "Індексація вже виконується. Дочекайтеся завершення або зупиніть її: /embedding stop.",
                category: ErrorCategory.Resource, severity: ErrorSeverity.Low).ToNomadException();
        EnterJobFieldsLocked(rebuild ? "REBUILD" : "INDEX_ALL", cancellationToken, out var token);
        await RunIndexAllBodyAsync(rebuild, token);
        return GetState().Index;
    }

    public EmbeddingState StopIndexing()
    {
        CancellationTokenSource? cts;
        lock (_sync)
        {
            cts = _jobCts;
            if (cts is not null && _jobState == EmbeddingJobStates.Running) _jobState = EmbeddingJobStates.Stopping;
        }
        if (cts is not null)
        {
            try { cts.Cancel(); } catch { /* ignore */ }
            try { _jobDone.Wait(15000); } catch { /* ignore */ }
            _log.Info("embedding", "Запит на зупинку індексації виконано; часткові дані нового покоління прибрано, попередній індекс збережено.");
        }
        return GetState();
    }

    public EmbeddingIndexState DeleteIndex()
    {
        if (!_indexLock.Wait(0))
            throw new EmbeddingException(NomadErrorCodes.EmbeddingIndexBusy,
                "Індексація виконується; спочатку зупиніть її (/embedding stop).",
                category: ErrorCategory.Resource, severity: ErrorSeverity.Low).ToNomadException();
        try
        {
            _index.DeleteAll();
            _log.Info("embedding", "Векторний індекс видалено за командою користувача; FTS5 і документи не змінені.");
            return GetState().Index;
        }
        finally
        {
            try { _indexLock.Release(); } catch { /* ignore */ }
        }
    }

    public async Task<EmbeddingIndexState> IndexDocumentAsync(string documentId, CancellationToken cancellationToken = default)
    {
        var id = (documentId ?? "").Trim();
        if (id.Length == 0)
            throw new EmbeddingException(NomadErrorCodes.ValidationFailed, "Не вказано ідентифікатор документа.",
                category: ErrorCategory.Validation, severity: ErrorSeverity.Low).ToNomadException();
        if (!_indexLock.Wait(0))
            throw new EmbeddingException(NomadErrorCodes.EmbeddingIndexBusy,
                "Індексація вже виконується. Дочекайтеся завершення або зупиніть її: /embedding stop.",
                category: ErrorCategory.Resource, severity: ErrorSeverity.Low).ToNomadException();
        EnterJobFieldsLocked("INDEX_DOCUMENT", cancellationToken, out var token);
        try
        {
            await IndexDocumentBodyAsync(id, token);
            ExitJob(EmbeddingJobStates.Completed, null);
        }
        catch (OperationCanceledException)
        {
            ExitJob(EmbeddingJobStates.Stopped, null);
            throw;
        }
        catch (EmbeddingException ex)
        {
            RecordError(ex.Code, ex.Message);
            ExitJob(EmbeddingJobStates.Failed, ex.Message);
            throw ex.ToNomadException();
        }
        catch (NomadException ex)
        {
            RecordError(ex.Error.Code, ex.Error.Message);
            ExitJob(EmbeddingJobStates.Failed, ex.Error.Message);
            throw;
        }
        catch (Exception ex)
        {
            var ne = NomadException.Create(NomadErrorCodes.EmbeddingRequestFailed, ErrorCategory.Ai,
                $"Не вдалося проіндексувати документ: {ex.Message}", ErrorSeverity.Medium, true, null, ex);
            RecordError(ne.Error.Code, ne.Error.Message);
            ExitJob(EmbeddingJobStates.Failed, ne.Error.Message);
            throw ne;
        }
        return GetState().Index;
    }

    public async Task<bool> WaitForIdleAsync(TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            lock (_sync)
            {
                if (_queue.Count == 0 && !_workerActive && _jobCts is null) return true;
            }
            await Task.Delay(40).ConfigureAwait(false);
        }
        lock (_sync)
        {
            return _queue.Count == 0 && !_workerActive && _jobCts is null;
        }
    }

    // ==================== full index / rebuild ====================

    private async Task RunIndexAllBodyAsync(bool forceRebuild, CancellationToken ct)
    {
        var targetGen = "";
        var useNew = false;
        try
        {
            await _provider.EnsureReadyAsync(ct);
            var pst = _provider.GetState();
            if (pst.Model is null || pst.Model.Dimension is null)
                throw new EmbeddingException(NomadErrorCodes.EmbeddingModelLoadFailed, "Провайдер не повернув опис моделі або розмірність вектора.");
            var descriptor = BuildDescriptor(pst);
            if (descriptor.Dimension is null || descriptor.Dimension <= 0)
                throw new EmbeddingException(NomadErrorCodes.EmbeddingModelLoadFailed, "Не визначено розмірність embedding-вектора.");

            string? activeGen = null;
            EmbeddingIndexDescriptor? stored = null;
            try
            {
                activeGen = _index.GetMeta(EmbeddingMetaKeys.ActiveGeneration);
                stored = EmbeddingIndexDescriptor.FromJson(_index.GetMeta(EmbeddingMetaKeys.ActiveDescriptor));
            }
            catch { /* немає метаданих — буде створено нове покоління */ }
            var compatible = !string.IsNullOrEmpty(activeGen) && stored is not null &&
                             stored.StaticKey == descriptor.StaticKey && stored.Dimension == descriptor.Dimension;
            useNew = forceRebuild || !compatible;
            targetGen = useNew ? _index.NewGenerationId() : activeGen!;
            if (useNew)
            {
                _index.SetBuilding(targetGen, descriptor, descriptor.FullKey, descriptor.StaticKey);
                _log.Info("embedding", $"Безпечна перебудова індексу: нове покоління {targetGen} (поточне {activeGen ?? "немає"} залишається робочим до успішного завершення).");
            }

            ct.ThrowIfCancellationRequested();
            var kbSources = LoadKbSources();
            var refusalHashes = _index.LoadRefusalHashes();
            var memorySources = LoadMemorySources(refusalHashes);
            var total = kbSources.Count + memorySources.Count;
            SetJobProgress(0, total, "");
            var processed = 0;
            var maxChunks = Math.Max(1, _config.Embedding.MaxChunksPerSource);
            var dim = descriptor.Dimension.Value;

            foreach (var doc in kbSources)
            {
                ct.ThrowIfCancellationRequested();
                SetJobCurrent($"документ: {doc.Title}");
                if (!useNew)
                {
                    var existing = _index.GetSource(targetGen, EmbeddingSourceKinds.Knowledge, doc.Id);
                    if (existing is not null && existing.Value.Checksum == doc.Checksum && existing.Value.Chunks > 0)
                    {
                        processed++;
                        SetJobProgress(processed, total, $"документ: {doc.Title}");
                        continue;
                    }
                }
                var chunkRows = new List<(int ChunkIndex, string Text)>();
                var usable = 0;
                var skippedSecrets = 0;
                var truncated = 0;
                foreach (var chunk in doc.Chunks)
                {
                    if (chunkRows.Count >= maxChunks) { truncated++; continue; }
                    if (IsSecret(chunk.Content)) { skippedSecrets++; continue; }
                    chunkRows.Add((chunk.ChunkIndex, ComposeKbText(chunk.Heading, chunk.Content)));
                    usable++;
                }
                if (truncated > 0)
                    _log.Warn("embedding", $"Документ «{doc.Title}»: зайвих фрагментів понад ліміт {maxChunks} не проіндексовано ({truncated}).");
                if (skippedSecrets > 0)
                    _log.Warn("embedding", $"Документ «{doc.Title}»: {skippedSecrets} фрагмент(ів) містять секрети і не індексуються.");

                if (usable == 0)
                {
                    _index.DeleteSourceInGeneration(targetGen, EmbeddingSourceKinds.Knowledge, doc.Id);
                }
                else
                {
                    var rows = await EmbedChunksAsync(chunkRows, doc.Title, dim, ct);
                    _index.ReplaceSource(targetGen, EmbeddingSourceKinds.Knowledge, doc.Id, doc.Checksum, descriptor.FullKey,
                        doc.SourceType, doc.Title, rows, DateTimeOffset.UtcNow);
                }
                processed++;
                SetJobProgress(processed, total, $"документ: {doc.Title}");
            }

            foreach (var rec in memorySources)
            {
                ct.ThrowIfCancellationRequested();
                SetJobCurrent($"пам'ять: {rec.Title}");
                if (!useNew)
                {
                    var existing = _index.GetSource(targetGen, EmbeddingSourceKinds.Memory, rec.Id);
                    if (existing is not null && existing.Value.Checksum == rec.Checksum && existing.Value.Chunks > 0)
                    {
                        processed++;
                        SetJobProgress(processed, total, $"пам'ять: {rec.Title}");
                        continue;
                    }
                }
                var chunkRows = rec.Chunks.Select((t, i) => (ChunkIndex: i, Text: t)).ToList();
                if (chunkRows.Count == 0)
                {
                    _index.DeleteSourceInGeneration(targetGen, EmbeddingSourceKinds.Memory, rec.Id);
                }
                else
                {
                    var rows = await EmbedChunksAsync(chunkRows, rec.Title, dim, ct);
                    _index.ReplaceSource(targetGen, EmbeddingSourceKinds.Memory, rec.Id, rec.Checksum, descriptor.FullKey,
                        rec.Category, rec.Title, rows, DateTimeOffset.UtcNow);
                }
                processed++;
                SetJobProgress(processed, total, $"пам'ять: {rec.Title}");
            }

            ct.ThrowIfCancellationRequested();
            if (useNew)
            {
                _index.ActivateGeneration(targetGen, descriptor, descriptor.FullKey, descriptor.StaticKey, DateTimeOffset.UtcNow);
            }
            else
            {
                var cleaned = _index.CleanupStale(targetGen);
                _index.TouchLastIndexed(DateTimeOffset.UtcNow);
                if (cleaned.Vectors > 0 || cleaned.Sources > 0)
                    _log.Info("embedding", $"Прибрано застарілі вектори: {cleaned.Vectors} фрагмент(ів), {cleaned.Sources} джерел(о).");
            }
            SetJobProgress(total, total, "");
            lock (_sync) _lastError = null;
            ExitJob(EmbeddingJobStates.Completed, null);
            _log.Info("embedding", $"Індексацію завершено: джерел {total} (документів {kbSources.Count}, записів пам'яті {memorySources.Count}); " +
                                   $"покоління {targetGen}; {(useNew ? "нове покоління активовано" : "інкрементальне оновлення")}.");
        }
        catch (OperationCanceledException)
        {
            CleanupBuilding(useNew, targetGen);
            ExitJob(EmbeddingJobStates.Stopped, null);
            _log.Info("embedding", "Індексацію зупинено; дані не пошкоджено" + (useNew ? "; попередній індекс збережено." : "."));
        }
        catch (Exception ex)
        {
            CleanupBuilding(useNew, targetGen);
            var code = ex is EmbeddingException ee ? ee.Code : ex is NomadException ne ? ne.Error.Code : NomadErrorCodes.EmbeddingRequestFailed;
            RecordError(code, ex.Message);
            ExitJob(EmbeddingJobStates.Failed, ex.Message);
            _log.Error("embedding", $"Індексація не виконана [{code}]: {ex.Message}");
        }
    }

    private void CleanupBuilding(bool useNew, string targetGen)
    {
        if (!useNew || string.IsNullOrEmpty(targetGen)) return;
        try
        {
            _index.DeleteGeneration(targetGen);
            _index.ClearBuilding();
        }
        catch (Exception ex)
        {
            _log.Warn("embedding", $"Не вдалося прибрати часткове покоління {targetGen}: {ex.Message}");
        }
    }

    private async Task WaitForResourcesAsync(CancellationToken ct)
    {
        if (_resources is null || _provider.Id != LocalEmbeddingProvider.ProviderId) return;
        // Адаптивний резерв RAM — попередження, а не заборона: фактичну нестачу пам'яті повідомить запуск embedding-процесу.
        ResourceSnapshot snap;
        try { snap = _resources.Snapshot(); }
        catch { return; }
        if (!snap.RamReserveOk)
            _log.Warn("embedding", $"Після запуску embedding-моделі вільної RAM може залишитися менше адаптивного запасу " +
                                   $"(вільно {snap.AvailableRamGb} ГБ із {snap.TotalRamGb} ГБ, запас {snap.RamReservePercent}%); " +
                                   "це попередження, не заборона — індексацію продовжено.");
        await Task.CompletedTask;
    }

    private async Task<List<EmbeddingVectorRow>> EmbedChunksAsync(IReadOnlyList<(int ChunkIndex, string Text)> chunks,
        string title, int dimension, CancellationToken ct)
    {
        var rows = new List<EmbeddingVectorRow>();
        var batchSize = Math.Clamp(_config.Embedding.BatchSize, 1, 32);
        for (var start = 0; start < chunks.Count; start += batchSize)
        {
            ct.ThrowIfCancellationRequested();
            await WaitForResourcesAsync(ct);
            var batch = chunks.Skip(start).Take(batchSize).ToList();
            var inputs = batch.Select(c => new EmbeddingInput(c.Text, title)).ToList();
            var vectors = await _provider.EmbedAsync(inputs, EmbeddingKind.Document, ct);
            if (vectors.Length != batch.Count)
                throw new EmbeddingException(NomadErrorCodes.EmbeddingRequestFailed,
                    $"Провайдер повернув {vectors.Length} вектор(ів) замість {batch.Count}.");
            for (var i = 0; i < batch.Count; i++)
            {
                if (vectors[i].Length != dimension)
                    throw new EmbeddingException(NomadErrorCodes.EmbeddingRequestFailed,
                        $"Розмірність вектора ({vectors[i].Length}) не збігається з конфігурацією індексу ({dimension}); індекс не оновлено.");
                rows.Add(new EmbeddingVectorRow(batch[i].ChunkIndex, batch[i].Text, vectors[i]));
            }
        }
        return rows;
    }

    private sealed record KbSource(string Id, string Title, string SourceType, string Checksum,
        List<(int ChunkIndex, string? Heading, string Content)> Chunks);

    private sealed record MemorySource(string Id, string Title, string Content, string Category, string Reliability,
        string Checksum, List<string> Chunks);

    private List<KbSource> LoadKbSources()
    {
        var chunksByDoc = new Dictionary<string, List<(int, string?, string)>>(StringComparer.Ordinal);
        using var cn = _db.OpenConnection();
        using (var cmd = cn.CreateCommand())
        {
            cmd.CommandText = "SELECT document_id, chunk_index, heading, content FROM kb_chunks ORDER BY document_id, chunk_index;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var docId = r.GetString(0);
                if (!chunksByDoc.TryGetValue(docId, out var list))
                {
                    list = new List<(int, string?, string)>();
                    chunksByDoc[docId] = list;
                }
                list.Add((r.GetInt32(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetString(3)));
            }
        }
        var result = new List<KbSource>();
        using (var cmd = cn.CreateCommand())
        {
            cmd.CommandText = "SELECT id, title, source_type, checksum FROM kb_documents ORDER BY imported_at, id;";
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var id = r.GetString(0);
                chunksByDoc.TryGetValue(id, out var chunks);
                result.Add(new KbSource(id, r.GetString(1), r.GetString(2), r.GetString(3),
                    chunks ?? new List<(int, string?, string)>()));
            }
        }
        return result;
    }

    private List<MemorySource> LoadMemorySources(HashSet<string> refusalHashes)
    {
        var result = new List<MemorySource>();
        var maxChunks = Math.Max(1, _config.Embedding.MaxChunksPerSource);
        using var cn = _db.OpenConnection();
        using var cmd = cn.CreateCommand();
        cmd.CommandText = """
            SELECT id, title, content, category, reliability FROM memory_drafts
            WHERE status = 'APPROVED' AND reliability IN ('CONFIRMED','INFERRED')
            ORDER BY updated_at, id;
            """;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            var id = r.GetString(0);
            var title = r.GetString(1);
            var content = r.GetString(2);
            var category = r.GetString(3);
            var reliability = r.GetString(4);
            if (IsRefusedContent(content, refusalHashes)) continue;
            if (IsSecret(content))
            {
                _log.Warn("embedding", $"Запис пам'яті {id} містить секрет і не індексується.");
                continue;
            }
            var checksum = SourceChecksum(title, content, category, reliability);
            var chunks = ChunkMemory(content, _config.Embedding.ChunkChars, _config.Embedding.ChunkOverlap)
                .Take(maxChunks).ToList();
            result.Add(new MemorySource(id, title, content, category, reliability, checksum, chunks));
        }
        return result;
    }

    // ==================== single source indexing ====================

    private (string Generation, bool CreatedNew, EmbeddingIndexDescriptor Stored) EnsureActiveForSingle(EmbeddingIndexDescriptor descriptor)
    {
        var gen = _index.GetMeta(EmbeddingMetaKeys.ActiveGeneration);
        var stored = EmbeddingIndexDescriptor.FromJson(_index.GetMeta(EmbeddingMetaKeys.ActiveDescriptor));
        if (!string.IsNullOrEmpty(gen))
        {
            if (stored is null)
                throw new EmbeddingException(NomadErrorCodes.EmbeddingIndexIncompatible,
                    "Метадані сумісності індексу відсутні або пошкоджені; потрібна перебудова: /embedding rebuild.");
            var dimMismatch = stored.Dimension is int sd && descriptor.Dimension is int cd && sd != cd;
            if (stored.StaticKey != descriptor.StaticKey || dimMismatch)
            {
                var diffs = EmbeddingIndexDescriptor.Diff(stored, descriptor);
                throw new EmbeddingException(NomadErrorCodes.EmbeddingIndexIncompatible,
                    "Індекс несумісний з поточною конфігурацією" +
                    (diffs.Count > 0 ? " (" + string.Join("; ", diffs) + ")" : "") +
                    ". Потрібна перебудова індексу: /embedding index або /embedding rebuild.");
            }
            return (gen!, false, stored);
        }
        var newGen = _index.NewGenerationId();
        _index.SetBuilding(newGen, descriptor, descriptor.FullKey, descriptor.StaticKey);
        return (newGen, true, descriptor);
    }

    private async Task<EmbeddingIndexDescriptor> PrepareSingleAsync(CancellationToken ct)
    {
        await _provider.EnsureReadyAsync(ct);
        var pst = _provider.GetState();
        if (pst.Model is null || pst.Model.Dimension is null)
            throw new EmbeddingException(NomadErrorCodes.EmbeddingModelLoadFailed, "Провайдер не повернув опис моделі або розмірність вектора.");
        var descriptor = BuildDescriptor(pst);
        if (descriptor.Dimension is null || descriptor.Dimension <= 0)
            throw new EmbeddingException(NomadErrorCodes.EmbeddingModelLoadFailed, "Не визначено розмірність embedding-вектора.");
        return descriptor;
    }

    private async Task IndexDocumentBodyAsync(string documentId, CancellationToken ct)
    {
        var descriptor = await PrepareSingleAsync(ct);
        var dim = descriptor.Dimension!.Value;
        var (gen, createdNew, _) = EnsureActiveForSingle(descriptor);
        try
        {
            string title, sourceType, checksum;
            var chunks = new List<(int ChunkIndex, string? Heading, string Content)>();
            using (var cn = _db.OpenConnection())
            {
                using (var cmd = cn.CreateCommand())
                {
                    cmd.CommandText = "SELECT title, source_type, checksum FROM kb_documents WHERE id = $id;";
                    cmd.Parameters.AddWithValue("$id", documentId);
                    using var r = cmd.ExecuteReader();
                    if (!r.Read())
                        throw NomadException.Create(NomadErrorCodes.KbDocumentNotFound, ErrorCategory.NotFound,
                            $"Документ бази знань не знайдено: {documentId}.", ErrorSeverity.Low, true);
                    title = r.GetString(0);
                    sourceType = r.GetString(1);
                    checksum = r.GetString(2);
                }
                using (var cmd = cn.CreateCommand())
                {
                    cmd.CommandText = "SELECT chunk_index, heading, content FROM kb_chunks WHERE document_id = $id ORDER BY chunk_index;";
                    cmd.Parameters.AddWithValue("$id", documentId);
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                        chunks.Add((r.GetInt32(0), r.IsDBNull(1) ? null : r.GetString(1), r.GetString(2)));
                }
            }

            if (!createdNew)
            {
                var existing = _index.GetSource(gen, EmbeddingSourceKinds.Knowledge, documentId);
                if (existing is not null && existing.Value.Checksum == checksum && existing.Value.Chunks > 0)
                {
                    _index.TouchLastIndexed(DateTimeOffset.UtcNow);
                    return;
                }
            }

            var maxChunks = Math.Max(1, _config.Embedding.MaxChunksPerSource);
            var rowsIn = new List<(int ChunkIndex, string Text)>();
            var skippedSecrets = 0;
            foreach (var c in chunks)
            {
                if (rowsIn.Count >= maxChunks) break;
                if (IsSecret(c.Content)) { skippedSecrets++; continue; }
                rowsIn.Add((c.ChunkIndex, ComposeKbText(c.Heading, c.Content)));
            }
            if (skippedSecrets > 0)
                _log.Warn("embedding", $"Документ «{title}»: {skippedSecrets} фрагмент(ів) містять секрети і не індексуються.");

            var now = DateTimeOffset.UtcNow;
            if (rowsIn.Count == 0)
            {
                _index.DeleteSourceInGeneration(gen, EmbeddingSourceKinds.Knowledge, documentId);
            }
            else
            {
                var rows = await EmbedChunksAsync(rowsIn, title, dim, ct);
                _index.ReplaceSource(gen, EmbeddingSourceKinds.Knowledge, documentId, checksum, descriptor.FullKey,
                    sourceType, title, rows, now);
            }
            if (createdNew) _index.ActivateGeneration(gen, descriptor, descriptor.FullKey, descriptor.StaticKey, now);
            else _index.TouchLastIndexed(now);
            _log.Info("embedding", $"Проіндексовано документ «{title}» ({documentId}): фрагментів {rowsIn.Count}.");
        }
        catch
        {
            if (createdNew) CleanupBuilding(true, gen);
            throw;
        }
    }

    private async Task IndexMemoryBodyAsync(string memoryId, CancellationToken ct)
    {
        var descriptor = await PrepareSingleAsync(ct);
        var dim = descriptor.Dimension!.Value;
        var (gen, createdNew, _) = EnsureActiveForSingle(descriptor);
        try
        {
            MemoryDraft? rec = null;
            try { rec = _memory.Get(memoryId); }
            catch (NomadException) { /* запис видалено */ }
            if (rec is null || !IsMemoryEligible(rec))
            {
                // DRAFT/REJECTED/UNVERIFIED, заборонений або видалений запис не індексується; старі вектори прибираються.
                _index.DeleteSourceEveryGeneration(EmbeddingSourceKinds.Memory, memoryId);
                if (createdNew) CleanupBuilding(true, gen);
                return;
            }
            var title = MemoryService.EffectiveTitle(rec);
            var checksum = SourceChecksum(title, rec.Content, rec.Category, rec.Reliability);
            if (!createdNew)
            {
                var existing = _index.GetSource(gen, EmbeddingSourceKinds.Memory, memoryId);
                if (existing is not null && existing.Value.Checksum == checksum && existing.Value.Chunks > 0)
                {
                    _index.TouchLastIndexed(DateTimeOffset.UtcNow);
                    return;
                }
            }
            var pieces = ChunkMemory(rec.Content, _config.Embedding.ChunkChars, _config.Embedding.ChunkOverlap)
                .Take(Math.Max(1, _config.Embedding.MaxChunksPerSource)).ToList();
            var rowsIn = pieces.Select((t, i) => (ChunkIndex: i, Text: t)).ToList();
            var now = DateTimeOffset.UtcNow;
            if (rowsIn.Count == 0)
            {
                _index.DeleteSourceInGeneration(gen, EmbeddingSourceKinds.Memory, memoryId);
            }
            else
            {
                var rows = await EmbedChunksAsync(rowsIn, title, dim, ct);
                _index.ReplaceSource(gen, EmbeddingSourceKinds.Memory, memoryId, checksum, descriptor.FullKey,
                    rec.Category, title, rows, now);
            }
            if (createdNew) _index.ActivateGeneration(gen, descriptor, descriptor.FullKey, descriptor.StaticKey, now);
            else _index.TouchLastIndexed(now);
            _log.Info("embedding", $"Проіндексовано запис пам'яті {memoryId} ({rec.Category}/{rec.Reliability}): фрагментів {rowsIn.Count}.");
        }
        catch
        {
            if (createdNew) CleanupBuilding(true, gen);
            throw;
        }
    }

    // ==================== events / queue ====================

    public void KnowledgeDocumentChanged(string documentId)
    {
        if (string.IsNullOrWhiteSpace(documentId)) return;
        try
        {
            _index.DeleteSourceEveryGeneration(EmbeddingSourceKinds.Knowledge, documentId);
            Enqueue(EmbeddingSourceKinds.Knowledge, documentId);
        }
        catch (Exception ex)
        {
            _log.Warn("embedding", $"Не вдалося оновити вектори документа {documentId}: {ex.Message}");
        }
    }

    public void KnowledgeDocumentDeleted(string documentId)
    {
        if (string.IsNullOrWhiteSpace(documentId)) return;
        try { _index.DeleteSourceEveryGeneration(EmbeddingSourceKinds.Knowledge, documentId); }
        catch (Exception ex) { _log.Warn("embedding", $"Не вдалося прибрати вектори документа {documentId}: {ex.Message}"); }
    }

    public void MemoryChanged(string memoryId)
    {
        if (string.IsNullOrWhiteSpace(memoryId)) return;
        try
        {
            _index.DeleteSourceEveryGeneration(EmbeddingSourceKinds.Memory, memoryId);
            MemoryDraft? rec = null;
            try { rec = _memory.Get(memoryId); }
            catch (NomadException) { }
            if (rec is not null && IsMemoryEligible(rec)) Enqueue(EmbeddingSourceKinds.Memory, memoryId);
        }
        catch (Exception ex)
        {
            _log.Warn("embedding", $"Не вдалося оновити вектори запису пам'яті {memoryId}: {ex.Message}");
        }
    }

    public void MemoryDeleted(string memoryId)
    {
        if (string.IsNullOrWhiteSpace(memoryId)) return;
        try { _index.DeleteSourceEveryGeneration(EmbeddingSourceKinds.Memory, memoryId); }
        catch (Exception ex) { _log.Warn("embedding", $"Не вдалося прибрати вектори запису пам'яті {memoryId}: {ex.Message}"); }
    }

    private bool IsMemoryEligible(MemoryDraft rec)
    {
        if (rec.Status != MemoryStatuses.Approved) return false;
        if (rec.Reliability is not (MemoryReliabilities.Confirmed or MemoryReliabilities.Inferred)) return false;
        if (string.IsNullOrWhiteSpace(rec.Content)) return false;
        try { if (_memory.IsRefused(rec.Content)) return false; } catch { /* ignore */ }
        if (IsSecret(rec.Content)) return false;
        return true;
    }

    private void Enqueue(string kind, string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        if (!_config.Embedding.AutoIndex) return;
        try { if (!_provider.IsConfigured) return; }
        catch { return; }
        lock (_sync)
        {
            if (_disposed) return;
            var key = kind + ":" + id;
            if (_queueKeys.Contains(key)) return;
            if (_queue.Count >= _config.Embedding.MaxQueueSize)
            {
                _log.Warn("embedding", $"Черга індексації переповнена (максимум {_config.Embedding.MaxQueueSize}); " +
                                       $"зміну {kind}:{id} не додано. Виконайте /embedding index повторно.");
                return;
            }
            _queueKeys.Add(key);
            _queue.Enqueue((kind, id));
            EnsureWorkerLocked();
        }
        try { _queueSignal.Release(); } catch (SemaphoreFullException) { /* ignore */ }
    }

    private void EnsureWorkerLocked()
    {
        if (_workerTask is not null && !_workerTask.IsCompleted) return;
        try { _workerCts?.Dispose(); } catch { /* ignore */ }
        _workerCts = new CancellationTokenSource();
        var token = _workerCts.Token;
        _workerTask = Task.Run(() => WorkerLoopAsync(token));
    }

    private async Task WorkerLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await _queueSignal.WaitAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            (string Kind, string Id) item;
            lock (_sync)
            {
                if (_queue.Count == 0) continue;
                item = _queue.Dequeue();
                _queueKeys.Remove(item.Kind + ":" + item.Id);
                _workerActive = true;
            }
            try
            {
                await RunQueuedItemAsync(item.Kind, item.Id, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { /* stop */ }
            catch (EmbeddingException ex)
            {
                _log.Warn("embedding", $"Фонова індексація {item.Kind}:{item.Id} пропущена [{ex.Code}]: {ex.Message}");
            }
            catch (NomadException ex)
            {
                _log.Warn("embedding", $"Фонова індексація {item.Kind}:{item.Id} пропущена [{ex.Error.Code}]: {ex.Error.Message}");
            }
            catch (Exception ex)
            {
                _log.Warn("embedding", $"Фонова індексація {item.Kind}:{item.Id} не виконана: {ex.Message}");
            }
            finally
            {
                lock (_sync) _workerActive = false;
            }
        }
    }

    private async Task RunQueuedItemAsync(string kind, string id, CancellationToken ct)
    {
        await _indexLock.WaitAsync(ct).ConfigureAwait(false);
        EnterJobFieldsLocked(kind == EmbeddingSourceKinds.Knowledge ? "INDEX_DOCUMENT" : "INDEX_MEMORY", ct, out var token);
        try
        {
            if (kind == EmbeddingSourceKinds.Knowledge) await IndexDocumentBodyAsync(id, token).ConfigureAwait(false);
            else await IndexMemoryBodyAsync(id, token).ConfigureAwait(false);
            ExitJob(EmbeddingJobStates.Completed, null);
        }
        catch (OperationCanceledException)
        {
            ExitJob(EmbeddingJobStates.Stopped, null);
            throw;
        }
        catch (Exception ex)
        {
            var code = ex is EmbeddingException ee ? ee.Code : ex is NomadException ne ? ne.Error.Code : NomadErrorCodes.EmbeddingRequestFailed;
            RecordError(code, ex.Message);
            ExitJob(EmbeddingJobStates.Failed, ex.Message);
            throw;
        }
    }

    // ==================== semantic / hybrid search ====================

    public EmbeddingFusionOptions Fusion => new(_config.Embedding.RrfK, _config.Embedding.FtsWeight, _config.Embedding.SemanticWeight);

    private EmbeddingIndexDescriptor RequireCompatibleActiveIndex(EmbeddingProviderState pst, out string generation, out int? storedDimension)
    {
        generation = "";
        storedDimension = null;
        if (!_config.Embedding.Enabled || !pst.Configured || pst.Model is null)
            throw new EmbeddingException(NomadErrorCodes.EmbeddingNotConfigured,
                string.IsNullOrWhiteSpace(pst.Detail) ? "Embedding Engine не налаштовано (NOT CONFIGURED)." : pst.Detail,
                category: ErrorCategory.Configuration, severity: ErrorSeverity.Low);
        var gen = _index.GetMeta(EmbeddingMetaKeys.ActiveGeneration);
        var desc = EmbeddingIndexDescriptor.FromJson(_index.GetMeta(EmbeddingMetaKeys.ActiveDescriptor));
        if (string.IsNullOrEmpty(gen) || desc is null)
            throw new EmbeddingException(NomadErrorCodes.EmbeddingIndexEmpty,
                "Векторний індекс порожній. Запустіть індексацію: /embedding index (або WEB → Embedding Engine → Індексувати все).",
                category: ErrorCategory.Validation, severity: ErrorSeverity.Low);
        var current = BuildDescriptor(pst);
        var dimMismatch = desc.Dimension is int sd && current.Dimension is int cd && sd != cd;
        if (desc.StaticKey != current.StaticKey || dimMismatch)
        {
            var diffs = EmbeddingIndexDescriptor.Diff(desc, current);
            throw new EmbeddingException(NomadErrorCodes.EmbeddingIndexIncompatible,
                "Індекс несумісний з поточною конфігурацією" +
                (diffs.Count > 0 ? " (" + string.Join("; ", diffs) + ")" : "") +
                ". Потрібна перебудова індексу: /embedding index або /embedding rebuild. Вектори різних конфігурацій не змішуються.",
                category: ErrorCategory.Validation, severity: ErrorSeverity.Medium);
        }
        generation = gen!;
        storedDimension = desc.Dimension;
        return desc;
    }

    private static void EnsureDimension(int? storedDimension, int actual)
    {
        if (storedDimension is int s && s != actual)
            throw new EmbeddingException(NomadErrorCodes.EmbeddingIndexIncompatible,
                $"Розмірність вектора запиту ({actual}) не збігається з розмірністю індексу ({s}); потрібна перебудова індексу: /embedding rebuild.",
                category: ErrorCategory.Validation, severity: ErrorSeverity.Medium);
    }

    private async Task<float[]> EmbedQueryVectorAsync(string query, CancellationToken ct)
    {
        var vectors = await _provider.EmbedAsync(new[] { new EmbeddingInput(query) }, EmbeddingKind.Query, ct);
        if (vectors.Length != 1)
            throw new EmbeddingException(NomadErrorCodes.EmbeddingRequestFailed, "Провайдер не повернув вектор запиту.");
        return vectors[0];
    }

    /// <summary>Семантичний пошук лише по базі знань (викликається KnowledgeBaseService для HYBRID/SEMANTIC_ONLY).</summary>
    public async Task<IReadOnlyList<SearchHit>> SearchKnowledgeAsync(string query, int limit, SearchOptions options,
        CancellationToken cancellationToken = default)
    {
        var q = (query ?? "").Trim();
        if (q.Length == 0)
            throw new EmbeddingException(NomadErrorCodes.EmbeddingInvalidText, "Порожній запит пошуку.",
                category: ErrorCategory.Validation, severity: ErrorSeverity.Low).ToNomadException();
        try
        {
            var pst = _provider.GetState();
            RequireCompatibleActiveIndex(pst, out var gen, out var storedDim);
            var qv = await EmbedQueryVectorAsync(q, cancellationToken);
            EnsureDimension(storedDim, qv.Length);
            var matches = _index.SearchKnowledge(gen, qv, options.Origin, options.SourceType,
                _config.Embedding.MinSemanticSimilarity, Math.Clamp(limit, 1, 20));
            lock (_sync) _lastError = null;
            return matches.Select(m => new SearchHit
            {
                DocumentId = m.DocumentId,
                ChunkIndex = m.ChunkIndex,
                Heading = m.Heading,
                Title = m.Title,
                SourceType = m.SourceType,
                Origin = m.Origin,
                Language = m.Language,
                ImportedAt = m.ImportedAt,
                SourceName = m.SourceName,
                Snippet = MakeSnippet(m.Content),
                Score = Math.Round(m.Similarity, 4),
                SemanticScore = Math.Round(m.Similarity, 4),
                SearchType = HybridRanker.SearchTypeSemantic
            }).ToList();
        }
        catch (OperationCanceledException) { throw; }
        catch (NomadException) { throw; }
        catch (EmbeddingException ex)
        {
            RecordError(ex.Code, ex.Message);
            _log.Warn("embedding", $"Семантичний пошук не виконано [{ex.Code}]: {ex.Message}");
            throw ex.ToNomadException();
        }
        catch (Exception ex)
        {
            var ne = NomadException.Create(NomadErrorCodes.EmbeddingRequestFailed, ErrorCategory.Ai,
                $"Семантичний пошук не виконано: {ex.Message}", ErrorSeverity.Medium, true, null, ex);
            RecordError(ne.Error.Code, ne.Error.Message);
            throw ne;
        }
    }

    /// <summary>Уніфікований пошук (база знань + довготривала пам'ять) для /embedding search, WEB і API.</summary>
    public async Task<EmbeddingSearchResponse> SearchAsync(EmbeddingSearchRequest request, CancellationToken cancellationToken = default)
    {
        var q = (request?.Query ?? "").Trim();
        if (q.Length == 0)
            throw new EmbeddingException(NomadErrorCodes.EmbeddingInvalidText, "Порожній запит пошуку.",
                category: ErrorCategory.Validation, severity: ErrorSeverity.Low).ToNomadException();
        var limit = Math.Clamp(request!.Limit, 1, 20);
        var lang = ChatLanguages.IsSupported(request.Language) ? request.Language : ChatLanguages.Ukrainian;
        var origin = NormalizeOriginFilter(request.Origin);
        var sourceType = NormalizeTypeFilter(request.SourceType);

        var configured = GetMode();
        string requested;
        if (request.Mode is null) requested = configured;
        else
        {
            requested = EmbeddingModes.Normalize(request.Mode)
                        ?? throw new EmbeddingException(NomadErrorCodes.EmbeddingInvalidMode,
                            $"Невідомий режим пошуку «{request.Mode}». Дозволено: {string.Join(", ", EmbeddingModes.All)}.",
                            category: ErrorCategory.Validation, severity: ErrorSeverity.Low).ToNomadException();
        }

        var pst = SafeProviderState();
        var index = BuildIndexState(pst);
        var effective = requested is EmbeddingModes.Auto or EmbeddingModes.Hybrid
            ? ResolveEffectiveMode(requested, pst, index)
            : requested;
        var notice = "";
        if (requested is EmbeddingModes.Auto or EmbeddingModes.Hybrid && effective == EmbeddingModes.FtsOnly)
        {
            notice = !pst.Configured
                ? $"Семантичний канал недоступний ({pst.Status}: {Truncate(pst.Detail, 220)}); виконано лише FTS5."
                : !index.Compatible
                    ? $"Індекс несумісний; виконано лише FTS5. {index.IncompatibleReason}"
                    : index.State is EmbeddingIndexStates.Empty or EmbeddingIndexStates.Error
                        ? "Векторний індекс порожній; виконано лише FTS5. Запустіть індексацію: /embedding index."
                        : "Семантичний канал недоступний; виконано лише FTS5.";
        }

        var kbFts = new List<EmbeddingSearchHit>();
        var memFts = new List<EmbeddingSearchHit>();
        if (effective != EmbeddingModes.SemanticOnly)
        {
            var fetch = effective == EmbeddingModes.Hybrid ? Math.Min(20, limit * 3) : limit;
            if (request.IncludeKnowledge)
            {
                var resp = _kb.SearchFtsOnly(q, fetch, lang, new SearchOptions { Origin = origin, SourceType = sourceType });
                kbFts.AddRange(resp.Results.Select(FromSearchHit));
            }
            if (request.IncludeMemory)
            {
                var refusalHashes = _index.LoadRefusalHashes();
                var mem = _memory.Search(q, MemoryStatuses.Approved, null, null, includeIdentity: true, fetch, lang);
                foreach (var rec in mem.Results)
                {
                    if (rec.Status != MemoryStatuses.Approved) continue;
                    if (rec.Reliability is not (MemoryReliabilities.Confirmed or MemoryReliabilities.Inferred)) continue;
                    if (IsRefusedContent(rec.Content, refusalHashes) || IsSecret(rec.Content)) continue;
                    memFts.Add(FromMemoryDraft(rec, 0, rec.Score ?? 0, HybridRanker.SearchTypeFts));
                }
            }
        }

        var kbSem = new List<EmbeddingSearchHit>();
        var memSem = new List<EmbeddingSearchHit>();
        if (effective != EmbeddingModes.FtsOnly)
        {
            try
            {
                var pstNow = _provider.GetState();
                RequireCompatibleActiveIndex(pstNow, out var gen, out var storedDim);
                var qv = await EmbedQueryVectorAsync(q, cancellationToken);
                EnsureDimension(storedDim, qv.Length);
                var semLimit = effective == EmbeddingModes.Hybrid ? Math.Min(20, limit * 2) : limit;
                if (request.IncludeKnowledge)
                {
                    var matches = _index.SearchKnowledge(gen, qv, origin, sourceType, _config.Embedding.MinSemanticSimilarity, semLimit);
                    kbSem.AddRange(matches.Select(FromKnowledgeMatch));
                }
                if (request.IncludeMemory)
                {
                    var refusalHashes = _index.LoadRefusalHashes();
                    var matches = _index.SearchMemory(gen, qv, _config.Embedding.MinSemanticSimilarity, semLimit,
                        content => !IsRefusedContent(content, refusalHashes) && !IsSecret(content));
                    memSem.AddRange(matches.Select(FromMemoryMatch));
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is EmbeddingException or NomadException)
            {
                var code = ex is EmbeddingException ee ? ee.Code : ((NomadException)ex).Error.Code;
                var message = ex is EmbeddingException ee2 ? ee2.Message : ((NomadException)ex).Error.Message;
                RecordError(code, message);
                _log.Warn("embedding", $"Семантичний пошук не виконано [{code}]: {message}");
                if (effective == EmbeddingModes.SemanticOnly)
                    throw ex is EmbeddingException ee3 ? ee3.ToNomadException() : (NomadException)ex;
                // HYBRID: безпечний відкат на FTS5 (індекс не змінюється).
                var fallback = HybridRanker.MergeSingleChannel(kbFts, memFts, semantic: false, limit);
                return new EmbeddingSearchResponse
                {
                    Query = q, Mode = requested, EffectiveMode = EmbeddingModes.FtsOnly, Count = fallback.Count,
                    Results = fallback, Notice = $"Семантичний пошук недоступний ({message}); використано FTS5.",
                    MessageLanguage = lang
                };
            }
        }

        List<EmbeddingSearchHit> results = effective switch
        {
            EmbeddingModes.FtsOnly => HybridRanker.MergeSingleChannel(kbFts, memFts, semantic: false, limit),
            EmbeddingModes.SemanticOnly => HybridRanker.MergeSingleChannel(kbSem, memSem, semantic: true, limit),
            _ => HybridRanker.FuseUnified(kbFts, memFts, kbSem, memSem, Fusion, limit)
        };
        lock (_sync) _lastError = null;
        return new EmbeddingSearchResponse
        {
            Query = q, Mode = requested, EffectiveMode = effective, Count = results.Count, Results = results,
            Notice = notice, MessageLanguage = lang
        };
    }

    private static EmbeddingSearchHit FromSearchHit(SearchHit h) => new()
    {
        SourceKind = EmbeddingSourceKinds.Knowledge, SourceId = h.DocumentId, DocumentId = h.DocumentId,
        ChunkIndex = h.ChunkIndex, Heading = h.Heading, Title = h.Title, SourceType = h.SourceType, Origin = h.Origin,
        Language = h.Language, ImportedAt = h.ImportedAt, SourceName = h.SourceName, Snippet = h.Snippet,
        Score = h.Score, FtsScore = h.Score, SemanticScore = h.SemanticScore, SearchType = HybridRanker.SearchTypeFts
    };

    private static EmbeddingSearchHit FromKnowledgeMatch(KnowledgeVectorMatch m) => new()
    {
        SourceKind = EmbeddingSourceKinds.Knowledge, SourceId = m.DocumentId, DocumentId = m.DocumentId,
        ChunkIndex = m.ChunkIndex, Heading = m.Heading, Title = m.Title, SourceType = m.SourceType, Origin = m.Origin,
        Language = m.Language, ImportedAt = m.ImportedAt, SourceName = m.SourceName, Snippet = MakeSnippet(m.Content),
        Score = Math.Round(m.Similarity, 4), SemanticScore = Math.Round(m.Similarity, 4),
        SearchType = HybridRanker.SearchTypeSemantic
    };

    private static EmbeddingSearchHit FromMemoryDraft(MemoryDraft rec, int chunkIndex, double score, string searchType) => new()
    {
        SourceKind = EmbeddingSourceKinds.Memory, SourceId = rec.Id, MemoryId = rec.Id, DocumentId = "", ChunkIndex = chunkIndex,
        Title = MemoryService.EffectiveTitle(rec), SourceType = rec.Category, Origin = "MEMORY", Language = null,
        ImportedAt = rec.UpdatedAt, SourceName = rec.Reliability, Snippet = MakeSnippet(rec.Content),
        Score = Math.Round(score, 4), FtsScore = searchType == HybridRanker.SearchTypeFts ? Math.Round(score, 4) : null,
        SemanticScore = searchType == HybridRanker.SearchTypeSemantic ? Math.Round(score, 4) : null, SearchType = searchType
    };

    private static EmbeddingSearchHit FromMemoryMatch(MemoryVectorMatch m) => new()
    {
        SourceKind = EmbeddingSourceKinds.Memory, SourceId = m.MemoryId, MemoryId = m.MemoryId, DocumentId = "",
        ChunkIndex = m.ChunkIndex, Title = string.IsNullOrWhiteSpace(m.Title) ? MakeSnippet(m.Content) : m.Title,
        SourceType = m.Category, Origin = "MEMORY", Language = null, ImportedAt = m.UpdatedAt, SourceName = m.Reliability,
        Snippet = MakeSnippet(m.Content), Score = Math.Round(m.Similarity, 4), SemanticScore = Math.Round(m.Similarity, 4),
        SearchType = HybridRanker.SearchTypeSemantic
    };

    private static string? NormalizeOriginFilter(string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin)) return null;
        var value = origin.Trim().ToUpperInvariant();
        if (value is "ALL" or "*") return null;
        if (!KnowledgeOrigins.All.Contains(value))
            throw NomadException.Create(NomadErrorCodes.ValidationFailed, ErrorCategory.Validation,
                $"origin: дозволено {string.Join("/", KnowledgeOrigins.All)} (отримано '{origin}').", ErrorSeverity.Low, true);
        return value;
    }

    private static string? NormalizeTypeFilter(string? sourceType)
    {
        if (string.IsNullOrWhiteSpace(sourceType)) return null;
        var value = sourceType.Trim().ToLowerInvariant();
        if (value is "all" or "*") return null;
        if (!KnowledgeSourceTypes.All.Contains(value))
            throw NomadException.Create(NomadErrorCodes.ValidationFailed, ErrorCategory.Validation,
                $"type: дозволено {string.Join("/", KnowledgeSourceTypes.All)} (отримано '{sourceType}').", ErrorSeverity.Low, true);
        return value;
    }

    // ==================== text helpers ====================

    private bool IsSecret(string text) => _redactor.Redact(text) != text;

    private static string NormalizeForHash(string? text) =>
        string.IsNullOrWhiteSpace(text) ? "" : RefusalWhitespace.Replace(text.Trim().ToLowerInvariant(), " ");

    private static string HashText(string normalized) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized))).ToLowerInvariant();

    private static bool IsRefusedContent(string content, HashSet<string> refusalHashes)
    {
        if (refusalHashes.Count == 0) return false;
        var normalized = NormalizeForHash(content);
        return normalized.Length > 0 && refusalHashes.Contains(HashText(normalized));
    }

    private static string SourceChecksum(params string[] parts) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\u001f", parts)))).ToLowerInvariant();

    private static string ComposeKbText(string? heading, string content)
    {
        var body = (content ?? "").Trim();
        if (string.IsNullOrWhiteSpace(heading)) return body;
        return heading!.Trim() + "\n" + body;
    }

    private static string MakeSnippet(string? content)
    {
        var text = (content ?? "").Trim();
        if (text.Length <= 320) return text;
        return text[..320].TrimEnd() + "…";
    }

    private static string Truncate(string? text, int max)
    {
        var t = (text ?? "").Trim();
        return t.Length <= max ? t : t[..max] + "…";
    }

    /// <summary>Розбиття тексту запису пам'яті на фрагменти (вікно chunkChars з перекриттям overlap).</summary>
    public static List<string> ChunkMemory(string? content, int chunkChars, int overlap)
    {
        var result = new List<string>();
        var text = (content ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (text.Length == 0) return result;
        chunkChars = Math.Clamp(chunkChars, 50, 100000);
        overlap = Math.Clamp(overlap, 0, chunkChars - 1);
        if (text.Length <= chunkChars)
        {
            result.Add(text);
            return result;
        }
        var pos = 0;
        var guard = 0;
        while (pos < text.Length && guard++ < 100000)
        {
            var len = Math.Min(chunkChars, text.Length - pos);
            if (pos + len < text.Length)
            {
                var window = text.Substring(pos, len);
                var cut = window.LastIndexOfAny(new[] { '\n', '.', '!', '?', ';', ' ' });
                if (cut > len / 2) len = cut + 1;
            }
            var piece = text.Substring(pos, len).Trim();
            if (piece.Length > 0) result.Add(piece);
            if (pos + len >= text.Length) break;
            pos += Math.Max(1, len - overlap);
        }
        return result;
    }

    // ==================== dispose ====================

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
        }
        try
        {
            lock (_sync) _jobCts?.Cancel();
        }
        catch { /* ignore */ }
        try { _jobDone.Wait(5000); } catch { /* ignore */ }
        try
        {
            lock (_sync)
            {
                _workerCts?.Cancel();
                _queueSignal.Release();
            }
        }
        catch { /* ignore */ }
        try { _workerTask?.Wait(3000); } catch { /* ignore */ }
        try { _provider.Stop(); } catch { /* ignore */ }
    }
}
