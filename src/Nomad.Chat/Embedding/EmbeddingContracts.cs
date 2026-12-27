using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Nomad.Ai;
using Nomad.Core;

namespace Nomad.Chat;

public static class EmbeddingIndexStates
{
    public const string Empty = "EMPTY";
    public const string Ready = "READY";
    public const string Indexing = "INDEXING";
    public const string Incompatible = "INCOMPATIBLE";
    public const string Error = "ERROR";
}

public static class EmbeddingJobStates
{
    public const string Idle = "IDLE";
    public const string Running = "RUNNING";
    public const string Stopping = "STOPPING";
    public const string Stopped = "STOPPED";
    public const string Completed = "COMPLETED";
    public const string Failed = "FAILED";
}

public static class EmbeddingSourceKinds
{
    public const string Knowledge = "kb";
    public const string Memory = "memory";
}

/// <summary>Опис конфігурації, з якою сумісний векторний індекс (EMBEDDING-01 §11).</summary>
public sealed record EmbeddingIndexDescriptor(
    string EngineVersion,
    string ProviderId,
    string ModelId,
    string ModelName,
    string ModelVersion,
    string ModelFile,
    long ModelSizeBytes,
    string RuntimeVersion,
    string Pooling,
    string Normalization,
    string PromptVersion,
    string QueryTemplate,
    string DocumentTemplate,
    string SourceChunking,
    int ChunkChars,
    int ChunkOverlap,
    int MaxChunksPerSource,
    int? Dimension)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    [System.Text.Json.Serialization.JsonIgnore]
    public string StaticKey => Hash(this with { Dimension = null });
    [System.Text.Json.Serialization.JsonIgnore]
    public string FullKey => Hash(this);

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static EmbeddingIndexDescriptor? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<EmbeddingIndexDescriptor>(json, Json); }
        catch (JsonException) { return null; }
    }

    private static string Hash(EmbeddingIndexDescriptor d)
    {
        var json = JsonSerializer.Serialize(d, Json);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)))[..24].ToLowerInvariant();
    }

    /// <summary>Людиночитні відмінності між збереженим і поточним описом (для повідомлення про несумісність).</summary>
    public static List<string> Diff(EmbeddingIndexDescriptor stored, EmbeddingIndexDescriptor current)
    {
        var diffs = new List<string>();
        void Check(string name, string a, string b) { if (!string.Equals(a, b, StringComparison.Ordinal)) diffs.Add($"{name}: «{a}» → «{b}»"); }
        Check("модель", stored.ModelName, current.ModelName);
        Check("версія моделі", stored.ModelVersion, current.ModelVersion);
        Check("файл моделі", stored.ModelFile, current.ModelFile);
        if (stored.ModelSizeBytes != current.ModelSizeBytes) diffs.Add($"розмір файлу моделі: {stored.ModelSizeBytes} → {current.ModelSizeBytes}");
        Check("версія рушія", stored.RuntimeVersion, current.RuntimeVersion);
        Check("pooling", stored.Pooling, current.Pooling);
        Check("нормалізація", stored.Normalization, current.Normalization);
        Check("шаблон запиту", stored.QueryTemplate, current.QueryTemplate);
        Check("шаблон документа", stored.DocumentTemplate, current.DocumentTemplate);
        Check("версія інструкцій", stored.PromptVersion, current.PromptVersion);
        Check("обробка тексту", stored.SourceChunking, current.SourceChunking);
        if (stored.ChunkChars != current.ChunkChars) diffs.Add($"розмір фрагмента: {stored.ChunkChars} → {current.ChunkChars}");
        if (stored.ChunkOverlap != current.ChunkOverlap) diffs.Add($"перекриття: {stored.ChunkOverlap} → {current.ChunkOverlap}");
        if (stored.MaxChunksPerSource != current.MaxChunksPerSource) diffs.Add($"максимум фрагментів: {stored.MaxChunksPerSource} → {current.MaxChunksPerSource}");
        if (stored.Dimension != current.Dimension) diffs.Add($"розмірність вектора: {stored.Dimension?.ToString() ?? "н/д"} → {current.Dimension?.ToString() ?? "н/д"}");
        Check("версія рушія embeddings", stored.EngineVersion, current.EngineVersion);
        return diffs;
    }
}

public sealed class EmbeddingErrorInfo
{
    public string Code { get; init; } = "";
    public string Message { get; init; } = "";
    public string At { get; init; } = "";
}

