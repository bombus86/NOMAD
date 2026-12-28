using System.Globalization;
using Nomad.Ai;

namespace Nomad.Chat.Gpu;

/// <summary>Wave 1: параметри початку облікованої задачі (workload) у GpuWorkloadManager.</summary>
public sealed record GpuWorkloadStart
{
    public string TaskType { get; init; } = GpuTaskTypes.Llm;
    public string Operation { get; init; } = GpuOperations.LlmInference;
    public string ModelId { get; init; } = "";
    public string ModelName { get; init; } = "";
    public string Priority { get; init; } = GpuWorkloadPriorities.Background;
    public string RequestedMode { get; init; } = GpuExecutionModes.Auto;
    public string EffectiveState { get; init; } = GpuEffectiveStates.Cpu;
    public string Device { get; init; } = "CPU";
    public string Backend { get; init; } = GpuBackends.Cpu;
    public string SelectionSource { get; init; } = GpuSelectionSources.AutoDetect;
    public string ReasonCode { get; init; } = GpuWave1Codes.None;
    public string Reason { get; init; } = "";
}

/// <summary>
/// Wave 1: GpuWorkloadManager — реєстр сумісності операцій (LLM/Embeddings активні; Vector/Image/Audio — лише
/// контракти), облік активних задач, пріоритет інтерактивного чату (фонові GPU-задачі відкладаються, коли
/// активний інтерактивний діалог), журнал рішень із полями taskType, selectionSource, requestedMode,
/// effectiveState, device, reasonCode, тривалість, піковий слід RAM/VRAM. Без штучних обмежень ресурсів.
/// </summary>
public sealed class GpuWorkloadManager
{
    private readonly object _lock = new();
    private readonly GpuMemoryResidency _residency;
    private readonly Func<DateTimeOffset> _clock;
    private readonly int _interactiveGraceMs;
    private readonly Dictionary<string, WorkloadEntry> _active = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<GpuDecisionRecord> _decisions = new();
    private readonly Dictionary<string, GpuTaskEffectiveState> _taskStates = new(StringComparer.OrdinalIgnoreCase);
    private DateTimeOffset _lastInteractiveAt = DateTimeOffset.MinValue;
    private int _interactiveActive;
    private int _backgroundActive;
    private int _sequence;

    public GpuWorkloadManager(GpuMemoryResidency residency, Func<DateTimeOffset>? clock = null, int interactiveGraceMs = 1500)
    {
        _residency = residency ?? throw new ArgumentNullException(nameof(residency));
        _clock = clock ?? (() => DateTimeOffset.Now);
        _interactiveGraceMs = Math.Max(0, interactiveGraceMs);
    }

    private sealed class WorkloadEntry
    {
        public string Id = "";
        public GpuWorkloadStart Start = new();
        public DateTimeOffset StartedAt;
        public string State = GpuWorkloadStates.Running;
    }

