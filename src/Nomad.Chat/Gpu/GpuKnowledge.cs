using Nomad.Ai;

namespace Nomad.Chat.Gpu;

/// <summary>Статуси операцій GPU-08 (Knowledge &amp; Vector Computing) у звіті /gpu knowledge.</summary>
public static class GpuKnowledgeStatuses
{
    /// <summary>GPU-шлях готовий: план обрав GPU offload без fallback (gpuLayers &gt; 0).</summary>
    public const string GpuReady = "GPU_READY";
    /// <summary>Виконання на CPU (режим CPU або GPU-обробник відсутній); GPU не залучено.</summary>
    public const string Cpu = "CPU";
    /// <summary>GPU-шлях запитано, але він недоступний — фактично CPU (fallback із кодом причини).</summary>
    public const string CpuFallback = "CPU_FALLBACK";
    /// <summary>Джерело/модель не налаштовані — план неможливо побудувати.</summary>
    public const string NotConfigured = "NOT_CONFIGURED";
}

/// <summary>Одна операція Knowledge &amp; Vector Computing: CPU-шлях, GPU-шлях, план і фактичний режим (без вигадок).</summary>
public sealed record GpuKnowledgeOperation
{
    public string Operation { get; init; } = "";
    public string Title { get; init; } = "";
    public string CpuPath { get; init; } = "";
    public string GpuPath { get; init; } = "";
    public string PlannedMode { get; init; } = GpuModes.Cpu;
    public string PlannedBackend { get; init; } = GpuBackends.Cpu;
    public string PlannedDevice { get; init; } = "CPU";
    public int GpuLayers { get; init; }
    public string FallbackReasonCode { get; init; } = EmbeddingGpuFallbackCodes.None;
    public string FallbackReason { get; init; } = "";
    public string ActualMode { get; init; } = GpuModes.Cpu;
    public string ActualBackend { get; init; } = GpuBackends.Cpu;
    /// <summary>true лише якщо план реально обрав GPU offload (Runnable, gpuLayers &gt; 0, без fallback).</summary>
    public bool GpuAccelerationAvailable { get; init; }
    public string Status { get; init; } = GpuKnowledgeStatuses.Cpu;
}

/// <summary>Звіт GPU-08: стан GPU-прискорення embeddings, індексації бази знань, векторного пошуку й порівняння векторів.</summary>
public sealed record GpuKnowledgeReport
{
    public string GeneratedAt { get; init; } = "";
    public string HardwareSummary { get; init; } = "";
    public bool BackendsChecked { get; init; }
    public string BackendSummary { get; init; } = "";
    public IReadOnlyList<string> RuntimeBackends { get; init; } = Array.Empty<string>();
    public bool EmbeddingOffloadReady { get; init; }
    /// <summary>Стан EMBEDDING ENGINE (рядок статусу провайдера) або "NOT CONFIGURED", якщо стан недоступний.</summary>
    public string EmbeddingStatus { get; init; } = "";
    public string EmbeddingModel { get; init; } = "";
    public string EmbeddingActualMode { get; init; } = GpuModes.Cpu;
    public string EmbeddingActualBackend { get; init; } = GpuBackends.Cpu;
    public AiGpuLaunchInfo EmbeddingGpu { get; init; } = new();
    /// <summary>План запуску embedding-рушія для поточної моделі (null — модель не визначена).</summary>
    public EmbeddingGpuLaunchPlan? EmbeddingPlan { get; init; }
    /// <summary>План виконання операції VECTOR_SEARCH через єдиний інтерфейс GPU ENGINE (GPU-03).</summary>
    public GpuExecutionPlan VectorPlan { get; init; } = new();
    public IReadOnlyList<GpuKnowledgeOperation> Operations { get; init; } = Array.Empty<GpuKnowledgeOperation>();
    public string Summary { get; init; } = "";
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();
}

