using System.Globalization;
using Nomad.Ai;

namespace Nomad.Chat.Gpu;

/// <summary>Wave 1: вхідні дані GPU Opportunity Detection (усередині AUTO).</summary>
public sealed record GpuOpportunityInput
{
    public bool Enabled { get; init; }
    public bool AllowExperimental { get; init; }
    public string PreferredBackend { get; init; } = GpuBackends.Auto;
    public string PreferredDevice { get; init; } = "AUTO";
    public GpuHardwareReport? Hardware { get; init; }
    public GpuBackendDiscoveryReport? Backends { get; init; }
    public IReadOnlyDictionary<string, GpuLlmRuntimeMatch> RuntimeMatches { get; init; } =
        new Dictionary<string, GpuLlmRuntimeMatch>(StringComparer.OrdinalIgnoreCase);
    public EmbeddingState? Embedding { get; init; }
    /// <summary>Активний інтерактивний діалог: фонову GPU-задачу відкладено (пріоритет інтерактивного чату).</summary>
    public bool InteractiveBusy { get; init; }
    public string ExecutionMode { get; init; } = GpuExecutionModes.Auto;
}

/// <summary>
/// Wave 1: GPU Opportunity Detection — окремий механізм усередині AUTO, який шукає корисну роботу для GPU
/// навіть тоді, коли основна LLM залишається на CPU (напр., embeddings/індексація). Наявність GPU не є доказом
/// прискорення: кандидат доступний лише за наявності сумісного GPU backend (API AVAILABLE), сумісного GPU-runtime
/// llama.cpp, моделі та бюджету пам'яті на повний слід (weights + runtime/batch/KV overhead). Vector/Image/Audio —
/// лише контрактні кандидати без імітації готовності. Обчислень не виконує, процесів не запускає.
/// </summary>
public static class GpuOpportunityDetector
{
    public static GpuOpportunityReport Detect(GpuOpportunityInput input, Func<DateTimeOffset> clock)
    {
        ArgumentNullException.ThrowIfNull(input);
        var now = clock().ToString("O", CultureInfo.InvariantCulture);
        var candidates = new List<GpuOpportunityCandidate>
        {
            EvaluateEmbeddings(input),
            Contract(GpuTaskTypes.Vector, GpuOperations.VectorSearch, "векторний пошук (cosine/dot, RRF) — керований код NOMAD на CPU"),
            Contract(GpuTaskTypes.Image, GpuOperations.ImageProcessing, "обробка зображень — медіа-рушії не підключено (NOT_IMPLEMENTED)"),
            Contract(GpuTaskTypes.Image, GpuOperations.Ocr, "OCR — медіа-рушії не підключено (NOT_IMPLEMENTED)"),
            Contract(GpuTaskTypes.Audio, GpuOperations.AudioProcessing, "обробка аудіо — медіа-рушії не підключено (NOT_IMPLEMENTED)"),
            Contract(GpuTaskTypes.Audio, GpuOperations.Asr, "ASR — медіа-рушії не підключено (NOT_IMPLEMENTED)")
        };
        return new GpuOpportunityReport
        {
            GeneratedAt = now,
            ExecutionMode = input.ExecutionMode,
            InteractiveBusy = input.InteractiveBusy,
            Candidates = candidates
        };
    }

    private static GpuOpportunityCandidate Contract(string taskType, string operation, string note) => new()
    {
        TaskType = taskType, Operation = operation, Available = false, ContractOnly = true,
        RecommendedDevice = "CPU", Backend = GpuBackends.Cpu,
        ReasonCode = GpuWave1Codes.OpportunityContractOnly,
        Reason = "контракт розширення без імітації готовності: " + note + "; GPU-обробник не реалізовано."
    };

    private static GpuOpportunityCandidate Embeddings(GpuOpportunityInput input, string code, string reason,
        GpuBackendDiscoveryReport? backends = null, EmbeddingGpuLaunchPlan? plan = null) => new()
    {
        TaskType = GpuTaskTypes.Embeddings, Operation = GpuOperations.Embeddings,
        Available = false, ContractOnly = false, RecommendedDevice = "CPU", Backend = GpuBackends.Cpu,
        ReasonCode = code, Reason = reason,
        ModelId = input.Embedding?.Model?.Id ?? "",
        GpuLayers = plan?.GpuLayers ?? 0, RuntimePath = plan?.RuntimePath ?? ""
    };