/// <summary>Стан векторного індексу: сумісність, кількості, поточна/остання операція індексації.</summary>
public sealed class EmbeddingIndexState
{
    public string State { get; init; } = EmbeddingIndexStates.Empty;
    public bool Compatible { get; init; } = true;
    public string IncompatibleReason { get; init; } = "";
    public int IndexedDocuments { get; init; }
    public int IndexedFragments { get; init; }
    public int IndexedMemoryRecords { get; init; }
    public int IndexedMemoryFragments { get; init; }
    public int TotalDocuments { get; init; }
    public int TotalEligibleMemory { get; init; }
    public int PendingSources { get; init; }
    public string JobState { get; init; } = EmbeddingJobStates.Idle;
    public string JobKind { get; init; } = "NONE";
    public int JobTotal { get; init; }
    public int JobProcessed { get; init; }
    public string CurrentSource { get; init; } = "";
    public int Queued { get; init; }
    public string? LastIndexedAt { get; init; }
    public string? LastError { get; init; }
    public string? ActiveConfigKey { get; init; }
    public string? ActiveGeneration { get; init; }
    public string? ActiveDescriptorJson { get; init; }
    public int? ActiveDimension { get; init; }
    public string JobStartedAt { get; init; } = "";
    public string JobFinishedAt { get; init; } = "";
}

/// <summary>Повний стан NOMAD EMBEDDING ENGINE для WEB, CLI та API (спільне джерело правди).</summary>
public sealed class EmbeddingState
{
    public string Status { get; init; } = EmbeddingStatuses.NotConfigured;
    public string Detail { get; init; } = "";
    public string ModuleStatus { get; init; } = "NOT CONFIGURED";
    public string ModuleDetail { get; init; } = "";
    public bool Enabled { get; init; } = true;
    public bool ProviderConfigured { get; init; }
    public string ProviderId { get; init; } = "none";
    /// <summary>Налаштований режим пошуку (AUTO|FTS_ONLY|SEMANTIC_ONLY|HYBRID).</summary>
    public string Mode { get; init; } = EmbeddingModes.Auto;
    /// <summary>Фактичний режим, який буде застосовано зараз (AUTO/HYBRID → HYBRID або FTS_ONLY).</summary>
    public string EffectiveMode { get; init; } = EmbeddingModes.FtsOnly;
    public IReadOnlyList<string> Modes { get; init; } = EmbeddingModes.All;
    public EmbeddingModelInfo? Model { get; init; }
    public AiRuntimeInfo Runtime { get; init; } = new();
    public IReadOnlyList<string> ModelDirectories { get; init; } = Array.Empty<string>();
    public EmbeddingIndexState Index { get; init; } = new();
    public EmbeddingErrorInfo? LastError { get; init; }
    public EmbeddingResourceInfo Resources { get; init; } = new();
    public string Notice { get; init; } = "";
    /// <summary>GPU-08: фактичний режим запуску embedding-рушія (CPU-only або GPU offload) і причина fallback.</summary>
    public AiGpuLaunchInfo Gpu { get; init; } = new();
}

public sealed class EmbeddingResourceInfo
{
    public string EffectiveProfile { get; init; } = "";
    public int CpuLimitPercent { get; init; }
    public int RamReservePercent { get; init; }
    public double TotalRamGb { get; init; }
    public double AvailableRamGb { get; init; }
    /// <summary>Загальний, зайнятий і вільний обсяг RAM (ГБ).</summary>
    public double UsedRamGb { get; init; }
    /// <summary>Фактичне поточне навантаження CPU всієї системи, % (не ліміт).</summary>
    public double CpuLoadPercent { get; init; }
    public bool RamReserveOk { get; init; }
    public int LogicalCores { get; init; }
    public int Threads { get; init; }
    public int BatchSize { get; init; }
    public int MaxQueueSize { get; init; }
}

/// <summary>Інформація про активну модель та сумісність індексу (для /embedding model і /api/embedding/model).</summary>
public sealed class EmbeddingModelResponse
{
    public bool Configured { get; init; }
    public string Status { get; init; } = EmbeddingStatuses.NotConfigured;
    public string ProviderId { get; init; } = "none";
    public AiRuntimeInfo Runtime { get; init; } = new();
    public EmbeddingModelInfo? Model { get; init; }
    public int? Dimension { get; init; }
    public string Normalization { get; init; } = LocalEmbeddingProvider.Normalization;
    public string Pooling { get; init; } = LocalEmbeddingProvider.Pooling;
    public string QueryTemplate { get; init; } = LocalEmbeddingProvider.QueryTemplate;
    public string DocumentTemplate { get; init; } = LocalEmbeddingProvider.DocumentTemplate;
    public string PromptVersion { get; init; } = LocalEmbeddingProvider.PromptVersion;
    public string? ActiveConfigKey { get; init; }
    public EmbeddingIndexDescriptor? ActiveIndex { get; init; }
}