/// <summary>
/// GPU-08: чистий планувальник запуску embedding-рушія llama.cpp з GPU offload. Використовує ту саму модель
/// рішень, що й GPU-04 (режими CPU/CPU-GPU/GPU/AUTO, вибір GPU backend за перевіркою API і наявністю сумісного
/// GPU-runtime llama.cpp, контроль пам'яті, gpuLayers, KV-cache, fallback на CPU). Не запускає процесів
/// і не змінює конфігурацію; за відсутності GPU-шляху повертає CPU-план із кодом причини.
/// </summary>
public static class GpuEmbeddingPlanner
{
    public static EmbeddingGpuLaunchPlan Plan(EmbeddingGpuOffloadRequest request, GpuExecutionPolicy policy,
        GpuBackendDiscoveryReport? backends, IReadOnlyDictionary<string, GpuLlmRuntimeMatch> runtimeMatches,
        Func<DateTimeOffset> clock)
    {
        request ??= new EmbeddingGpuOffloadRequest();
        var op = string.IsNullOrWhiteSpace(request.Operation) ? GpuOperations.Embeddings : request.Operation.Trim().ToUpperInvariant();
        var llmRequest = new LlmGpuOffloadRequest
        {
            Operation = op,
            ModelId = request.ModelId ?? "",
            ModelName = request.ModelName ?? "",
            ModelPath = request.ModelPath ?? "",
            ModelFormat = string.IsNullOrWhiteSpace(request.ModelFormat) ? "GGUF" : request.ModelFormat,
            Quantization = string.IsNullOrWhiteSpace(request.Quantization) ? "UNKNOWN" : request.Quantization,
            Architecture = string.IsNullOrWhiteSpace(request.Architecture) ? "UNKNOWN" : request.Architecture,
            LayerCount = request.LayerCount,
            EmbeddingLength = request.EmbeddingLength,
            ContextSize = request.ContextSize,
            ModelSizeBytes = request.ModelSizeBytes,
            AvailableRamBytes = request.AvailableRamBytes,
            RuntimePath = request.RuntimePath,
            RequestedMode = request.RequestedMode,
            GpuLayers = request.GpuLayers,
            KvCacheType = request.KvCacheType,
            ForceCpu = request.ForceCpu,
            FailureReason = request.FailureReason
        };
        var plan = GpuLlmOffloadPlanner.Plan(llmRequest, policy, backends, runtimeMatches, clock);
        var diagnostics = new List<string>
        {
            $"GPU-08: embedding-рушій llama.cpp --embedding; операція {op}; призначення {request.Purpose ?? "embeddings"}."
        };
        diagnostics.AddRange(plan.Diagnostics);
        if (string.Equals(plan.RequestedMode, GpuModes.Auto, StringComparison.OrdinalIgnoreCase) && plan.GpuLayers == 0)
            diagnostics.Add("GPU-08: benchmark-профіль для embedding-моделі не вимірюється (GPU-05 — лише LLM), тому AUTO обирає CPU; " +
                            "для GPU offload embeddings оберіть режим CPU-GPU або GPU.");
        return new EmbeddingGpuLaunchPlan
        {
            Runnable = plan.Runnable,
            Mode = plan.Mode,
            RequestedMode = plan.RequestedMode,
            Backend = plan.Backend,
            Device = plan.Device,
            DeviceArgument = plan.DeviceArgument,
            GpuLayers = plan.GpuLayers,
            GpuLayersSetting = plan.GpuLayersSetting,
            TotalLayers = plan.TotalLayers,
            KvCacheType = plan.KvCacheType,
            RuntimePath = plan.RuntimePath,
            AccelerationStatus = plan.AccelerationStatus,
            FallbackUsed = plan.FallbackUsed,
            FallbackReasonCode = plan.FallbackReasonCode,
            FallbackReason = plan.FallbackReason,
            Error = plan.Error,
            LaunchParameters = plan.LaunchParameters,
            Diagnostics = diagnostics,
            CreatedAt = plan.CreatedAt
        };
    }
}
