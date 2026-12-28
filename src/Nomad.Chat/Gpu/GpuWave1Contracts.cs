namespace Nomad.Chat.Gpu;

/// <summary>
/// Wave 1: режими виконання NOMAD (основна нормативна модель). BASIC — гарантований CPU-only;
/// AUTO — CPU-GPU Hybrid (розподіл задач, GPU Opportunity Detection, резидентність, безпечний fallback);
/// MANUAL — строгий GPU-Only для обчислювальних операцій без прихованого CPU fallback.
/// </summary>
public static class GpuExecutionModes
{
    public const string Basic = "BASIC";
    public const string Auto = "AUTO";
    public const string Manual = "MANUAL";
    public static readonly string[] All = { Basic, Auto, Manual };

    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var v = value.Trim().ToUpperInvariant();
        return All.Contains(v) ? v : null;
    }
}

/// <summary>Wave 1: джерело вибору режиму — автовизначення (до явного вибору) або явний вибір власника.</summary>
public static class GpuSelectionSources
{
    public const string AutoDetect = "AUTO_DETECT";
    public const string UserSelected = "USER_SELECTED";
    public static readonly string[] All = { AutoDetect, UserSelected };
}

/// <summary>
/// Wave 1: типи задач для окремого requestedMode / effectiveState. Активні: LLM, EMBEDDINGS.
/// VECTOR, IMAGE, AUDIO — лише інтерфейсні контракти розширення без імітації готовності.
/// </summary>
public static class GpuTaskTypes
{
    public const string Llm = "LLM";
    public const string Embeddings = "EMBEDDINGS";
    public const string Vector = "VECTOR";
    public const string Image = "IMAGE";
    public const string Audio = "AUDIO";
    public static readonly string[] All = { Llm, Embeddings, Vector, Image, Audio };
    public static readonly string[] Active = { Llm, Embeddings };

    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var v = value.Trim().ToUpperInvariant();
        return All.Contains(v) ? v : null;
    }
}

/// <summary>Wave 1: фактичний стан задачі (пристрій/режим виконання).</summary>
public static class GpuEffectiveStates
{
    public const string Cpu = "CPU";
    public const string Gpu = "GPU";
    public const string CpuGpu = "CPU-GPU";
    public const string None = "NONE";
}

/// <summary>Wave 1: пріоритет задачі — інтерактивний чат має пріоритет над фоновими/допоміжними GPU-задачами.</summary>
public static class GpuWorkloadPriorities
{
    public const string Interactive = "INTERACTIVE";
    public const string Background = "BACKGROUND";
}

/// <summary>Wave 1: стан облікованої задачі (workload).</summary>
public static class GpuWorkloadStates
{
    public const string Running = "RUNNING";
    public const string Queued = "QUEUED";
    public const string Deferred = "DEFERRED";
    public const string Planned = "PLANNED";
    public const string Completed = "COMPLETED";
    public const string Failed = "FAILED";
    public const string Released = "RELEASED";
}

/// <summary>Wave 1: стан резидентної моделі (GpuMemoryResidency).</summary>
public static class GpuResidencyStates
{
    public const string Resident = "RESIDENT";
    public const string Loading = "LOADING";
    public const string Unloading = "UNLOADING";
    public const string Unloaded = "UNLOADED";
    public const string Deferred = "DEFERRED";
}

/// <summary>Wave 1: статус операції в реєстрі сумісності GpuWorkloadManager.</summary>
public static class GpuOperationRegistryStatuses
{
    public const string Active = "ACTIVE";
    public const string ContractOnly = "CONTRACT_ONLY";
}