    /// <summary>Реєстр сумісності операцій: активні (LLM, EMBEDDINGS) і контрактні (Vector, Image, Audio) без імітації готовності.</summary>
    public static IReadOnlyList<GpuOperationRegistryEntry> OperationRegistry { get; } = new[]
    {
        new GpuOperationRegistryEntry
        {
            TaskType = GpuTaskTypes.Llm, Operation = GpuOperations.LlmInference, Status = GpuOperationRegistryStatuses.Active,
            GpuHandler = "llama.cpp GPU-runtime (llama-server -ngl N) через план GPU-04/GPU-06",
            CpuHandler = "llama.cpp CPU (llama-server -ngl 0)", Note = "Активна обчислювальна операція Wave 1."
        },
        new GpuOperationRegistryEntry
        {
            TaskType = GpuTaskTypes.Embeddings, Operation = GpuOperations.Embeddings, Status = GpuOperationRegistryStatuses.Active,
            GpuHandler = "llama.cpp GPU-runtime (llama-server --embedding -ngl N) через план GPU-08",
            CpuHandler = "llama.cpp CPU (--embedding -ngl 0)", Note = "Активна обчислювальна операція Wave 1."
        },
        new GpuOperationRegistryEntry
        {
            TaskType = GpuTaskTypes.Embeddings, Operation = "KB_INDEXING", Status = GpuOperationRegistryStatuses.Active,
            GpuHandler = "той самий embedding-рушій (EmbedAsync Document)", CpuHandler = "той самий embedding-рушій (CPU)",
            Note = "Фонова задача; не має погіршувати інтерактивний діалог."
        },
        new GpuOperationRegistryEntry
        {
            TaskType = GpuTaskTypes.Vector, Operation = GpuOperations.VectorSearch, Status = GpuOperationRegistryStatuses.ContractOnly,
            GpuHandler = "", CpuHandler = "керований код NOMAD (EmbeddingIndex.Dot, RRF)",
            Note = "Контракт розширення: GPU-обробник не реалізовано; обчислення на CPU."
        },
        new GpuOperationRegistryEntry
        {
            TaskType = GpuTaskTypes.Vector, Operation = "VECTOR_COMPARE", Status = GpuOperationRegistryStatuses.ContractOnly,
            GpuHandler = "", CpuHandler = "керований код NOMAD (EmbeddingIndex.Dot)", Note = "Контракт розширення: GPU-обробник не реалізовано."
        },
        new GpuOperationRegistryEntry
        {
            TaskType = GpuTaskTypes.Image, Operation = GpuOperations.ImageProcessing, Status = GpuOperationRegistryStatuses.ContractOnly,
            GpuHandler = "", CpuHandler = "", Note = "Контракт розширення: медіа-рушії не підключено (NOT_IMPLEMENTED)."
        },
        new GpuOperationRegistryEntry
        {
            TaskType = GpuTaskTypes.Image, Operation = GpuOperations.Ocr, Status = GpuOperationRegistryStatuses.ContractOnly,
            GpuHandler = "", CpuHandler = "", Note = "Контракт розширення: OCR-рушій не підключено (NOT_IMPLEMENTED)."
        },
        new GpuOperationRegistryEntry
        {
            TaskType = GpuTaskTypes.Audio, Operation = GpuOperations.AudioProcessing, Status = GpuOperationRegistryStatuses.ContractOnly,
            GpuHandler = "", CpuHandler = "", Note = "Контракт розширення: аудіо-рушій не підключено (NOT_IMPLEMENTED)."
        },
        new GpuOperationRegistryEntry
        {
            TaskType = GpuTaskTypes.Audio, Operation = GpuOperations.Asr, Status = GpuOperationRegistryStatuses.ContractOnly,
            GpuHandler = "", CpuHandler = "", Note = "Контракт розширення: ASR-рушій не підключено (NOT_IMPLEMENTED)."
        },
        new GpuOperationRegistryEntry
        {
            TaskType = GpuTaskTypes.Audio, Operation = GpuOperations.VideoProcessing, Status = GpuOperationRegistryStatuses.ContractOnly,
            GpuHandler = "", CpuHandler = "", Note = "Контракт розширення: відео-рушій не підключено (NOT_IMPLEMENTED)."
        }
    };

    /// <summary>Чи є активний інтерактивний діалог (або щойно завершився — у межах grace-періоду).</summary>
    public bool IsInteractiveBusy
    {
        get
        {
            lock (_lock)
            {
                if (_interactiveActive > 0) return true;
                return _interactiveGraceMs > 0 && _lastInteractiveAt != DateTimeOffset.MinValue &&
                       (_clock() - _lastInteractiveAt).TotalMilliseconds < _interactiveGraceMs;
            }
        }
    }

    public int ActiveInteractive { get { lock (_lock) return _interactiveActive; } }
    public int ActiveBackground { get { lock (_lock) return _backgroundActive; } }

    /// <summary>
    /// Чи можна зараз запускати фонову GPU-задачу (embeddings/індексація). Якщо активний інтерактивний
    /// діалог — false з кодом GPU_INTERACTIVE_PRIORITY: фонову роботу слід відкласти/перенести в чергу або CPU.
    /// </summary>
    public bool CanStartBackgroundGpu(out string reasonCode, out string reason)
    {
        if (IsInteractiveBusy)
        {
            reasonCode = GpuWave1Codes.InteractivePriority;
            reason = "активний інтерактивний діалог має пріоритет: фонова GPU-задача відкладається (CPU/черга).";
            return false;
        }
        reasonCode = GpuWave1Codes.None;
        reason = "";
        return true;
    }