    private static GpuOpportunityCandidate EvaluateEmbeddings(GpuOpportunityInput input)
    {
        if (!input.Enabled)
            return Embeddings(input, GpuWave1Codes.NoGpuOpportunity, "GPU ENGINE вимкнено (gpuEngine.enabled=false) — GPU Opportunity Detection не активний.");
        if (input.Hardware is null || input.Hardware.Devices.Count == 0)
            return Embeddings(input, GpuWave1Codes.AutoDetectNoGpu, "GPU не виявлено — корисної GPU-роботи немає.");
        if (input.Backends is null || input.Backends.Backends.Count == 0)
            return Embeddings(input, GpuWave1Codes.NoGpuOpportunity, "перевірка backend не виконувалася — наявність GPU не є доказом прискорення.");
        if (input.InteractiveBusy)
            return Embeddings(input, GpuWave1Codes.InteractivePriority, "активний інтерактивний діалог має пріоритет — фонову GPU-задачу відкладено (CPU/черга).");

        var emb = input.Embedding;
        if (emb?.Model is null)
            return Embeddings(input, GpuWave1Codes.NoGpuOpportunity, "embedding-модель не визначена — GPU-роботи для embeddings немає.");

        var request = BuildEmbeddingRequest(input, emb);
        var policy = new GpuExecutionPolicy
        {
            Enabled = input.Enabled,
            ConfiguredMode = GpuModes.CpuGpu,
            SessionMode = null,
            PreferredBackend = input.PreferredBackend,
            PreferredDevice = input.PreferredDevice,
            CpuFallback = true,
            AllowExperimental = input.AllowExperimental,
            GpuLayers = "AUTO",
            KvCacheType = "AUTO"
        };
        EmbeddingGpuLaunchPlan plan;
        try
        {
            plan = GpuEmbeddingPlanner.Plan(request, policy, input.Backends, input.RuntimeMatches, () => DateTimeOffset.Now);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Embeddings(input, GpuWave1Codes.NoGpuOpportunity, $"помилка оцінки GPU-шляху embeddings: {ex.GetType().Name}.");
        }

        if (!plan.Runnable || plan.FallbackUsed || plan.GpuLayers <= 0 || string.IsNullOrWhiteSpace(plan.RuntimePath))
        {
            var detail = plan.FallbackUsed
                ? $"{plan.FallbackReasonCode}: {plan.FallbackReason}"
                : plan.Runnable ? "GPU-шари не виділено." : $"{plan.FallbackReasonCode}: {plan.FallbackReason}";
            return Embeddings(input, GpuWave1Codes.NoGpuOpportunity, "GPU-шлях embeddings недоступний — " + detail, input.Backends, plan);
        }

        ulong estimated = 0, budget = 0;
        if (plan.LaunchParameters.TryGetValue("estimatedGpuMemoryBytes", out var estText) &&
            ulong.TryParse(estText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var est)) estimated = est;
        if (plan.LaunchParameters.TryGetValue("gpuMemoryBudgetBytes", out var budgetText) &&
            ulong.TryParse(budgetText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bud)) budget = bud;

        return new GpuOpportunityCandidate
        {
            TaskType = GpuTaskTypes.Embeddings, Operation = GpuOperations.Embeddings,
            Available = true, ContractOnly = false,
            RecommendedDevice = plan.Device, Backend = plan.Backend,
            ReasonCode = GpuWave1Codes.OpportunityEmbeddings,
            Reason = $"виявлено корисну GPU-роботу для embeddings (основна LLM може залишатися на CPU): backend {plan.Backend}, " +
                     $"пристрій {plan.Device}, gpuLayers {plan.GpuLayers}" + (plan.TotalLayers is int t ? $"/{t}" : "") +
                     $", повний слід {Mb(estimated)}, бюджет {Mb(budget)}.",
            ModelId = emb.Model.Id, EstimatedFootprintBytes = estimated,
            BudgetBytes = budget > 0 ? budget : null, GpuLayers = plan.GpuLayers, RuntimePath = plan.RuntimePath ?? ""
        };
    }

    private static EmbeddingGpuOffloadRequest BuildEmbeddingRequest(GpuOpportunityInput input, EmbeddingState state)
    {
        var model = state.Model!;
        var ctx = model.ContextLength is int trained && trained > 0 ? Math.Min(trained, 2048) : 512;
        return new EmbeddingGpuOffloadRequest
        {
            Operation = GpuOperations.Embeddings,
            Purpose = "opportunity",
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
            RuntimePath = state.Runtime?.Path,
            RequestedMode = GpuModes.CpuGpu
        };
    }

    private static string Mb(ulong bytes) => (bytes / 1048576.0).ToString("0.#", CultureInfo.InvariantCulture) + " МБ";
}