/// <summary>Wave 1: коди причин рішень (reasonCode) — режими, відмови MANUAL, opportunity, резидентність, paired p95.</summary>
public static class GpuWave1Codes
{
    public const string None = "NONE";
    public const string UserSelected = "USER_SELECTED";
    public const string AutoDetectGpuAvailable = "AUTO_DETECT_GPU_AVAILABLE";
    public const string AutoDetectNoGpu = "AUTO_DETECT_NO_GPU";
    public const string AutoDetectNoScenario = "AUTO_DETECT_NO_SUPPORTED_SCENARIO";
    public const string AutoDetectDisabled = "AUTO_DETECT_GPU_ENGINE_DISABLED";
    public const string BasicCpuOnly = "BASIC_CPU_ONLY";
    public const string AutoHybrid = "AUTO_HYBRID";
    public const string ManualStrictGpu = "MANUAL_STRICT_GPU";
    /// <summary>MANUAL: GPU підтримує операцію, але пам'яті VRAM/RAM недостатньо — явна відмова без fallback.</summary>
    public const string GpuInsufficientVram = "GPU_INSUFFICIENT_VRAM";
    /// <summary>MANUAL: GPU або backend не підтримує операцію — явна відмова без fallback.</summary>
    public const string GpuOpUnsupported = "GPU_OP_UNSUPPORTED";
    public const string ManualHintSwitchMode = "Перемкніться на AUTO або BASIC, щоб дозволити виконання на CPU.";
    public const string NoGpuOpportunity = "NO_GPU_OPPORTUNITY";
    public const string OpportunityEmbeddings = "GPU_OPPORTUNITY_EMBEDDINGS";
    public const string OpportunityContractOnly = "CONTRACT_ONLY_NOT_IMPLEMENTED";
    public const string InteractivePriority = "GPU_INTERACTIVE_PRIORITY";
    public const string BackgroundDeferred = "BACKGROUND_DEFERRED";
    public const string ResidencyAdmitted = "RESIDENCY_ADMITTED";
    public const string ResidencyRetained = "RESIDENCY_RETAINED";
    public const string ResidencyUnloaded = "RESIDENCY_UNLOADED";
    public const string ResidencyMemoryPressure = "RESIDENCY_MEMORY_PRESSURE";
    public const string ResidencyInsufficientBudget = "RESIDENCY_INSUFFICIENT_BUDGET";
    /// <summary>Модель зайнята (активна операція або запити) — вивантаження відкладено, ресурси не звільнялися.</summary>
    public const string ModelBusyActiveRequests = "MODEL_BUSY_ACTIVE_REQUESTS";
    public const string ResidencyDisabled = "RESIDENCY_DISABLED";
    public const string CpuTask = "CPU_TASK";
    public const string PairedProfileMismatch = "PAIRED_PROFILE_MISMATCH";
    public const string PairedTimeout = "PAIRED_TIMEOUTS";
    public const string PairedSwapDetected = "PAIRED_SWAP_DETECTED";
    public const string PairedOrphanProcesses = "PAIRED_ORPHAN_PROCESSES";
    public const string PairedWithinLimit = "PAIRED_WITHIN_LIMIT";
    public const string PairedDegraded = "PAIRED_DEGRADED";
}

/// <summary>Wave 1: стан вибору режиму виконання (selectionSource, requestedMode, причина автовизначення).</summary>
public sealed record GpuExecutionModeState
{
    public string SelectionSource { get; init; } = GpuSelectionSources.AutoDetect;
    /// <summary>Запитаний режим: BASIC / AUTO / MANUAL (при AUTO_DETECT — результат автовизначення).</summary>
    public string RequestedMode { get; init; } = GpuExecutionModes.Basic;
    /// <summary>Фактичний режим (для AUTO_DETECT збігається з requestedMode; явний вибір не перезаписується).</summary>
    public string EffectiveMode { get; init; } = GpuExecutionModes.Basic;
    public string ReasonCode { get; init; } = GpuWave1Codes.AutoDetectNoGpu;
    public string Reason { get; init; } = "";
    public bool AutoDetected { get; init; } = true;
    public bool GpuCompatible { get; init; }
    public bool SupportedScenario { get; init; }
    /// <summary>Legacy-режим GPU ENGINE (gpuEngine.mode), узгоджений із Wave 1.</summary>
    public string LegacyMode { get; init; } = GpuModes.Cpu;
    public string EvaluatedAt { get; init; } = "";
}