    /// <summary>Початок облікованої задачі; Dispose фіксує тривалість, пікові RAM/VRAM і запис журналу рішень.</summary>
    public IDisposable BeginWorkload(GpuWorkloadStart start)
    {
        ArgumentNullException.ThrowIfNull(start);
        var now = _clock();
        var id = "w" + Interlocked.Increment(ref _sequence).ToString(CultureInfo.InvariantCulture);
        var entry = new WorkloadEntry { Id = id, Start = start, StartedAt = now, State = GpuWorkloadStates.Running };
        lock (_lock)
        {
            _active[id] = entry;
            if (string.Equals(start.Priority, GpuWorkloadPriorities.Interactive, StringComparison.OrdinalIgnoreCase))
            {
                _interactiveActive++;
                _lastInteractiveAt = now;
            }
            else _backgroundActive++;
            _taskStates[start.TaskType] = new GpuTaskEffectiveState
            {
                TaskType = start.TaskType, RequestedMode = start.RequestedMode, EffectiveState = start.EffectiveState,
                Device = start.Device, Backend = start.Backend, ReasonCode = start.ReasonCode, Reason = start.Reason,
                ModelId = start.ModelId, UpdatedAt = now.ToString("O", CultureInfo.InvariantCulture)
            };
        }
        return new WorkloadScope(this, id);
    }

    private void EndWorkload(string id)
    {
        WorkloadEntry? entry;
        DateTimeOffset ended = _clock();
        lock (_lock)
        {
            if (!_active.TryGetValue(id, out entry)) return;
            _active.Remove(id);
            var interactive = string.Equals(entry.Start.Priority, GpuWorkloadPriorities.Interactive, StringComparison.OrdinalIgnoreCase);
            if (interactive)
            {
                if (_interactiveActive > 0) _interactiveActive--;
                _lastInteractiveAt = ended;
            }
            else if (_backgroundActive > 0) _backgroundActive--;
        }
        var snapshot = _residency.Snapshot();
        var durationMs = (long)Math.Max(0, (ended - entry.StartedAt).TotalMilliseconds);
        RecordDecision(new GpuDecisionRecord
        {
            At = ended.ToString("O", CultureInfo.InvariantCulture),
            TaskType = entry.Start.TaskType, Operation = entry.Start.Operation, ModelId = entry.Start.ModelId,
            Priority = entry.Start.Priority, SelectionSource = entry.Start.SelectionSource,
            RequestedMode = entry.Start.RequestedMode, EffectiveState = entry.Start.EffectiveState,
            Device = entry.Start.Device, Backend = entry.Start.Backend, ReasonCode = entry.Start.ReasonCode,
            Reason = entry.Start.Reason, Status = GpuWorkloadStates.Completed, DurationMs = durationMs,
            PeakRamMb = snapshot.PeakRamMb, PeakVramMb = snapshot.PeakVramMb
        });
    }