public sealed class EmbeddingTextResult
{
    public string Kind { get; init; } = "query";
    public int Dimension { get; init; }
    public string Normalization { get; init; } = "L2";
    public string ModelName { get; init; } = "";
    public string ModelVersion { get; init; } = "UNKNOWN";
    public IReadOnlyList<float>? Vector { get; init; }
    public double? Norm { get; init; }
}

public sealed class EmbeddingSearchRequest
{
    public string Query { get; init; } = "";
    public int Limit { get; init; } = 5;
    /// <summary>Явний режим пошуку (FTS_ONLY|SEMANTIC_ONLY|HYBRID|AUTO); null = поточний налаштований режим.</summary>
    public string? Mode { get; init; }
    public bool IncludeMemory { get; init; } = true;
    public bool IncludeKnowledge { get; init; } = true;
    public string? Origin { get; init; }
    public string? SourceType { get; init; }
    public string Language { get; init; } = "uk";
}

public sealed class EmbeddingSearchHit
{
    /// <summary>kb | memory</summary>
    public string SourceKind { get; init; } = EmbeddingSourceKinds.Knowledge;
    public string SourceId { get; init; } = "";
    public string DocumentId { get; init; } = "";
    public string? MemoryId { get; init; }
    public int ChunkIndex { get; init; }
    public string? Heading { get; init; }
    public string Title { get; init; } = "";
    /// <summary>Тип документа (builtin/txt/md/pdf/docx/rtf/text) або категорія запису пам'яті.</summary>
    public string SourceType { get; init; } = "";
    /// <summary>Походження джерела (SYSTEM/USER/UNVERIFIED) або MEMORY для записів пам'яті. Довіра не змінюється пошуком.</summary>
    public string Origin { get; init; } = "";
    public string? Language { get; init; }
    public string ImportedAt { get; init; } = "";
    public string SourceName { get; init; } = "";
    public string Snippet { get; init; } = "";
    /// <summary>Підсумкова оцінка (для FTS_ONLY/SEMANTIC_ONLY — власна оцінка каналу, для HYBRID — RRF).</summary>
    public double Score { get; init; }
    public double? FtsScore { get; init; }
    public double? SemanticScore { get; init; }
    /// <summary>Який пошук знайшов результат: fts | semantic | hybrid (обидва канали).</summary>
    public string SearchType { get; init; } = "fts";
}

public sealed class EmbeddingSearchResponse
{
    public string Query { get; init; } = "";
    public string Mode { get; init; } = EmbeddingModes.Auto;
    public string EffectiveMode { get; init; } = EmbeddingModes.FtsOnly;
    public int Count { get; init; }
    public IReadOnlyList<EmbeddingSearchHit> Results { get; init; } = Array.Empty<EmbeddingSearchHit>();
    public string Notice { get; init; } = "";
    public string MessageLanguage { get; init; } = "uk";
}

public sealed record EmbeddingFusionOptions(int RrfK, double FtsWeight, double SemanticWeight);

/// <summary>Події зміни джерел для інкрементальної індексації (викликаються KB та Memory, ніколи не кидають винятків).</summary>
public interface IEmbeddingEvents
{
    void KnowledgeDocumentChanged(string documentId);
    void KnowledgeDocumentDeleted(string documentId);
    void MemoryChanged(string memoryId);
    void MemoryDeleted(string memoryId);
}

/// <summary>Місток KB → Embedding Service: семантичний пошук лише по базі знань (без рекурсії у FTS).</summary>
public interface IKnowledgeSemanticSearch
{
    /// <summary>Фактичний режим для поточного стану: FTS_ONLY, SEMANTIC_ONLY або HYBRID (AUTO уже розкрито).</summary>
    string ResolveSearchMode();
    Task<IReadOnlyList<SearchHit>> SearchKnowledgeAsync(string query, int limit, SearchOptions options, CancellationToken cancellationToken = default);
    EmbeddingFusionOptions Fusion { get; }
}