/// <summary>Wave 1: requestedMode vs effectiveState окремо для кожного типу задачі.</summary>
public sealed record GpuTaskEffectiveState
{
    public string TaskType { get; init; } = GpuTaskTypes.Llm;
    public string RequestedMode { get; init; } = GpuExecutionModes.Basic;
    public string EffectiveState { get; init; } = GpuEffectiveStates.Cpu;
    public string Device { get; init; } = "CPU";
    public string Backend { get; init; } = GpuBackends.Cpu;
    public string ReasonCode { get; init; } = GpuWave1Codes.None;
    public string Reason { get; init; } = "";
    public string ModelId { get; init; } = "";
    public int GpuLayers { get; init; }
    public bool GpuActive { get; init; }
    public bool ContractOnly { get; init; }
    public string UpdatedAt { get; init; } = "";
}

/// <summary>Wave 1: один GPU у звіті /gpu devices (фактичні дані виявлення, API, звірки VRAM).</summary>
public sealed record GpuDeviceSummary
{
    public int Index { get; init; }
    public string Name { get; init; } = "";
    public string Vendor { get; init; } = "";
    public string Type { get; init; } = GpuDeviceTypes.Unknown;
    public string DriverVersion { get; init; } = "";
    public string PciId { get; init; } = "";
    /// <summary>Обсяг пам'яті, заявлений драйвером/ОС (байт); null — невідомо.</summary>
    public ulong? VramReportedBytes { get; init; }
    /// <summary>Підтверджений VRAM (крос-API звірка, найменше відоме значення); null — не підтверджено.</summary>
    public ulong? VramConfirmedBytes { get; init; }
    public string VramSource { get; init; } = GpuDetectionStatuses.Unknown;
    /// <summary>Використано резидентною пам'яттю NOMAD (оцінка повного сліду), байт.</summary>
    public ulong VramUsedByNomadBytes { get; init; }
    /// <summary>Оцінка вільного VRAM для NOMAD: підтверджений бюджет мінус зайняте NOMAD; null — невідомо.</summary>
    public ulong? VramFreeForNomadBytes { get; init; }
    public string Backend { get; init; } = "";
    public string ApiStatus { get; init; } = "";
    public string SupportStatus { get; init; } = "";
    public string Runtime { get; init; } = "";
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();
}