    private sealed class WorkloadScope : IDisposable
    {
        private GpuWorkloadManager? _owner;
        private readonly string _id;
        public WorkloadScope(GpuWorkloadManager owner, string id) { _owner = owner; _id = id; }
        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            owner?.EndWorkload(_id);
        }
    }

    /// <summary>
    /// Pin резидентної моделі на час запиту/операції з обліком задачі. Для LLM пріоритет — INTERACTIVE,
    /// для EMBEDDINGS — BACKGROUND. Повертає null, якщо модель невідома координатору резидентної пам'яті.
    /// </summary>
    public IDisposable? BeginResidentRequest(string key, string operation)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        var snapshot = _residency.Snapshot();
        var model = snapshot.Models.FirstOrDefault(m => string.Equals(m.Key, key, StringComparison.OrdinalIgnoreCase));
        var lease = _residency.BeginRequest(key, operation);
        if (lease is null) return null;
        var taskType = model?.TaskType ?? (key.StartsWith(GpuTaskTypes.Llm + ":", StringComparison.OrdinalIgnoreCase) ? GpuTaskTypes.Llm : GpuTaskTypes.Embeddings);
        var priority = string.Equals(taskType, GpuTaskTypes.Llm, StringComparison.OrdinalIgnoreCase)
            ? GpuWorkloadPriorities.Interactive : GpuWorkloadPriorities.Background;
        var state = model is null ? GpuEffectiveStates.Cpu
            : model.GpuLayers > 0 ? (string.Equals(model.Mode, GpuModes.CpuGpu, StringComparison.OrdinalIgnoreCase) ? GpuEffectiveStates.CpuGpu : GpuEffectiveStates.Gpu)
            : GpuEffectiveStates.Cpu;
        var workload = BeginWorkload(new GpuWorkloadStart
        {
            TaskType = taskType, Operation = operation, ModelId = model?.ModelId ?? "", ModelName = model?.ModelName ?? "",
            Priority = priority, RequestedMode = taskType, EffectiveState = state, Device = model?.Device ?? "CPU",
            Backend = model?.Backend ?? GpuBackends.Cpu, ReasonCode = GpuWave1Codes.None
        });
        return new CombinedLease(workload, lease);
    }

    private sealed class CombinedLease : IDisposable
    {
        private IDisposable? _first;
        private IDisposable? _second;
        public CombinedLease(IDisposable first, IDisposable second) { _first = first; _second = second; }
        public void Dispose()
        {
            Interlocked.Exchange(ref _first, null)?.Dispose();
            Interlocked.Exchange(ref _second, null)?.Dispose();
        }
    }

    /// <summary>Запис рішення в журнал (обмежений розмір, останні 200).</summary>
    public void RecordDecision(GpuDecisionRecord record)
    {
        if (record is null) return;
        lock (_lock)
        {
            _decisions.Add(record);
            if (_decisions.Count > 200) _decisions.RemoveRange(0, _decisions.Count - 200);
        }
    }

    /// <summary>Оновлення стану типу задачі (requestedMode / effectiveState / device / reasonCode).</summary>
    public void SetTaskState(GpuTaskEffectiveState state)
    {
        if (state is null || string.IsNullOrWhiteSpace(state.TaskType)) return;
        lock (_lock) _taskStates[state.TaskType] = state;
    }

    /// <summary>Скидання зафіксованих станів задач (після зміни режиму виконання).</summary>
    public void ClearTaskStates()
    {
        lock (_lock) _taskStates.Clear();
    }

    /// <summary>Стан усіх типів задач (для відсутніх — контрактний CPU/NONE без імітації готовності; активні без запису — UpdatedAt="").</summary>
    public IReadOnlyList<GpuTaskEffectiveState> GetTaskStates(GpuExecutionModeState mode)
    {
        lock (_lock)
        {
            var result = new List<GpuTaskEffectiveState>();
            foreach (var task in GpuTaskTypes.All)
            {
                if (_taskStates.TryGetValue(task, out var state))
                {
                    result.Add(state with
                    {
                        RequestedMode = string.IsNullOrWhiteSpace(state.RequestedMode) ? mode.RequestedMode : state.RequestedMode
                    });
                    continue;
                }
                var contract = task is GpuTaskTypes.Vector or GpuTaskTypes.Image or GpuTaskTypes.Audio;
                result.Add(new GpuTaskEffectiveState
                {
                    TaskType = task, RequestedMode = mode.RequestedMode,
                    EffectiveState = GpuEffectiveStates.Cpu, Device = "CPU", Backend = GpuBackends.Cpu,
                    ReasonCode = contract ? GpuWave1Codes.OpportunityContractOnly : "",
                    Reason = contract ? "контракт розширення: обчислювальний GPU-обробник не реалізовано; стан CPU." : "",
                    ContractOnly = contract, UpdatedAt = contract ? _clock().ToString("O", CultureInfo.InvariantCulture) : ""
                });
            }
            return result;
        }
    }

    /// <summary>Звіт /gpu workloads: активні задачі, останні рішення, стани типів задач, реєстр операцій.</summary>
    public GpuWorkloadsReport GetReport(GpuExecutionModeState mode)
    {
        var now = _clock();
        List<GpuWorkloadInfo> active;
        List<GpuDecisionRecord> decisions;
        int interactive, background;
        lock (_lock)
        {
            active = _active.Values.Select(e =>
            {
                var snap = _residency.Snapshot();
                return new GpuWorkloadInfo
                {
                    Id = e.Id, TaskType = e.Start.TaskType, Operation = e.Start.Operation, ModelId = e.Start.ModelId,
                    Priority = e.Start.Priority, State = e.State, RequestedMode = e.Start.RequestedMode,
                    EffectiveState = e.Start.EffectiveState, Device = e.Start.Device, Backend = e.Start.Backend,
                    SelectionSource = e.Start.SelectionSource, ReasonCode = e.Start.ReasonCode, Reason = e.Start.Reason,
                    StartedAt = e.StartedAt, DurationMs = (long)Math.Max(0, (now - e.StartedAt).TotalMilliseconds),
                    PeakRamMb = snap.PeakRamMb, PeakVramMb = snap.PeakVramMb
                };
            }).ToList();
            decisions = _decisions.TakeLast(50).Reverse().ToList();
            interactive = _interactiveActive;
            background = _backgroundActive;
        }
        return new GpuWorkloadsReport
        {
            GeneratedAt = now.ToString("O", CultureInfo.InvariantCulture),
            ExecutionMode = mode,
            TaskStates = GetTaskStates(mode),
            Active = active,
            RecentDecisions = decisions,
            OperationRegistry = OperationRegistry,
            ActiveInteractive = interactive,
            ActiveBackground = background,
            BackgroundGpuDeferred = IsInteractiveBusy
        };
    }
}
