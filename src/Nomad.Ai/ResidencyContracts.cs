namespace Nomad.Ai;

/// <summary>
/// Wave 1: типи задач для обліку резидентності GPU/RAM (Nomad.Ai не залежить від Nomad.Chat).
/// </summary>
public static class GpuResidencyTaskTypes
{
    public const string Llm = "LLM";
    public const string Embeddings = "EMBEDDINGS";
}

/// <summary>Wave 1: запит на допуск моделі до пам'яті (VRAM/RAM) перед запуском runtime.</summary>
public sealed record GpuResidencyRequest
{
    public string TaskType { get; init; } = GpuResidencyTaskTypes.Llm;
    public string ModelId { get; init; } = "";
    public string ModelName { get; init; } = "";
    /// <summary>Пристрій виконання: "CPU" або назва GPU з плану запуску.</summary>
    public string Device { get; init; } = "CPU";
    public string Backend { get; init; } = "CPU";
    /// <summary>Фактичний режим плану: CPU / CPU-GPU / GPU.</summary>
    public string Mode { get; init; } = "CPU";
    public int GpuLayers { get; init; }
    public int? TotalLayers { get; init; }
    /// <summary>Розмір ваг моделі на диску (байт) — лише складова повного сліду, не бюджет.</summary>
    public ulong WeightsBytes { get; init; }
    /// <summary>Оцінка runtime/batch/KV-накладних витрат (байт).</summary>
    public ulong OverheadBytes { get; init; }
    /// <summary>Повний очікуваний слід моделі в пам'яті: weights + runtime/batch/KV overhead (байт).</summary>
    public ulong TotalBytes { get; init; }
    public string Reason { get; init; } = "";
}

/// <summary>Wave 1: рішення GpuMemoryResidency щодо допуску моделі (з переліком вивантажених/зайнятих ключів).</summary>
public sealed record GpuResidencyAdmission
{
    public bool Allowed { get; init; } = true;
    public string ReasonCode { get; init; } = "NONE";
    public string Reason { get; init; } = "";
    public IReadOnlyList<string> EvictedKeys { get; init; } = Array.Empty<string>();
    /// <summary>Зайняті моделі, які не вивантажувалися (активні операції/запити) — їхні ресурси не звільнялися.</summary>
    public IReadOnlyList<string> BusyKeys { get; init; } = Array.Empty<string>();
}

/// <summary>Wave 1: результат спроби безпечного вивантаження резидентної моделі.</summary>
public sealed record GpuResidencyUnloadResult
{
    public bool Unloaded { get; init; }
    /// <summary>true — модель зайнята (є активні операції/запити); вивантаження відкладено, ресурси не звільнялися.</summary>
    public bool Deferred { get; init; }
    public string ReasonCode { get; init; } = "NONE";
    public string Reason { get; init; } = "";
    public string Key { get; init; } = "";
}

/// <summary>
/// Wave 1: контракт координатора резидентної пам'яті між LLM/EMBEDDING ENGINE (Nomad.Ai) і GPU ENGINE (Nomad.Chat).
/// Реалізація зобов'язана не звільняти ресурси моделі, поки вона виконує операцію або має активні запити.
/// </summary>
public interface IGpuResidencyCoordinator
{
    /// <summary>Перевірка бюджету перед запуском; може безпечно вивантажити простоюючі моделі (не зайняті).</summary>
    GpuResidencyAdmission Admit(GpuResidencyRequest request);

    /// <summary>Реєстрація резидентної моделі після успішного запуску runtime; повертає ключ моделі.</summary>
    string Register(GpuResidencyRequest request);

    /// <summary>Повідомлення про фактичне завершення runtime (зупинка користувачем, збій, fallback).</summary>
    void MarkUnloaded(string key, string reason);

    /// <summary>
    /// Позначає активний запит/операцію над резидентною моделлю (pin). Поки lease не звільнено,
    /// модель не може бути вивантажена. null — модель невідома координатору.
    /// </summary>
    IDisposable? BeginRequest(string key, string operation);

    /// <summary>Запит на безпечне вивантаження: виконується лише за відсутності активних операцій/запитів.</summary>
    GpuResidencyUnloadResult RequestUnload(string key, string reason);

    /// <summary>Спроба вивантажити всі простоюючі моделі (тиск пам'яті); зайняті не чіпаються.</summary>
    int ReleaseIdle(string reason);
}

/// <summary>
/// Wave 1: оцінка ПОВНОГО сліду моделі для GpuMemoryResidency: weights + runtime/batch/KV overhead
/// (не розмір файлу на диску). Для GPU-плану використовується estimatedGpuMemoryBytes планувальника
/// (ваги + KV-cache + службові буфери); для CPU — ваги + ~15% + 128 МБ буферів.
/// </summary>
public static class GpuResidencyFootprint
{
    public const ulong Mib = 1024UL * 1024UL;

    public static GpuResidencyRequest ForLlm(string modelId, string modelName, string device, string backend, string mode,
        int gpuLayers, int? totalLayers, long modelSizeBytes, ulong? estimatedGpuMemoryBytes, string reason = "") =>
        Build(GpuResidencyTaskTypes.Llm, modelId, modelName, device, backend, mode, gpuLayers, totalLayers, modelSizeBytes, estimatedGpuMemoryBytes, reason);

    public static GpuResidencyRequest ForEmbeddings(string modelId, string modelName, string device, string backend, string mode,
        int gpuLayers, int? totalLayers, long modelSizeBytes, ulong? estimatedGpuMemoryBytes, string reason = "") =>
        Build(GpuResidencyTaskTypes.Embeddings, modelId, modelName, device, backend, mode, gpuLayers, totalLayers, modelSizeBytes, estimatedGpuMemoryBytes, reason);

    private static GpuResidencyRequest Build(string taskType, string modelId, string modelName, string device, string backend,
        string mode, int gpuLayers, int? totalLayers, long modelSizeBytes, ulong? estimatedTotal, string reason)
    {
        var weights = modelSizeBytes > 0 ? (ulong)modelSizeBytes : 0;
        ulong total, overhead;
        if (estimatedTotal is ulong est && est > 0)
        {
            total = est;
            overhead = est > weights ? est - weights : 0;
        }
        else if (gpuLayers > 0)
        {
            overhead = 64UL * Mib + weights / 10;
            total = weights + overhead;
        }
        else
        {
            total = weights > 0 ? (ulong)Math.Ceiling(weights * 1.15) + 128UL * Mib : 0;
            overhead = total > weights ? total - weights : 0;
        }
        return new GpuResidencyRequest
        {
            TaskType = taskType, ModelId = modelId ?? "", ModelName = modelName ?? "",
            Device = string.IsNullOrWhiteSpace(device) ? "CPU" : device, Backend = string.IsNullOrWhiteSpace(backend) ? "CPU" : backend,
            Mode = string.IsNullOrWhiteSpace(mode) ? "CPU" : mode, GpuLayers = gpuLayers, TotalLayers = totalLayers,
            WeightsBytes = weights, OverheadBytes = overhead, TotalBytes = total, Reason = reason
        };
    }

    public static ulong? ParseUlong(IReadOnlyDictionary<string, string>? parameters, string key)
    {
        if (parameters is null || !parameters.TryGetValue(key, out var text)) return null;
        return ulong.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : null;
    }
}