/// <summary>Wave 1: звіт /gpu devices — пристрої, backend/API, VRAM, сумісний GPU-runtime.</summary>
public sealed record GpuDevicesReport
{
    public string GeneratedAt { get; init; } = "";
    public string HardwareSummary { get; init; } = "";
    public string BackendSummary { get; init; } = "";
    public IReadOnlyList<GpuDeviceSummary> Devices { get; init; } = Array.Empty<GpuDeviceSummary>();
    public IReadOnlyList<string> RuntimeBackends { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();
}

/// <summary>Wave 1: бюджет пам'яті для резидентної моделі (повний слід, не розмір файлу).</summary>
public sealed record GpuMemoryBudgetInfo
{
    public string Device { get; init; } = "CPU";
    public ulong? TotalBytes { get; init; }
    public ulong ReserveBytes { get; init; }
    public ulong? BudgetBytes { get; init; }
    public ulong UsedByResidentsBytes { get; init; }
    public ulong? FreeForNewBytes { get; init; }
    public string Source { get; init; } = "";
    public double AvailableRamGb { get; init; }
    public double TotalRamGb { get; init; }
    public double ModelsFootprintGb { get; init; }
}

/// <summary>Wave 1: одна резидентна модель у GpuMemoryResidency (повний слід: weights + runtime/batch/KV overhead).</summary>
public sealed record GpuResidentModelInfo
{
    public string Key { get; init; } = "";
    public string TaskType { get; init; } = "";
    public string ModelId { get; init; } = "";
    public string ModelName { get; init; } = "";
    public string Device { get; init; } = "CPU";
    public string Backend { get; init; } = "CPU";
    public string Mode { get; init; } = "CPU";
    public int GpuLayers { get; init; }
    public int? TotalLayers { get; init; }
    public string State { get; init; } = GpuResidencyStates.Resident;
    /// <summary>true — є активна операція або активні запити (вивантаження заборонено).</summary>
    public bool Pinned { get; init; }
    public int ActiveOperations { get; init; }
    public int ActiveRequests { get; init; }
    public ulong WeightsBytes { get; init; }
    public ulong OverheadBytes { get; init; }
    public ulong TotalBytes { get; init; }
    public string FootprintFormula { get; init; } = "";
    public DateTimeOffset LoadedAt { get; init; }
    public DateTimeOffset LastUsedAt { get; init; }
    public string ReasonCode { get; init; } = GpuWave1Codes.None;
    public string LastUnloadResult { get; init; } = "";
}

/// <summary>Wave 1: знімок резидентної пам'яті (для /gpu memory, WEB, рішень про вивантаження).</summary>
public sealed record GpuResidencySnapshot
{
    public string GeneratedAt { get; init; } = "";
    public GpuMemoryBudgetInfo Budget { get; init; } = new();
    public IReadOnlyList<GpuResidentModelInfo> Models { get; init; } = Array.Empty<GpuResidentModelInfo>();
    public ulong PeakResidentBytes { get; init; }
    public double PeakRamMb { get; init; }
    public double PeakVramMb { get; init; }
    public int UnloadDeferredBusyCount { get; init; }
    public int UnloadCompletedCount { get; init; }
    public IReadOnlyList<string> RecentEvents { get; init; } = Array.Empty<string>();
}

/// <summary>Wave 1: облікована задача (активна або нещодавно завершена) у GpuWorkloadManager.</summary>
public sealed record GpuWorkloadInfo
{
    public string Id { get; init; } = "";
    public string TaskType { get; init; } = "";
    public string Operation { get; init; } = "";
    public string ModelId { get; init; } = "";
    public string Priority { get; init; } = GpuWorkloadPriorities.Background;
    public string State { get; init; } = GpuWorkloadStates.Running;
    public string RequestedMode { get; init; } = "";
    public string EffectiveState { get; init; } = GpuEffectiveStates.Cpu;
    public string Device { get; init; } = "CPU";
    public string Backend { get; init; } = GpuBackends.Cpu;
    public string SelectionSource { get; init; } = GpuSelectionSources.AutoDetect;
    public string ReasonCode { get; init; } = GpuWave1Codes.None;
    public string Reason { get; init; } = "";
    public DateTimeOffset StartedAt { get; init; }
    public long DurationMs { get; init; }
    public double PeakRamMb { get; init; }
    public double PeakVramMb { get; init; }
}

/// <summary>Wave 1: запис журналу рішень (обов'язкові поля ТЗ §4.1: taskType, selectionSource, requestedMode, effectiveState, device, reasonCode, тривалість, піковий слід RAM/VRAM).</summary>
public sealed record GpuDecisionRecord
{
    public string At { get; init; } = "";
    public string TaskType { get; init; } = "";
    public string Operation { get; init; } = "";
    public string ModelId { get; init; } = "";
    public string Priority { get; init; } = "";
    public string SelectionSource { get; init; } = "";
    public string RequestedMode { get; init; } = "";
    public string EffectiveState { get; init; } = "";
    public string Device { get; init; } = "CPU";
    public string Backend { get; init; } = GpuBackends.Cpu;
    public string ReasonCode { get; init; } = GpuWave1Codes.None;
    public string Reason { get; init; } = "";
    public string Status { get; init; } = GpuWorkloadStates.Completed;
    public long DurationMs { get; init; }
    public double PeakRamMb { get; init; }
    public double PeakVramMb { get; init; }
}

/// <summary>Wave 1: звіт /gpu workloads — активні задачі, останні рішення, стан за типами задач.</summary>
public sealed record GpuWorkloadsReport
{
    public string GeneratedAt { get; init; } = "";
    public GpuExecutionModeState ExecutionMode { get; init; } = new();
    public IReadOnlyList<GpuTaskEffectiveState> TaskStates { get; init; } = Array.Empty<GpuTaskEffectiveState>();
    public IReadOnlyList<GpuWorkloadInfo> Active { get; init; } = Array.Empty<GpuWorkloadInfo>();
    public IReadOnlyList<GpuDecisionRecord> RecentDecisions { get; init; } = Array.Empty<GpuDecisionRecord>();
    public IReadOnlyList<GpuOperationRegistryEntry> OperationRegistry { get; init; } = Array.Empty<GpuOperationRegistryEntry>();
    public int ActiveInteractive { get; init; }
    public int ActiveBackground { get; init; }
    public bool BackgroundGpuDeferred { get; init; }
}

/// <summary>Wave 1: запис реєстру сумісності операцій GpuWorkloadManager.</summary>
public sealed record GpuOperationRegistryEntry
{
    public string TaskType { get; init; } = "";
    public string Operation { get; init; } = "";
    public string Status { get; init; } = GpuOperationRegistryStatuses.ContractOnly;
    public string GpuHandler { get; init; } = "";
    public string CpuHandler { get; init; } = "";
    public string Note { get; init; } = "";
}

/// <summary>Wave 1: кандидат GPU Opportunity Detection (наявність GPU не є доказом прискорення).</summary>
public sealed record GpuOpportunityCandidate
{
    public string TaskType { get; init; } = "";
    public string Operation { get; init; } = "";
    public bool Available { get; init; }
    public bool ContractOnly { get; init; }
    public string RecommendedDevice { get; init; } = "CPU";
    public string Backend { get; init; } = GpuBackends.Cpu;
    public string ReasonCode { get; init; } = GpuWave1Codes.NoGpuOpportunity;
    public string Reason { get; init; } = "";
    public string ModelId { get; init; } = "";
    public ulong EstimatedFootprintBytes { get; init; }
    public ulong? BudgetBytes { get; init; }
    public int GpuLayers { get; init; }
    public string RuntimePath { get; init; } = "";
}

/// <summary>Wave 1: результат GPU Opportunity Detection (усередині AUTO).</summary>
public sealed record GpuOpportunityReport
{
    public string GeneratedAt { get; init; } = "";
    public string ExecutionMode { get; init; } = GpuExecutionModes.Auto;
    public bool InteractiveBusy { get; init; }
    public IReadOnlyList<GpuOpportunityCandidate> Candidates { get; init; } = Array.Empty<GpuOpportunityCandidate>();
    public bool HasOpportunity => Candidates.Any(c => c.Available);
}

/// <summary>Wave 1: результат явної зміни режиму BASIC/AUTO/MANUAL (команда /gpu mode basic|auto|manual, WEB).</summary>
public sealed record GpuExecutionModeChangeResult
{
    public bool Ok { get; init; }
    public string PreviousMode { get; init; } = "";
    public string Mode { get; init; } = "";
    public string SelectionSource { get; init; } = GpuSelectionSources.UserSelected;
    public bool Persisted { get; init; }
    public string? PersistPath { get; init; }
    public string? PersistError { get; init; }
    public GpuExecutionModeState? State { get; init; }
    public string Error { get; init; } = "";
}

/// <summary>Wave 1: повний стан для WEB/API (/api/gpu/status) — єдиний контракт CLI та WEB.</summary>
public sealed record GpuWave1Status
{
    public string GeneratedAt { get; init; } = "";
    public GpuExecutionModeState ExecutionMode { get; init; } = new();
    public GpuEngineStatus Engine { get; init; } = new();
    public IReadOnlyList<GpuTaskEffectiveState> TaskStates { get; init; } = Array.Empty<GpuTaskEffectiveState>();
    public GpuDevicesReport Devices { get; init; } = new();
    public GpuResidencySnapshot Memory { get; init; } = new();
    public GpuWorkloadsReport Workloads { get; init; } = new();
    public GpuOpportunityReport Opportunities { get; init; } = new();
    public GpuPairedComparisonReport? Paired { get; init; }
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();
}
